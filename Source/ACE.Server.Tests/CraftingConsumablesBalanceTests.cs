using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.DatLoader;
using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Factories.Entity;
using ACE.Server.Factories.Tables.Wcids;
using ACE.Server.Network;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;

using FactoryWeenieClassName = ACE.Server.Factories.Enum.WeenieClassName;

namespace ACE.Server.Tests
{
    [TestClass]
    public class CraftingConsumablesBalanceTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellComponentsTableField = typeof(PortalDatDatabase).GetField("<SpellComponentsTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SecondaryAttrTableField = typeof(PortalDatDatabase).GetField("<SecondaryAttributeTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SkillTableField = typeof(PortalDatDatabase).GetField("<SkillTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo XpTableField = typeof(PortalDatDatabase).GetField("<XpTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo GuidBackingField = typeof(WorldObject).GetField("<Guid>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo VitalsField = typeof(Creature).GetField("Vitals", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo SkillsField = typeof(Creature).GetField("Skills", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo DamageHistoryField = typeof(Creature).GetField("<DamageHistory>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SelectedTargetsField = typeof(Creature).GetField("selectedTargets", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SessionField = typeof(Player).GetField("<Session>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo NetworkIsReleasedField = typeof(NetworkSession).GetField("isReleased", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EquippedObjectsField = typeof(Creature).GetField("<EquippedObjects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            prevConfig = ConfigManager.Config;
            SetRuleset(Ruleset.CustomDM);

            prevPortalDat = DatManager.PortalDat;
            var stubPortalDat = (PortalDatDatabase)RuntimeHelpers.GetUninitializedObject(typeof(PortalDatDatabase));

            var secTable = new SecondaryAttributeTable
            {
                MaxHealth = new Attribute2ndBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Endurance, W = 1, X = 1, Y = 0, Z = 2 } },
                MaxStamina = new Attribute2ndBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Endurance, W = 1, X = 1, Y = 0, Z = 1 } },
                MaxMana = new Attribute2ndBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Self, W = 1, X = 1, Y = 0, Z = 1 } },
            };

            var skillTable = new SkillTable
            {
                SkillBaseHash = new Dictionary<uint, SkillBase>
                {
                    [(uint)Skill.Cooking] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Coordination, Attr2 = (uint)PropertyAttribute.Focus, X = 1, Y = 1, Z = 3 } },
                }
            };

            SpellTableField.SetValue(stubPortalDat, new SpellTable());
            SpellComponentsTableField.SetValue(stubPortalDat, new SpellComponentsTable());
            SecondaryAttrTableField.SetValue(stubPortalDat, secTable);
            SkillTableField.SetValue(stubPortalDat, skillTable);
            var xpTable = new XpTable();
            xpTable.CharacterLevelXPList.AddRange(new ulong[101]);
            XpTableField.SetValue(stubPortalDat, xpTable);
            PortalDatBackingField.SetValue(null, stubPortalDat);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            PortalDatBackingField.SetValue(null, prevPortalDat);
            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        private static void SetRuleset(Ruleset ruleset)
        {
            var config = new MasterConfiguration();
            config.Server.WorldRuleset = ruleset;
            ConfigManager.Initialize(config);
        }

        private static T CreateStubObject<T>(uint guid, WeenieType weenieType) where T : WorldObject
        {
            var obj = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            var biota = new Biota
            {
                WeenieType = weenieType,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesBool = new Dictionary<PropertyBool, bool>(),
                PropertiesString = new Dictionary<PropertyString, string>(),
                PropertiesDID = new Dictionary<PropertyDataId, uint>(),
                PropertiesSpellBook = new Dictionary<int, float>(),
                PropertiesAttribute = new Dictionary<PropertyAttribute, PropertiesAttribute>(),
                PropertiesAttribute2nd = new Dictionary<PropertyAttribute2nd, PropertiesAttribute2nd>(),
                PropertiesSkill = new Dictionary<Skill, PropertiesSkill>(),
                PropertiesPosition = new Dictionary<PositionType, PropertiesPosition>(),
                PropertiesEnchantmentRegistry = new List<PropertiesEnchantmentRegistry>(),
            };
            BiotaBackingField.SetValue(obj, biota);
            BiotaLockField.SetValue(obj, new System.Threading.ReaderWriterLockSlim());
            GuidBackingField.SetValue(obj, new ObjectGuid(guid));
            obj.EnchantmentManager = new ACE.Server.WorldObjects.Managers.EnchantmentManagerWithCaching(obj);
            typeof(WorldObject).GetField("<Sequences>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Network.Sequence.SequenceManager());
            return obj;
        }

        private static Player CreatePlayer(uint cookingSkill = 328, SkillAdvancementClass cookingSac = SkillAdvancementClass.Trained, uint maxHealth = 350, uint currentHealth = 50)
        {
            var player = CreateStubObject<Player>(0x50000100, WeenieType.Creature);
            player.SetProperty(PropertyString.Name, "TestPlayer");
            player.SetProperty(PropertyInt.Level, 100);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>();
            foreach (var attr in new[] { PropertyAttribute.Endurance, PropertyAttribute.Coordination, PropertyAttribute.Focus, PropertyAttribute.Self })
            {
                player.Biota.PropertiesAttribute[attr] = new PropertiesAttribute { InitLevel = 100, LevelFromCP = 0 };
                attrs[attr] = new CreatureAttribute(player, attr);
            }
            AttributesField.SetValue(player, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>();
            player.Biota.PropertiesAttribute2nd[PropertyAttribute2nd.MaxHealth] = new PropertiesAttribute2nd { InitLevel = maxHealth - 50, CurrentLevel = currentHealth };
            var healthVital = new CreatureVital(player, PropertyAttribute2nd.MaxHealth);
            healthVital.Current = currentHealth;
            vitals[PropertyAttribute2nd.MaxHealth] = healthVital;

            foreach (var vital in new[] { PropertyAttribute2nd.MaxStamina, PropertyAttribute2nd.MaxMana })
            {
                player.Biota.PropertiesAttribute2nd[vital] = new PropertiesAttribute2nd { InitLevel = 200, CurrentLevel = 200 };
                var cv = new CreatureVital(player, vital);
                cv.Current = cv.MaxValue;
                vitals[vital] = cv;
            }
            VitalsField.SetValue(player, vitals);

            // Base Cooking with 100 Coord + 100 Focus rounds (100+100)/3 to 67
            uint pointsRaised = cookingSkill > 67 ? cookingSkill - 67 : 0;
            player.Biota.PropertiesSkill[Skill.Cooking] = new PropertiesSkill { SAC = cookingSac, LevelFromPP = (ushort)pointsRaised };
            SkillsField.SetValue(player, new Dictionary<Skill, CreatureSkill>
            {
                [Skill.Cooking] = new CreatureSkill(player, Skill.Cooking, player.Biota.PropertiesSkill[Skill.Cooking]),
            });

            DamageHistoryField.SetValue(player, new DamageHistory(player));
            SelectedTargetsField.SetValue(player, Activator.CreateInstance(SelectedTargetsField.FieldType));
            EquippedObjectsField.SetValue(player, new Dictionary<ObjectGuid, WorldObject>());

            var session = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
            var network = (NetworkSession)RuntimeHelpers.GetUninitializedObject(typeof(NetworkSession));
            NetworkIsReleasedField.SetValue(network, true);
            session.Network = network;
            SessionField.SetValue(player, session);

            return player;
        }

        private static Food CreatePotion(int boostValue)
        {
            var food = CreateStubObject<Food>(0x50000200, WeenieType.Food);
            food.Name = "Health Philtre";
            food.BoosterEnum = PropertyAttribute2nd.Health;
            food.BoostValue = boostValue;
            return food;
        }

        [TestMethod]
        public void CustomDM_ConsumeWcids_T2Chances_IncludesStaminaDraughtWithoutDuplicateStaminaPotion()
        {
            SetRuleset(Ruleset.CustomDM);
            var t2Field = typeof(ConsumeWcids).GetField("T2_Chances", BindingFlags.Static | BindingFlags.NonPublic);
            var t2 = (ChanceTable<FactoryWeenieClassName>)t2Field.GetValue(null);

            var draughtEntries = t2.Where(e => e.result == FactoryWeenieClassName.staminadraught).ToList();
            var potionEntries = t2.Where(e => e.result == FactoryWeenieClassName.staminapotion).ToList();

            Assert.AreEqual(1, draughtEntries.Count, "CustomDM T2_Chances should include staminadraught once");
            Assert.AreEqual(1.0f, draughtEntries[0].chance, 0.0001f);
            Assert.AreEqual(1, potionEntries.Count, "CustomDM T2_Chances should not duplicate staminapotion");
            Assert.AreEqual(2.0f, potionEntries[0].chance, 0.0001f);
        }

        [TestMethod]
        public void CustomDM_GetCookingMod_UsesGentlerSlopeForInstantPotionsAndPreservesFoodSlope()
        {
            SetRuleset(Ruleset.CustomDM);
            var player = CreatePlayer(cookingSkill: 328, cookingSac: SkillAdvancementClass.Trained);
            var potion = CreatePotion(140);

            var foodMod = potion.GetCookingMod(player, isInstantPotion: false);
            var potionMod = potion.GetCookingMod(player, isInstantPotion: true);

            Assert.AreEqual(1.0f + (328 - 50) * Food.FoodCookingSlope, foodMod, 0.001f);
            Assert.AreEqual(1.0f + (328 - 50) * Food.CustomDMInstantPotionCookingSlope, potionMod, 0.001f);
            Assert.AreEqual(1.834f, foodMod, 0.001f);
            Assert.AreEqual(1.417f, potionMod, 0.001f);
        }

        [TestMethod]
        public void CustomDM_GetCookingMod_UntrainedOrLowSkill_ReturnsOne()
        {
            SetRuleset(Ruleset.CustomDM);
            var untrained = CreatePlayer(cookingSkill: 328, cookingSac: SkillAdvancementClass.Untrained);
            var potion = CreatePotion(140);

            Assert.AreEqual(1.0f, potion.GetCookingMod(untrained, isInstantPotion: true), 0.0001f);
            Assert.AreEqual(1.0f, potion.GetCookingMod(untrained, isInstantPotion: false), 0.0001f);
        }

        [TestMethod]
        public void CustomDM_BoostVital_AppliesGentlerInstantPotionCookingMod()
        {
            SetRuleset(Ruleset.CustomDM);
            var player = CreatePlayer(cookingSkill: 328, cookingSac: SkillAdvancementClass.Trained, maxHealth: 350, currentHealth: 50);
            var philtre = CreatePotion(140);

            philtre.BoostVital(player);

            // 140 * (1 + (328 - 50) * 0.0015) = 140 * 1.417 = 198.38 -> 198
            Assert.AreEqual(248u, player.Health.Current);
        }

        [TestMethod]
        public void NonCustomDM_GetCookingMod_KeepsDefaultSlopeForInstantPotions()
        {
            SetRuleset(Ruleset.EoR);
            try
            {
                var player = CreatePlayer(cookingSkill: 328, cookingSac: SkillAdvancementClass.Trained);
                var potion = CreatePotion(140);

                var potionMod = potion.GetCookingMod(player, isInstantPotion: true);
                Assert.AreEqual(1.834f, potionMod, 0.001f);
            }
            finally
            {
                SetRuleset(Ruleset.CustomDM);
            }
        }
    }
}
