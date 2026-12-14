using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.Server.Entity;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    [TestClass]
    public class ProficiencyTests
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
        [TestMethod]
        public void StandardKillXpScalesWithLevelAndClampsLowLevels()
        {
            var l1 = Proficiency.GetStandardKillXP(1);
            var l10 = Proficiency.GetStandardKillXP(10);
            var l50 = Proficiency.GetStandardKillXP(50);
            var l100 = Proficiency.GetStandardKillXP(100);

            Assert.AreEqual(l1, Proficiency.GetStandardKillXP(0));
            Assert.AreEqual(l1, Proficiency.GetStandardKillXP(-5));
            Assert.AreEqual(Creature.GetCreatureDeathXP(10, 95), l10);
            Assert.AreEqual(Creature.GetCreatureDeathXP(50, 375), l50);
            Assert.AreEqual(Creature.GetCreatureDeathXP(100, 725), l100);
            Assert.IsTrue(l1 < l10 && l10 < l50 && l50 < l100);
        }

        [TestMethod]
        public void PoolAdditionAppliesTenPercentAndCapsAtTwentyFiveStandardKills()
        {
            var stdKill = Proficiency.GetStandardKillXP(50);
            var cap = stdKill * Proficiency.PoolCapStandardKills;

            Assert.AreEqual(1000, Proficiency.CalculatePoolAddition(0, 10000, 50));
            Assert.AreEqual(1000, Proficiency.CalculatePoolAddition(1000, 0, 50));
            Assert.AreEqual(1000, Proficiency.CalculatePoolAddition(1000, -5000, 50));
            Assert.AreEqual(500, Proficiency.CalculatePoolAddition(-100, 5000, 50));
            Assert.AreEqual(cap, Proficiency.CalculatePoolAddition(cap - 500, 100000, 50));
            Assert.AreEqual(cap, Proficiency.CalculatePoolAddition(0, cap * 20, 50));
        }

        [TestMethod]
        public void DifficultyChallengeModSkipsTrivialAndRampsSmoothly()
        {
            Assert.AreEqual(0.0, Proficiency.GetDifficultyChallengeMod(0, 100));
            Assert.AreEqual(0.0, Proficiency.GetDifficultyChallengeMod(74, 300));
            Assert.AreEqual(0.25 / 0.85, Proficiency.GetDifficultyChallengeMod(75, 300), 0.0001);
            Assert.AreEqual(0.5 / 0.85, Proficiency.GetDifficultyChallengeMod(150, 300), 0.0001);
            Assert.AreEqual(1.0, Proficiency.GetDifficultyChallengeMod(255, 300), 0.0001);
            Assert.AreEqual(1.0, Proficiency.GetDifficultyChallengeMod(500, 300), 0.0001);

            // Low-skill floor of 50 keeps level 1 checks working naturally
            Assert.AreEqual(0.0, Proficiency.GetDifficultyChallengeMod(12, 10));
            Assert.IsTrue(Proficiency.GetDifficultyChallengeMod(20, 10) > 0.0);
            Assert.AreEqual(1.0, Proficiency.GetDifficultyChallengeMod(45, 10), 0.0001);
        }

        [TestMethod]
        public void XpShareChallengeModSkipsTrivialSharesAndCapsAtOne()
        {
            var stdKill = Proficiency.GetStandardKillXP(50);

            Assert.AreEqual(0.0, Proficiency.GetXpShareChallengeMod(0, 50));
            Assert.AreEqual(0.0, Proficiency.GetXpShareChallengeMod(-100, 50));
            Assert.AreEqual(0.0, Proficiency.GetXpShareChallengeMod(stdKill / 10, 50));
            Assert.AreEqual(0.5, Proficiency.GetXpShareChallengeMod(stdKill / 2, 50), 0.001);
            Assert.AreEqual(1.0, Proficiency.GetXpShareChallengeMod(stdKill, 50), 0.0001);
            Assert.AreEqual(1.0, Proficiency.GetXpShareChallengeMod(stdKill * 5, 50), 0.0001);
        }

        [TestMethod]
        public void MasteryGrantRespectsPoolTargetRankCapExperienceLeftAndMaxLevel()
        {
            var stdKill = Proficiency.GetStandardKillXP(50);
            var bigPool = stdKill * 10;

            // High-rank skill: capped at 1 standard kill * challengeMod
            Assert.AreEqual((uint)stdKill, Proficiency.CalculateMasteryGrant(bigPool, 50, 1.0, 27_000_000, 500_000_000, 50_000_000));
            Assert.AreEqual((uint)(stdKill / 2), Proficiency.CalculateMasteryGrant(bigPool, 50, 0.5, 27_000_000, 500_000_000, 50_000_000));

            // Low-rank skill: capped at 1 rank cost so newly trained skills climb organically without draining the pool
            Assert.AreEqual(310u, Proficiency.CalculateMasteryGrant(bigPool, 50, 1.0, 310, 500_000_000, 50_000_000));

            // Pool-limited
            Assert.AreEqual(1234u, Proficiency.CalculateMasteryGrant(1234, 50, 1.0, 27_000_000, 500_000_000, 50_000_000));

            // Skill experience-left limited
            Assert.AreEqual(500u, Proficiency.CalculateMasteryGrant(bigPool, 50, 1.0, 27_000_000, 500, 50_000_000));

            // Remaining XP to max level limited
            Assert.AreEqual(750u, Proficiency.CalculateMasteryGrant(bigPool, 50, 1.0, 27_000_000, 500_000_000, 750));

            // Zero-grant guards
            Assert.AreEqual(0u, Proficiency.CalculateMasteryGrant(0, 50, 1.0, 10000, 10000, 10000));
            Assert.AreEqual(0u, Proficiency.CalculateMasteryGrant(bigPool, 50, 0.0, 10000, 10000, 10000));
            Assert.AreEqual(0u, Proficiency.CalculateMasteryGrant(bigPool, 50, 1.0, 10000, 0, 10000));
            Assert.AreEqual(0u, Proficiency.CalculateMasteryGrant(bigPool, 50, 1.0, 10000, 10000, 0));
        }
    }
}
