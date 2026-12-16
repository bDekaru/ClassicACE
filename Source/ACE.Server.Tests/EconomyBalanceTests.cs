using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Factories.Enum;
using ACE.Server.Factories.Tables.Wcids;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    [TestClass]
    public class EconomyBalanceTests
    {
        [TestMethod]
        public void SalvageWcids_GetShopPriceMod_UsesFourTierPricing()
        {
            Assert.AreEqual(1, SalvageWcids.GetShopPriceMod((uint)WeenieClassName.materialleather));
            Assert.AreEqual(1, SalvageWcids.GetShopPriceMod((uint)WeenieClassName.materialivory));
            Assert.AreEqual(1, SalvageWcids.GetShopPriceMod((uint)WeenieClassName.materialpyreal));

            Assert.AreEqual(2, SalvageWcids.GetShopPriceMod((uint)WeenieClassName.materialamber));
            Assert.AreEqual(2, SalvageWcids.GetShopPriceMod((uint)WeenieClassName.materialiron));
            Assert.AreEqual(2, SalvageWcids.GetShopPriceMod((uint)WeenieClassName.materialsteel));
            Assert.AreEqual(2, SalvageWcids.GetShopPriceMod((uint)WeenieClassName.materialredgarnet));

            foreach (var cantrip in new[]
            {
                WeenieClassName.materialcarnelian,
                WeenieClassName.materialsmokyquartz,
                WeenieClassName.materialbloodstone,
                WeenieClassName.materialrosequartz,
                WeenieClassName.materialagate,
                WeenieClassName.materiallapislazuli,
                WeenieClassName.materialredjade,
                WeenieClassName.materialcitrine,
                WeenieClassName.materiallavenderjade,
            })
                Assert.AreEqual(3, SalvageWcids.GetShopPriceMod((uint)cantrip), $"Expected 3x for {cantrip}");

            foreach (var rare in new[]
            {
                WeenieClassName.materialperidot,
                WeenieClassName.materialyellowtopaz,
                WeenieClassName.materialzircon,
                WeenieClassName.materialmalachite,
                WeenieClassName.materialhematite,
                WeenieClassName.materialazurite,
                WeenieClassName.materialsunstone,
                WeenieClassName.materialblackopal,
                WeenieClassName.materialfireopal,
                WeenieClassName.materialtigereye,
            })
                Assert.AreEqual(5, SalvageWcids.GetShopPriceMod((uint)rare), $"Expected 5x for {rare}");
        }

        [TestMethod]
        public void Player_CalculateExplorationScripReward_ScalesWithDungeonSize()
        {
            Assert.AreEqual(3, Player.CalculateExplorationScripReward(5, 0));
            Assert.AreEqual(4, Player.CalculateExplorationScripReward(10, 1));
            Assert.AreEqual(4, Player.CalculateExplorationScripReward(25, 0));
            Assert.AreEqual(5, Player.CalculateExplorationScripReward(25, 1));
            Assert.AreEqual(5, Player.CalculateExplorationScripReward(38, 0));
            Assert.AreEqual(6, Player.CalculateExplorationScripReward(50, 0));
            Assert.AreEqual(7, Player.CalculateExplorationScripReward(200, 1));
        }

        [TestMethod]
        public void TreasureMap_DropChanceAndChestLockpick_FollowAwarenessCurvePlusBonus()
        {
            Assert.AreEqual(0.003f, TreasureMap.DropChance, 0.00001f);

            foreach (var level in new[] { 1, 10, 25, 50, 100, 150 })
            {
                var expected = WorldObject.GetUtilitySkillDifficultyForLevel(level) + TreasureMap.ChestLockpickBonus;
                Assert.AreEqual(expected, TreasureMap.GetChestLockpickDifficulty(level), $"Level {level} chest lockpick mismatch");
            }

            Assert.AreEqual(330, TreasureMap.GetChestLockpickDifficulty(100));
        }
    }
}
