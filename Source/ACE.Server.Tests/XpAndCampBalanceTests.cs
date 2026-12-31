using System;
using System.Collections.Concurrent;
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
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

using FactoryWeenieClassName = ACE.Server.Factories.Enum.WeenieClassName;

namespace ACE.Server.Tests
{
    [TestClass]
    public class XpAndCampBalanceTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;
        private static Dictionary<string, object> prevBoolProps;
        private static Dictionary<string, object> prevLongProps;
        private static Dictionary<string, object> prevDoubleProps;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellComponentsTableField = typeof(PortalDatDatabase).GetField("<SpellComponentsTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SecondaryAttrTableField = typeof(PortalDatDatabase).GetField("<SecondaryAttributeTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SkillTableField = typeof(PortalDatDatabase).GetField("<SkillTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo XpTableField = typeof(PortalDatDatabase).GetField("<XpTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo GuidBackingField = typeof(WorldObject).GetField("<Guid>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ActionQueueField = typeof(Player).GetField("actionQueue", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CurrentLandblockField = typeof(WorldObject).GetField("currentLandblock", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo VitalsField = typeof(Creature).GetField("Vitals", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo SkillsField = typeof(Creature).GetField("Skills", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo DamageHistoryField = typeof(Creature).GetField("<DamageHistory>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SelectedTargetsField = typeof(Creature).GetField("selectedTargets", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EquippedObjectsField = typeof(Creature).GetField("<EquippedObjects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SessionField = typeof(Player).GetField("<Session>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo NetworkIsReleasedField = typeof(NetworkSession).GetField("isReleased", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CurrentBundlesField = typeof(NetworkSession).GetField("currentBundles", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CurrentBundleLocksField = typeof(NetworkSession).GetField("currentBundleLocks", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo LandblockIdField = typeof(Landblock).GetField("<Id>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ExplorationSiteLevelField = typeof(Landblock).GetField("<ExplorationSiteLevel>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo LandblockWorldObjectsField = typeof(Landblock).GetField("worldObjects", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo LandblockPendingAdditionsField = typeof(Landblock).GetField("pendingAdditions", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo UpdateXpAndLevelMethod = typeof(Player).GetMethod("UpdateXpAndLevel", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo CachedBoolField = typeof(PropertyManager).GetField("CachedBooleanSettings", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo CachedLongField = typeof(PropertyManager).GetField("CachedLongSettings", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo CachedDoubleField = typeof(PropertyManager).GetField("CachedDoubleSettings", BindingFlags.Static | BindingFlags.NonPublic);

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            prevConfig = ConfigManager.Config;
            SetRuleset(Ruleset.CustomDM);

            prevPortalDat = DatManager.PortalDat;
            var stubPortalDat = (PortalDatDatabase)RuntimeHelpers.GetUninitializedObject(typeof(PortalDatDatabase));
            SpellTableField.SetValue(stubPortalDat, new SpellTable());
            SpellComponentsTableField.SetValue(stubPortalDat, new SpellComponentsTable());
            SecondaryAttrTableField.SetValue(stubPortalDat, new SecondaryAttributeTable
            {
                MaxHealth = new Attribute2ndBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Endurance, W = 1, X = 1, Y = 0, Z = 2 } },
                MaxStamina = new Attribute2ndBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Endurance, W = 1, X = 1, Y = 0, Z = 1 } },
                MaxMana = new Attribute2ndBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Self, W = 1, X = 1, Y = 0, Z = 1 } },
            });
            SkillTableField.SetValue(stubPortalDat, new SkillTable
            {
                SkillBaseHash = new Dictionary<uint, SkillBase>
                {
                    [(uint)Skill.ArcaneLore] = new SkillBase { Formula = new ACE.DatLoader.Entity.SkillFormula { Attr1 = (uint)PropertyAttribute.Focus, X = 1, Z = 3 } },
                }
            });

            var xpTable = new XpTable();
            for (ulong lvl = 0; lvl <= 105; lvl++)
                xpTable.CharacterLevelXPList.Add(lvl * lvl * 1000);
            for (int lvl = 0; lvl <= 105; lvl++)
                xpTable.CharacterLevelSkillCreditList.Add(0);
            XpTableField.SetValue(stubPortalDat, xpTable);
            PortalDatBackingField.SetValue(null, stubPortalDat);

            prevBoolProps = SnapshotCache<bool>(CachedBoolField);
            prevLongProps = SnapshotCache<long>(CachedLongField);
            prevDoubleProps = SnapshotCache<double>(CachedDoubleField);
            ResetDefaultProperties();
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            RestoreCache<bool>(CachedBoolField, prevBoolProps);
            RestoreCache<long>(CachedLongField, prevLongProps);
            RestoreCache<double>(CachedDoubleField, prevDoubleProps);
            PortalDatBackingField.SetValue(null, prevPortalDat);
            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        [TestInitialize]
        public void TestInitialize()
        {
            SetRuleset(Ruleset.CustomDM);
            ResetDefaultProperties();
        }

        private static void SetRuleset(Ruleset ruleset)
        {
            var config = new MasterConfiguration();
            config.Server.WorldRuleset = ruleset;
            ConfigManager.Initialize(config);
        }

        private static Dictionary<string, object> SnapshotCache<T>(FieldInfo field)
        {
            var dict = (System.Collections.IDictionary)field.GetValue(null);
            var copy = new Dictionary<string, object>();
            foreach (System.Collections.DictionaryEntry kvp in dict)
                copy[(string)kvp.Key] = kvp.Value;
            return copy;
        }

        private static void RestoreCache<T>(FieldInfo field, Dictionary<string, object> snapshot)
        {
            var dict = (System.Collections.IDictionary)field.GetValue(null);
            dict.Clear();
            foreach (var kvp in snapshot)
                dict[kvp.Key] = kvp.Value;
        }

        private static void SetCachedProperty<T>(FieldInfo field, string key, T value)
        {
            var dict = (System.Collections.IDictionary)field.GetValue(null);
            var entryType = field.FieldType.GetGenericArguments()[1];
            var entry = Activator.CreateInstance(entryType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { false, value, "" }, null);
            dict[key] = entry;
        }

        private static void ResetDefaultProperties()
        {
            SetCachedProperty(CachedBoolField, "allow_xp_at_max_level", false);
            SetCachedProperty(CachedBoolField, "fellow_quest_bonus", false);
            SetCachedProperty(CachedLongField, "max_level", 100L);
            SetCachedProperty(CachedDoubleField, "xp_modifier", 1.0);
            SetCachedProperty(CachedDoubleField, "quest_xp_modifier", 1.0);
            SetCachedProperty(CachedDoubleField, "hardcore_pk_xp_modifier", 1.0);
            SetCachedProperty(CachedDoubleField, "hardcore_npk_xp_modifier", 1.0);
            SetCachedProperty(CachedDoubleField, "exploration_bonus_xp", 0.5);
            SetCachedProperty(CachedDoubleField, "hot_dungeon_bonus_xp", 1.0);
            SetCachedProperty(CachedDoubleField, "relive_bonus_xp", 1.0);
            for (int tier = 1; tier <= 6; tier++)
            {
                SetCachedProperty(CachedDoubleField, $"xp_modifier_kill_tier{tier}", 1.0);
                SetCachedProperty(CachedDoubleField, $"xp_modifier_reward_tier{tier}", 1.0);
            }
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
            obj.EnchantmentManager = new EnchantmentManagerWithCaching(obj);
            typeof(WorldObject).GetField("<Sequences>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(obj, new Network.Sequence.SequenceManager());
            return obj;
        }

        private static Player CreatePlayer(int level = 50, bool captureNetworkMessages = false)
        {
            var player = CreateStubObject<Player>(0x50000100, WeenieType.Creature);
            player.SetProperty(PropertyString.Name, "TestPlayer");
            player.SetProperty(PropertyInt.Level, level);
            player.SetProperty(PropertyInt64.TotalExperience, (long)DatManager.PortalDat.XpTable.CharacterLevelXPList[level]);
            player.SetProperty(PropertyInt64.AvailableExperience, 0);
            ActionQueueField.SetValue(player, new ActionQueue());
            EquippedObjectsField.SetValue(player, new Dictionary<ObjectGuid, WorldObject>());

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>();
            foreach (var attr in new[] { PropertyAttribute.Endurance, PropertyAttribute.Focus, PropertyAttribute.Self })
            {
                player.Biota.PropertiesAttribute[attr] = new PropertiesAttribute { InitLevel = 100, LevelFromCP = 0 };
                attrs[attr] = new CreatureAttribute(player, attr);
            }
            AttributesField.SetValue(player, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>();
            foreach (var vital in new[] { PropertyAttribute2nd.MaxHealth, PropertyAttribute2nd.MaxStamina, PropertyAttribute2nd.MaxMana })
            {
                player.Biota.PropertiesAttribute2nd[vital] = new PropertiesAttribute2nd { InitLevel = 200, CurrentLevel = 200 };
                var cv = new CreatureVital(player, vital);
                cv.Current = cv.MaxValue;
                vitals[vital] = cv;
            }
            VitalsField.SetValue(player, vitals);
            SkillsField.SetValue(player, new Dictionary<Skill, CreatureSkill>());
            DamageHistoryField.SetValue(player, new DamageHistory(player));
            SelectedTargetsField.SetValue(player, Activator.CreateInstance(SelectedTargetsField.FieldType));

            var session = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
            var network = (NetworkSession)RuntimeHelpers.GetUninitializedObject(typeof(NetworkSession));
            if (captureNetworkMessages)
            {
                var bundleType = CurrentBundlesField.FieldType.GetElementType();
                var bundles = Array.CreateInstance(bundleType, (int)GameMessageGroup.QueueMax);
                var locks = new object[(int)GameMessageGroup.QueueMax];
                for (int i = 0; i < (int)GameMessageGroup.QueueMax; i++)
                {
                    bundles.SetValue(Activator.CreateInstance(bundleType), i);
                    locks[i] = new object();
                }
                CurrentBundlesField.SetValue(network, bundles);
                CurrentBundleLocksField.SetValue(network, locks);
                NetworkIsReleasedField.SetValue(network, false);
            }
            else
                NetworkIsReleasedField.SetValue(network, true);

            session.Network = network;
            SessionField.SetValue(player, session);
            return player;
        }

        private static List<GameMessage> GetEnqueuedMessages(Player player)
        {
            var bundles = (Array)CurrentBundlesField.GetValue(player.Session.Network);
            var messagesField = bundles.GetValue(0).GetType().GetField("messages", BindingFlags.Instance | BindingFlags.NonPublic);
            var results = new List<GameMessage>();
            foreach (var bundle in bundles)
            {
                var queue = (Queue<GameMessage>)messagesField.GetValue(bundle);
                results.AddRange(queue);
            }
            return results;
        }

        [TestMethod]
        public void GetCreatureDeathXP_UsesFloatingPointHitpointsDivision()
        {
            int xpAt150 = Creature.GetCreatureDeathXP(50, 150);
            int xpAt155 = Creature.GetCreatureDeathXP(50, 155);

            Assert.IsTrue(xpAt155 > xpAt150, $"Expected 155 HP ({xpAt155}) to exceed 150 HP ({xpAt150}) without truncating HP to multiples of 10");
        }

        [TestMethod]
        public void ExplorationMarker_ActOnUse_MatchesHighBitLandblock()
        {
            const ushort highBitLandblock = 0xF418;
            var landblock = (Landblock)RuntimeHelpers.GetUninitializedObject(typeof(Landblock));
            LandblockIdField.SetValue(landblock, new LandblockId((uint)highBitLandblock << 16));
            ExplorationSiteLevelField.SetValue(landblock, 40);
            LandblockWorldObjectsField.SetValue(landblock, new Dictionary<ObjectGuid, WorldObject>());
            LandblockPendingAdditionsField.SetValue(landblock, new Dictionary<ObjectGuid, WorldObject>());

            var marker = CreateStubObject<GenericObject>(0x50000200, WeenieType.Generic);
            marker.Biota.WeenieClassId = (uint)FactoryWeenieClassName.explorationMarker;
            CurrentLandblockField.SetValue(marker, landblock);

            var player = CreatePlayer(level: 50);
            player.Exploration1LandblockId = highBitLandblock;
            player.Exploration1MarkerProgressTracker = 2;

            marker.ActOnUse(player);

            Assert.AreEqual(1, player.Exploration1MarkerProgressTracker, "Clicking an exploration marker in landblock 0xF418 should decrement the marker tracker");
            Assert.IsTrue((player.XpTrackerTotalXp ?? 0) > 0, "Clicking an exploration marker in landblock 0xF418 should award exploration XP");
        }

        [TestMethod]
        public void EarnXP_TurnInCampPenalty_AppliesToPositiveAndProportionalQuestXP()
        {
            var posPlayer = CreatePlayer(level: 50);
            posPlayer.EarnXP(1000, XpType.Quest, 50, 12345, 70, null, ShareType.None);
            Assert.AreEqual(700, posPlayer.XpTrackerTotalXp, "Positive fixed Quest XP turn-in should apply turn-in camp penalty");

            var propPlayer = CreatePlayer(level: 50);
            propPlayer.GrantLevelProportionalXp(0.10, 0, 0, xpSourceId: 12345, xpSourceCampValue: 70);
            var expectedLevelXp = (long)Math.Round(propPlayer.GetXPBetweenLevels(50, 51) * 0.10);
            var expectedCampedXp = (long)Math.Round(expectedLevelXp * 0.70);
            Assert.AreEqual(expectedCampedXp, propPlayer.XpTrackerTotalXp, "AwardLevelProportionalXP turn-in should apply turn-in camp penalty");

            var talkPlayer = CreatePlayer(level: 50);
            talkPlayer.GrantLevelProportionalXp(0.10, 0, 0);
            Assert.AreEqual(expectedLevelXp, talkPlayer.XpTrackerTotalXp, "Non-Give AwardLevelProportionalXP without sourceId should not apply camp penalty");
        }

        [TestMethod]
        public void EarnXP_Exploration_AppliesRewardTierModifier()
        {
            SetCachedProperty(CachedDoubleField, "xp_modifier_reward_tier3", 1.0);
            var baselinePlayer = CreatePlayer(level: 30);
            baselinePlayer.EarnXP(-1030, XpType.Exploration, null, null, 0, null, ShareType.None);
            var baselineXp = baselinePlayer.XpTrackerTotalXp ?? 0;

            SetCachedProperty(CachedDoubleField, "xp_modifier_reward_tier3", 1.5);
            var boostedPlayer = CreatePlayer(level: 30);
            boostedPlayer.EarnXP(-1030, XpType.Exploration, null, null, 0, null, ShareType.None);
            var boostedXp = boostedPlayer.XpTrackerTotalXp ?? 0;

            Assert.IsTrue(baselineXp > 0);
            Assert.AreEqual((long)Math.Round(baselineXp * 1.5), boostedXp, 2, "Exploration XP should respect xp_modifier_reward_tier*");
        }

        [TestMethod]
        public void Fellowship_SplitXp_EmptyLikeGroup_DoesNotThrow()
        {
            var leader = CreatePlayer(level: 50);
            var fellowship = (Fellowship)RuntimeHelpers.GetUninitializedObject(typeof(Fellowship));
            fellowship.FellowshipMembers = new Dictionary<uint, WeakReference<Player>>();
            fellowship.ShareXP = true;

            fellowship.SplitXp(1000, XpType.Quest, ShareType.All, leader);
            Assert.AreEqual(0, leader.XpTrackerTotalXp ?? 0);
        }

        [TestMethod]
        public void UpdateXpAndLevel_CustomDM_SuppressesChatAtMaxLevelOnly()
        {
            var cappedPlayer = CreatePlayer(level: 100, captureNetworkMessages: true);
            UpdateXpAndLevelMethod.Invoke(cappedPlayer, new object[] { 5000L, XpType.Kill, "T: 100% A: 100% R: 100%", "" });

            var cappedChats = GetEnqueuedMessages(cappedPlayer).OfType<GameMessageSystemChat>().ToList();
            Assert.AreEqual(0, cappedChats.Count, "Max-level CustomDM player with allow_xp_at_max_level=false should not receive XP earned chat");
            Assert.AreEqual(0, cappedPlayer.AvailableExperience ?? 0);

            var levelingPlayer = CreatePlayer(level: 99, captureNetworkMessages: true);
            var xpToCap = (long)(DatManager.PortalDat.XpTable.CharacterLevelXPList[100] - DatManager.PortalDat.XpTable.CharacterLevelXPList[99]);
            UpdateXpAndLevelMethod.Invoke(levelingPlayer, new object[] { xpToCap + 500, XpType.Kill, "T: 100% A: 100% R: 100%", "" });

            var levelingChats = GetEnqueuedMessages(levelingPlayer).OfType<GameMessageSystemChat>().ToList();
            Assert.IsTrue(levelingChats.Count >= 2, "Kill that advances a player from 99 to 100 should emit both level-up and XP earned chat");
            Assert.AreEqual(100, levelingPlayer.Level);
        }

        [TestMethod]
        public void ExtendedTier_FollowsTheLevel100Scale()
        {
            foreach (var (level, tier) in new (int, double)[] { (1, 1), (8, 1), (15, 2), (30, 3), (40, 3.25), (50, 4), (70, 5), (90, 6), (275, 6) })
                Assert.AreEqual(tier, Creature.CalculateExtendedTier(level), 1e-6, $"level {level}");
        }
    }
}
