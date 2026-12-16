using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using ACE.Common;
using MySqlConnector;

namespace ACE.DbTool
{
    public static class WorldDbTool
    {
        private const int RowsPerInsert = 500;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly Regex AutoIncrementRegex = new Regex(@" AUTO_INCREMENT=\d+\b", RegexOptions.Compiled);

        private sealed class ColumnInfo
        {
            public string Name;
            public string DataType;
        }

        public static (string ConnectionString, string Database, string Host) BuildConnection(string configPath, string databaseOverride, bool includeDatabase = true)
        {
            if (!File.Exists(configPath))
                throw new FileNotFoundException($"Config file not found: {configPath}");

            ConfigManager.Initialize(configPath);

            var world = ConfigManager.Config.MySql.World;
            var database = string.IsNullOrWhiteSpace(databaseOverride) ? world.Database : databaseOverride;

            var builder = new MySqlConnectionStringBuilder
            {
                Server = world.Host,
                Port = world.Port,
                UserID = world.Username,
                Password = world.Password,
                DefaultCommandTimeout = 0,
                TreatTinyAsBoolean = false,
                AllowZeroDateTime = true,
                ConvertZeroDateTime = false,
                SslMode = MySqlSslMode.None,
                AllowPublicKeyRetrieval = true,
                AllowUserVariables = true,
                CharacterSet = "utf8mb4"
            };

            if (includeDatabase)
                builder.Database = database;

            return (builder.ConnectionString, database, $"{world.Host}:{world.Port}");
        }

        public static (int Tables, long Rows) Export(string connectionString, string database, string outDir)
        {
            var tablesDir = Path.Combine(outDir, "tables");
            Directory.CreateDirectory(outDir);
            Directory.CreateDirectory(tablesDir);

            using var conn = new MySqlConnection(connectionString);
            conn.Open();

            // Consistent point-in-time snapshot across all tables
            using (var txCmd = new MySqlCommand("SET SESSION TRANSACTION ISOLATION LEVEL REPEATABLE READ; START TRANSACTION WITH CONSISTENT SNAPSHOT;", conn))
                txCmd.ExecuteNonQuery();

            try
            {
                var tables = ReadTableNames(conn, database);
                var columnsByTable = ReadColumns(conn, database);
                var primaryKeysByTable = ReadPrimaryKeys(conn, database);

                WriteSchemaFile(conn, tables, Path.Combine(outDir, "schema.sql"));

                var expectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long totalRows = 0;

                foreach (var table in tables)
                {
                    var fileName = $"{table}.sql";
                    expectedFiles.Add(fileName);

                    var cols = columnsByTable[table];
                    var orderCols = primaryKeysByTable.TryGetValue(table, out var pk) && pk.Count > 0
                        ? pk
                        : cols.Select(c => c.Name).ToList();

                    totalRows += WriteTableFile(conn, table, cols, orderCols, Path.Combine(tablesDir, fileName));
                }

                // Remove stale table files left over from dropped tables
                foreach (var existing in Directory.GetFiles(tablesDir, "*.sql"))
                {
                    if (!expectedFiles.Contains(Path.GetFileName(existing)))
                        File.Delete(existing);
                }

                return (tables.Count, totalRows);
            }
            finally
            {
                using var endCmd = new MySqlCommand("COMMIT;", conn);
                endCmd.ExecuteNonQuery();
            }
        }

