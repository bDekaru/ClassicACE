using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class HungerTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SecondaryAttrTableField = typeof(PortalDatDatabase).GetField("<SecondaryAttributeTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesBackingField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo VitalsBackingField = typeof(Creature).GetField("Vitals", BindingFlags.Instance | BindingFlags.Public);

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            prevConfig = ConfigManager.Config;
            var config = new MasterConfiguration();
            config.Server.WorldRuleset = Ruleset.CustomDM;
            ConfigManager.Initialize(config);

            prevPortalDat = DatManager.PortalDat;
            var stubPortalDat = (PortalDatDatabase)RuntimeHelpers.GetUninitializedObject(typeof(PortalDatDatabase));
            SecondaryAttrTableField.SetValue(stubPortalDat, new SecondaryAttributeTable());
            SpellTableField.SetValue(stubPortalDat, new SpellTable());
            PortalDatBackingField.SetValue(null, stubPortalDat);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            PortalDatBackingField.SetValue(null, prevPortalDat);

            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        private static Creature CreateStubCreature(uint maxHealth, uint maxStamina, uint maxMana)
        {
            var creature = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
            var biota = new Biota
            {
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesAttribute = new Dictionary<PropertyAttribute, PropertiesAttribute>
                {
                    [PropertyAttribute.Endurance] = new PropertiesAttribute(),
                    [PropertyAttribute.Self] = new PropertiesAttribute(),
                },
                PropertiesAttribute2nd = new Dictionary<PropertyAttribute2nd, PropertiesAttribute2nd>
                {
                    [PropertyAttribute2nd.MaxHealth] = new PropertiesAttribute2nd { InitLevel = maxHealth, CurrentLevel = maxHealth },
                    [PropertyAttribute2nd.MaxStamina] = new PropertiesAttribute2nd { InitLevel = maxStamina, CurrentLevel = maxStamina },
                    [PropertyAttribute2nd.MaxMana] = new PropertiesAttribute2nd { InitLevel = maxMana, CurrentLevel = maxMana },
                },
                PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>(),
            };

            BiotaBackingField.SetValue(creature, biota);
            BiotaLockField.SetValue(creature, new ReaderWriterLockSlim());
            creature.EnchantmentManager = new EnchantmentManagerWithCaching(creature);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>
            {
                [PropertyAttribute.Endurance] = new CreatureAttribute(creature, PropertyAttribute.Endurance),
                [PropertyAttribute.Self] = new CreatureAttribute(creature, PropertyAttribute.Self),
            };
            AttributesBackingField.SetValue(creature, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>
            {
                [PropertyAttribute2nd.MaxHealth] = new CreatureVital(creature, PropertyAttribute2nd.MaxHealth),
                [PropertyAttribute2nd.MaxStamina] = new CreatureVital(creature, PropertyAttribute2nd.MaxStamina),
                [PropertyAttribute2nd.MaxMana] = new CreatureVital(creature, PropertyAttribute2nd.MaxMana),
            };
            VitalsBackingField.SetValue(creature, vitals);

            return creature;
        }

        [TestMethod]
        public void MaxAndStartingPoolConstantsMatchRebalance()
        {
            Assert.AreEqual(1000d, Creature.MaxRegenPoolValue);
            Assert.AreEqual(625d, Creature.StartingRegenPoolValue);
        }

        [TestMethod]
        public void GetExtraRegenScalesWithMaxVitalAndDrainsOneToOne()
        {
            var creature = CreateStubCreature(200, 300, 400);
            creature.ExtraHealthRegenPool = 500;
            creature.ExtraStaminaRegenPool = 500;
            creature.ExtraManaRegenPool = 500;
            creature.Health.Current = 100;
            creature.Stamina.Current = 200;
            creature.Mana.Current = 300;

            var hpRegen = creature.GetExtraRegen(creature.Health);
            var stamRegen = creature.GetExtraRegen(creature.Stamina);
            var manaRegen = creature.GetExtraRegen(creature.Mana);

            Assert.AreEqual(0.70, hpRegen, 1e-6);
            Assert.AreEqual(1.20, stamRegen, 1e-6);
            Assert.AreEqual(1.20, manaRegen, 1e-6);
            Assert.AreEqual(499.30, creature.ExtraHealthRegenPool.Value, 1e-6);
            Assert.AreEqual(498.80, creature.ExtraStaminaRegenPool.Value, 1e-6);
            Assert.AreEqual(498.80, creature.ExtraManaRegenPool.Value, 1e-6);
        }

        [TestMethod]
        public void GetExtraRegenClampsOverCapSavedPoolAndMissingVital()
        {
            var creature = CreateStubCreature(300, 400, 400);
            creature.ExtraHealthRegenPool = 2250;
            creature.ExtraStaminaRegenPool = 0.5;
            creature.Health.Current = 299;
            creature.Stamina.Current = 300;

            var hpRegen = creature.GetExtraRegen(creature.Health);
            var stamRegen = creature.GetExtraRegen(creature.Stamina);

            Assert.AreEqual(1.0, hpRegen, 1e-6);
            Assert.AreEqual(999.0, creature.ExtraHealthRegenPool.Value, 1e-6);
            Assert.AreEqual(0.5, stamRegen, 1e-6);
            Assert.AreEqual(0.0, creature.ExtraStaminaRegenPool.Value, 1e-6);
            Assert.AreEqual(0.0, creature.GetExtraRegen(creature.Mana), 1e-6);
        }
    }
}
