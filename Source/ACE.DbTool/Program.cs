using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ACE.DbTool
{
    public static class Program
    {
        private const string Usage =
@"ACE.DbTool export --config <Config.js> [--world-db <name>] --out <folder>
ACE.DbTool import --config <Config.js> [--world-db <name>] --in <folder> [--force]
ACE.DbTool pack --in <folder> --out <file.sql>

  export  writes schema.sql and one deterministic PK-sorted SQL file per table under <folder>/tables/.
  import  loads schema.sql and tables/*.sql into the target MySQL/MariaDB database (--force overwrites existing tables).
  pack    combines schema.sql and tables/*.sql into a single standalone .sql file for release archives.";

        public static int Main(string[] args)
        {
            if (args.Length == 0 || args[0] == "-h" || args[0] == "--help")
            {
                Console.WriteLine(Usage);
                return 0;
            }

            try
            {
                var sw = Stopwatch.StartNew();

                switch (args[0].ToLowerInvariant())
                {
                    case "export":
                        return RunExport(args, sw);
                    case "import":
                        return RunImport(args, sw);
                    case "pack":
                        return RunPack(args, sw);
                    default:
                        Console.Error.WriteLine($"Unknown command '{args[0]}'.");
                        Console.WriteLine(Usage);
                        return 2;
                }
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
        }

        private static int RunExport(string[] args, Stopwatch sw)
        {
            var opts = ParseArgs(args, new[] { "--config", "--world-db", "--out" });
            var configPath = Require(opts, "--config");
            var outDir = Path.GetFullPath(Require(opts, "--out"));
            opts.TryGetValue("--world-db", out var dbOverride);

            var (connStr, database, host) = WorldDbTool.BuildConnection(configPath, dbOverride);
            var (tables, rows) = WorldDbTool.Export(connStr, database, outDir);

            Console.WriteLine($"Exported {database} on {host} -> {outDir} ({tables} tables, {rows.ToString("N0", CultureInfo.InvariantCulture)} rows) in {sw.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)}s.");
            return 0;
        }

        private static int RunImport(string[] args, Stopwatch sw)
        {
            var opts = ParseArgs(args, new[] { "--config", "--world-db", "--in" }, new[] { "--force" }, out var flags);
            var configPath = Require(opts, "--config");
            var inDir = Path.GetFullPath(Require(opts, "--in"));
            opts.TryGetValue("--world-db", out var dbOverride);

            var (connStr, database, host) = WorldDbTool.BuildConnection(configPath, dbOverride, includeDatabase: false);
            var (tables, statements) = WorldDbTool.Import(connStr, database, inDir, flags.Contains("--force"));

            Console.WriteLine($"Imported {inDir} -> {database} on {host} ({tables} tables, {statements.ToString("N0", CultureInfo.InvariantCulture)} statements) in {sw.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)}s.");
            return 0;
        }

        private static int RunPack(string[] args, Stopwatch sw)
        {
            var opts = ParseArgs(args, new[] { "--in", "--out" });
            var inDir = Path.GetFullPath(Require(opts, "--in"));
            var outFile = Path.GetFullPath(Require(opts, "--out"));

            var tables = WorldDbTool.Pack(inDir, outFile);
            var size = new FileInfo(outFile).Length;

            Console.WriteLine($"Packed {inDir} -> {outFile} ({tables} tables, {size.ToString("N0", CultureInfo.InvariantCulture)} bytes) in {sw.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)}s.");
            return 0;
        }

        private static Dictionary<string, string> ParseArgs(string[] args, string[] valueOptions, string[] flagOptions = null)
        {
            return ParseArgs(args, valueOptions, flagOptions, out _);
        }

        private static Dictionary<string, string> ParseArgs(string[] args, string[] valueOptions, string[] flagOptions, out HashSet<string> flags)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            flags = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];

                if (valueOptions.Contains(arg))
                {
                    if (i + 1 >= args.Length)
                        throw new ArgumentException($"{arg} needs a value.");

                    values[arg] = args[++i];
                }
                else if (flagOptions != null && flagOptions.Contains(arg))
                    flags.Add(arg);
                else
                    throw new ArgumentException($"Unexpected argument: {arg}");
            }

            return values;
        }

        private static string Require(Dictionary<string, string> opts, string name)
        {
            if (!opts.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"Missing required option {name}.");

            return value;
        }
    }
}