        public static (int Tables, long Statements) Import(string connectionString, string database, string inDir, bool force)
        {
            var schemaPath = Path.Combine(inDir, "schema.sql");
            var tablesDir = Path.Combine(inDir, "tables");

            if (!File.Exists(schemaPath))
                throw new FileNotFoundException($"Missing schema.sql in {inDir}");
            if (!Directory.Exists(tablesDir))
                throw new DirectoryNotFoundException($"Missing tables directory in {inDir}");

            using var conn = new MySqlConnection(connectionString);
            conn.Open();

            var escapedDb = EscapeId(database);

            using (var cmd = new MySqlCommand($"CREATE DATABASE IF NOT EXISTS {escapedDb} CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;", conn))
                cmd.ExecuteNonQuery();

            var existingTables = ReadTableNames(conn, database);
            if (existingTables.Count > 0 && !force)
                throw new InvalidOperationException($"Database '{database}' already has {existingTables.Count} tables. Pass --force to overwrite.");

            using (var cmd = new MySqlCommand($"USE {escapedDb}; SET FOREIGN_KEY_CHECKS=0; SET UNIQUE_CHECKS=0; SET SQL_MODE='NO_AUTO_VALUE_ON_ZERO';", conn))
                cmd.ExecuteNonQuery();

            long statements = 0;

            try
            {
                // Drop existing tables first so removed tables don't linger across imports
                foreach (var oldTable in existingTables)
                {
                    using var dropCmd = new MySqlCommand($"DROP TABLE IF EXISTS {EscapeId(oldTable)};", conn);
                    dropCmd.ExecuteNonQuery();
                }

                statements += ExecuteSqlFile(conn, schemaPath);

                // schema.sql re-enables foreign key checks for standalone use; turn them off while loading tables in alphabetical order
                using (var fkOff = new MySqlCommand("SET FOREIGN_KEY_CHECKS=0;", conn))
                    fkOff.ExecuteNonQuery();

                var tableFiles = Directory.GetFiles(tablesDir, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();

                foreach (var file in tableFiles)
                    statements += ExecuteSqlFile(conn, file);

                return (tableFiles.Count, statements);
            }
            finally
            {
                using var restoreCmd = new MySqlCommand("SET UNIQUE_CHECKS=1; SET FOREIGN_KEY_CHECKS=1;", conn);
                restoreCmd.ExecuteNonQuery();
            }
        }

        public static int Pack(string inDir, string outFile)
        {
            var schemaPath = Path.Combine(inDir, "schema.sql");
            var tablesDir = Path.Combine(inDir, "tables");

            if (!File.Exists(schemaPath))
                throw new FileNotFoundException($"Missing schema.sql in {inDir}");
            if (!Directory.Exists(tablesDir))
                throw new DirectoryNotFoundException($"Missing tables directory in {inDir}");

            var parent = Path.GetDirectoryName(outFile);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            var tableFiles = Directory.GetFiles(tablesDir, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();

            using var writer = new StreamWriter(outFile, false, Utf8NoBom) { NewLine = "\n" };

            writer.WriteLine("SET NAMES utf8mb4;");
            writer.WriteLine("SET FOREIGN_KEY_CHECKS=0;");
            writer.WriteLine("SET UNIQUE_CHECKS=0;");
            writer.WriteLine("SET SQL_MODE='NO_AUTO_VALUE_ON_ZERO';");
            writer.WriteLine();
            CopyFileLines(schemaPath, writer);
            writer.WriteLine();
            writer.WriteLine("SET FOREIGN_KEY_CHECKS=0;");

            foreach (var file in tableFiles)
            {
                writer.WriteLine();
                CopyFileLines(file, writer);
            }

            writer.WriteLine();
            writer.WriteLine("SET UNIQUE_CHECKS=1;");
            writer.WriteLine("SET FOREIGN_KEY_CHECKS=1;");

            return tableFiles.Count;
        }

        private static List<string> ReadTableNames(MySqlConnection conn, string database)
        {
            var tables = new List<string>();
            using var cmd = new MySqlCommand(
                "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME;", conn);
            cmd.Parameters.AddWithValue("@db", database);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                tables.Add(reader.GetString(0));

            tables.Sort(StringComparer.Ordinal);
            return tables;
        }

        private static Dictionary<string, List<ColumnInfo>> ReadColumns(MySqlConnection conn, string database)
        {
            var map = new Dictionary<string, List<ColumnInfo>>(StringComparer.Ordinal);
            using var cmd = new MySqlCommand(
                "SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db AND EXTRA NOT LIKE '%GENERATED%' ORDER BY TABLE_NAME, ORDINAL_POSITION;", conn);
            cmd.Parameters.AddWithValue("@db", database);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var table = reader.GetString(0);
                if (!map.TryGetValue(table, out var list))
                    map[table] = list = new List<ColumnInfo>();

                list.Add(new ColumnInfo { Name = reader.GetString(1), DataType = reader.GetString(2).ToLowerInvariant() });
            }

            return map;
        }

        private static Dictionary<string, List<string>> ReadPrimaryKeys(MySqlConnection conn, string database)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            using var cmd = new MySqlCommand(
                "SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA = @db AND CONSTRAINT_NAME = 'PRIMARY' ORDER BY TABLE_NAME, ORDINAL_POSITION;", conn);
            cmd.Parameters.AddWithValue("@db", database);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var table = reader.GetString(0);
                if (!map.TryGetValue(table, out var list))
                    map[table] = list = new List<string>();

                list.Add(reader.GetString(1));
            }

            return map;
        }

        private static void WriteSchemaFile(MySqlConnection conn, List<string> tables, string path)
        {
            using var writer = new StreamWriter(path, false, Utf8NoBom) { NewLine = "\n" };

            writer.WriteLine("SET FOREIGN_KEY_CHECKS=0;");
            writer.WriteLine();

            foreach (var table in tables)
            {
                using var cmd = new MySqlCommand($"SHOW CREATE TABLE {EscapeId(table)};", conn);
                using var reader = cmd.ExecuteReader();
                reader.Read();
                var ddl = reader.GetString(1).Replace("\r\n", "\n");
                ddl = AutoIncrementRegex.Replace(ddl, "");

                writer.WriteLine($"DROP TABLE IF EXISTS {EscapeId(table)};");
                writer.Write(ddl);
                writer.WriteLine(";");
                writer.WriteLine();
            }

            writer.WriteLine("SET FOREIGN_KEY_CHECKS=1;");
        }

