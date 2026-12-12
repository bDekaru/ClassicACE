using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity.Mutations;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    [TestClass]
    public class SkillFormulaTests
    {
        [TestMethod]
        public void FiftyFiftyIsAccurate()
        {
            var result = SkillCheck.GetSkillChance(100, 100);
            Assert.AreEqual(0.5d, result);
        }

        [TestMethod]
        public void CalcArmorModUsesRulesetAndOverride()
        {
            var prev = ConfigManager.Config;
            try
            {
                var config = new MasterConfiguration();
                config.Server.WorldRuleset = Ruleset.CustomDM;
                ConfigManager.Initialize(config);

                Assert.AreEqual(40.0f / (160.0f + 40.0f), SkillFormula.CalcArmorMod(160.0f), 0.0001f);
                Assert.AreEqual(SkillFormula.ArmorMod / (160.0f + SkillFormula.ArmorMod), SkillFormula.CalcArmorMod(160.0f, SkillFormula.ArmorMod), 0.0001f);
                Assert.AreEqual(1.0f - (-40.0f / 40.0f), SkillFormula.CalcArmorMod(-40.0f), 0.0001f);

                config.Server.WorldRuleset = Ruleset.EoR;
                Assert.AreEqual(SkillFormula.ArmorMod / (160.0f + SkillFormula.ArmorMod), SkillFormula.CalcArmorMod(160.0f), 0.0001f);
            }
            finally
            {
                if (prev != null)
                    ConfigManager.Initialize(prev);
            }
        }

        [TestMethod]
        public void CalcArmorFlatDRScalesQuadratically()
        {
            Assert.AreEqual(0.0f, SkillFormula.CalcArmorFlatDR(0.0f));
            Assert.AreEqual(0.0f, SkillFormula.CalcArmorFlatDR(-50.0f));
            Assert.AreEqual(1.0f, SkillFormula.CalcArmorFlatDR(135.0f), 0.0001f);
            Assert.AreEqual((375.0f / 135.0f) * (375.0f / 135.0f), SkillFormula.CalcArmorFlatDR(375.0f), 0.0001f);
        }

        [TestMethod]
        public void ArmorCategoryEvadeCapPenaltiesMatchSpec()
        {
            Assert.AreEqual(0.0f, SkillFormula.GetArmorCategoryEvadeCapPenaltyPerSlot(ArmorCategory.Cloth));
            Assert.AreEqual(0.0f, SkillFormula.GetArmorCategoryEvadeCapPenaltyPerSlot(ArmorCategory.Light));
            Assert.AreEqual(0.025f, SkillFormula.GetArmorCategoryEvadeCapPenaltyPerSlot(ArmorCategory.Medium), 0.0001f);
            Assert.AreEqual(0.045f, SkillFormula.GetArmorCategoryEvadeCapPenaltyPerSlot(ArmorCategory.Heavy), 0.0001f);
        }

        [TestMethod]
        [DataRow("ArmorLevel.CustomDM.cloth_armor_level.txt")]
        [DataRow("ArmorLevel.CustomDM.light_armor_level.txt")]
        [DataRow("ArmorLevel.CustomDM.medium_armor_level.txt")]
        [DataRow("ArmorLevel.CustomDM.heavy_armor_level.txt")]
        public void CustomDMArmorMutationScriptsLoad(string scriptName)
        {
            var filter = MutationCache.GetMutation(scriptName);
            Assert.IsNotNull(filter, $"Failed to load mutation script {scriptName}");
            Assert.IsTrue(filter.Mutations.Count >= 7, $"Expected at least 7 mutation blocks in {scriptName}");
        }
    }
}
