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
using ACE.Server.Entity;
using ACE.Server.Network;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.Tests
{
    [TestClass]
    public class SecondarySkillsBalanceTests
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
        private static readonly FieldInfo ActiveHoTsField = typeof(Creature).GetField("ActiveHealOverTimeList", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo DoTHoTLockField = typeof(Creature).GetField("DoTHoTListLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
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
                    [(uint)Skill.Healing] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Coordination, Attr2 = (uint)PropertyAttribute.Focus, X = 1, Y = 1, Z = 3 } },
                    [(uint)Skill.Alchemy] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Coordination, Attr2 = (uint)PropertyAttribute.Focus, X = 1, Y = 1, Z = 3 } },
                    [(uint)Skill.AssessCreature] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 2 } },
                    [(uint)Skill.Deception] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Coordination, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 3 } },
                    [(uint)Skill.Sneaking] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Coordination, Attr2 = (uint)PropertyAttribute.Focus, X = 1, Y = 1, Z = 3 } },
                    [(uint)Skill.Appraise] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, Attr2 = (uint)PropertyAttribute.Self, X = 1, Y = 1, Z = 2 } },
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

        private static T CreateStubObject<T>(uint guid, WeenieType weenieType = WeenieType.Generic) where T : WorldObject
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
            typeof(WorldObject).GetField("ephemeralPositions", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Dictionary<PositionType, ACE.Entity.Position>());
            typeof(WorldObject).GetField("positionCache", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Dictionary<PositionType, ACE.Entity.Position>());
            return obj;
        }

        private static Player CreateStubPlayer(uint guid, int level = 100)
        {
            var player = CreateStubObject<Player>(guid, WeenieType.Creature);
            player.SetProperty(PropertyString.Name, "TestPlayer");
            player.SetProperty(PropertyInt.Level, level);
            player.Location = new ACE.Entity.Position(0x00010001, 10f, 10f, 0f, 0f, 0f, 0f, 1f);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>();
            foreach (var attr in new[] { PropertyAttribute.Strength, PropertyAttribute.Endurance, PropertyAttribute.Coordination, PropertyAttribute.Quickness, PropertyAttribute.Focus, PropertyAttribute.Self })
            {
                player.Biota.PropertiesAttribute[attr] = new PropertiesAttribute { InitLevel = 100, LevelFromCP = 0 };
                attrs[attr] = new CreatureAttribute(player, attr);
            }
            AttributesField.SetValue(player, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>();
            foreach (var vital in new[] { PropertyAttribute2nd.MaxHealth, PropertyAttribute2nd.MaxStamina, PropertyAttribute2nd.MaxMana })
            {
                player.Biota.PropertiesAttribute2nd[vital] = new PropertiesAttribute2nd { InitLevel = 300, CurrentLevel = 300 };
                var cv = new CreatureVital(player, vital);
                cv.Current = cv.MaxValue;
                vitals[vital] = cv;
            }
            VitalsField.SetValue(player, vitals);

            SkillsField.SetValue(player, new Dictionary<Skill, CreatureSkill>());
            DamageHistoryField.SetValue(player, new DamageHistory(player));
            SelectedTargetsField.SetValue(player, Activator.CreateInstance(SelectedTargetsField.FieldType));
            player.EmoteManager = new ACE.Server.WorldObjects.Managers.EmoteManager(player);
            var squelch = (ACE.Server.WorldObjects.Managers.SquelchManager)RuntimeHelpers.GetUninitializedObject(typeof(ACE.Server.WorldObjects.Managers.SquelchManager));
            squelch.Player = player;
            squelch.Squelches = new ACE.Server.Network.Structure.SquelchDB(new List<ACE.Database.Models.Shard.CharacterPropertiesSquelch>(), SquelchMask.None);
            player.SquelchManager = squelch;
            EquippedObjectsField.SetValue(player, new Dictionary<ObjectGuid, WorldObject>());
            ActiveHoTsField.SetValue(player, new List<Creature.HoTInfo>());
            DoTHoTLockField.SetValue(player, new System.Threading.ReaderWriterLockSlim());

            var session = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
            var network = (NetworkSession)RuntimeHelpers.GetUninitializedObject(typeof(NetworkSession));
            NetworkIsReleasedField.SetValue(network, true);
            session.Network = network;
            SessionField.SetValue(player, session);

            return player;
        }

        private static void SetSkill(Player player, Skill skill, SkillAdvancementClass sac, ushort initLevel)
        {
            var prop = new PropertiesSkill { SAC = sac, InitLevel = initLevel, LevelFromPP = 0 };
            player.Biota.PropertiesSkill[skill] = prop;
            player.Skills[skill] = new CreatureSkill(player, skill, prop);
        }

        private static Healer CreateStubHealer(uint guid, int boostValue = 30, double healkitMod = 1.5)
        {
            var kit = CreateStubObject<Healer>(guid, WeenieType.Healer);
            kit.SetProperty(PropertyInt.BoostValue, boostValue);
            kit.SetProperty(PropertyFloat.HealkitMod, healkitMod);
            kit.SetProperty(PropertyInt.BoosterEnum, (int)PropertyAttribute2nd.MaxHealth);
            return kit;
        }

        [TestMethod]
        public void AssessDebuffRange_EqualizesMagicAndUsesGentlerPhysicalCurve()
        {
            // Magic Yield caps at index 1 (Level II, -15 MagicD on 0.07 sigmoid == -35 physical on 0.03 sigmoid)
            Assert.AreEqual((0, 0), Creature.GetAssessDebuffSpellLevelRange(100, CombatType.Magic, 8));
            Assert.AreEqual((0, 1), Creature.GetAssessDebuffSpellLevelRange(200, CombatType.Magic, 8));
            Assert.AreEqual((1, 1), Creature.GetAssessDebuffSpellLevelRange(450, CombatType.Magic, 8));

            // Physical uses gentler thresholds (step 40 starting at 30/110) up to index 5 (Level VI, -35)
            Assert.AreEqual((0, 2), Creature.GetAssessDebuffSpellLevelRange(130, CombatType.Melee, 8));
            Assert.AreEqual((2, 4), Creature.GetAssessDebuffSpellLevelRange(210, CombatType.Melee, 8));
            Assert.AreEqual((5, 5), Creature.GetAssessDebuffSpellLevelRange(325, CombatType.Missile, 8));

            // Bounds safety when spell list has fewer than 6 entries (inclusive random index must stay <= Count - 1)
            var (minShort, maxShort) = Creature.GetAssessDebuffSpellLevelRange(500, CombatType.Melee, 4);
            Assert.AreEqual(3, minShort);
            Assert.AreEqual(3, maxShort);
        }

        [TestMethod]
        public void Healing_AlchemyHoT_PerPlayerCooldownUntrainedGuardAndMagnitude()
        {
            SetRuleset(Ruleset.CustomDM);
            var player = CreateStubPlayer(0x50000001, level: 100);
            var kit1 = CreateStubHealer(0x70000001);
            var kit2 = CreateStubHealer(0x70000002);

            // Untrained Alchemy must not apply HoT or start cooldown
            SetSkill(player, Skill.Alchemy, SkillAdvancementClass.Untrained, 0);
            kit1.TryProcAlchemyHoT(player, player, 100, 100, PropertyAttribute2nd.MaxHealth);
            Assert.AreEqual(0, player.NextAlchemyProcAttemptTime);
            var hots = (List<Creature.HoTInfo>)ActiveHoTsField.GetValue(player);
            Assert.AreEqual(0, hots.Count);

            // Trained high-skill Alchemy procs once and gates a second distinct kit via player cooldown
            SetSkill(player, Skill.Alchemy, SkillAdvancementClass.Trained, 500);
            kit1.TryProcAlchemyHoT(player, player, 9999, 100, PropertyAttribute2nd.MaxHealth);
            Assert.IsTrue(player.NextAlchemyProcAttemptTime > Time.GetUnixTime());
            Assert.AreEqual(1, hots.Count);
            Assert.AreEqual(125, hots[0].TotalAmount);
            Assert.AreEqual(25, hots[0].TickAmount);

            kit2.TryProcAlchemyHoT(player, player, 0, 100, PropertyAttribute2nd.MaxHealth);
            Assert.AreEqual(1, hots.Count);
        }

        [TestMethod]
        public void ApplyHoT_ClampsTickAmountToPreventZeroTickInfiniteLoop()
        {
            var player = CreateStubPlayer(0x50000002, level: 50);
            player.ApplyHoT(0, 4, DamageType.Health, player, CombatType.Melee);
            var hots = (List<Creature.HoTInfo>)ActiveHoTsField.GetValue(player);
            Assert.AreEqual(1, hots.Count);
            Assert.AreEqual(1, hots[0].TickAmount);

            player.ApplyHoT(5, 0, DamageType.Health, player, CombatType.Melee);
            Assert.AreEqual(1, hots.Count);
        }

        [TestMethod]
        public void Healing_DoSkillCheck_IsHomogenousBetweenTrainedAndSpecializedInCustomDM()
        {
            SetRuleset(Ruleset.CustomDM);
            var kit = CreateStubHealer(0x70000003, boostValue: 30);

            var trained = CreateStubPlayer(0x50000003, level: 100);
            var spec = CreateStubPlayer(0x50000004, level: 100);
            SetSkill(trained, Skill.Healing, SkillAdvancementClass.Trained, 300);
            SetSkill(spec, Skill.Healing, SkillAdvancementClass.Specialized, 300);

            // Same total skill (367), missingVital 200 in NonCombat -> diff 400.
            // Effective skill = round((367 + 30) * 1.30) = 516 -> ~97% pass rate for both Trained and Spec.
            int trainedPass = 0, specPass = 0;
            for (var i = 0; i < 400; i++)
            {
                var d = 0;
                if (kit.DoSkillCheck(trained, trained, 200, ref d))
                    trainedPass++;
                if (kit.DoSkillCheck(spec, spec, 200, ref d))
                    specPass++;
            }

            Assert.IsTrue(trainedPass > 340, $"Expected homogenous high pass rate for Trained, got {trainedPass}/400");
            Assert.IsTrue(Math.Abs(trainedPass - specPass) < 40, $"Expected Trained ({trainedPass}) and Spec ({specPass}) to match at equal skill");
        }

        [TestMethod]
        public void Sneaking_BrokenByExternalDamageNotSelfDamage()
        {
            SetRuleset(Ruleset.CustomDM);
            var player = CreateStubPlayer(0x50000005, level: 50);
            var attacker = CreateStubPlayer(0x50000006, level: 50);
            player.Teleporting = true; // avoid landblock/physics broadcast calls in EndSneaking action chain

            player.IsSneaking = true;
            player.TakeDamage(player, DamageType.Slash, 10, BodyPart.Chest);
            Assert.IsTrue(player.IsSneaking, "Self-damage should not break sneaking");

            player.TakeDamage(attacker, DamageType.Slash, 10, BodyPart.Chest);
            Assert.IsFalse(player.IsSneaking, "External physical damage must break sneaking");

            player.IsSneaking = true;
            player.TakeDamageOverTime(10, DamageType.Acid, suppressEffects: true);
            Assert.IsFalse(player.IsSneaking, "DoT damage must break sneaking");

            player.IsSneaking = true;
            player.TakeDamage_Falling(10);
            Assert.IsFalse(player.IsSneaking, "Falling damage must break sneaking");
        }

        [TestMethod]
        public void Appraise_FormulasScaleWithinCustomDMLevel100Range()
        {
            Assert.AreEqual(25u, MagnifyingGlass.GetAppraisalDifficulty(0));
            Assert.AreEqual(170u, MagnifyingGlass.GetAppraisalDifficulty(50000));
            Assert.AreEqual(350u, MagnifyingGlass.GetAppraisalDifficulty(250000));
            Assert.AreEqual(350u, MagnifyingGlass.GetAppraisalDifficulty(1_000_000));

            var (t1, t2, t3) = MagnifyingGlass.GetBuyHaggleDifficulties(250000);
            Assert.AreEqual(340u, t1);
            Assert.AreEqual(385u, t2);
            Assert.AreEqual(430u, t3);

            var (low1, low2, low3) = MagnifyingGlass.GetBuyHaggleDifficulties(1000);
            Assert.AreEqual(58u, low1);
            Assert.AreEqual(103u, low2);
            Assert.AreEqual(148u, low3);
        }

        [TestMethod]
        public void AlchemyProcDifficulty_ScalesSmoothlyWithLevel()
        {
            Assert.AreEqual(27, Healer.GetAlchemyProcDifficulty(1));
            Assert.AreEqual(55, Healer.GetAlchemyProcDifficulty(15));
            Assert.AreEqual(125, Healer.GetAlchemyProcDifficulty(50));
            Assert.AreEqual(225, Healer.GetAlchemyProcDifficulty(100));
        }
    }
}
