using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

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
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    [TestClass]
    public class SpellTransferAndManaTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellComponentsTableField = typeof(PortalDatDatabase).GetField("<SpellComponentsTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo GuidBackingField = typeof(WorldObject).GetField("<Guid>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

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

            var spellTable = new SpellTable();
            AddSpell(spellTable, SpellId.HeartSeekerSelf6, "Heart Seeker VI", MagicSchool.ItemEnchantment, SpellCategory.AttackModRaising, ItemType.MeleeWeapon | ItemType.MissileWeapon, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.BloodDrinkerSelf6, "Blood Drinker VI", MagicSchool.ItemEnchantment, SpellCategory.DamageRaising, ItemType.MeleeWeapon | ItemType.MissileWeapon, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.CANTRIPHEARTTHIRST2, "Major Heart Thirst", MagicSchool.ItemEnchantment, SpellCategory.ExtraAttackModRaising, ItemType.MeleeWeapon | ItemType.MissileWeapon, 10, 2, Scarab.Lead, "Additional spells can be layered over this.");
            AddSpell(spellTable, SpellId.CANTRIPBLOODTHIRST2, "Major Blood Thirst", MagicSchool.ItemEnchantment, SpellCategory.MaxDamageRaising, ItemType.MeleeWeapon | ItemType.MissileWeapon, 10, 2, Scarab.Lead, "Additional spells can be layered over this.");
            AddSpell(spellTable, SpellId.DefenderSelf6, "Defender VI", MagicSchool.ItemEnchantment, SpellCategory.DefenseModRaising, ItemType.WeaponOrCaster, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.HermeticLinkSelf6, "Hermetic Link VI", MagicSchool.ItemEnchantment, SpellCategory.ManaConversionModRaising, ItemType.Caster, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.CantripHermeticLink2, "Major Hermetic Link", MagicSchool.ItemEnchantment, SpellCategory.ExtraManaConversionBonus, ItemType.WeaponOrCaster, 10, 2, Scarab.Lead, "Additional spells can be layered over this.");
            AddSpell(spellTable, SpellId.SpiritDrinkerSelf6, "Spirit Drinker VI", MagicSchool.ItemEnchantment, SpellCategory.SpellDamageRaising, ItemType.Caster, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.HeartBlocker6, "Heart Blocker VI", MagicSchool.ItemEnchantment, SpellCategory.BlockModRaising, ItemType.Armor | ItemType.Clothing, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.CantripHeartBlocker2, "Major Heart Blocker", MagicSchool.ItemEnchantment, SpellCategory.ExtraBlockModRaising, ItemType.Armor | ItemType.Clothing, 10, 2, Scarab.Lead, "Additional spells can be layered over this.");
            AddSpell(spellTable, SpellId.AcidBane6, "Acid Bane VI", MagicSchool.ItemEnchantment, SpellCategory.AcidicResistanceRaising, ItemType.Armor | ItemType.Clothing, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.CANTRIPACIDBANE2, "Major Acid Bane", MagicSchool.ItemEnchantment, SpellCategory.ExtraAcidResistanceRaising, ItemType.Armor | ItemType.Clothing, 10, 2, Scarab.Lead, "Additional spells can be layered over this.");
            AddSpell(spellTable, SpellId.StrengthOther3, "Strength Other III", MagicSchool.CreatureEnchantment, SpellCategory.StrengthRaising, ItemType.Creature, 30, 100, Scarab.Copper);
            AddSpell(spellTable, SpellId.StrengthOther6, "Strength Other VI", MagicSchool.CreatureEnchantment, SpellCategory.StrengthRaising, ItemType.Creature, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.EnduranceOther6, "Endurance Other VI", MagicSchool.CreatureEnchantment, SpellCategory.EnduranceRaising, ItemType.Creature, 60, 250, Scarab.Pyreal);
            AddSpell(spellTable, SpellId.FlameBolt6, "Flame Bolt VI", MagicSchool.WarMagic, SpellCategory.Undef, ItemType.Creature, 60, 250, Scarab.Pyreal, "", SpellType.Projectile, 0);

            var compTable = new SpellComponentsTable();
            SpellTableField.SetValue(stubPortalDat, spellTable);
            SpellComponentsTableField.SetValue(stubPortalDat, compTable);
            PortalDatBackingField.SetValue(null, stubPortalDat);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            PortalDatBackingField.SetValue(null, prevPortalDat);
            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        private static void AddSpell(SpellTable table, SpellId id, string name, MagicSchool school, SpellCategory category, ItemType targetType, uint baseMana, uint power, Scarab scarab, string desc = "", SpellType metaType = SpellType.Enchantment, SpellFlags flags = SpellFlags.Beneficial)
        {
            table.Spells[(uint)id] = new SpellBase
            {
                MetaSpellId = (uint)id,
                Name = name,
                Desc = desc,
                School = school,
                Category = category,
                NonComponentTargetType = (uint)targetType,
                BaseMana = baseMana,
                Power = power,
                MetaSpellType = metaType,
                Bitfield = (uint)flags,
                Formula = new List<uint> { (uint)scarab }
            };
        }

        private static WorldObject CreateStubItem(uint id, ItemType itemType, int workmanship = 8, int? armorLevel = null, EquipMask validLocations = EquipMask.None)
        {
            var item = (WorldObject)RuntimeHelpers.GetUninitializedObject(typeof(GenericObject));
            var biota = new Biota
            {
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesBool = new Dictionary<PropertyBool, bool>(),
                PropertiesString = new Dictionary<PropertyString, string>(),
                PropertiesDID = new Dictionary<PropertyDataId, uint>(),
                PropertiesSpellBook = new Dictionary<int, float>(),
            };
            BiotaBackingField.SetValue(item, biota);
            BiotaLockField.SetValue(item, new ReaderWriterLockSlim());
            GuidBackingField.SetValue(item, new ObjectGuid(id));
            item.Name = "Test Item";
            item.ItemType = itemType;
            item.ItemWorkmanship = workmanship;
            if (armorLevel.HasValue)
                item.ArmorLevel = armorLevel.Value;
            if (validLocations != EquipMask.None)
                item.ValidLocations = validLocations;
            return item;
        }

        [TestMethod]
        public void SpellTransferEnforcesItemEnchantmentTargetTypes()
        {
            var sword = CreateStubItem(1, ItemType.MeleeWeapon);
            var wand = CreateStubItem(2, ItemType.Caster);
            var armor = CreateStubItem(3, ItemType.Armor, armorLevel: 200);
            var shield = CreateStubItem(4, ItemType.Armor, armorLevel: 150, validLocations: EquipMask.Shield);
            shield.CombatUse = CombatUse.Shield;
            var shirt = CreateStubItem(5, ItemType.Clothing);
            var ring = CreateStubItem(6, ItemType.Jewelry);
            var gem = CreateStubItem(7, ItemType.Gem);

            // Weapon-only spells & cantrips must not go on Casters or Jewelry
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(wand, SpellId.HeartSeekerSelf6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(wand, SpellId.BloodDrinkerSelf6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(wand, SpellId.CANTRIPHEARTTHIRST2).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(ring, SpellId.CANTRIPBLOODTHIRST2).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(sword, SpellId.HeartSeekerSelf6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(sword, SpellId.CANTRIPHEARTTHIRST2).Result);

            // Caster-only spells & Hermetic Link cantrip must not go on Melee weapons
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(sword, SpellId.HermeticLinkSelf6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(sword, SpellId.SpiritDrinkerSelf6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(sword, SpellId.CantripHermeticLink2).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(wand, SpellId.HermeticLinkSelf6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(wand, SpellId.CantripHermeticLink2).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(wand, SpellId.DefenderSelf6).Result);

            // Shield-only Heart Blocker & cantrip must only go on Shields
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(armor, SpellId.HeartBlocker6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(ring, SpellId.HeartBlocker6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(armor, SpellId.CantripHeartBlocker2).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(shield, SpellId.HeartBlocker6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(shield, SpellId.CantripHeartBlocker2).Result);

            // Armor Banes & Bane cantrips require ArmorLevel (rejected on 0-AL Clothing, Jewelry, Weapons)
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(ring, SpellId.AcidBane6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(shirt, SpellId.AcidBane6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(sword, SpellId.CANTRIPACIDBANE2).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(armor, SpellId.AcidBane6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(armor, SpellId.CANTRIPACIDBANE2).Result);

            // Gems must reject harmful/non-enchantment spells, cantrips, and ItemEnchantments
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(gem, SpellId.FlameBolt6).Result);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.TargetCannotContainSpell, SpellTransferScroll.InjectSpell(gem, SpellId.AcidBane6).Result);
        }

        [TestMethod]
        public void SpellTransferUpdatesManaRateAndScalesMaxManaByWorkmanship()
        {
            // Jewelry already holding 1,200 mana at L3 burn rate (-0.025/s): injecting L6 must still update ManaRate to -0.05/s
            var jewelry = CreateStubItem(20, ItemType.Jewelry, workmanship: 4);
            jewelry.Biota.PropertiesSpellBook[(int)SpellId.StrengthOther3] = 2.0f;
            jewelry.ItemMaxMana = 1200;
            jewelry.ItemCurMana = 1200;
            jewelry.ManaRate = -0.025;

            var res = SpellTransferScroll.InjectSpell(jewelry, SpellId.EnduranceOther6);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, res.Result);
            Assert.AreEqual(-0.05, jewelry.ManaRate.Value, 0.0001);

            // Non-magic WK 10 armor gets workmanship-scaled pool: 60 * 2.0 * 10 = 1,200 (vs WK 10 jewelry 60 * 2.0 * 16 = 1,920)
            var wk10Armor = CreateStubItem(21, ItemType.Armor, workmanship: 10, armorLevel: 200);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(wk10Armor, SpellId.StrengthOther6).Result);
            Assert.AreEqual(1200, wk10Armor.ItemMaxMana);
            Assert.AreEqual(-0.05, wk10Armor.ManaRate.Value, 0.0001);

            var wk10Ring = CreateStubItem(22, ItemType.Jewelry, workmanship: 10);
            Assert.AreEqual(SpellTransferScroll.InjectSpellResult.Success, SpellTransferScroll.InjectSpell(wk10Ring, SpellId.StrengthOther6).Result);
            Assert.AreEqual(1920, wk10Ring.ItemMaxMana);
        }

        [TestMethod]
        public void MenhirStoneCapsMatchTierAndStoneLimits()
        {
            // T1 (cap 250): Minor 150, Lesser 250
            Assert.AreEqual(150, Player.GetMenhirStoneCap(1, 0.10));
            Assert.AreEqual(250, Player.GetMenhirStoneCap(1, 0.25));
            Assert.AreEqual(250, Player.GetMenhirStoneCap(1, 3.00));

            // T2 (600): Lesser 400, Standard 600
            Assert.AreEqual(400, Player.GetMenhirStoneCap(2, 0.25));
            Assert.AreEqual(600, Player.GetMenhirStoneCap(2, 0.60));

            // T3 (1200): Standard 1000, Moderate 1200
            Assert.AreEqual(1000, Player.GetMenhirStoneCap(3, 0.60));
            Assert.AreEqual(1200, Player.GetMenhirStoneCap(3, 1.20));

            // T4 (2500): Moderate 2500, Greater 2500
            Assert.AreEqual(2500, Player.GetMenhirStoneCap(4, 1.20));
            Assert.AreEqual(2500, Player.GetMenhirStoneCap(4, 2.00));

            // T5 (6000): Greater 6000, Major 6000
            Assert.AreEqual(6000, Player.GetMenhirStoneCap(5, 2.00));
            Assert.AreEqual(6000, Player.GetMenhirStoneCap(5, 3.00));

            // T6 (15000): Minor still capped at 150, Greater 6000, Major 15000
            Assert.AreEqual(150, Player.GetMenhirStoneCap(6, 0.10));
            Assert.AreEqual(6000, Player.GetMenhirStoneCap(6, 2.00));
            Assert.AreEqual(15000, Player.GetMenhirStoneCap(6, 3.00));

            // Invalid inputs
            Assert.AreEqual(0, Player.GetMenhirStoneCap(0, 3.00));
            Assert.AreEqual(0, Player.GetMenhirStoneCap(7, 3.00));
            Assert.AreEqual(0, Player.GetMenhirStoneCap(1, 0.0));
        }

        [TestMethod]
        public void ManaStonePreservesLeftoverManaInCustomDM()
        {
            var stone = (ManaStone)RuntimeHelpers.GetUninitializedObject(typeof(ManaStone));
            var biota = new Biota
            {
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesBool = new Dictionary<PropertyBool, bool>(),
                PropertiesString = new Dictionary<PropertyString, string>(),
                PropertiesDID = new Dictionary<PropertyDataId, uint>(),
                PropertiesSpellBook = new Dictionary<int, float>(),
            };
            BiotaBackingField.SetValue(stone, biota);
            BiotaLockField.SetValue(stone, new ReaderWriterLockSlim());
            GuidBackingField.SetValue(stone, new ObjectGuid(30));
            typeof(WorldObject).GetField("<Sequences>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(stone, new Network.Sequence.SequenceManager());
            stone.Name = "Major Mana Stone";
            stone.SetProperty(PropertyFloat.ManaStoneDestroyChance, 0.0);

            var finishMethod = typeof(ManaStone).GetMethod("FinishManaTransfer", BindingFlags.Instance | BindingFlags.NonPublic);
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var session = (Network.Session)RuntimeHelpers.GetUninitializedObject(typeof(Network.Session));
            var networkSession = (Network.NetworkSession)RuntimeHelpers.GetUninitializedObject(typeof(Network.NetworkSession));
            session.Network = networkSession;
            typeof(Network.NetworkSession).GetField("isReleased", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(networkSession, true);
            typeof(Player).GetField("<Session>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(player, session);

            // CustomDM preserves leftover mana when stone survives
            stone.ItemCurMana = 13800;
            stone.UiEffects = UiEffects.Magical;
            finishMethod.Invoke(stone, new object[] { player });
            Assert.AreEqual(13800, stone.ItemCurMana);
            Assert.AreEqual(UiEffects.Magical, stone.UiEffects);

            // CustomDM clears stone when depleted
            stone.ItemCurMana = 0;
            finishMethod.Invoke(stone, new object[] { player });
            Assert.IsNull(stone.ItemCurMana);
            Assert.AreEqual(UiEffects.Undef, stone.UiEffects);

            // Non-CustomDM wipes leftover mana (retail behavior)
            var origRuleset = ConfigManager.Config.Server.WorldRuleset;
            try
            {
                ConfigManager.Config.Server.WorldRuleset = Ruleset.EoR;
                stone.ItemCurMana = 5000;
                stone.UiEffects = UiEffects.Magical;
                finishMethod.Invoke(stone, new object[] { player });
                Assert.IsNull(stone.ItemCurMana);
                Assert.AreEqual(UiEffects.Undef, stone.UiEffects);
            }
            finally
            {
                ConfigManager.Config.Server.WorldRuleset = origRuleset;
            }
        }
    }
}