        private static long WriteTableFile(MySqlConnection conn, string table, List<ColumnInfo> cols, List<string> orderCols, string path)
        {
            var colList = string.Join(", ", cols.Select(c => EscapeId(c.Name)));
            var orderList = string.Join(", ", orderCols.Select(EscapeId));
            var insertHeader = $"INSERT INTO {EscapeId(table)} ({colList}) VALUES";

            // the server sends FLOAT values with only 6 significant digits unless they are cast
            var selectList = string.Join(", ", cols.Select(c => c.DataType == "float" ? $"CAST({EscapeId(c.Name)} AS DOUBLE)" : EscapeId(c.Name)));

            using var cmd = new MySqlCommand($"SELECT {selectList} FROM {EscapeId(table)} ORDER BY {orderList};", conn);
            using var reader = cmd.ExecuteReader();
            using var writer = new StreamWriter(path, false, Utf8NoBom) { NewLine = "\n" };

            var sb = new StringBuilder(512);
            long rowCount = 0;
            var inChunk = 0;

            while (reader.Read())
            {
                if (inChunk == 0)
                    writer.WriteLine(insertHeader);
                else
                    writer.WriteLine(",");

                sb.Clear();
                sb.Append('(');

                for (var i = 0; i < cols.Count; i++)
                {
                    if (i > 0)
                        sb.Append(',');

                    AppendSqlValue(sb, reader.GetValue(i), cols[i].DataType);
                }

                sb.Append(')');
                writer.Write(sb.ToString());

                rowCount++;
                inChunk++;

                if (inChunk >= RowsPerInsert)
                {
                    writer.WriteLine(";");
                    inChunk = 0;
                }
            }

            if (inChunk > 0)
                writer.WriteLine(";");
            else if (rowCount == 0)
                writer.WriteLine($"-- Empty table: {table}");

            return rowCount;
        }

        private static long ExecuteSqlFile(MySqlConnection conn, string path)
        {
            var sb = new StringBuilder();
            long executed = 0;

            // Every exported tuple escapes newlines, so a line ending with ';' is always a statement terminator
            foreach (var rawLine in File.ReadLines(path, Utf8NoBom))
            {
                if (sb.Length == 0 && (string.IsNullOrWhiteSpace(rawLine) || rawLine.StartsWith("--", StringComparison.Ordinal)))
                    continue;

                sb.Append(rawLine);
                sb.Append('\n');

                if (rawLine.EndsWith(";", StringComparison.Ordinal))
                {
                    using var cmd = new MySqlCommand(sb.ToString(), conn);
                    cmd.ExecuteNonQuery();
                    sb.Clear();
                    executed++;
                }
            }

            if (sb.Length > 0)
            {
                using var cmd = new MySqlCommand(sb.ToString(), conn);
                cmd.ExecuteNonQuery();
                executed++;
            }

            return executed;
        }

        private static void CopyFileLines(string srcPath, StreamWriter writer)
        {
            foreach (var line in File.ReadLines(srcPath, Utf8NoBom))
                writer.WriteLine(line);
        }

        private static void AppendSqlValue(StringBuilder sb, object value, string dataType)
        {
            if (value == null || value is DBNull)
            {
                sb.Append("NULL");
                return;
            }

            if (dataType == "bit")
            {
                var bits = Convert.ToUInt64(value, CultureInfo.InvariantCulture);
                sb.Append("b'").Append(Convert.ToString((long)bits, 2)).Append('\'');
                return;
            }

            // selected as double, written as the shortest text of the stored float
            if (dataType == "float")
                value = Convert.ToSingle(value, CultureInfo.InvariantCulture);

            switch (value)
            {
                case bool b:
                    sb.Append(b ? '1' : '0');
                    break;
                case sbyte or byte or short or ushort or int or uint or long or ulong:
                    sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
                case float f:
                    sb.Append((f == 0f ? 0f : f).ToString("G", CultureInfo.InvariantCulture));
                    break;
                case double d:
                    sb.Append((d == 0d ? 0d : d).ToString("G", CultureInfo.InvariantCulture));
                    break;
                case decimal m:
                    sb.Append(m.ToString(CultureInfo.InvariantCulture));
                    break;
                case DateTime dt:
                    sb.Append('\'').Append(dt.Ticks % TimeSpan.TicksPerSecond == 0
                        ? dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                        : dt.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)).Append('\'');
                    break;
                case MySqlDateTime mdt:
                    sb.Append('\'');
                    if (mdt.IsValidDateTime)
                        sb.Append(mdt.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                    else
                        sb.Append("0000-00-00 00:00:00");
                    sb.Append('\'');
                    break;
                case byte[] bytes:
                    if (bytes.Length == 0)
                        sb.Append("X''");
                    else
                    {
                        sb.Append("0x");
                        foreach (var b in bytes)
                            sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                    }
                    break;
                case string s:
                    AppendEscapedString(sb, s);
                    break;
                default:
                    AppendEscapedString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
            }
        }

        private static void AppendEscapedString(StringBuilder sb, string s)
        {
            sb.Append('\'');

            foreach (var ch in s)
            {
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\'': sb.Append("\\'"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\0': sb.Append("\\0"); break;
                    case '\u001a': sb.Append("\\Z"); break;
                    default: sb.Append(ch); break;
                }
            }

            sb.Append('\'');
        }

        private static string EscapeId(string identifier) => $"`{identifier.Replace("`", "``")}`";
    }
}
