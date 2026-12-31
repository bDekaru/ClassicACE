using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.CreatureGeneration;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    [TestClass]
    public class CreatureGenerationTests
    {
        private static MasterConfiguration prevConfig;

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            prevConfig = ConfigManager.Config;
            var config = new MasterConfiguration();
            config.Server.WorldRuleset = Ruleset.CustomDM;
            ConfigManager.Initialize(config);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        private static string ShippedFolder =>Path.Combine(AppContext.BaseDirectory, "CreatureGeneration", "Data", "families");

        private static string ShippedCurve => Path.Combine(AppContext.BaseDirectory, "CreatureGeneration", "Data", "curve.json");

        private static LadderRung Rung(uint wcid, string name, int min, int max, string stage = "free", string archetype = "melee") =>
            new() { Wcid = wcid, Name = name, Stage = stage, Archetype = archetype, Levels = new[] { min, max } };

        private static CreatureFamily Family(params LadderRung[] rungs) => new()
        {
            Family = "test",
            Levels = new[] { 1, 100 },
            Stages = { ["free"] = new FamilyStage(), ["group"] = new FamilyStage { Group = "standard" } },
            Ladder = rungs.ToList()
        };

        private static string FamilyJson(string family, string rungs) =>
            "{ \"family\": \"" + family + "\", \"levels\": [1, 50], \"stages\": { \"free\": {} }, \"ladder\": [" + rungs + "] }";

        private static string RungJson(int wcid, string name, int min, int max) =>
            "{ \"wcid\": " + wcid + ", \"name\": \"" + name + "\", \"stage\": \"free\", \"archetype\": \"melee\", \"levels\": [" + min + ", " + max + "] }";

        private static string WriteFolder(params (string file, string json)[] files)
        {
            var folder = Path.Combine(Path.GetTempPath(), "creaturegen-" + Guid.NewGuid());
            Directory.CreateDirectory(folder);

            foreach (var (file, json) in files)
                File.WriteAllText(Path.Combine(folder, file), json);

            return folder;
        }

        [TestMethod]
        public void ShippedFamilies_LoadWithoutProblems()
        {
            var set = CreatureFamilySet.Load(ShippedFolder, null, out var problems);

            Assert.AreEqual(0, problems.Count, string.Join("; ", problems));
            CollectionAssert.AreEquivalent(new[] { "drudge-aerbax", "drudge-free", "drudge-virindi" }, set.Families.Select(f => f.Family).ToList());

            Assert.IsTrue(set.TryGetRung(1631, out var family, out var rung));
            Assert.AreEqual("drudge-virindi", family.Family);
            Assert.AreEqual("Drudge Servant", rung.Name);

            Assert.IsTrue(set.TryGetRung(1407, out _, out var variantRung), "a converted Slave variant belongs to the Robber rung");
            Assert.AreEqual("Drudge Robber", variantRung.Name);
        }

        [TestMethod]
        public void ShippedFamilies_SeraphsAreAStandardGroup()
        {
            var set = CreatureFamilySet.Load(ShippedFolder, null, out _);

            Assert.IsTrue(set.TryGetRung(22899, out var family, out var seraph));
            Assert.AreEqual(6, family.Stages[seraph.Stage].HealthFactor());
        }

        [TestMethod]
        public void Validate_SoundFamily_HasNoErrors()
        {
            var family = Family(Rung(1, "A", 1, 5), Rung(2, "B", 6, 10), Rung(3, "C", 5, 20, archetype: "caster"));

            Assert.AreEqual(0, family.Validate().Count);
        }

        [TestMethod]
        public void Validate_FlagsGapsAndOverlapsWithinOneLadderOnly()
        {
            Assert.AreEqual(1, Family(Rung(1, "A", 1, 5), Rung(2, "B", 7, 10)).Validate().Count, "gap");
            Assert.AreEqual(1, Family(Rung(1, "A", 1, 6), Rung(2, "B", 6, 10)).Validate().Count, "overlap");
            Assert.AreEqual(0, Family(Rung(1, "A", 1, 6), Rung(2, "B", 3, 10, stage: "group")).Validate().Count, "other stage");
            Assert.AreEqual(0, Family(Rung(1, "A", 1, 6), Rung(2, "B", 3, 10, archetype: "archer")).Validate().Count, "other archetype");
        }

        [TestMethod]
        public void Validate_FlagsBadValues()
        {
            Assert.IsTrue(Family(Rung(1, "A", 1, 5), Rung(1, "B", 6, 9)).Validate().Any(e => e.Contains("twice")));
            Assert.IsTrue(Family(Rung(1, "A", 1, 5, stage: "nowhere")).Validate().Any(e => e.Contains("stage")));
            Assert.IsTrue(Family(Rung(1, "A", 1, 5, archetype: "tank")).Validate().Any(e => e.Contains("archetype")));
            Assert.IsTrue(Family(Rung(1, "A", 0, 5)).Validate().Any(e => e.Contains("outside")));

            var family = Family(Rung(1, "A", 1, 5));
            family.Stages["group"].Group = "huge";
            Assert.IsTrue(family.Validate().Any(e => e.Contains("group must be")));

            family = Family(Rung(1, "A", 1, 5));
            family.Levels = new[] { 1, CreatureFamily.MaxLevel + 1 };
            Assert.IsTrue(family.Validate().Any(e => e.Contains("levels")));
        }

        [TestMethod]
        public void ChooseRung_KeepsTheRungWhoseRangeFitsAndOtherwiseTakesTheNearest()
        {
            var a = Rung(1, "A", 1, 5);
            var b = Rung(2, "B", 6, 10);
            var other = Rung(3, "C", 1, 20, archetype: "caster");
            var family = Family(a, b, other);

            Assert.AreSame(a, family.ChooseRung(b, 3));
            Assert.AreSame(b, family.ChooseRung(a, 8));
            Assert.AreSame(b, family.ChooseRung(a, 40), "beyond the ladder takes the end rung");
            Assert.AreSame(a, family.ChooseRung(b, 0), "below the ladder takes the first rung");
            Assert.AreSame(other, family.ChooseRung(other, 50), "never leaves the archetype");
        }

        [TestMethod]
        public void Load_SkipsOnlyTheFamilyThatFails()
        {
            var folder = WriteFolder(
                ("a.json", FamilyJson("a", RungJson(1, "One", 1, 10))),
                ("b.json", FamilyJson("b", RungJson(1, "One", 1, 10))),
                ("c.json", FamilyJson("c", RungJson(3, "Three", 1, 5) + "," + RungJson(4, "Four", 8, 10))),
                ("d.json", "{ not json"),
                ("e.json", FamilyJson("e", RungJson(5, "Five", 1, 10))),
                ("f.json", FamilyJson("f", RungJson(6, "Six", 1, 10)).Replace("\"levels\": [1, 50]", "\"points\": null, \"levels\": [1, 50]")),
                ("g.json", FamilyJson("g", RungJson(7, "Seven", 1, 10)).Replace("\"family\"", "\"famly\"")));

            try
            {
                var set = CreatureFamilySet.Load(folder, null, out var problems);

                CollectionAssert.AreEqual(new[] { "a", "e" }, set.Families.Select(f => f.Family).ToList());
                Assert.IsTrue(problems.Any(p => p.StartsWith("b.json") && p.Contains("already in family a")));
                Assert.IsTrue(problems.Any(p => p.StartsWith("c.json") && p.Contains("gap")));
                Assert.IsTrue(problems.Any(p => p.StartsWith("d.json")));
                Assert.IsTrue(problems.Any(p => p.StartsWith("f.json")), "null content");
                Assert.IsTrue(problems.Any(p => p.StartsWith("g.json")), "misspelled key");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [TestMethod]
        public void Load_MissingFolder_IsReportedNotThrown()
        {
            var set = CreatureFamilySet.Load(Path.Combine(Path.GetTempPath(), "creaturegen-missing-" + Guid.NewGuid()), null, out var problems);

            Assert.AreEqual(0, set.Families.Count);
            Assert.AreEqual(1, problems.Count);
        }

        [TestMethod]
        public void Load_ChecksTheLadderAgainstTheWeenies()
        {
            var folder = WriteFolder(
                ("a.json", FamilyJson("a", RungJson(1, "One", 1, 10))),
                ("b.json", FamilyJson("b", RungJson(2, "Two", 1, 10))),
                ("c.json", FamilyJson("c", RungJson(3, "Three", 1, 10).Replace("}", ", \"variants\": [4] }"))));

            try
            {
                var set = CreatureFamilySet.Load(folder, wcid => wcid switch { 1 => "One", 2 => "Deux", 3 => "Three", 4 => "Other", _ => null }, out var problems);

                CollectionAssert.AreEqual(new[] { "a" }, set.Families.Select(f => f.Family).ToList());
                Assert.IsTrue(problems.Any(p => p.StartsWith("b.json") && p.Contains("named Deux")));
                Assert.IsTrue(problems.Any(p => p.StartsWith("c.json") && p.Contains("weenie 4 is named Other")), "a variant must carry the rung's name");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        private static CreatureCurve SoundCurve() => new()
        {
            Variance = 0.7,
            PowerupTime = 1,
            Levels = Enumerable.Range(1, CreatureCurve.MaxLevel).Select(l => new CurveLevel
            {
                Level = l, Health = 100 + l, Attack = 20 + l, MeleeDefense = 70 + l, MissileDefense = 60 + l, MagicDefense = 30 + l, Armor = 16, ArcherAttack = 10 + l, CasterAttack = 15 + l, SpellDamage = 2 + l, Damage = 17 + l, Cycle = 2, Stamina = 120, Deception = 45 + l,
                Attributes = new CurveAttributes { Strength = 20, Endurance = 20, Coordination = 20, Focus = 20, Self = 20, Quickness = 20 }
            }).ToList()
        };

        [TestMethod]
        public void FactorOf_IsTheMeanOfTheFlagsAndOneForWhatTheTableLacks()
        {
            var level = new CurveLevel { TypeFactors = new() { ["Slash"] = 1.0, ["Pierce"] = 1.5, ["Fire"] = 0.7 } };

            Assert.AreEqual(1.5, level.FactorOf(DamageType.Pierce), 1e-9);
            Assert.AreEqual(3.2 / 3, level.FactorOf(DamageType.Slash | DamageType.Fire | DamageType.Pierce), 1e-9, "the mean of 1.0, 0.7 and 1.5");
            Assert.AreEqual(1.25, level.FactorOf(DamageType.Slash | DamageType.Pierce), 1e-9);
            Assert.AreEqual(1.0, level.FactorOf(DamageType.Bludgeon), "not in the table");
            Assert.AreEqual(1.0, level.FactorOf(DamageType.Nether), "not a type the table covers");
            Assert.AreEqual(1.0, level.FactorOf(DamageType.Undef));
        }

        [TestMethod]
        public void ShippedCurve_LoadsAndGrowsWithLevel()
        {
            var curve = CreatureCurve.Load(ShippedCurve);

            Assert.AreEqual(1, curve.At(1).Level);
            Assert.AreEqual(CreatureCurve.MaxLevel, curve.At(CreatureCurve.MaxLevel).Level);
            Assert.IsNull(curve.At(0));
            Assert.IsNull(curve.At(CreatureCurve.MaxLevel + 1), "above the last level the curve is not measured");

            for (var level = 2; level <= CreatureCurve.MaxLevel; level++)
            {
                var (below, row) = (curve.At(level - 1), curve.At(level));

                Assert.IsTrue(row.Health >= below.Health && row.Attack >= below.Attack && row.Damage >= below.Damage, $"level {level} is easier than level {level - 1}");
                Assert.IsTrue(level <= 100 || (row.Health > below.Health && row.Attack > below.Attack && row.MeleeDefense > below.MeleeDefense && row.Damage > below.Damage), $"level {level} does not grow above the level cap");
            }
        }

        [TestMethod]
        public void Validate_Curve_FlagsMissingRowsAndBadValues()
        {
            Assert.AreEqual(0, SoundCurve().Validate().Count);

            var curve = SoundCurve();
            curve.Levels.RemoveAt(50);
            Assert.AreEqual(1, curve.Validate().Count, "a missing row");

            curve = SoundCurve();
            curve.Levels[9].Health = 0;
            curve.Levels[19].Attributes = null;
            curve.Levels[29].Cycle = 0;
            curve.Variance = 0;
            Assert.AreEqual(4, curve.Validate().Count, "a zero health, no attributes, no cycle, no variance");

            curve = SoundCurve();
            curve.Levels[4].TypeFactors["Fire"] = 0;
            curve.Levels[5].TypeFactors["Acid"] = double.NaN;
            Assert.AreEqual(2, curve.Validate().Count, "a type factor that is zero or not a number");
        }

        [TestMethod]
        public void Load_Curve_ThrowsOnAnUnusableFile()
        {
            var folder = WriteFolder(("empty.json", "{}"), ("bad.json", "not json"));

            try
            {
                Assert.ThrowsExactly<InvalidDataException>(() => CreatureCurve.Load(Path.Combine(folder, "empty.json")));
                Assert.ThrowsExactly<JsonException>(() => CreatureCurve.Load(Path.Combine(folder, "bad.json")));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [TestMethod]
        public void Build_PutsTheCreatureAtTheLevelWithoutTouchingTheTemplate()
        {
            var bodyParts = new Dictionary<CombatBodyPart, PropertiesBodyPart> { [CombatBodyPart.Head] = new() { BaseArmor = 50, DVal = 10 } };
            var template = new Weenie
            {
                WeenieClassId = 7,
                WeenieType = WeenieType.Creature,
                PropertiesInt = new Dictionary<PropertyInt, int> { [PropertyInt.Level] = 3, [PropertyInt.CreatureType] = 2 },
                PropertiesAttribute = new Dictionary<PropertyAttribute, PropertiesAttribute> { [PropertyAttribute.Strength] = new() { InitLevel = 400, LevelFromCP = 5 } },
                PropertiesBodyPart = bodyParts,
            };

            var curve = SoundCurve();
            var weenie = CreatureGenerator.Build(template, curve, 40);

            Assert.AreEqual(7u, weenie.WeenieClassId);
            Assert.AreEqual(40, weenie.PropertiesInt[PropertyInt.Level]);
            Assert.AreEqual(2, weenie.PropertiesInt[PropertyInt.CreatureType], "the rest of the weenie stays");
            Assert.AreEqual(20u, weenie.PropertiesAttribute[PropertyAttribute.Strength].InitLevel);
            Assert.AreEqual(0u, weenie.PropertiesAttribute[PropertyAttribute.Strength].LevelFromCP);
            Assert.AreEqual(6, weenie.PropertiesAttribute.Count);
            Assert.AreEqual(curve.PowerupTime, weenie.PropertiesFloat[PropertyFloat.PowerupTime]);
            Assert.AreEqual(1.0, weenie.PropertiesFloat[PropertyFloat.ResistFire], "a weenie without a shape takes the same from every type");
            Assert.AreEqual(1.0, weenie.PropertiesFloat[PropertyFloat.ArmorModVsPierce]);
            Assert.AreSame(bodyParts, weenie.PropertiesBodyPart, "finished creatures replace their body parts, the weenie's stay shared");

            Assert.AreEqual(3, template.PropertiesInt[PropertyInt.Level]);
            Assert.AreEqual(400u, template.PropertiesAttribute[PropertyAttribute.Strength].InitLevel);
            Assert.IsNull(template.PropertiesFloat);
        }

        [TestMethod]
        public void Build_ScalesTheShapeSoThatTheBestDamageTypeIsPlain()
        {
            var template = new Weenie
            {
                PropertiesFloat = new Dictionary<PropertyFloat, double> { [PropertyFloat.ResistFire] = 2, [PropertyFloat.ResistCold] = 0.5, [PropertyFloat.ResistAcid] = 0 },
            };

            var floats = CreatureGenerator.Build(template, SoundCurve(), 10).PropertiesFloat;

            Assert.AreEqual(1.0, floats[PropertyFloat.ResistFire], 1e-6);
            Assert.AreEqual(0.25, floats[PropertyFloat.ResistCold], 1e-6);
            Assert.AreEqual(0.5, floats[PropertyFloat.ResistSlash], 1e-6, "a type it does not list");
            Assert.AreEqual(0, floats[PropertyFloat.ResistAcid], "immunities stay");
            Assert.AreEqual(2, template.PropertiesFloat[PropertyFloat.ResistFire]);

            // unarmored against slash: that is the best type, and the difference shows in the resistances
            template.PropertiesFloat = new Dictionary<PropertyFloat, double> { [PropertyFloat.ArmorModVsSlash] = 0 };
            floats = CreatureGenerator.Build(template, SoundCurve(), 10).PropertiesFloat;

            var slash = ACE.Server.WorldObjects.SkillFormula.CalcArmorMod(0) / ACE.Server.WorldObjects.SkillFormula.CalcArmorMod(16);
            Assert.AreEqual(1, floats[PropertyFloat.ResistSlash], 1e-6);
            Assert.AreEqual(1 / slash, floats[PropertyFloat.ResistFire], 1e-6);
            Assert.AreEqual(1, floats[PropertyFloat.ArmorModVsSlash], "the armor is the same against every type");
        }

        [TestMethod]
        public void ShippedTraits_AreSoundAndFollowTheTable()
        {
            var traits = CreatureTraits.Load(Path.Combine(AppContext.BaseDirectory, "CreatureGeneration", "Data", "creature-types.json"));

            Assert.AreEqual("warded", traits[CreatureType.Olthoi].Defense);
            Assert.IsTrue(traits[CreatureType.Golem].Toughness > traits[CreatureType.Zefir].Toughness);
        }

        [TestMethod]
        public void Load_Traits_ThrowsOnABadRow()
        {
            var folder = WriteFolder(("tough.json", "{ \"Rat\": { \"toughness\": 3 } }"), ("style.json", "{ \"Rat\": { \"defense\": \"wet\" } }"),
                ("null.json", "{ \"Rat\": null }"), ("type.json", "{ \"Rats\": { \"tempo\": \"fast\" } }"));

            try
            {
                foreach (var file in new[] { "tough.json", "style.json", "null.json" })
                    Assert.ThrowsExactly<InvalidDataException>(() => CreatureTraits.Load(Path.Combine(folder, file)), file);

                Assert.ThrowsExactly<JsonException>(() => CreatureTraits.Load(Path.Combine(folder, "type.json")));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        private static string ShippedFactions => Path.Combine(AppContext.BaseDirectory, "CreatureGeneration", "Data", "creature-factions.json");

        [TestMethod]
        public void ShippedFactions_SayWhoHelpsWhom()
        {
            var set = CreatureFactionSet.Load(ShippedFactions, region => new[] { region == "Aphus Lassel" ? 0x5B4Au : 0xE0u });
            CreatureFaction Named(CreatureType type, string name, uint? landblock = null) => set.Find(type, 0, name, landblock);

            var clans = Named(CreatureType.Banderling, "Banderling Scout");
            var altered = Named(CreatureType.Banderling, "Banderling Striker");
            var captive = Named(CreatureType.Drudge, "Drudge Slave");
            var renegade = Named(CreatureType.Tumerok, "Tumerok War Monger");
            var warrior = Named(CreatureType.Tumerok, "Tumerok Warrior");
            var director = Named(CreatureType.Virindi, "Virindi Director");

            Assert.AreEqual("Banderling/free", clans.ToString());
            Assert.IsTrue(clans.Helps.Contains(clans));
            Assert.IsTrue(clans.Helps.Contains(altered), "one type, and only one of them serves a power");
            Assert.IsTrue(clans.Helps.Contains(captive) && captive.Helps.Contains(clans), "an alliance counts for both, whoever names it");
            Assert.IsFalse(clans.Helps.Contains(Named(CreatureType.Mosswart, "Mosswart Feeder")), "foes");
            Assert.IsTrue(warrior.Helps.Contains(director), "one allegiance across types");
            Assert.IsFalse(renegade.Helps.Contains(warrior), "one type, but two allegiances");
            Assert.IsTrue(!director.Helps.Contains(renegade) && director.Opposes.Contains(renegade), "a foe of the whole type");
            Assert.AreSame(renegade, Named(CreatureType.Tumerok, "Tumerok Warrior", 0x6549), "the garrison of a renegade stronghold");
            Assert.AreEqual("Golem", Named(CreatureType.Golem, "Any Golem").ToString());
            Assert.IsNull(Named(CreatureType.Drudge, "Drudge Nobody"));

            Assert.AreEqual("Tusker/captive", Named(CreatureType.Tusker, "Tusker Slave").ToString());
            Assert.AreEqual("Tusker/freed", Named(CreatureType.Tusker, "Tusker Slave", 0x5B4A).ToString());
            Assert.AreEqual("Tusker/freed", Named(CreatureType.Tusker, "Freed Tusker Slave").ToString());
        }

        [TestMethod]
        public void Faction_OverridesItsTypesTraits()
        {
            var type = new CreatureTraits { Toughness = 0.8, Defense = "evasive", Tempo = "fast" };
            var faction = new CreatureFaction { Toughness = 1.4, Speed = 1.15 };

            var solo = faction.Over(type, true);
            Assert.AreEqual(1.4, solo.Toughness);
            Assert.AreEqual("evasive", solo.Defense);
            Assert.AreEqual("fast", solo.Tempo);
            Assert.AreEqual(1.15, solo.Speed);

            Assert.AreEqual(0.8, faction.Over(type, false).Toughness, "a group creature's size has its health already");
        }

        [TestMethod]
        public void Load_Factions_ThrowsOnABadEntry()
        {
            string Json(string rats) => "{ \"allegiances\": { \"cult\": \"\" }, \"types\": { \"Rat\": [" + rats + "] } }";
            var folder = WriteFolder(
                ("allegiance.json", Json("{ \"allegiance\": \"none\" }")),
                ("ally.json", Json("{ \"allies\": [\"Mite\"] }")),
                ("speed.json", Json("{ \"speed\": 3 }")),
                ("mixed.json", Json("{ }, { \"family\": \"wild\", \"names\": [\"Red Rat\"] }")),
                ("empty.json", Json("{ \"family\": \"wild\" }")),
                ("twice.json", Json("{ \"family\": \"wild\", \"names\": [\"Red Rat\"] }, { \"family\": \"tame\", \"names\": [\"Red Rat\"] }")),
                ("landblock.json", Json("{ \"landblocks\": [\"Caul\"] }")),
                ("region.json", Json("{ \"region\": \"Nowhere\" }")),
                ("null.json", Json("null")));

            try
            {
                foreach (var file in Directory.GetFiles(folder))
                    Assert.ThrowsExactly<InvalidDataException>(() => CreatureFactionSet.Load(file, _ => Array.Empty<uint>()), file);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [TestMethod]
        public void RunSkillFor_ChangesTheRunRateByTheMultiple()
        {
            double Rate(double skill) => (11 * skill / (skill + 200) + 4) / 4;

            Assert.AreEqual(130, CreatureGenerator.RunSkillFor(130, 1), 1e-9);
            foreach (var speed in new[] { 0.85, 1.15 })
                Assert.AreEqual(Rate(200) * speed, Rate(CreatureGenerator.RunSkillFor(200, speed)), 1e-9);

            Assert.AreEqual(0, CreatureGenerator.RunSkillFor(5, 0.7), 1e-9, "no slower than without the skill");
        }

        [TestMethod]
        public void Traits_KeepTheHealthLostPerKillAndMoveTheHitChances()
        {
            var row = SoundCurve().At(50);
            var plain = new CreatureTraits().Apply(row);
            Assert.AreEqual(row.Health, plain.Health, 1e-9);
            Assert.AreEqual(row.MeleeDefense, plain.MeleeDefense, 1e-9);

            var tough = new CreatureTraits { Toughness = 1.3 }.Apply(row);
            Assert.AreEqual(row.Health * row.Damage, tough.Health * tough.Damage, 1e-6);
            Assert.AreEqual(row.Health * row.SpellDamage, tough.Health * tough.SpellDamage, 1e-6);

            // the plain creature is hit 80% of the time
            double Hit(double defense, double plainDefense) => 1 / (1 + Math.Exp(SkillCheck.CustomDMPlayerAttackFactor * (defense - plainDefense)) * 0.2 / 0.8);
            var elusive = new CreatureTraits { Defense = "elusive" }.Apply(row);
            Assert.AreEqual(0.65, Hit(elusive.MeleeDefense, row.MeleeDefense), 1e-9);
            Assert.AreEqual(0.8, Hit(elusive.MissileDefense, row.MissileDefense), 1e-9);
            Assert.AreEqual(0.65, Hit(elusive.MagicDefense, row.MagicDefense), 1e-9);

            row.Armor = 10;
            var armored = new CreatureTraits { Defense = "armored" }.Apply(row);
            Assert.AreEqual(1, armored.Health / row.Health * SkillFormula.CalcArmorMod(10) / SkillFormula.CalcArmorMod((float)armored.Armor), 0.01, "as long a fight for weapons");
            Assert.AreEqual(10, row.Armor, "the curve row stays");
        }

        [TestMethod]
        public void SpellBook_CastsEachRoleInItsShareOfTheAttacks()
        {
            // the AI rolls the book in order until a spell succeeds
            static Dictionary<int, double> Cast(Dictionary<int, float> book)
            {
                var left = 1.0;
                return book.ToDictionary(s => s.Key, s =>
                {
                    var share = left * (s.Value - 2.0);
                    left -= share;
                    return share;
                });
            }

            var caster = Cast(CreatureSpellBook.Chances(new()
            {
                [1] = (CreatureSpellBook.Role.War, 0.05), [2] = (CreatureSpellBook.Role.War, 0.05), [3] = (CreatureSpellBook.Role.Debuff, 0.02),
                [4] = (CreatureSpellBook.Role.Drain, 0.02), [5] = (CreatureSpellBook.Role.Drain, 0.01),
            }, CasterKind.War));
            Assert.AreEqual(0.55, caster[1] + caster[2], 1e-5);
            Assert.AreEqual(caster[1], caster[2], 1e-5);
            Assert.AreEqual(0.10, caster[3], 1e-5);
            Assert.AreEqual(0.05, caster[4], 1e-5);
            Assert.IsFalse(caster.ContainsKey(5), "one drain is kept, the one with the highest authored chance");

            var fighter = Cast(CreatureSpellBook.Chances(new() { [1] = (CreatureSpellBook.Role.War, 0.05) }, CasterKind.None));
            Assert.AreEqual(0.10, fighter[1], 1e-5, "a role takes the share of those the book lacks");

            var support = CreatureSpellBook.Chances(new() { [1] = (CreatureSpellBook.Role.War, 0.05), [2] = (CreatureSpellBook.Role.Heal, 0.02) }, CasterKind.War);
            Assert.AreEqual(2, support.Keys.First(), "heals and buffs are rolled first");
            Assert.AreEqual(2.70f, support[1], 1e-5f, "and leave the others their chance");
        }

        [TestMethod]
        public void SpellBook_SupportCaster_HelpsItsAlliesFirst()
        {
            var book = CreatureSpellBook.Chances(new()
            {
                [1] = (CreatureSpellBook.Role.War, 0.05), [2] = (CreatureSpellBook.Role.HealOther, 0.02), [3] = (CreatureSpellBook.Role.OtherBuff, 0.02),
                [4] = (CreatureSpellBook.Role.OtherBuff, 0.02), [5] = (CreatureSpellBook.Role.Heal, 0.02),
            }, CasterKind.Support);
            CollectionAssert.AreEqual(new[] { 5, 2, 3, 4, 1 }, book.Keys.ToList());
            Assert.AreEqual(2.50f, book[2], 1e-5f);
            Assert.AreEqual(2.125f, book[3], 1e-5f, "the buffs share their chance");
            Assert.AreEqual(2.70f, book[1], 1e-5f, "with nobody to help it casts as many war spells as a caster");

            book = CreatureSpellBook.Chances(new() { [1] = (CreatureSpellBook.Role.HealOther, 0.02), [2] = (CreatureSpellBook.Role.Drain, 0.02) }, CasterKind.Support);
            Assert.AreEqual(2.05f, book[2], 1e-5f, "without war spells it fights with its weapon");
        }

        [TestMethod]
        public void SpellBook_LimitCastShare_KeepsTheProportions()
        {
            var book = CreatureSpellBook.Chances(new()
            {
                [1] = (CreatureSpellBook.Role.War, 0.05), [2] = (CreatureSpellBook.Role.War, 0.05), [3] = (CreatureSpellBook.Role.Debuff, 0.02),
                [4] = (CreatureSpellBook.Role.Heal, 0.02),
            }, CasterKind.War);
            var support = new HashSet<int> { 4 };

            var limited = CreatureSpellBook.LimitCastShare(book, support, 0.30);

            Assert.AreEqual(0.70, CreatureSpellBook.CastShare(book, support), 1e-4);
            Assert.AreEqual(0.30, CreatureSpellBook.CastShare(limited, support), 1e-4);
            Assert.AreEqual((book[4] - 2.0) * 0.30 / 0.70, limited[4] - 2.0, 1e-5, "the support spells are cast less by the same factor");
            CollectionAssert.AreEqual(book.Keys.ToList(), limited.Keys.ToList());

            // the first war spell after the debuff: its share of all attacks falls as the total does
            var (debuff, war) = (limited[3] - 2.0, limited[1] - 2.0);
            Assert.AreEqual((1 - (book[3] - 2.0)) * (book[1] - 2.0) * 0.30 / 0.70, (1 - debuff) * war, 1e-4);

            // one that casts less already stays as it is
            Assert.AreEqual(book[1], CreatureSpellBook.LimitCastShare(book, support, 0.90)[1], 1e-5);
        }

        [TestMethod]
        public void KillXp_IsAStandardKillPaidForTheLengthOfTheFight()
        {
            var standard = ACE.Server.Entity.Proficiency.GetStandardKillXP(50);

            Assert.AreEqual(standard, CreatureGenerator.KillXp(50, 1));
            Assert.AreEqual(standard * (9 * 1.3 + 17) / 26, CreatureGenerator.KillXp(50, 1.3), 1);
            Assert.AreEqual(standard * (9 * 6 + 17) / 26, CreatureGenerator.KillXp(50, 6), 1);
        }

        [TestMethod]
        public void GetLevel_FollowsTheMapAndTheWeeniesOwnProperties()
        {
            CreatureGenerationManager.Load();
            PropertyManager.ModifyBool("creature_generation_default", true);

            try
            {
                var (landblock, map) = CreatureGenerationManager.LandblockLevels.First(l => l.Value.Level is > 20 and < 80);
                var location = new Position((landblock << 16) | 1, 96, 96, 0, 0, 0, 0, 1);

                Weenie Creature(params (PropertyInt, int)[] ints) => new()
                {
                    WeenieClassId = 999999, WeenieType = WeenieType.Creature,
                    PropertiesInt = ints.Append((PropertyInt.Level, map.AuthoredMedian)).ToDictionary(p => p.Item1, p => p.Item2)
                };

                Assert.AreEqual(map.Level, CreatureGenerationManager.GetLevel(Creature(), location));
                Assert.AreEqual((int)Math.Round(map.Level * 1.2), CreatureGenerationManager.GetLevel(Creature((PropertyInt.SpawnLevelOffsetPercent, 20)), location));
                Assert.AreEqual(7, CreatureGenerationManager.GetLevel(Creature((PropertyInt.SpawnLevelFixed, 7)), location));
                Assert.AreEqual(CreatureFamily.MaxLevel, CreatureGenerationManager.GetLevel(Creature((PropertyInt.SpawnLevelFixed, 500)), location));
                Assert.IsNull(CreatureGenerationManager.GetLevel(Creature((PropertyInt.PlayerKillerStatus, (int)PlayerKillerStatus.RubberGlue)), location), "an NPC");

                var excluded = Creature();
                excluded.PropertiesBool = new Dictionary<PropertyBool, bool> { [PropertyBool.LevelGenerationExcluded] = true };
                Assert.IsNull(CreatureGenerationManager.GetLevel(excluded, location));

                PropertyManager.ModifyBool("creature_generation_default", false);
                Assert.IsNull(CreatureGenerationManager.GetLevel(Creature(), location), "in no family while the default is off");
            }
            finally
            {
                PropertyManager.ModifyBool("creature_generation_default", false);
            }
        }

        [TestMethod]
        public void RelativeLevel_FollowsTheAuthoredLevelOverTheMedianWithinLimits()
        {
            var map = new CreatureGenerationManager.LandblockLevel(40, 100);

            Assert.AreEqual(40, CreatureGenerationManager.RelativeLevel(map, 100));
            Assert.AreEqual(44, CreatureGenerationManager.RelativeLevel(map, 110));
            Assert.AreEqual(50, CreatureGenerationManager.RelativeLevel(map, 200), "at most 1.25x");
            Assert.AreEqual(32, CreatureGenerationManager.RelativeLevel(map, 10), "at least 0.8x");
            Assert.AreEqual(40, CreatureGenerationManager.RelativeLevel(map, null));
        }

        [TestMethod]
        public void Build_ReturnsNullAboveTheCurve()
        {
            Assert.IsNull(CreatureGenerator.Build(new Weenie(), SoundCurve(), CreatureCurve.MaxLevel + 1));
            Assert.IsNull(CreatureGenerator.Build(new Weenie(), SoundCurve(), 0));
        }

        [TestMethod]
        public void SwingProfile_CycleIsTheAnimationAndWindUpSharedByItsStrikes()
        {
            var shares = new Dictionary<CombatBodyPart, double>();

            Assert.AreEqual(3.0, new CreatureGenerator.SwingProfile(shares, 2.0, 1).Cycle(1.0), 1e-9);
            Assert.AreEqual(1.5, new CreatureGenerator.SwingProfile(shares, 2.0, 2).Cycle(1.0), 1e-9, "a swing of two strikes");
            Assert.IsTrue(new CreatureGenerator.SwingProfile(shares, 1.0, 1).Cycle(1.0) < new CreatureGenerator.SwingProfile(shares, 2.0, 1).Cycle(1.0), "a faster swing has the shorter cycle");
        }

        [TestMethod]
        public void StrikeRow_KeepsTheDamagePerSecondAtAnyWindUp()
        {
            var curve = SoundCurve();
            var row = curve.At(10);
            var swings = new CreatureGenerator.SwingProfile(new Dictionary<CombatBodyPart, double>(), 2.0, 1);

            Assert.AreEqual(row.Damage * 2.5 / 2, CreatureGenerator.StrikeRow(row, curve, 0.5, swings).Damage, 1e-9);

            // without a profile: the curve's cycle of 2 seconds, 1 of them wind-up
            Assert.AreEqual(row.Damage, CreatureGenerator.StrikeRow(row, curve, 1, null).Damage, 1e-9);
            Assert.AreEqual(row.Damage * 1.5 / 2, CreatureGenerator.StrikeRow(row, curve, 0.5, null).Damage, 1e-9);
            Assert.AreEqual(row.Damage * 2.75 / 2, CreatureGenerator.StrikeRow(row, curve, 1.75, null).Damage, 1e-9);
        }

        [TestMethod]
        public void MoveSkillAt_KeepsTheWeeniesPaceAndGrowsWithTheLevel()
        {
            Assert.AreEqual(130, CreatureGenerator.MoveSkillAt(130, 30, 30), 1e-9);
            Assert.AreEqual(260, CreatureGenerator.MoveSkillAt(130, 5, 40), 1e-9, "8 times the level");
            Assert.AreEqual(300, CreatureGenerator.MoveSkillAt(300, 126, 90), 1e-9, "level 126 is 90 on the curve");
            Assert.AreEqual(2, CreatureGenerator.MoveSkillAt(300, 20, 60) / CreatureGenerator.MoveSkillAt(150, 20, 60), 1e-9, "a fast kind stays as much faster");
        }

        [TestMethod]
        public void MeanStrikeDamage_FollowsHowOftenEachPartStrikes()
        {
            var row = SoundCurve().At(10);
            var parts = new Dictionary<CombatBodyPart, PropertiesBodyPart>
            {
                [CombatBodyPart.Head] = new() { DVal = 100, DType = DamageType.Bludgeon },
                [CombatBodyPart.Torso] = new() { DVal = 20, DType = DamageType.Bludgeon },
                [CombatBodyPart.Breath] = new() { DVal = 300, DType = DamageType.Bludgeon },
                [CombatBodyPart.Foot] = new() { DVal = 0, DType = DamageType.Bludgeon },
            };
            var shares = new Dictionary<CombatBodyPart, double> { [CombatBodyPart.Head] = 0.5, [CombatBodyPart.Torso] = 0.1, [CombatBodyPart.Breath] = 0.2, [CombatBodyPart.Foot] = 0.2 };
            var bludgeon = row.FactorOf(DamageType.Bludgeon);

            Assert.AreEqual((50 + 2 + 60) * bludgeon, CreatureGenerator.MeanStrikeDamage(parts, shares, row, false), 1e-9, "every strike counts, one without damage too");
            Assert.AreEqual((50 + 2) / 0.8 * bludgeon, CreatureGenerator.MeanStrikeDamage(parts, shares, row, true), 1e-9, "a breath set on its own leaves the mean");
            Assert.AreEqual(1, CreatureGenerator.MeanStrikeDamage(parts, new Dictionary<CombatBodyPart, double>(), row, false), "nothing strikes");
        }

        [TestMethod]
        public void ExtendedTier_FollowsTheLevel100Scale()
        {
            foreach (var (level, tier) in new (int, double)[] { (1, 1), (8, 1), (15, 2), (30, 3), (40, 3.25), (50, 4), (70, 5), (90, 6), (275, 6) })
                Assert.AreEqual(tier, Creature.CalculateExtendedTier(level), 1e-6, $"level {level}");
        }

        [TestMethod]
        public void Build_ReturnsNullOutsideCustomDM()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.EoR;

            try
            {
                Assert.IsNull(CreatureGenerator.Build(new Weenie(), SoundCurve(), 10));
            }
            finally
            {
                ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            }
        }
    }
}
