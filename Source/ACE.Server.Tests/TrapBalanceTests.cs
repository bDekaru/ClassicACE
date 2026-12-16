using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class TrapBalanceTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellComponentsTableField = typeof(PortalDatDatabase).GetField("<SpellComponentsTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SecondaryAttrTableField = typeof(PortalDatDatabase).GetField("<SecondaryAttributeTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SkillTableField = typeof(PortalDatDatabase).GetField("<SkillTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo GuidBackingField = typeof(WorldObject).GetField("<Guid>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EquippedObjectsField = typeof(Creature).GetField("<EquippedObjects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo VitalsField = typeof(Creature).GetField("Vitals", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo SkillsField = typeof(Creature).GetField("Skills", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo DamageHistoryField = typeof(Creature).GetField("<DamageHistory>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SelectedTargetsField = typeof(Creature).GetField("selectedTargets", BindingFlags.Instance | BindingFlags.NonPublic);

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
            spellTable.Spells[(uint)SpellId.FlameBolt6] = new SpellBase
            {
                MetaSpellId = (uint)SpellId.FlameBolt6,
                Name = "Flame Bolt VI",
                School = MagicSchool.WarMagic,
                Category = (SpellCategory)121,
                Bitfield = 0,
                BaseMana = 30,
                Power = 250,
                MetaSpellType = SpellType.Projectile,
                Formula = new List<uint> { (uint)Scarab.Pyreal }
            };
            spellTable.Spells[(uint)SpellId.HarmOther6] = new SpellBase
            {
                MetaSpellId = (uint)SpellId.HarmOther6,
                Name = "Harm Other VI",
                School = MagicSchool.LifeMagic,
                Category = SpellCategory.HealthLowering,
                Bitfield = 0,
                BaseMana = 30,
                Power = 275,
                MetaSpellType = SpellType.Boost,
                Formula = new List<uint> { (uint)Scarab.Pyreal }
            };
            spellTable.Spells[(uint)SpellId.HealOther6] = new SpellBase
            {
                MetaSpellId = (uint)SpellId.HealOther6,
                Name = "Heal Other VI",
                School = MagicSchool.LifeMagic,
                Category = SpellCategory.HealthRaising,
                Bitfield = (uint)SpellFlags.Beneficial,
                BaseMana = 30,
                Power = 250,
                MetaSpellType = SpellType.Boost,
                Formula = new List<uint> { (uint)Scarab.Pyreal }
            };
            spellTable.Spells[(uint)SpellId.Corrosion1] = new SpellBase
            {
                MetaSpellId = (uint)SpellId.Corrosion1,
                Name = "Corrosion I",
                School = MagicSchool.VoidMagic,
                Category = SpellCategory.NetherDamageOverTimeRaising,
                Bitfield = 0,
                BaseMana = 20,
                Power = 1,
                MetaSpellType = SpellType.EnchantmentProjectile,
                Formula = new List<uint> { (uint)Scarab.Pyreal }
            };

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
                    [(uint)Skill.WarMagic] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 4 } },
                    [(uint)Skill.LifeMagic] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 4 } },
                    [(uint)Skill.VoidMagic] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 4 } },
                    [(uint)Skill.MagicDefense] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 7 } },
                    [(uint)Skill.Shield] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Strength, Attr2 = (uint)PropertyAttribute.Endurance, X = 1, Y = 1, Z = 4 } },
                }
            };

            SpellTableField.SetValue(stubPortalDat, spellTable);
            SpellComponentsTableField.SetValue(stubPortalDat, new SpellComponentsTable());
            SecondaryAttrTableField.SetValue(stubPortalDat, secTable);
            SkillTableField.SetValue(stubPortalDat, skillTable);
            PortalDatBackingField.SetValue(null, stubPortalDat);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            PortalDatBackingField.SetValue(null, prevPortalDat);
            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        private static T CreateStubObject<T>(uint guid, uint wcid = 0, WeenieType weenieType = WeenieType.Generic) where T : WorldObject
        {
            var obj = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            var biota = new Biota
            {
                WeenieClassId = wcid,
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
                PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>(),
            };
            BiotaBackingField.SetValue(obj, biota);
            BiotaLockField.SetValue(obj, new ReaderWriterLockSlim());
            GuidBackingField.SetValue(obj, new ObjectGuid(guid));
            typeof(WorldObject).GetField("<Sequences>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Network.Sequence.SequenceManager());
            typeof(WorldObject).GetField("ephemeralPositions", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Dictionary<PositionType, ACE.Entity.Position>());
            typeof(WorldObject).GetField("positionCache", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Dictionary<PositionType, ACE.Entity.Position>());
            return obj;
        }

        private static T CreateStubCreature<T>(uint guid, uint maxHealth = 400, uint curHealth = 400) where T : Creature
        {
            var creature = CreateStubObject<T>(guid, weenieType: WeenieType.Creature);
            creature.Name = $"Test{typeof(T).Name}{guid}";
            EquippedObjectsField.SetValue(creature, new Dictionary<ObjectGuid, WorldObject>());
            DamageHistoryField.SetValue(creature, new DamageHistory(creature));
            SelectedTargetsField.SetValue(creature, Activator.CreateInstance(SelectedTargetsField.FieldType));
            creature.EnchantmentManager = new EnchantmentManagerWithCaching(creature);
            creature.EmoteManager = new EmoteManager(creature);

            if (creature is Player player)
            {
                var session = (Network.Session)RuntimeHelpers.GetUninitializedObject(typeof(Network.Session));
                var network = (Network.NetworkSession)RuntimeHelpers.GetUninitializedObject(typeof(Network.NetworkSession));
                typeof(Network.NetworkSession).GetField("isReleased", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(network, true);
                session.Network = network;
                typeof(Player).GetField("<Session>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(player, session);
            }

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>();
            foreach (var attr in new[] { PropertyAttribute.Strength, PropertyAttribute.Endurance, PropertyAttribute.Coordination, PropertyAttribute.Quickness, PropertyAttribute.Focus, PropertyAttribute.Self })
            {
                creature.Biota.PropertiesAttribute[attr] = new PropertiesAttribute { InitLevel = 100 };
                attrs[attr] = new CreatureAttribute(creature, attr);
            }
            AttributesField.SetValue(creature, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>();
            void InitVital(PropertyAttribute2nd vital, uint max, uint cur)
            {
                var baseFromAttrs = vital == PropertyAttribute2nd.MaxHealth ? 50u : 100u;
                creature.Biota.PropertiesAttribute2nd[vital] = new PropertiesAttribute2nd { InitLevel = max - baseFromAttrs, CurrentLevel = cur };
                var cv = new CreatureVital(creature, vital);
                cv.Current = cur == max ? cv.MaxValue : cur;
                vitals[vital] = cv;
            }

            InitVital(PropertyAttribute2nd.MaxHealth, maxHealth, curHealth);
            InitVital(PropertyAttribute2nd.MaxStamina, 250, 250);
            InitVital(PropertyAttribute2nd.MaxMana, 300, 300);
            VitalsField.SetValue(creature, vitals);

            var skills = new Dictionary<Skill, CreatureSkill>();
            foreach (var skill in new[] { Skill.WarMagic, Skill.LifeMagic, Skill.VoidMagic, Skill.MagicDefense, Skill.Shield })
            {
                creature.Biota.PropertiesSkill[skill] = new PropertiesSkill { SAC = SkillAdvancementClass.Untrained };
                skills[skill] = new CreatureSkill(creature, skill, creature.Biota.PropertiesSkill[skill]);
            }
            SkillsField.SetValue(creature, skills);

            return creature;
        }

        [TestMethod]
        public void LevelCurves_ScaleSmoothlyAndDifferentiateL1FromL5()
        {
            Assert.AreEqual(25, WorldObject.GetUtilitySkillDifficultyForLevel(1));
            Assert.AreEqual(50, WorldObject.GetUtilitySkillDifficultyForLevel(5));
            Assert.AreEqual(75, WorldObject.GetUtilitySkillDifficultyForLevel(10));
            Assert.AreEqual(300, WorldObject.GetUtilitySkillDifficultyForLevel(100));
            Assert.AreEqual(385, WorldObject.GetUtilitySkillDifficultyForLevel(200));
            Assert.AreEqual(385, WorldObject.GetUtilitySkillDifficultyForLevel(500));

            Assert.AreEqual(30, WorldObject.GetTrapSpellcraftForLevel(1));
            Assert.AreEqual(55, WorldObject.GetTrapSpellcraftForLevel(5));
            Assert.AreEqual(245, WorldObject.GetTrapSpellcraftForLevel(100));
            Assert.AreEqual(330, WorldObject.GetTrapSpellcraftForLevel(200));

            // Strictly non-decreasing across the full level span
            for (var lvl = 1; lvl < 260; lvl++)
            {
                Assert.IsTrue(WorldObject.GetUtilitySkillDifficultyForLevel(lvl + 1) >= WorldObject.GetUtilitySkillDifficultyForLevel(lvl));
                Assert.IsTrue(WorldObject.GetTrapSpellcraftForLevel(lvl + 1) >= WorldObject.GetTrapSpellcraftForLevel(lvl));
                Assert.IsTrue(WorldObject.GetTrapSpellLevelCenter(lvl + 1) >= WorldObject.GetTrapSpellLevelCenter(lvl));
            }
        }

        [TestMethod]
        public void RollTrapSpellLevel_RespectsLowLevelCapsAndReachesL8AtHighLevels()
        {
            for (var i = 0; i < 300; i++)
            {
                Assert.AreEqual(1, WorldObject.RollTrapSpellLevel(1));
                Assert.AreEqual(1, WorldObject.RollTrapSpellLevel(5));

                var l10 = WorldObject.RollTrapSpellLevel(10);
                Assert.IsTrue(l10 is >= 1 and <= 2, $"L10 rolled unexpected spell level {l10}");

                var l15 = WorldObject.RollTrapSpellLevel(15);
                Assert.IsTrue(l15 is >= 1 and <= 2, $"L15 rolled unexpected spell level {l15}");

                var l50 = WorldObject.RollTrapSpellLevel(50);
                Assert.IsTrue(l50 is >= 2 and <= 5, $"L50 rolled unexpected spell level {l50}");

                var l100 = WorldObject.RollTrapSpellLevel(100);
                Assert.IsTrue(l100 is >= 4 and <= 6, $"L100 rolled unexpected spell level {l100}");
            }

            var sawL8At200 = false;
            for (var i = 0; i < 500; i++)
            {
                var l200 = WorldObject.RollTrapSpellLevel(200);
                Assert.IsTrue(l200 is >= 6 and <= 8, $"L200 rolled unexpected spell level {l200}");
                if (l200 == 8)
                    sawL8At200 = true;
            }
            Assert.IsTrue(sawL8At200, "Expected L200 traps to roll L8 spells");
        }

        [TestMethod]
        public void TrapProjectile_Deals75PercentDamageAndNeverCritsInCustomDM()
        {
            var trap = CreateStubObject<Switch>(100, 50143, WeenieType.Switch);
            var monster = CreateStubCreature<Creature>(101);
            var target = CreateStubCreature<Player>(102);

            var bolt = new Spell(SpellId.FlameBolt6, false);
            bolt._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.FlameBolt6,
                EType = (int)DamageType.Fire,
                BaseIntensity = 100,
                Variance = 0,
                NumProjectiles = 1,
            };

            var projectile = CreateStubObject<SpellProjectile>(103, weenieType: WeenieType.ProjectileSpell);
            projectile.Spell = bolt;

            for (var i = 0; i < 200; i++)
            {
                bool criticalHit = false, critDefended = false, overpower = false, resisted = false, blocked = false, isPerfectBlock = false;
                float damageBlocked = 0f;
                var damage = projectile.CalculateDamage(trap, target, ref criticalHit, ref critDefended, ref overpower, ref resisted, ref blocked, ref isPerfectBlock, ref damageBlocked);

                Assert.IsNotNull(damage);
                Assert.IsFalse(criticalHit, "Traps must not crit in CustomDM");
                Assert.AreEqual(75.0f, damage.Value, 0.01f);
            }

            // Monster projectile spells still use 50% base damage
            var sawNonCritMonsterHit = false;
            for (var i = 0; i < 50; i++)
            {
                bool criticalHit = false, critDefended = false, overpower = false, resisted = false, blocked = false, isPerfectBlock = false;
                float damageBlocked = 0f;
                var damage = projectile.CalculateDamage(monster, target, ref criticalHit, ref critDefended, ref overpower, ref resisted, ref blocked, ref isPerfectBlock, ref damageBlocked);
                if (!criticalHit)
                {
                    Assert.AreEqual(50.0f, damage.Value, 0.01f);
                    sawNonCritMonsterHit = true;
                    break;
                }
            }
            Assert.IsTrue(sawNonCritMonsterHit);
        }

        [TestMethod]
        public void TrapHarmBoost_Deals75PercentDamageWhileFountainHealStaysFull()
        {
            var boostMethod = typeof(WorldObject).GetMethod("HandleCastSpell_Boost", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(boostMethod);

            var trap = CreateStubObject<Switch>(200, 50143, WeenieType.Switch);
            var fountain = CreateStubObject<Switch>(201, 153, WeenieType.Switch);
            var casterPlayer = CreateStubCreature<Player>(202);
            var target = CreateStubCreature<Player>(203, maxHealth: 400, curHealth: 400);
            target.ResistHealthDrain = 1.0;

            var harmSpell = new Spell(SpellId.HarmOther6, false);
            harmSpell._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.HarmOther6,
                DamageType = (int)DamageType.Health,
                Boost = -100,
                BoostVariance = 0,
            };

            // Trap Harm Other scales to 75% (-75 HP)
            var fullHp = target.Health.MaxValue;
            boostMethod.Invoke(trap, new object[] { harmSpell, target, false });
            Assert.AreEqual(fullHp - 75u, target.Health.Current);

            // Player Harm Other stays at 100% (-100 HP)
            boostMethod.Invoke(casterPlayer, new object[] { harmSpell, target, false });
            Assert.AreEqual(fullHp - 175u, target.Health.Current);

            // Fountain Heal Other (positive boost from non-creature) stays at 100% (+100 HP)
            var healSpell = new Spell(SpellId.HealOther6, false);
            healSpell._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.HealOther6,
                DamageType = (int)DamageType.Health,
                Boost = 100,
                BoostVariance = 0,
            };
            boostMethod.Invoke(fountain, new object[] { healSpell, target, false });
            Assert.AreEqual(fullHp - 75u, target.Health.Current);
        }

        [TestMethod]
        public void TrapDot_Deals75PercentWhileMonsterDotStays50Percent()
        {
            var trap = CreateStubObject<Switch>(300, 50143, WeenieType.Switch);
            var monster = CreateStubCreature<Creature>(301);
            var target = CreateStubCreature<Player>(302);

            var dotSpell = new Spell(SpellId.Corrosion1, false);
            dotSpell._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.Corrosion1,
                DotDuration = 15.0,
            };

            Assert.AreEqual(-75.0f, trap.CalculateDotEnchantment_StatModValue(dotSpell, target, null, -100.0f), 0.01f);
            Assert.AreEqual(-50.0f, monster.CalculateDotEnchantment_StatModValue(dotSpell, target, null, -100.0f), 0.01f);
        }
    }
}
