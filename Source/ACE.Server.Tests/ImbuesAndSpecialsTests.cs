using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Factories.Tables;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class ImbuesAndSpecialsTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SkillTableField = typeof(PortalDatDatabase).GetField("<SkillTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SecondaryAttrTableField = typeof(PortalDatDatabase).GetField("<SecondaryAttributeTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesBackingField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo SkillsBackingField = typeof(Creature).GetField("Skills", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo EquippedObjectsField = typeof(Creature).GetField("<EquippedObjects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo VitalsField = typeof(Creature).GetField("Vitals", BindingFlags.Instance | BindingFlags.Public);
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
            var skillTable = new SkillTable
            {
                SkillBaseHash = new Dictionary<uint, ACE.DatLoader.Entity.SkillBase>
                {
                    [(uint)Skill.Sword] = new ACE.DatLoader.Entity.SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = 1, Attr2 = 4, X = 1, Y = 1, Z = 3 } },
                    [(uint)Skill.Bow] = new ACE.DatLoader.Entity.SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = 4, Attr2 = 0, X = 1, Y = 0, Z = 2 } },
                    [(uint)Skill.WarMagic] = new ACE.DatLoader.Entity.SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = 5, Attr2 = 6, X = 1, Y = 1, Z = 4 } },
                    [(uint)Skill.UnarmedCombat] = new ACE.DatLoader.Entity.SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = 4, Attr2 = 5, X = 1, Y = 1, Z = 3 } },
                    [(uint)Skill.MeleeDefense] = new ACE.DatLoader.Entity.SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = 3, Attr2 = 4, X = 1, Y = 1, Z = 3 } },
                    [(uint)Skill.MagicDefense] = new ACE.DatLoader.Entity.SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = 5, Attr2 = 6, X = 1, Y = 1, Z = 7 } },
                }
            };
            SkillTableField.SetValue(stubPortalDat, skillTable);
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

        private static Creature CreateStubCreature(Dictionary<Skill, (uint baseRanks, SkillAdvancementClass sac)> skills = null, System.Type type = null)
        {
            var creature = (Creature)RuntimeHelpers.GetUninitializedObject(type ?? typeof(Creature));
            var biota = new Biota
            {
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesBool = new Dictionary<PropertyBool, bool>(),
                PropertiesAttribute = new Dictionary<PropertyAttribute, PropertiesAttribute>
                {
                    [PropertyAttribute.Strength] = new PropertiesAttribute { InitLevel = 100 },
                    [PropertyAttribute.Endurance] = new PropertiesAttribute { InitLevel = 100 },
                    [PropertyAttribute.Quickness] = new PropertiesAttribute { InitLevel = 100 },
                    [PropertyAttribute.Coordination] = new PropertiesAttribute { InitLevel = 100 },
                    [PropertyAttribute.Focus] = new PropertiesAttribute { InitLevel = 100 },
                    [PropertyAttribute.Self] = new PropertiesAttribute { InitLevel = 100 },
                },
                PropertiesSkill = new Dictionary<Skill, PropertiesSkill>(),
                PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>(),
            };

            BiotaBackingField.SetValue(creature, biota);
            BiotaLockField.SetValue(creature, new ReaderWriterLockSlim());
            EquippedObjectsField.SetValue(creature, new Dictionary<ObjectGuid, WorldObject>());
            creature.EnchantmentManager = new EnchantmentManagerWithCaching(creature);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>();
            foreach (var kvp in biota.PropertiesAttribute)
                attrs[kvp.Key] = new CreatureAttribute(creature, kvp.Key);
            AttributesBackingField.SetValue(creature, attrs);

            var skillDict = new Dictionary<Skill, CreatureSkill>();
            if (skills != null)
            {
                foreach (var kvp in skills)
                {
                    biota.PropertiesSkill[kvp.Key] = new PropertiesSkill
                    {
                        LevelFromPP = (ushort)kvp.Value.baseRanks,
                        InitLevel = 0,
                        SAC = kvp.Value.sac,
                    };
                    skillDict[kvp.Key] = new CreatureSkill(creature, kvp.Key, biota.PropertiesSkill[kvp.Key]);
                }
            }
            SkillsBackingField.SetValue(creature, skillDict);

            return creature;
        }

        private static WorldObject CreateStubItem(uint guid, ImbuedEffectType imbue = ImbuedEffectType.Undef, CoverageMask coverage = default, bool isShield = false)
        {
            var item = (WorldObject)RuntimeHelpers.GetUninitializedObject(typeof(GenericObject));
            var biota = new Biota
            {
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesBool = new Dictionary<PropertyBool, bool>(),
            };
            BiotaBackingField.SetValue(item, biota);
            BiotaLockField.SetValue(item, new ReaderWriterLockSlim());
            GuidBackingField.SetValue(item, new ObjectGuid(guid));

            if (imbue != ImbuedEffectType.Undef)
                item.ImbuedEffect = imbue;
            if (coverage != default)
                item.ClothingPriority = coverage;
            if (isShield)
            {
                item.ItemType = ItemType.Armor;
                item.ValidLocations = EquipMask.Shield;
                item.CombatUse = CombatUse.Shield;
            }

            return item;
        }

        [TestMethod]
        public void ArmorRendingScalesFrom15To40PercentAndStacksWithCleaving()
        {
            var low = CreateStubCreature(new Dictionary<Skill, (uint, SkillAdvancementClass)>
            {
                [Skill.Sword] = (0, SkillAdvancementClass.Specialized),
            });
            var high = CreateStubCreature(new Dictionary<Skill, (uint, SkillAdvancementClass)>
            {
                [Skill.Sword] = (400, SkillAdvancementClass.Specialized),
            });

            var lowMod = WorldObject.GetArmorRendingMod(low, low.GetCreatureSkill(Skill.Sword));
            var highMod = WorldObject.GetArmorRendingMod(high, high.GetCreatureSkill(Skill.Sword));

            // Base skill includes attribute contribution ((100+100)/3 = 66) for low, capped at 400 for high.
            Assert.IsTrue(lowMod < 0.85f && lowMod > 0.78f, $"Unexpected low armorRendingMod={lowMod}");
            Assert.AreEqual(0.60f, highMod, 0.001f);

            // Stacked with Armor Cleaving (0.75f -> 0.25f ignore, 0.4x adds +0.10f -> 0.50f).
            var stacked = highMod - (1.0f - WorldObject.CustomDMArmorCleavingMod) * 0.4f;
            Assert.AreEqual(0.50f, stacked, 0.001f);
        }

        [TestMethod]
        public void ResistanceRendingPenetratesOnlyResistancesAndNotNeutralOrImmune()
        {
            var caster = CreateStubCreature(new Dictionary<Skill, (uint, SkillAdvancementClass)>
            {
                [Skill.WarMagic] = (360, SkillAdvancementClass.Specialized),
            });
            var wand = CreateStubItem(1, ImbuedEffectType.ResistanceRending);

            // CustomDM GetWeaponResistanceModifier returns 1.0 so regular melee hits are unaffected.
            Assert.AreEqual(1.0f, WorldObject.GetWeaponResistanceModifier(wand, caster, caster.GetCreatureSkill(Skill.WarMagic), DamageType.Fire), 0.001f);

            var pen = WorldObject.GetSpellResistancePenetration(wand, caster, caster.GetCreatureSkill(Skill.WarMagic), DamageType.Fire);
            Assert.AreEqual(0.50f, pen, 0.001f);

            // Stacked with Resistance Cleaving -> 65%.
            wand.ResistanceModifierType = DamageType.All;
            wand.ResistanceModifier = WorldObject.CustomDMResistanceCleaving;
            var stackedPen = WorldObject.GetSpellResistancePenetration(wand, caster, caster.GetCreatureSkill(Skill.WarMagic), DamageType.Fire);
            Assert.AreEqual(0.65f, stackedPen, 0.001f);

            var target = CreateStubCreature();
            target.ResistFire = 0.50;
            Assert.AreEqual(0.75, target.GetResistanceMod(ResistanceType.Fire, caster, null, 1.0f, pen), 0.001);
            Assert.AreEqual(0.825, target.GetResistanceMod(ResistanceType.Fire, caster, null, 1.0f, stackedPen), 0.001);

            // Neutral (1.0), weak (1.5), and immune (0.0) are unchanged.
            target.ResistFire = 1.0;
            Assert.AreEqual(1.0, target.GetResistanceMod(ResistanceType.Fire, caster, null, 1.0f, stackedPen), 0.001);
            target.ResistFire = 1.5;
            Assert.AreEqual(1.5, target.GetResistanceMod(ResistanceType.Fire, caster, null, 1.0f, stackedPen), 0.001);
            target.ResistFire = 0.0;
            Assert.AreEqual(0.0, target.GetResistanceMod(ResistanceType.Fire, caster, null, 1.0f, stackedPen), 0.001);
        }

        [TestMethod]
        public void ResistanceRendingUnarmedProcScalesFromUnarmedWhenWarUntrained()
        {
            var monk = CreateStubCreature(new Dictionary<Skill, (uint, SkillAdvancementClass)>
            {
                [Skill.UnarmedCombat] = (400, SkillAdvancementClass.Specialized),
                [Skill.WarMagic] = (0, SkillAdvancementClass.Untrained),
            });
            var katar = CreateStubItem(2, ImbuedEffectType.ResistanceRending);
            katar.WeaponSkill = Skill.UnarmedCombat;

            var pen = WorldObject.GetSpellResistancePenetration(katar, monk, monk.GetCreatureSkill(Skill.WarMagic), DamageType.Fire, fromProc: true);
            // 400 * 0.85 = 340 -> 0.20 + 0.30 * (340/360) = 0.4833
            Assert.AreEqual(0.20f + 0.30f * (340.0f / 360.0f), pen, 0.002f);
        }

        [TestMethod]
        public void DefenseImbueCountsDistinctCoveredAreasAndRespectsCap()
        {
            var player = CreateStubCreature();
            var robeCoverage = CoverageMask.OuterwearChest | CoverageMask.OuterwearAbdomen |
                               CoverageMask.OuterwearUpperArms | CoverageMask.OuterwearLowerArms |
                               CoverageMask.OuterwearUpperLegs | CoverageMask.OuterwearLowerLegs;
            var robe = CreateStubItem(10, ImbuedEffectType.MeleeDefense, robeCoverage);
            var undershirt = CreateStubItem(11, ImbuedEffectType.MeleeDefense, CoverageMask.UnderwearChest);
            var shield = CreateStubItem(12, ImbuedEffectType.MeleeDefense, default, isShield: true);

            Assert.AreEqual(6, Creature.GetDefenseImbueCoveredAreas(robe));
            Assert.AreEqual(1, Creature.GetDefenseImbueCoveredAreas(undershirt));
            Assert.AreEqual(1, Creature.GetDefenseImbueCoveredAreas(shield));

            // Robe (6 areas) + undershirt on already-covered Chest (0 extra) + shield (1) = 7 distinct areas * 4 = 28.
            player.EquippedObjects[robe.Guid] = robe;
            player.EquippedObjects[undershirt.Guid] = undershirt;
            player.EquippedObjects[shield.Guid] = shield;

            Assert.AreEqual(28u, player.GetCustomDMDefenseImbueBonus(ImbuedEffectType.MeleeDefense, 300));
            // Capped at baseSkill / 6 (120 / 6 = 20).
            Assert.AreEqual(20u, player.GetCustomDMDefenseImbueBonus(ImbuedEffectType.MeleeDefense, 120));
        }

        [TestMethod]
        public void HighWorkmanshipJewelryImbuesUpgradeAndStripCleanly()
        {
            Assert.AreEqual((int)SpellId.CANTRIPSTRENGTH2, RecipeManager.GetHighWorkmanshipJewelryImbueSpell((int)SpellId.CANTRIPSTRENGTH1));
            Assert.AreEqual((int)SpellId.CANTRIPWILLPOWER2, RecipeManager.GetHighWorkmanshipJewelryImbueSpell((int)SpellId.CANTRIPWILLPOWER1));
            Assert.AreEqual((int)SpellId.CANTRIPMANAGAIN2, RecipeManager.GetHighWorkmanshipJewelryImbueSpell((int)SpellId.CANTRIPMANAGAIN1));
            Assert.AreEqual((int)SpellId.WarriorsGreaterVitality, RecipeManager.GetHighWorkmanshipJewelryImbueSpell((int)SpellId.WarriorsVitality));
            Assert.AreEqual((int)SpellId.WarriorsGreaterVigor, RecipeManager.GetHighWorkmanshipJewelryImbueSpell((int)SpellId.WarriorsVigor));
            Assert.AreEqual((int)SpellId.WizardsGreaterIntellect, RecipeManager.GetHighWorkmanshipJewelryImbueSpell((int)SpellId.WizardsIntellect));

            var spells = new List<SpellId>
            {
                SpellId.CANTRIPSTRENGTH2,
                SpellId.WarriorsGreaterVitality,
                SpellId.StrengthSelf6,
            };
            var tinkerLog = $"{(uint)MaterialType.Carnelian},{(uint)MaterialType.Hematite}";
            SpellTransferScroll.RemoveTinkerSpellsFromList(tinkerLog, spells);
            CollectionAssert.AreEqual(new List<SpellId> { SpellId.StrengthSelf6 }, spells);
        }

        [TestMethod]
        public void ExtraMutationEffectsRampAcrossTiers()
        {
            Assert.IsTrue(ExtraMutationEffects.GetArmorCleavingChanceForTier(1) < ExtraMutationEffects.GetArmorCleavingChanceForTier(6));
            Assert.IsTrue(ExtraMutationEffects.GetCasterEffectChanceForTier(1) < ExtraMutationEffects.GetCasterEffectChanceForTier(6));
        }

        [TestMethod]
        public void IronTinkerScalesByPercentageWithMinimums()
        {
            var modified = new HashSet<uint>();
            var ironBag = CreateStubItem(100);
            ironBag.MaterialType = MaterialType.Iron;

            // T1 single-strike sword (12 -> +2 min = 14)
            var t1Sword = CreateStubItem(101);
            t1Sword.ItemType = ItemType.MeleeWeapon;
            t1Sword.Damage = 12;
            Assert.IsTrue(RecipeManager.TryMutate(null, ironBag, t1Sword, null, 0x3800001A, modified));
            Assert.AreEqual(14, t1Sword.Damage);
            Assert.AreEqual(1, t1Sword.NumTimesTinkered);

            // T6 single-strike sword (46 -> +6 = 52)
            var t6Sword = CreateStubItem(102);
            t6Sword.ItemType = ItemType.MeleeWeapon;
            t6Sword.Damage = 46;
            Assert.IsTrue(RecipeManager.TryMutate(null, ironBag, t6Sword, null, 0x3800001A, modified));
            Assert.AreEqual(52, t6Sword.Damage);

            // T2 3-strike dagger (4 -> +1 min = 5) and T6 3-strike dagger (13 -> +2 = 15)
            var t2Dagger = CreateStubItem(103);
            t2Dagger.ItemType = ItemType.MeleeWeapon;
            t2Dagger.W_AttackType = AttackType.TripleThrust;
            t2Dagger.Damage = 4;
            Assert.IsTrue(RecipeManager.TryMutate(null, ironBag, t2Dagger, null, 0x3800001A, modified));
            Assert.AreEqual(5, t2Dagger.Damage);

            var t6Dagger = CreateStubItem(104);
            t6Dagger.ItemType = ItemType.MeleeWeapon;
            t6Dagger.W_AttackType = AttackType.TripleThrust;
            t6Dagger.Damage = 13;
            Assert.IsTrue(RecipeManager.TryMutate(null, ironBag, t6Dagger, null, 0x3800001A, modified));
            Assert.AreEqual(15, t6Dagger.Damage);
        }

        [TestMethod]
        public void MainAndUtilityTinkerSlotsTrackSeparately()
        {
            var weapon = CreateStubItem(110);
            weapon.ItemType = ItemType.MeleeWeapon;
            weapon.ItemWorkmanship = 10;
            Assert.AreEqual(4, weapon.MaxTinkerCount);
            Assert.AreEqual(3, weapon.MaxUtilityTinkerCount);

            var jewelry = CreateStubItem(111);
            jewelry.ItemType = ItemType.Jewelry;
            jewelry.ItemWorkmanship = 9;
            Assert.AreEqual(1, jewelry.MaxTinkerCount);
            Assert.AreEqual(3, jewelry.MaxUtilityTinkerCount);

            var lowWkWeapon = CreateStubItem(112);
            lowWkWeapon.ItemType = ItemType.MeleeWeapon;
            lowWkWeapon.ItemWorkmanship = 3;
            Assert.AreEqual(1, lowWkWeapon.MaxTinkerCount);
            Assert.AreEqual(1, lowWkWeapon.MaxUtilityTinkerCount);

            // Applying utility tinkers (Amber, Pyreal) does not consume NumTimesTinkered and increments UtilityTinkerCount
            var modified = new HashSet<uint>();
            var amberBag = CreateStubItem(113);
            amberBag.MaterialType = MaterialType.Amber;
            var pyrealBag = CreateStubItem(114);
            pyrealBag.MaterialType = MaterialType.Pyreal;
            weapon.ManaRate = -0.05;

            Assert.IsTrue(RecipeManager.TryMutate(null, amberBag, weapon, null, 0x38000104, modified));
            Assert.IsTrue(RecipeManager.TryMutate(null, pyrealBag, weapon, null, 0x38000103, modified));
            Assert.AreEqual(0, weapon.NumTimesTinkered);
            Assert.AreEqual(2, weapon.UtilityTinkerCount);

            // Classification checks: element gems are utility; Leather/Ivory/Sandstone are free
            Assert.IsTrue(RecipeManager.IsUtilityTinkerMaterial(MaterialType.RedGarnet));
            Assert.IsTrue(RecipeManager.IsUtilityTinkerMaterial(MaterialType.Emerald));
            Assert.IsTrue(RecipeManager.IsFreeTinkerMaterial(MaterialType.Sandstone));
            Assert.IsTrue(RecipeManager.IsFreeTinkerMaterial(MaterialType.Leather));
            Assert.IsTrue(RecipeManager.IsFreeTinkerMaterial(MaterialType.Ivory));
            Assert.IsFalse(RecipeManager.IsUtilityTinkerMaterial(MaterialType.Iron));
        }

        [TestMethod]
        [DataRow(0, 1, 1, 1, 1)]
        [DataRow(195, 4, 2, 4, 2)]
        [DataRow(275, 5, 2, 4, 2)]
        [DataRow(345, 6, 2, 4, 2)]
        [DataRow(390, 7, 3, 5, 3)]
        [DataRow(420, 8, 3, 5, 3)]
        public void QuestItemTinkerSlotsFollowTheEstimatedTier(int wieldDifficulty, int workmanship, int weaponSlots, int armorSlots, int utilitySlots)
        {
            foreach (var (type, slots) in new[] { (ItemType.MeleeWeapon, weaponSlots), (ItemType.Armor, armorSlots), (ItemType.Jewelry, 1) })
            {
                var item = CreateStubItem(120);
                item.ItemType = type;
                if (type == ItemType.Armor)
                    item.ArmorLevel = 100;
                item.WieldRequirements = WieldRequirement.Skill;
                item.WieldSkillType = (int)Skill.Sword;
                item.WieldDifficulty = wieldDifficulty;
                item.CriticalFrequency = 0.2;

                item.ExtraItemChecks();

                Assert.AreEqual(workmanship, item.TinkerWorkmanshipOverride);
                Assert.IsTrue(item.CanBeTinkered);
                Assert.AreEqual(slots, item.MaxTinkerCount, type.ToString());
                Assert.AreEqual(utilitySlots, item.MaxUtilityTinkerCount, type.ToString());
                Assert.IsNull(item.CriticalFrequency);
            }

            var untinkerable = CreateStubItem(121);
            untinkerable.ItemType = ItemType.MeleeWeapon;
            untinkerable.TinkerMaxCountOverride = 0;
            untinkerable.ExtraItemChecks();
            Assert.IsFalse(untinkerable.CanBeTinkered);
            Assert.AreEqual(0, untinkerable.MaxUtilityTinkerCount);
        }

        [TestMethod]
        public void CasterEffectsSixEffectRosterAndSafeSelfWardPool()
        {
            var expectedCount = System.Enum.GetValues(typeof(CasterEffect)).Length;
            Assert.AreEqual(7, expectedCount); // None + 6 active effects

            var allowedSelfSpells = new HashSet<uint>
            {
                (uint)SpellId.HealSelf1,
                (uint)SpellId.RevitalizeSelf1,
                (uint)SpellId.ManaBoostSelf1,
                (uint)SpellId.AblativeArmorSelf1,
            };

            var wand = CreateStubItem(120);
            wand.ItemType = ItemType.Caster;
            wand.W_DamageType = DamageType.Fire;

            for (int i = 0; i < 40; i++)
            {
                Factories.LootGenerationFactory.ApplyCasterEffect(wand, CasterEffect.CastExtraSpellSelf);
                Assert.IsTrue(wand.CasterEffectCastSpellId.HasValue && allowedSelfSpells.Contains(wand.CasterEffectCastSpellId.Value));
                Assert.AreEqual(WorldObject.CasterEffectExtraSpellChance, wand.CasterEffectTriggerChance);
            }

            Factories.LootGenerationFactory.ApplyCasterEffect(wand, CasterEffect.LessManaUsage);
            StringAssert.Contains(wand.GetCasterEffectAppraiseText(), "-30% mana cost");
            StringAssert.Contains(wand.GetCasterEffectAppraiseText(), "-50% component burn");

            Factories.LootGenerationFactory.ApplyCasterEffect(wand, CasterEffect.LowerFizzleChance);
            StringAssert.Contains(wand.GetCasterEffectAppraiseText(), "+25% cast success");
            StringAssert.Contains(wand.GetCasterEffectAppraiseText(), "+8% cast speed");

            Factories.LootGenerationFactory.ApplyCasterEffect(wand, CasterEffect.ExtraSpellIntensity);
            StringAssert.Contains(wand.GetCasterEffectAppraiseText(), "+12% spell intensity");

            Factories.LootGenerationFactory.ApplyCasterEffect(wand, CasterEffect.MirrorSpell);
            StringAssert.Contains(wand.GetCasterEffectAppraiseText(), "30% chance");
            StringAssert.Contains(wand.GetCasterEffectAppraiseText(), "8s cooldown");
        }

        [TestMethod]
        public void ArmorSalvageCostScalesByCoveredAreasAndPreservesBagState()
        {
            var steel = CreateStubItem(200);
            steel.ItemType = ItemType.TinkeringMaterial;
            steel.MaterialType = MaterialType.Steel;

            var peridot = CreateStubItem(201);
            peridot.ItemType = ItemType.TinkeringMaterial;
            peridot.MaterialType = MaterialType.Peridot;

            var linen = CreateStubItem(202);
            linen.ItemType = ItemType.TinkeringMaterial;
            linen.MaterialType = MaterialType.Linen;

            var leather = CreateStubItem(203);
            leather.ItemType = ItemType.TinkeringMaterial;
            leather.MaterialType = MaterialType.Leather;

            var amber = CreateStubItem(204);
            amber.ItemType = ItemType.TinkeringMaterial;
            amber.MaterialType = MaterialType.Amber;

            var opal = CreateStubItem(205);
            opal.ItemType = ItemType.TinkeringMaterial;
            opal.MaterialType = MaterialType.Opal;

            var breastplate = CreateStubItem(210);
            breastplate.ItemType = ItemType.Armor;
            breastplate.ClothingPriority = CoverageMask.OuterwearChest; // 1 area

            var sleeves = CreateStubItem(211);
            sleeves.ItemType = ItemType.Armor;
            sleeves.ClothingPriority = CoverageMask.OuterwearUpperArms | CoverageMask.OuterwearLowerArms; // 2 areas

            var coat = CreateStubItem(212);
            coat.ItemType = ItemType.Armor;
            coat.ClothingPriority = CoverageMask.OuterwearChest | CoverageMask.OuterwearUpperArms | CoverageMask.OuterwearLowerArms; // 3 areas

            var hauberk = CreateStubItem(213);
            hauberk.ItemType = ItemType.Armor;
            hauberk.ClothingPriority = CoverageMask.OuterwearChest | CoverageMask.OuterwearAbdomen | CoverageMask.OuterwearUpperArms | CoverageMask.OuterwearLowerArms; // 4 areas

            var robe = CreateStubItem(214);
            robe.ItemType = ItemType.Clothing;
            robe.ClothingPriority = CoverageMask.OuterwearChest | CoverageMask.OuterwearAbdomen | CoverageMask.OuterwearUpperArms |
                CoverageMask.OuterwearLowerArms | CoverageMask.OuterwearUpperLegs | CoverageMask.OuterwearLowerLegs | CoverageMask.Feet; // 7 areas

            var shield = CreateStubItem(215);
            shield.ItemType = ItemType.Armor;
            shield.CombatUse = CombatUse.Shield;

            var sword = CreateStubItem(216);
            sword.ItemType = ItemType.MeleeWeapon;

            // Main, defense imbue, utility, and free tinkers all scale at min(100, areas * 20) on armor
            Assert.AreEqual(20, RecipeManager.GetRequiredSalvageAmount(steel, breastplate));
            Assert.AreEqual(40, RecipeManager.GetRequiredSalvageAmount(steel, sleeves));
            Assert.AreEqual(60, RecipeManager.GetRequiredSalvageAmount(steel, coat));
            Assert.AreEqual(80, RecipeManager.GetRequiredSalvageAmount(steel, hauberk));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(steel, robe));

            Assert.AreEqual(20, RecipeManager.GetRequiredSalvageAmount(peridot, breastplate));
            Assert.AreEqual(20, RecipeManager.GetRequiredSalvageAmount(linen, breastplate));
            Assert.AreEqual(20, RecipeManager.GetRequiredSalvageAmount(leather, breastplate));
            Assert.AreEqual(60, RecipeManager.GetRequiredSalvageAmount(linen, coat));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(linen, robe));

            // Special cases: Amber (50 armor / 100 robe & weapon), Opal (100), Shield (20 imbue / 100 other), Weapons (100)
            Assert.AreEqual(50, RecipeManager.GetRequiredSalvageAmount(amber, breastplate));
            Assert.AreEqual(50, RecipeManager.GetRequiredSalvageAmount(amber, hauberk));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(amber, robe));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(amber, sword));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(opal, robe));
            Assert.AreEqual(20, RecipeManager.GetRequiredSalvageAmount(peridot, shield));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(steel, shield));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(linen, shield));
            Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(linen, sword));

            // Partial bag consumption updates Structure, Name, Value, and keeps workmanship inside its integer tier
            var bag = CreateStubItem(220);
            bag.ItemType = ItemType.TinkeringMaterial;
            bag.MaterialType = MaterialType.Steel;
            bag.Structure = 100;
            bag.Name = "Salvage (100)";
            bag.Value = 15000;
            bag.NumItemsInMaterial = 10;
            bag.ItemWorkmanship = 85; // 8.50

            Assert.IsTrue(RecipeManager.ConsumeSalvageUnits(bag, 20));
            Assert.AreEqual((ushort)80, bag.Structure);
            Assert.AreEqual("Salvage (80)", bag.Name);
            Assert.AreEqual(12000, bag.Value);
            Assert.AreEqual(8, bag.NumItemsInMaterial);
            Assert.AreEqual(8.5f, bag.Workmanship.Value, 0.01f);

            // Exact depletion returns false so caller destroys the bag
            Assert.IsFalse(RecipeManager.ConsumeSalvageUnits(bag, 80));

            // Boundary checks: 7.99 must never round up to 8.00, and 8.01 must never drop below 8.00
            var belowEight = CreateStubItem(221);
            belowEight.Structure = 100;
            belowEight.NumItemsInMaterial = 100;
            belowEight.ItemWorkmanship = 799;
            Assert.IsTrue(RecipeManager.ConsumeSalvageUnits(belowEight, 80));
            Assert.IsTrue(belowEight.Workmanship.Value < 8.0f);

            var aboveEight = CreateStubItem(222);
            aboveEight.Structure = 100;
            aboveEight.NumItemsInMaterial = 100;
            aboveEight.ItemWorkmanship = 801;
            Assert.IsTrue(RecipeManager.ConsumeSalvageUnits(aboveEight, 80));
            Assert.IsTrue(aboveEight.Workmanship.Value >= 8.0f);

            // Non-CustomDM rulesets stay at 100
            var prevRuleset = ConfigManager.Config.Server.WorldRuleset;
            try
            {
                ConfigManager.Config.Server.WorldRuleset = Ruleset.Infiltration;
                Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(steel, breastplate));
                Assert.AreEqual(100, RecipeManager.GetRequiredSalvageAmount(peridot, shield));
            }
            finally
            {
                ConfigManager.Config.Server.WorldRuleset = prevRuleset;
            }
        }

        private static Player CreateStubPlayer(params (WorldObject item, EquipMask slot)[] equipped)
        {
            var player = (Player)CreateStubCreature(type: typeof(Player));
            foreach (var (item, slot) in equipped)
            {
                item.CurrentWieldedLocation = slot;
                if (slot == EquipMask.MeleeWeapon)
                    item.ParentLocation = ParentLocation.RightHand;
                player.EquippedObjects[item.Guid] = item;
            }
            return player;
        }

        [TestMethod]
        public void PlayerSkillBlockChanceIsScaledBeforeTheShieldBonus()
        {
            var shield = CreateStubItem(1, isShield: true);
            shield.Biota.PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>();
            shield.EnchantmentManager = new EnchantmentManagerWithCaching(shield);
            shield.SetProperty(PropertyFloat.BlockMod, 0.1);

            float BlockChance(Creature wielder)
            {
                wielder.Biota.PropertiesAttribute2nd = new Dictionary<PropertyAttribute2nd, PropertiesAttribute2nd>
                {
                    [PropertyAttribute2nd.MaxStamina] = new PropertiesAttribute2nd { CurrentLevel = 100 },
                };
                VitalsField.SetValue(wielder, new Dictionary<PropertyAttribute2nd, CreatureVital>
                {
                    [PropertyAttribute2nd.MaxStamina] = new CreatureVital(wielder, PropertyAttribute2nd.MaxStamina),
                });
                return Creature.GetBlockChance(shield, wielder, 100, 100, false);
            }

            Assert.AreEqual(0.5f * SkillFormula.CustomDMPlayerSkillBlockMax + 0.1f, BlockChance(CreateStubPlayer()), 0.001f);
            Assert.AreEqual(0.6f, BlockChance(CreateStubCreature()), 0.001f);

            try
            {
                ConfigManager.Config.Server.WorldRuleset = Ruleset.Infiltration;
                Assert.AreEqual(0.6f, BlockChance(CreateStubPlayer()), 0.001f);
            }
            finally
            {
                ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            }
        }

        [TestMethod]
        public void ShieldSlowsShotsAndAnEmptyOffhandSpeedsSwings()
        {
            var sword = CreateStubItem(1);
            var shield = CreateStubItem(2, isShield: true);
            var thrown = CreateStubItem(3);
            thrown.SetProperty(PropertyInt.DefaultCombatStyle, (int)CombatStyle.ThrownWeapon);
            var bow = CreateStubItem(4);

            var oneHanded = CreateStubPlayer((sword, EquipMask.MeleeWeapon));
            Assert.AreEqual(SkillFormula.CustomDMEmptyOffhandSwingSpeedMod, oneHanded.GetEmptyOffhandSwingSpeedMod());
            Assert.AreEqual(1.0f, oneHanded.GetShieldShotTimeMod(bow));

            var withShield = CreateStubPlayer((sword, EquipMask.MeleeWeapon), (shield, EquipMask.Shield));
            Assert.AreEqual(1.0f, withShield.GetEmptyOffhandSwingSpeedMod());
            Assert.AreEqual(SkillFormula.CustomDMThrownShieldShotTimeMod, withShield.GetShieldShotTimeMod(thrown));
            Assert.AreEqual(SkillFormula.CustomDMLauncherShieldShotTimeMod, withShield.GetShieldShotTimeMod(bow));

            Assert.AreEqual(1.0f, CreateStubPlayer().GetEmptyOffhandSwingSpeedMod());
        }
    }
}
