using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;

namespace ACE.Server.Tests
{
    /// <summary>
    /// ChanceTable only checks itself the first time it is rolled, and then only logs.
    /// These find every table in the server and check them all up front, for each ruleset.
    /// </summary>
    [TestClass]
    public class ChanceTableTests
    {
        // the same tolerance ChanceTable.VerifyTable logs at
        private const decimal Threshold = 0.0000001M;

        // left empty outside CustomDM, which is the only ruleset that rolls them
        private static readonly string[] CustomDMTables = { "Robe_NumCantrips", "clothArmorCantrips", "spellSelectionGroup21", "AmmoWcids." };

        // the pre-ToD weapon tables, whose T1 tables are left empty in EoR
        private static readonly string[] LegacyWeaponTypes = { "AxeWcids", "DaggerWcids", "MaceWcids", "SpearWcids", "StaffWcids", "SwordWcids", "UnarmedWcids" };

        /// <summary>
        /// The tables are built by static constructors which read the ruleset,
        /// so each ruleset gets its own copy of the ACE assemblies
        /// </summary>
        private class RulesetContext : AssemblyLoadContext
        {
            public RulesetContext(Ruleset ruleset) : base(ruleset.ToString()) { }

            protected override Assembly Load(AssemblyName name)
            {
                if (!name.Name.StartsWith("ACE."))
                    return null;

                return LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, $"{name.Name}.dll"));
            }
        }

        [DataTestMethod]
        [DataRow(Ruleset.EoR)]
        [DataRow(Ruleset.Infiltration)]
        [DataRow(Ruleset.CustomDM)]
        public void ChanceTablesCanBeRolled(Ruleset ruleset)
        {
            var wrong = new List<string>();
            var count = 0;

            foreach (var (name, table) in FindTables(ruleset))
            {
                count++;

                if (ruleset != Ruleset.CustomDM && CustomDMTables.Any(name.Contains))
                    continue;

                // the pre-ToD low level bows
                if (ruleset == Ruleset.EoR && name.StartsWith("BowWcids") && name.EndsWith(".T1_Chances"))
                    continue;

                if (ruleset == Ruleset.EoR && LegacyWeaponTypes.Any(name.StartsWith) && name.Contains("_T1"))
                    continue;

                var isChance = table.GetType().GetField("TableType", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(table).ToString() == "Chance";
                var chances = ((IEnumerable)table).Cast<ITuple>().Select(i => (float)i[1]).ToList();

                if (chances.Any(i => i < 0))
                    wrong.Add($"{name} has a negative chance");

                if (!chances.Any(i => i > 0))
                    wrong.Add($"{name} has nothing to roll");
                else if (isChance)
                {
                    var total = chances.Sum(i => (decimal)i);
                    if (Math.Abs(1.0M - total) > Threshold)
                        wrong.Add($"{name} adds up to {total}");
                }
            }

            // so a change to how they are declared can't quietly leave nothing to check
            Assert.IsTrue(count > 300, $"only found {count} chance tables");
            Assert.AreEqual(0, wrong.Count, "\n" + string.Join("\n", wrong));
        }

        private static List<(string Name, object Table)> FindTables(Ruleset ruleset)
        {
            var context = new RulesetContext(ruleset);
            var server = context.LoadFromAssemblyName(new AssemblyName("ACE.Server"));
            var common = context.LoadFromAssemblyName(new AssemblyName("ACE.Common"));

            var configuration = Activator.CreateInstance(common.GetType("ACE.Common.MasterConfiguration"));
            var gameConfiguration = Activator.CreateInstance(common.GetType("ACE.Common.GameConfiguration"));
            var rulesetProperty = gameConfiguration.GetType().GetProperty("WorldRuleset");
            rulesetProperty.SetValue(gameConfiguration, Enum.Parse(rulesetProperty.PropertyType, ruleset.ToString()));
            configuration.GetType().GetProperty("Server").SetValue(configuration, gameConfiguration);

            var configManager = common.GetType("ACE.Common.ConfigManager");
            configManager.GetMethod("Initialize", new[] { configuration.GetType() }).Invoke(null, new[] { configuration });

            // CantripChance scales its tables by properties when it loads: use the defaults instead of asking the database
            server.GetType("ACE.Server.Managers.DefaultPropertyManager").GetMethod("LoadDefaultProperties").Invoke(null, null);

            var tables = new List<(string, object)>();

            foreach (var type in server.GetTypes())
            {
                // GemCountChance is built from the world database
                if (type.ContainsGenericParameters || type.Name == "GemCountChance")
                    continue;

                var fields = type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

                foreach (var field in fields.Where(i => MayHoldChanceTable(i.FieldType)))
                    Collect(tables, $"{type.Name}.{field.Name}", field.GetValue(null));
            }

            return tables;
        }

        private static bool IsChanceTable(Type type)
        {
            return type.IsGenericType && type.GetGenericTypeDefinition().FullName == "ACE.Server.Factories.Entity.ChanceTable`1";
        }

        private static bool MayHoldChanceTable(Type type)
        {
            if (type.IsArray)
                return MayHoldChanceTable(type.GetElementType());

            return IsChanceTable(type) || type.IsGenericType && type.GetGenericArguments().Any(MayHoldChanceTable);
        }

        private static void Collect(List<(string, object)> tables, string name, object value)
        {
            if (value == null)
                return;

            if (IsChanceTable(value.GetType()))
                tables.Add((name, value));
            else if (value is IDictionary dictionary)
            {
                foreach (DictionaryEntry entry in dictionary)
                    Collect(tables, $"{name}[{entry.Key}]", entry.Value);
            }
            else if (value is IEnumerable enumerable)
            {
                var i = 0;
                foreach (var item in enumerable)
                    Collect(tables, $"{name}[{i++}]", item);
            }
        }
    }
}
