using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Physics;
using ACE.Server.Physics.Common;

namespace ACE.Server.WorldObjects
{
    partial class WorldObject
    {
        private Dictionary<ObjectGuid, double> AwareList;
        private double NextAwarenessCheck;

        private static int AwarenessCheckInterval = 15;
        private static int RangeSquared = 50 * 50;
        private static int VanishRangeSquared = 20 * 20;

        public const float CustomDMTrapDamageMod = 0.75f;
        public const int DefaultTrapLevel = 45;

        private static readonly (int Level, double Value)[] UtilitySkillDifficultyCurve =
        {
            (1, 25), (5, 50), (10, 75), (25, 135), (50, 215), (100, 300), (150, 345), (200, 385)
        };

        private static readonly (int Level, double Value)[] TrapSpellcraftCurve =
        {
            (1, 30), (5, 55), (10, 80), (25, 125), (50, 175), (100, 245), (150, 290), (200, 330)
        };

        private static readonly (int Level, double Value)[] TrapSpellLevelCurve =
        {
            (1, 1.0), (5, 1.0), (10, 1.35), (25, 2.2), (50, 3.3), (80, 4.4), (100, 5.0), (150, 6.1), (200, 7.0), (250, 7.3)
        };

        private static double InterpolateByLevel(int level, (int Level, double Value)[] curve)
        {
            if (level <= curve[0].Level)
                return curve[0].Value;

            for (var i = 1; i < curve.Length; i++)
            {
                if (level <= curve[i].Level)
                {
                    var t = (double)(level - curve[i - 1].Level) / (curve[i].Level - curve[i - 1].Level);
                    return curve[i - 1].Value + t * (curve[i].Value - curve[i - 1].Value);
                }
            }

            return curve[curve.Length - 1].Value;
        }

        public static int GetUtilitySkillDifficultyForLevel(int level) => (int)Math.Round(InterpolateByLevel(level, UtilitySkillDifficultyCurve));

        public static int GetTrapSpellcraftForLevel(int level) => (int)Math.Round(InterpolateByLevel(level, TrapSpellcraftCurve));

        public static double GetTrapSpellLevelCenter(int level) => InterpolateByLevel(level, TrapSpellLevelCurve);

        public static int RollTrapSpellLevel(int level)
        {
            var center = GetTrapSpellLevelCenter(level);
            var lower = (int)Math.Floor(center);
            var spellLevel = ThreadSafeRandom.Next(0.0f, 1.0f) < center - lower ? lower + 1 : lower;

            // Keep low-level traps (center < 2.0) free of +1 overshoot spikes into L3 spells.
            if (center >= 2.0)
            {
                var varianceRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
                if (varianceRoll < 0.15)
                    spellLevel--;
                else if (varianceRoll >= 0.85)
                    spellLevel++;
            }

            return Math.Clamp(spellLevel, 1, 8);
        }

        public void AwarenessHeartbeat(double currentUnixTime)
        {
            if (NextAwarenessCheck <= currentUnixTime)
            {
                NextAwarenessCheck = Time.GetFutureUnixTime(AwarenessCheckInterval);

                CheckAwareness();

                if (AwareList != null && AwareList.Count > 0)
                {
                    var newList = new Dictionary<ObjectGuid, double>();
                    foreach (var entry in AwareList)
                    {
                        if (entry.Value < currentUnixTime)
                        {
                            var player = CurrentLandblock.GetObject(entry.Key) as Player ?? PhysicsObj?.ObjMaint?.GetKnownPlayersValuesAsPlayer().Find(p => p.Guid == entry.Key);
                            if (player != null)
                            {
                                var distSquared = Location.SquaredDistanceTo(player.Location);
                                if (distSquared > VanishRangeSquared)
                                    player.RemoveTrackedObject(this, false);
                                else
                                    newList.Add(entry.Key, entry.Value);
                            }
                        }
                        else
                            newList.Add(entry.Key, entry.Value);
                    }

                    AwareList = newList;
                }
            }
        }

        public void CheckAwareness()
        {
            var isDungeon = CurrentLandblock.PhysicsLandblock != null && CurrentLandblock.PhysicsLandblock.IsDungeon;
            foreach (var player in PhysicsObj.ObjMaint.GetKnownPlayersValuesAsPlayer())
            {
                if (isDungeon && Location.Landblock != player.Location.Landblock)
                    continue;

                var distSquared = Location.SquaredDistanceTo(player.Location);
                if (distSquared <= RangeSquared)
                {
                    if (player.TestAwareness(this))
                        MakeAware(player);
                }
            }
        }

        public bool IsAware(Player player)
        {
            if (WeenieClassId == (uint)Factories.Enum.WeenieClassName.explorationMarker)
            {
                if (CurrentLandblock == null)
                    return true;

                var landblockId = CurrentLandblock.Id.Landblock;
                if ((player.Exploration1LandblockId == landblockId && player.Exploration1MarkerProgressTracker > 0)
                 || (player.Exploration2LandblockId == landblockId && player.Exploration2MarkerProgressTracker > 0)
                 || (player.Exploration3LandblockId == landblockId && player.Exploration3MarkerProgressTracker > 0))
                    return true;
                else
                    return false;
            }

            if (AwareList == null)
                return false;

            if (!ResistAwareness.HasValue)
                return false;

            if ((Tier ?? 0) == 0)
                return false;

            return AwareList.ContainsKey(player.Guid);
        }

        public void MakeAware(Player player)
        {
            if (AwareList == null)
                AwareList = new Dictionary<ObjectGuid, double>();

            var expireTime = Time.GetFutureUnixTime(AwarenessCheckInterval);
            if (AwareList.ContainsKey(player.Guid))
                AwareList[player.Guid] = expireTime;
            else
            {
                AwareList.Add(player.Guid, expireTime);
                player.PhysicsObj.enqueue_obj(PhysicsObj);
            }
        }
    }
}
