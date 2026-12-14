using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class VitaeTests
    {
        private static MasterConfiguration prevConfig;

        private static readonly MethodInfo ThresholdMethod = typeof(Player).GetMethod("VitaeCPPoolThreshold", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo VitaeTickField = typeof(Player).GetField("vitaeTickTimestamp", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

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

        private static Player CreateStubPlayer(float? vitaeStatMod = null)
        {
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var biota = new Biota
            {
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>(),
            };

            if (vitaeStatMod.HasValue)
            {
                biota.PropertiesEnchantmentRegistry.Add(new PropertiesEnchantmentRegistry
                {
                    SpellId = (int)SpellId.Vitae,
                    LayerId = 1,
                    EnchantmentCategory = (uint)EnchantmentMask.Vitae,
                    StatModValue = vitaeStatMod.Value,
                });
            }

            BiotaBackingField.SetValue(player, biota);
            BiotaLockField.SetValue(player, new ReaderWriterLockSlim());
            player.EnchantmentManager = new EnchantmentManagerWithCaching(player);

            return player;
        }

        private static double InvokeThreshold(Player player, float vitae, int level)
        {
            Assert.IsNotNull(ThresholdMethod, "VitaeCPPoolThreshold method signature must remain compatible with reflection callers.");
            return (double)ThresholdMethod.Invoke(player, new object[] { vitae, level });
        }

        [TestMethod]
        public void CustomDMUsesEoRVitaeThresholdWithoutPreToDCap()
        {
            var player = CreateStubPlayer();
            var config = ConfigManager.Config;
            var originalRuleset = config.Server.WorldRuleset;

            try
            {
                config.Server.WorldRuleset = Ruleset.CustomDM;

                foreach (var level in new[] { 1, 10, 30, 60, 100, 126 })
                {
                    var expected = (Math.Pow(level, 2.5) * 2.5 + 20.0) * Math.Pow(0.95f, 5.0) + 0.5;
                    var actual = InvokeThreshold(player, 0.95f, level);
                    Assert.AreEqual(expected, actual, 0.0001, $"Level {level} mismatch");
                }

                // Level 100 must exceed the old 12,500 pre-ToD cap
                Assert.IsTrue(InvokeThreshold(player, 0.95f, 100) > 190000);

                // Infiltration keeps the pre-ToD 1999 formula and 12,500 cap
                config.Server.WorldRuleset = Ruleset.Infiltration;
                Assert.AreEqual(12500.0, InvokeThreshold(player, 0.95f, 100), 0.0001);
                var expectedL30Infil = (Math.Pow(30, 2) * 5 + 20) * Math.Pow(0.95f, 5.0) + 0.5;
                Assert.AreEqual(expectedL30Infil, InvokeThreshold(player, 0.95f, 30), 0.0001);
            }
            finally
            {
                config.Server.WorldRuleset = originalRuleset;
            }
        }

        [TestMethod]
        public void CorpseVitaeEligibilityRejectsBankedPreStreakCorpses()
        {
            var playerNoVitae = CreateStubPlayer();
            Assert.IsFalse(playerNoVitae.IsCorpseVitaeEligible(1000.0));

            var player = CreateStubPlayer(0.95f);
            player.VitaeStartTimestamp = 5000.0;

            Assert.IsFalse(player.IsCorpseVitaeEligible(1002.0));
            Assert.IsTrue(player.IsCorpseVitaeEligible(5000.0));
            Assert.IsTrue(player.IsCorpseVitaeEligible(5002.0));

            // Legacy characters without VitaeStartTimestamp still qualify
            player.VitaeStartTimestamp = null;
            Assert.IsTrue(player.IsCorpseVitaeEligible(1002.0));
        }

        [TestMethod]
        public void ResetVitaeDecaySetsTimestampsAndFullFiveMinuteInterval()
        {
            var player = CreateStubPlayer(0.95f);
            player.ResetVitaeDecay(1000.0);

            Assert.AreEqual(1000.0, player.VitaeDecayTimestamp);
            Assert.AreEqual(1000.0, player.VitaeStartTimestamp);
            var tickAt = (double)VitaeTickField.GetValue(player);
            Assert.AreEqual(1300.0, tickAt, 0.0001);
        }
    }
}
