using System;
using System.Collections.Generic;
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
using ACE.Server.Managers;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class PvpModifiersBalanceTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;
        private static Dictionary<string, object> prevDoubleProps;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellComponentsTableField = typeof(PortalDatDatabase).GetField("<SpellComponentsTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SkillTableField = typeof(PortalDatDatabase).GetField("<SkillTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo GuidBackingField = typeof(WorldObject).GetField("<Guid>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EphemeralPositionsField = typeof(WorldObject).GetField("ephemeralPositions", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PositionCacheField = typeof(WorldObject).GetField("positionCache", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo SkillsField = typeof(Creature).GetField("Skills", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo EquippedObjectsField = typeof(Creature).GetField("<EquippedObjects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CachedDoubleField = typeof(PropertyManager).GetField("CachedDoubleSettings", BindingFlags.Static | BindingFlags.NonPublic);

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            prevConfig = ConfigManager.Config;
            var config = new MasterConfiguration();
            config.Server.WorldRuleset = Ruleset.CustomDM;
            ConfigManager.Initialize(config);

            prevPortalDat = DatManager.PortalDat;
            var stubPortalDat = (PortalDatDatabase)RuntimeHelpers.GetUninitializedObject(typeof(PortalDatDatabase));
            SpellTableField.SetValue(stubPortalDat, new SpellTable());
            SpellComponentsTableField.SetValue(stubPortalDat, new SpellComponentsTable());
            SkillTableField.SetValue(stubPortalDat, new SkillTable
            {
                SkillBaseHash = new Dictionary<uint, SkillBase>
                {
                    [(uint)Skill.WarMagic] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 4 } },
                    [(uint)Skill.LifeMagic] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 4 } },
                    [(uint)Skill.VoidMagic] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 4 } },
                    [(uint)Skill.Shield] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Strength, Attr2 = (uint)PropertyAttribute.Coordination, X = 1, Y = 1, Z = 3 } },
                }
            });
            PortalDatBackingField.SetValue(null, stubPortalDat);

            prevDoubleProps = SnapshotCache(CachedDoubleField);
            ResetPvpProperties();
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            RestoreCache(CachedDoubleField, prevDoubleProps);
            PortalDatBackingField.SetValue(null, prevPortalDat);
            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        [TestInitialize]
        public void TestInitialize()
        {
            ResetPvpProperties();
        }

        private static Dictionary<string, object> SnapshotCache(FieldInfo field)
        {
            var dict = (System.Collections.IDictionary)field.GetValue(null);
            var copy = new Dictionary<string, object>();
            foreach (System.Collections.DictionaryEntry kvp in dict)
                copy[(string)kvp.Key] = kvp.Value;
            return copy;
        }

        private static void RestoreCache(FieldInfo field, Dictionary<string, object> snapshot)
        {
            var dict = (System.Collections.IDictionary)field.GetValue(null);
            dict.Clear();
            foreach (var kvp in snapshot)
                dict[kvp.Key] = kvp.Value;
        }

        private static void SetDouble(string key, double value)
        {
            var dict = (System.Collections.IDictionary)CachedDoubleField.GetValue(null);
            var entryType = CachedDoubleField.FieldType.GetGenericArguments()[1];
            var entry = Activator.CreateInstance(entryType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { false, value, "" }, null);
            dict[key] = entry;
        }

        private static void ResetPvpProperties()
        {
            SetDouble("pvp_dmg_mod_low_level", 10.0);
            SetDouble("pvp_dmg_mod_high_level", 80.0);
            SetDouble("pvp_dmg_mod_low_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_high_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_low_war_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_high_war_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_low_life_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_high_life_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_low_void_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_high_void_crit_chance", 1.0);
            SetDouble("pvp_dmg_mod_low_shield_level", 1.0);
            SetDouble("pvp_dmg_mod_high_shield_level", 1.0);
        }

        private static T CreateStubObject<T>(uint guid, WeenieType weenieType) where T : WorldObject
        {
            var obj = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            var biota = new Biota
            {
                WeenieType = weenieType,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesInt64 = new Dictionary<PropertyInt64, long>(),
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
            EphemeralPositionsField.SetValue(obj, Activator.CreateInstance(EphemeralPositionsField.FieldType));
            PositionCacheField.SetValue(obj, Activator.CreateInstance(PositionCacheField.FieldType));
            obj.EnchantmentManager = new EnchantmentManagerWithCaching(obj);
            return obj;
        }

        private static Player CreatePlayer(uint guid, int level)
        {
            var player = CreateStubObject<Player>(guid, WeenieType.Creature);
            player.SetProperty(PropertyInt.Level, level);
            player.Location = new ACE.Entity.Position(0x00010001, 0, 0, 0, 0, 0, 0, 1);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>();
            foreach (var attr in new[] { PropertyAttribute.Strength, PropertyAttribute.Coordination, PropertyAttribute.Focus, PropertyAttribute.Self })
            {
                player.Biota.PropertiesAttribute[attr] = new PropertiesAttribute { InitLevel = 100, LevelFromCP = 0 };
                attrs[attr] = new CreatureAttribute(player, attr);
            }
            AttributesField.SetValue(player, attrs);

            var skills = new Dictionary<Skill, CreatureSkill>();
            foreach (var s in new[] { Skill.WarMagic, Skill.LifeMagic, Skill.VoidMagic, Skill.Shield })
            {
                player.Biota.PropertiesSkill[s] = new PropertiesSkill { SAC = SkillAdvancementClass.Trained, LevelFromPP = 200 };
                skills[s] = new CreatureSkill(player, s, player.Biota.PropertiesSkill[s]);
            }
            SkillsField.SetValue(player, skills);
            EquippedObjectsField.SetValue(player, new Dictionary<ObjectGuid, WorldObject>());
            return player;
        }

        [TestMethod]
        public void GetWeaponMagicCritFrequency_PvP_UsesHighCritChanceKeysAtHighLevel()
        {
            var attacker = CreatePlayer(0x50000100, level: 100);
            var defender = CreatePlayer(0x50000101, level: 100);
            var wand = CreateStubObject<Caster>(0x50000200, WeenieType.Caster);
            wand.SetProperty(PropertyFloat.CriticalFrequency, 0.15);

            var warCrit = WorldObject.GetWeaponMagicCritFrequency(wand, attacker, attacker.GetCreatureSkill(Skill.WarMagic), defender, isPvP: true);
            var lifeCrit = WorldObject.GetWeaponMagicCritFrequency(wand, attacker, attacker.GetCreatureSkill(Skill.LifeMagic), defender, isPvP: true);
            var voidCrit = WorldObject.GetWeaponMagicCritFrequency(wand, attacker, attacker.GetCreatureSkill(Skill.VoidMagic), defender, isPvP: true);

            Assert.AreEqual(0.15f, warCrit, 0.0001f, "L100 War Biting Strike crit should not be zeroed out in PvP");
            Assert.AreEqual(0.15f, lifeCrit, 0.0001f, "L100 Life Biting Strike crit should not be zeroed out in PvP");
            Assert.AreEqual(0.15f, voidCrit, 0.0001f, "L100 Void Biting Strike crit should not be zeroed out in PvP");

            SetDouble("pvp_dmg_mod_high_war_crit_chance", 0.5);
            var scaledWarCrit = WorldObject.GetWeaponMagicCritFrequency(wand, attacker, attacker.GetCreatureSkill(Skill.WarMagic), defender, isPvP: true);
            Assert.AreEqual(0.075f, scaledWarCrit, 0.0001f);
        }

        [TestMethod]
        public void GetShieldMod_PvP_InterpolatesUsingDefenderLevel()
        {
            var lowAttacker = CreatePlayer(0x50000110, level: 10);
            lowAttacker.Location = new ACE.Entity.Position(0x00010001, 0, 2, 0, 0, 0, 0, 1);

            var highDefender = CreatePlayer(0x50000111, level: 80);
            var lowDefender = CreatePlayer(0x50000112, level: 10);

            var shieldA = CreateStubObject<Clothing>(0x50000210, WeenieType.Clothing);
            shieldA.SetProperty(PropertyInt.ItemType, (int)ItemType.Armor);
            shieldA.SetProperty(PropertyInt.CombatUse, (int)CombatUse.Shield);
            shieldA.SetProperty(PropertyInt.ValidLocations, (int)EquipMask.Shield);
            shieldA.SetProperty(PropertyInt.ArmorLevel, 200);
            shieldA.SetProperty(PropertyFloat.ArmorModVsSlash, 1.0);
            shieldA.SetProperty(PropertyInt.CurrentWieldedLocation, (int)EquipMask.Shield);
            highDefender.EquippedObjects[shieldA.Guid] = shieldA;

            var shieldB = CreateStubObject<Clothing>(0x50000211, WeenieType.Clothing);
            shieldB.SetProperty(PropertyInt.ItemType, (int)ItemType.Armor);
            shieldB.SetProperty(PropertyInt.CombatUse, (int)CombatUse.Shield);
            shieldB.SetProperty(PropertyInt.ValidLocations, (int)EquipMask.Shield);
            shieldB.SetProperty(PropertyInt.ArmorLevel, 200);
            shieldB.SetProperty(PropertyFloat.ArmorModVsSlash, 1.0);
            shieldB.SetProperty(PropertyInt.CurrentWieldedLocation, (int)EquipMask.Shield);
            lowDefender.EquippedObjects[shieldB.Guid] = shieldB;

            SetDouble("pvp_dmg_mod_low_shield_level", 1.0);
            SetDouble("pvp_dmg_mod_high_shield_level", 0.5);

            var highDefMod = highDefender.GetShieldMod(lowAttacker, DamageType.Slash, null, isPvP: true);
            var lowDefMod = lowDefender.GetShieldMod(lowAttacker, DamageType.Slash, null, isPvP: true);

            Assert.IsTrue(highDefMod < 1.0f && lowDefMod < 1.0f, $"Both defenders should actively mitigate damage via shield ({highDefMod}, {lowDefMod})");
            Assert.IsTrue(highDefMod > lowDefMod, $"L80 defender with 0.5 shield mod ({highDefMod}) should mitigate less than L10 defender with 1.0 shield mod ({lowDefMod}) against the same L10 attacker");
        }
    }
}
