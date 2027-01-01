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
using ACE.Server.Entity.Mutations;
using ACE.Server.Factories.Tables;
using ACE.Server.Factories.Tables.Wcids;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

using FactoryWcid = ACE.Server.Factories.Enum.WeenieClassName;

namespace ACE.Server.Tests
{
    [TestClass]
    public class SpellBalanceAndCasterTests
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
                BaseMana = 30,
                Power = 250,
                MetaSpellType = SpellType.Projectile,
                Formula = new List<uint> { (uint)Scarab.Pyreal }
            };
            spellTable.Spells[(uint)SpellId.DrainHealth6] = new SpellBase
            {
                MetaSpellId = (uint)SpellId.DrainHealth6,
                Name = "Drain Health Other VI",
                School = MagicSchool.LifeMagic,
                Category = SpellCategory.HealthLowering,
                BaseMana = 60,
                Power = 275,
                MetaSpellType = SpellType.Transfer,
                Formula = new List<uint> { (uint)Scarab.Pyreal }
            };
            spellTable.Spells[(uint)SpellId.StaminaToManaSelf6] = new SpellBase
            {
                MetaSpellId = (uint)SpellId.StaminaToManaSelf6,
                Name = "Stamina to Mana Self VI",
                School = MagicSchool.LifeMagic,
                Category = SpellCategory.StaminaLowering,
                BaseMana = 60,
                Power = 250,
                MetaSpellType = SpellType.Transfer,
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
                    [(uint)Skill.ManaConversion] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 6 } },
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
                PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>(),
            };
            BiotaBackingField.SetValue(obj, biota);
            BiotaLockField.SetValue(obj, new ReaderWriterLockSlim());
            GuidBackingField.SetValue(obj, new ObjectGuid(guid));
            typeof(WorldObject).GetField("<Sequences>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Network.Sequence.SequenceManager());
            return obj;
        }

        private static Player CreateStubPlayer(uint guid, uint maxHealth = 250, uint curHealth = 250, uint maxStamina = 250, uint curStamina = 250, uint maxMana = 300, uint curMana = 300)
        {
            var player = CreateStubObject<Player>(guid, weenieType: WeenieType.Creature);
            player.Name = $"TestPlayer{guid}";
            EquippedObjectsField.SetValue(player, new Dictionary<ObjectGuid, WorldObject>());
            DamageHistoryField.SetValue(player, new DamageHistory(player));
            SelectedTargetsField.SetValue(player, System.Activator.CreateInstance(SelectedTargetsField.FieldType));
            player.EnchantmentManager = new EnchantmentManagerWithCaching(player);
            player.EmoteManager = new EmoteManager(player);

            var session = (Network.Session)RuntimeHelpers.GetUninitializedObject(typeof(Network.Session));
            var network = (Network.NetworkSession)RuntimeHelpers.GetUninitializedObject(typeof(Network.NetworkSession));
            typeof(Network.NetworkSession).GetField("isReleased", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(network, true);
            session.Network = network;
            typeof(Player).GetField("<Session>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(player, session);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>();
            foreach (var attr in new[] { PropertyAttribute.Strength, PropertyAttribute.Endurance, PropertyAttribute.Coordination, PropertyAttribute.Quickness, PropertyAttribute.Focus, PropertyAttribute.Self })
            {
                player.Biota.PropertiesAttribute[attr] = new PropertiesAttribute { InitLevel = 100 };
                attrs[attr] = new CreatureAttribute(player, attr);
            }
            AttributesField.SetValue(player, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>();
            void InitVital(PropertyAttribute2nd vital, uint max, uint cur)
            {
                var baseFromAttrs = vital == PropertyAttribute2nd.MaxHealth ? 50u : 100u;
                player.Biota.PropertiesAttribute2nd[vital] = new PropertiesAttribute2nd { InitLevel = max - baseFromAttrs, CurrentLevel = cur };
                var cv = new CreatureVital(player, vital);
                cv.Current = cur == max ? cv.MaxValue : cur;
                vitals[vital] = cv;
            }

            InitVital(PropertyAttribute2nd.MaxHealth, maxHealth, curHealth);
            InitVital(PropertyAttribute2nd.MaxStamina, maxStamina, curStamina);
            InitVital(PropertyAttribute2nd.MaxMana, maxMana, curMana);
            VitalsField.SetValue(player, vitals);

            player.Biota.PropertiesSkill[Skill.ManaConversion] = new PropertiesSkill { SAC = SkillAdvancementClass.Untrained };
            SkillsField.SetValue(player, new Dictionary<Skill, CreatureSkill>
            {
                [Skill.ManaConversion] = new CreatureSkill(player, Skill.ManaConversion, player.Biota.PropertiesSkill[Skill.ManaConversion]),
            });

            return player;
        }

        [TestMethod]
        public void CalculateManaUsage_SpellbookCastIgnoresEquippedCasterSpellDID()
        {
            var player = CreateStubPlayer(100);
            var wand = CreateStubObject<Caster>(101, weenieType: WeenieType.Caster);
            wand.CurrentWieldedLocation = EquipMask.Held;
            wand.ItemType = ItemType.Caster;
            wand.SpellDID = (uint)SpellId.FlameBolt6;
            wand.ItemManaCost = 75;
            wand.W_DamageType = DamageType.Fire;
            player.EquippedObjects[wand.Guid] = wand;

            var flameBolt6 = new Spell(SpellId.FlameBolt6, false);
            flameBolt6._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.FlameBolt6,
                EType = (int)DamageType.Fire,
            };

            // Normal spellbook cast (casterItem == null) must pay base spell mana, not the wand's 2.5x ItemManaCost
            Assert.AreEqual(30u, player.CalculateManaUsage(player, flameBolt6, null, null));

            // Built-in wand cast (casterItem != null) must pay ItemManaCost
            Assert.AreEqual(75u, player.CalculateManaUsage(player, flameBolt6, null, wand));

            // LessManaUsage caster effect applies to spellbook casts, not built-in weapon casts
            wand.CasterEffectId = (int)CasterEffect.LessManaUsage;
            wand.CasterEffectSchool = (int)MagicSchool.WarMagic;
            Assert.AreEqual(21u, player.CalculateManaUsage(player, flameBolt6, null, null));
            Assert.AreEqual(75u, player.CalculateManaUsage(player, flameBolt6, null, wand));
        }

        [TestMethod]
        public void CasterSlotSpells_CustomDMOrbPoolAndElementalWandMatching()
        {
            var allowedOrbSpells = new HashSet<SpellId>
            {
                SpellId.HealOther1,
                SpellId.RevitalizeOther1,
                SpellId.ManaBoostOther1,
                SpellId.AblativeArmorOther1,
                SpellId.DispelLifeBadOther1,
            };

            foreach (var spellId in allowedOrbSpells)
                Assert.AreEqual(8, SpellLevelProgression.GetSpellLevels(spellId).Count, $"Expected 8 progression levels for {spellId}");

            var orb = CreateStubObject<Caster>(200, (uint)FactoryWcid.orb, WeenieType.Caster);
            for (var i = 0; i < 200; i++)
            {
                var rolled = CasterSlotSpells.Roll(orb);
                Assert.IsTrue(allowedOrbSpells.Contains(rolled), $"Unexpected CustomDM orb spell: {rolled}");
            }

            var elementalExpectations = new[]
            {
                (DamageType.Acid, SpellId.AcidStream1),
                (DamageType.Bludgeon, SpellId.ShockWave1),
                (DamageType.Cold, SpellId.FrostBolt1),
                (DamageType.Electric, SpellId.LightningBolt1),
                (DamageType.Fire, SpellId.FlameBolt1),
                (DamageType.Pierce, SpellId.ForceBolt1),
                (DamageType.Slash, SpellId.WhirlingBlade1),
            };

            foreach (var (damageType, expectedBolt) in elementalExpectations)
            {
                var elemWand = CreateStubObject<Caster>(201, (uint)FactoryWcid.wandfire, WeenieType.Caster);
                elemWand.W_DamageType = damageType;
                for (var i = 0; i < 25; i++)
                {
                    Assert.AreEqual(expectedBolt, CasterSlotSpells.Roll(elemWand));
                    Assert.AreEqual(expectedBolt, CasterSlotSpells.PseudoRandomRoll(elemWand, i + 1));
                }
            }
        }

        [TestMethod]
        public void CasterWcids_ForceNonNetherNeverReturnsNether()
        {
            var netherWcids = new HashSet<FactoryWcid>
            {
                FactoryWcid.ace43381_nethersceptre,
                FactoryWcid.ace43382_netherbaton,
                FactoryWcid.ace43383_netherstaff,
            };

            for (var tier = 3; tier <= 8; tier++)
            {
                for (var i = 0; i < 150; i++)
                {
                    var rolled = CasterWcids.Roll(tier, forceNonNether: true);
                    Assert.IsFalse(netherWcids.Contains(rolled), $"Tier {tier} forceNonNether returned {rolled}");
                }
            }
        }

        [TestMethod]
        public void CasterWcids_CustomDMRollsOnlyThePlainBaseTypes()
        {
            var baseTypes = new HashSet<FactoryWcid> { FactoryWcid.orb, FactoryWcid.sceptre, FactoryWcid.staff, FactoryWcid.wand };

            for (var tier = 1; tier <= 8; tier++)
            {
                for (var i = 0; i < 100; i++)
                {
                    var rolled = CasterWcids.Roll(tier);
                    Assert.IsTrue(baseTypes.Contains(rolled), $"Tier {tier} rolled {rolled}");
                }
            }
        }

        [TestMethod]
        public void CasterMutation_CustomDMLadderScalesTheBaseTypeShape()
        {
            var ladder = new Dictionary<int, double> { [0] = 1.0, [120] = 1.0, [175] = 1.1, [245] = 1.15, [310] = 1.2, [345] = 1.25, [375] = 1.3 };
            var rolledVariations = new HashSet<double>();

            // the scripts parse numbers in the current culture, which the server sets to en-US at startup
            var prevCulture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("en-US");
            MutationFilter mutation;
            MutationFilter variation;
            try
            {
                mutation = MutationCache.GetMutation("Casters.CustomDM.caster.txt");
                variation = MutationCache.GetMutation("Casters.CustomDM.spell_damage.txt");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = prevCulture;
            }

            for (var tier = 1; tier <= 6; tier++)
            {
                for (var i = 0; i < 100; i++)
                {
                    var staff = CreateStubObject<Caster>(500, (uint)FactoryWcid.staff, WeenieType.Caster);
                    staff.ElementalDamageMod = 1.15;
                    staff.SpellManaCostMod = 1.15;

                    mutation.TryMutate(staff, tier);

                    var wield = staff.WieldDifficulty ?? 0;
                    Assert.IsTrue(ladder.ContainsKey(wield), $"Tier {tier} rolled wield {wield}, which has no ladder step");
                    Assert.AreEqual(1.15 * ladder[wield], staff.ElementalDamageMod.Value, 0.0001, $"Damage at tier {tier}, wield {wield}");
                    Assert.AreEqual(1.15 * ladder[wield], staff.SpellManaCostMod.Value, 0.0001, $"Mana at tier {tier}, wield {wield}");

                    variation.TryMutate(staff, tier);

                    rolledVariations.Add(Math.Round(staff.ElementalDamageMod.Value / (1.15 * ladder[wield]), 4));
                    Assert.AreEqual(1.15 * ladder[wield], staff.SpellManaCostMod.Value, 0.0001, $"Varied mana at tier {tier}, wield {wield}");
                }
            }

            Assert.IsTrue(rolledVariations.SetEquals(new[] { 0.96, 0.98, 1.0, 1.02, 1.04 }), $"Rolled {string.Join(", ", rolledVariations)}");
        }

        [TestMethod]
        public void CasterMultipliers_CustomDMPlayerWandCoversEveryElementAndSpell()
        {
            var player = CreateStubPlayer(600);
            var otherPlayer = CreateStubPlayer(601);
            var monster = CreateStubObject<Creature>(602, weenieType: WeenieType.Creature);

            var staff = CreateStubObject<Caster>(603, (uint)FactoryWcid.staff, WeenieType.Caster);
            staff.EnchantmentManager = new EnchantmentManagerWithCaching(staff);
            staff.CurrentWieldedLocation = EquipMask.Held;
            staff.ItemType = ItemType.Caster;
            staff.ElementalDamageMod = 2.3;
            staff.SpellManaCostMod = 2.3;
            staff.SpellGestureSpeedMod = 0.87;
            player.EquippedObjects[staff.Guid] = staff;

            Assert.AreEqual(2.3f, WorldObject.GetCasterElementalDamageModifier(staff, player, monster, DamageType.Fire, true), 0.0001f);
            Assert.AreEqual(2.3f, WorldObject.GetCasterElementalDamageModifier(staff, player, monster, DamageType.Health, true), 0.0001f);
            Assert.AreEqual(2.3f, WorldObject.GetCasterElementalDamageModifier(staff, player, otherPlayer, DamageType.Fire, true), 0.0001f);

            // creature casters keep the matching-element rule
            Assert.AreEqual(1.0f, WorldObject.GetCasterElementalDamageModifier(staff, monster, player, DamageType.Fire, true), 0.0001f);
            // a spell that does not pay the mana multiplier (void, DoT) gets no all-element damage multiplier
            Assert.AreEqual(1.0f, WorldObject.GetCasterElementalDamageModifier(staff, player, monster, DamageType.Nether), 0.0001f);

            var flameBolt6 = new Spell(SpellId.FlameBolt6, false);
            flameBolt6._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.FlameBolt6,
                EType = (int)DamageType.Fire,
                NumProjectiles = 1,
            };
            var staminaToMana6 = new Spell(SpellId.StaminaToManaSelf6, false);
            staminaToMana6._spell = new ACE.Database.Models.World.Spell { Id = (uint)SpellId.StaminaToManaSelf6 };

            // the spells the wand multiplies pay its mana factor, other spells and the wand's own spell do not
            Assert.AreEqual(69u, player.CalculateManaUsage(player, flameBolt6, null, null));
            Assert.AreEqual(60u, player.CalculateManaUsage(player, staminaToMana6, null, null));
            staff.SpellDID = (uint)SpellId.FlameBolt6;
            staff.ItemManaCost = 75;
            Assert.AreEqual(75u, player.CalculateManaUsage(player, flameBolt6, null, staff));

            var text = staff.GetCasterMultipliersAppraiseText(2.3);
            StringAssert.Contains(text, "Bonus to Spell Damage: +130%.");
            StringAssert.Contains(text, "Damage Spell Mana Cost: +130%.");
            StringAssert.Contains(text, "Bonus to Cast Speed: -13%.");

            // a neutral caster (the sceptre) still shows its lines
            staff.SpellManaCostMod = 1.0;
            staff.SpellGestureSpeedMod = 1.0;
            text = staff.GetCasterMultipliersAppraiseText(1.0);
            StringAssert.Contains(text, "Bonus to Spell Damage: +0%.");
            StringAssert.Contains(text, "Damage Spell Mana Cost: +0%.");
            StringAssert.Contains(text, "Bonus to Cast Speed: +0%.");
        }

        [TestMethod]
        public void DrainTransfer_FullCasterHealthStillDealsFullDamageInCustomDM()
        {
            var transferMethod = typeof(WorldObject).GetMethod("HandleCastSpell_Transfer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(transferMethod);

            var caster = CreateStubPlayer(300, maxHealth: 250, curHealth: 250, maxStamina: 250, curStamina: 250, maxMana: 300, curMana: 300);
            var target = CreateStubPlayer(301, maxHealth: 400, curHealth: 400);
            target.ResistHealthDrain = 1.0;

            var drainSpell = new Spell(SpellId.DrainHealth6, false);
            drainSpell._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.DrainHealth6,
                Source = (int)PropertyAttribute2nd.Health,
                Destination = (int)PropertyAttribute2nd.Health,
                Proportion = 0.40f,
                LossPercent = 0.25f,
                TransferCap = 150,
                TransferBitfield = (int)(TransferFlags.TargetSource | TransferFlags.CasterDestination),
            };

            var fullCasterHp = caster.Health.MaxValue;
            var fullTargetHp = target.Health.MaxValue;
            Assert.AreEqual(0u, caster.Health.Missing);

            // At full caster HP, CustomDM Drain Health still drains up to cap (150) from target
            transferMethod.Invoke(caster, new object[] { drainSpell, target, false });
            Assert.AreEqual(fullTargetHp - 150u, target.Health.Current);
            Assert.AreEqual(fullCasterHp, caster.Health.Current);

            // Self-transfer (Stamina to Mana Self) must still throttle source cost when destination is full
            var fullCasterStamina = caster.Stamina.MaxValue;
            var fullCasterMana = caster.Mana.MaxValue;
            var transferSpell = new Spell(SpellId.StaminaToManaSelf6, false);
            transferSpell._spell = new ACE.Database.Models.World.Spell
            {
                Id = (uint)SpellId.StaminaToManaSelf6,
                Source = (int)PropertyAttribute2nd.Stamina,
                Destination = (int)PropertyAttribute2nd.Mana,
                Proportion = 0.50f,
                LossPercent = -0.50f,
                TransferCap = 0,
                TransferBitfield = (int)(TransferFlags.CasterSource | TransferFlags.CasterDestination),
            };

            transferMethod.Invoke(caster, new object[] { transferSpell, caster, false });
            Assert.AreEqual(fullCasterStamina, caster.Stamina.Current);
            Assert.AreEqual(fullCasterMana, caster.Mana.Current);
        }
    }
}
