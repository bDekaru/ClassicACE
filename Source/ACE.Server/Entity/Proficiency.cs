using System;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Entity.Enum;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.Entity
{
    public class Proficiency
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public static TimeSpan FullTime = TimeSpan.FromMinutes(15);

        public const double PoolFillRate = 0.10;
        public const int PoolCapStandardKills = 25;
        public const double MinChallengeRatio = 0.25;
        public const double FullChallengeRatio = 0.85;
        public const double MinXpShareChallengeMod = 0.20;
        public const float RunDistanceThreshold = 400.0f;
        public const double RunChallengeMod = 0.75;
        public const float MinJumpExtent = 0.5f;

        public static long GetStandardKillXP(int level)
        {
            var clampedLevel = Math.Max(level, 1);
            var typicalHp = 25 + 7 * clampedLevel;
            return Creature.GetCreatureDeathXP(clampedLevel, typicalHp);
        }

        public static double GetDifficultyChallengeMod(uint difficulty, uint skillCurrent)
        {
            if (difficulty == 0)
                return 0.0;

            var ratio = difficulty / Math.Max((double)skillCurrent, 50.0);
            if (ratio < MinChallengeRatio)
                return 0.0;

            return Math.Clamp(ratio / FullChallengeRatio, MinChallengeRatio, 1.0);
        }

        public static double GetXpShareChallengeMod(long sharedXp, int playerLevel)
        {
            if (sharedXp <= 0)
                return 0.0;

            var ratio = (double)sharedXp / Math.Max(GetStandardKillXP(playerLevel), 1);
            if (ratio < MinXpShareChallengeMod)
                return 0.0;

            return Math.Clamp(ratio, MinXpShareChallengeMod, 1.0);
        }

        public static long CalculatePoolAddition(long currentPool, long earnedXp, int playerLevel)
        {
            var safePool = Math.Max(currentPool, 0);
            if (earnedXp <= 0)
                return safePool;

            var cap = GetStandardKillXP(playerLevel) * PoolCapStandardKills;
            var added = (long)Math.Round(earnedXp * PoolFillRate);
            return Math.Min(safePool + added, cap);
        }

        public static uint CalculateMasteryGrant(long pool, int playerLevel, double challengeMod, ulong? nextRankCost, uint skillExperienceLeft, long remainingXpToMaxLevel)
        {
            if (pool <= 0 || challengeMod <= 0.0 || skillExperienceLeft == 0 || remainingXpToMaxLevel <= 0)
                return 0;

            var target = (long)Math.Floor(GetStandardKillXP(playerLevel) * challengeMod);
            if (target <= 0)
                return 0;

            var grant = Math.Min(pool, target);
            if (nextRankCost.HasValue)
                grant = Math.Min(grant, (long)Math.Min(nextRankCost.Value, uint.MaxValue));

            grant = Math.Min(grant, skillExperienceLeft);
            grant = Math.Min(grant, remainingXpToMaxLevel);

            return grant > 0 ? (uint)grant : 0;
        }

        public static void AddToPool(Player player, long earnedXp)
        {
            if (player == null || earnedXp <= 0 || player.IsOlthoiPlayer || player.IsMaxLevel)
                return;

            player.ProficiencyPoolXp = CalculatePoolAddition(player.ProficiencyPoolXp ?? 0, earnedXp, player.Level ?? 1);
        }

        public static void OnSuccessUseWithWeight(Player player, CreatureSkill skill, double challengeMod)
        {
            if (player == null || skill == null || player.IsOlthoiPlayer || player.IsMaxLevel || player.GameplayMode == GameplayModes.Limbo)
                return;

            if (skill.IsSecondary)
            {
                if (skill.SecondaryTo != Skill.None)
                    skill = player.GetCreatureSkill(skill.SecondaryTo);
                else
                    return;
            }

            if (skill.AdvancementClass < SkillAdvancementClass.Trained || skill.IsMaxRank)
                return;

            if (challengeMod <= 0.0)
                return;

            var pool = player.ProficiencyPoolXp ?? 0;
            if (pool <= 0)
                return;

            var currentTime = Time.GetUnixTime();
            var timeDiff = currentTime - skill.PropertiesSkill.LastUsedTime;

            if (timeDiff < 0)
            {
                log.LogWarning("Proficiency.OnSuccessUse({Name}, {Skill}) - timeDiff: {TimeDiff}", player.Name, skill.Skill, timeDiff);
                skill.PropertiesSkill.LastUsedTime = currentTime;
                return;
            }

            if (timeDiff < FullTime.TotalSeconds)
                return;

            var nextRankCost = player.GetXPBetweenSkillLevels(skill.AdvancementClass, skill.Ranks, skill.Ranks + 1);
            var remainingXp = player.GetRemainingXP(Player.GetMaxLevel()) ?? 0;
            var pp = CalculateMasteryGrant(pool, player.Level ?? 1, challengeMod, nextRankCost, skill.ExperienceLeft, remainingXp);

            if (pp == 0)
                return;

            skill.PropertiesSkill.LastUsedTime = currentTime;
            player.ProficiencyPoolXp = pool - pp;
            player.ChangesDetected = true;

            player.GrantXP(pp, XpType.Proficiency, ShareType.None, $"{skill.Skill.ToSentence()} skill");

            var raiseChain = new ActionChain();
            raiseChain.AddDelayForOneTick();
            raiseChain.AddAction(player, () =>
            {
                var raise = Math.Min(pp, skill.ExperienceLeft);
                if (raise > 0)
                    player.HandleActionRaiseSkill(skill.Skill, raise);
            });
            raiseChain.EnqueueChain();
        }

        public static void TryPassiveArcaneLore(Player player)
        {
            if (player == null || player.IsOlthoiPlayer || player.IsMaxLevel || (player.ProficiencyPoolXp ?? 0) <= 0)
                return;

            var arcaneSkill = player.GetCreatureSkill(Skill.ArcaneLore);
            if (arcaneSkill == null || arcaneSkill.AdvancementClass < SkillAdvancementClass.Trained || arcaneSkill.IsMaxRank)
                return;

            if (Time.GetUnixTime() - arcaneSkill.PropertiesSkill.LastUsedTime < FullTime.TotalSeconds)
                return;

            uint maxDifficulty = 0;
            foreach (var item in player.EquippedObjects.Values)
            {
                var itemDiff = item.ItemDifficulty;
                if (itemDiff.HasValue && itemDiff.Value > maxDifficulty && arcaneSkill.Current >= itemDiff.Value)
                    maxDifficulty = (uint)itemDiff.Value;
            }

            if (maxDifficulty > 0)
                OnSuccessUse(player, arcaneSkill, maxDifficulty);
        }

        public static void OnSuccessUse(Player player, CreatureSkill skill, uint difficulty)
        {
            //Console.WriteLine($"Proficiency.OnSuccessUse({player.Name}, {skill.Skill}, targetDiff: {difficulty})");

            // TODO: this formula still probably needs some work to match up with retail truly...

            // possible todo: does this only apply to players?
            // ie., can monsters still level up from skill usage, or killing players?
            // it was possible on release, but i think they might have removed that feature?

            if (player.IsOlthoiPlayer)
                return;

            if (skill.IsSecondary)
            {
                if (skill.SecondaryTo != Skill.None)
                    skill = player.GetCreatureSkill(skill.SecondaryTo);
                else
                    return;
            }

            // ensure skill is at least trained
            if (skill.AdvancementClass < SkillAdvancementClass.Trained)
                return;

            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
            {
                var challengeMod = GetDifficultyChallengeMod(difficulty, skill.Current);
                OnSuccessUseWithWeight(player, skill, challengeMod);
                return;
            }

            var last_difficulty = skill.PropertiesSkill.ResistanceAtLastCheck;
            var last_used_time = skill.PropertiesSkill.LastUsedTime;

            var currentTime = Time.GetUnixTime();

            var timeDiff = currentTime - last_used_time;

            if (timeDiff < 0)
            {
                // can happen if server clock is rewound back in time
                log.LogWarning("Proficiency.OnSuccessUse({Name}, {Skill}, {Difficulty}) - timeDiff: {TimeDiff}", player.Name, skill.Skill, difficulty, timeDiff);
                skill.PropertiesSkill.LastUsedTime = currentTime;       // update to prevent log spam
                return;
            }

            var difficulty_check = difficulty > last_difficulty;
            var time_check = timeDiff >= FullTime.TotalSeconds;

            if (difficulty_check || time_check)
            {
                // todo: not independent variables?
                // always scale if timeDiff < FullTime?
                var timeScale = 1.0f;
                if (!time_check)
                {
                    // 10 mins elapsed from 15 min FullTime:
                    // 0.66f timeScale
                    timeScale = (float)(timeDiff / FullTime.TotalSeconds);

                    // any rng involved?
                }

                skill.PropertiesSkill.ResistanceAtLastCheck = difficulty;
                skill.PropertiesSkill.LastUsedTime = currentTime;

                player.ChangesDetected = true;

                if (player.IsMaxLevel) return;

                var pp = (uint)Math.Round(difficulty * timeScale);
                var totalXPGranted = (long)Math.Round(pp * 1.1f);   // give additional 10% of proficiency XP to unassigned XP

                if (totalXPGranted > 10000)
                {
                    log.LogWarning("Proficiency.OnSuccessUse({Name}, {Skill}, {Difficulty}) - totalXPGranted: {TotalXPGranted:N0}", player.Name, skill.Skill, difficulty, totalXPGranted);
                }

                var maxLevel = Player.GetMaxLevel();
                var remainingXP = player.GetRemainingXP(maxLevel).Value;

                if (totalXPGranted > remainingXP)
                {
                    // checks and balances:
                    // total xp = pp * 1.1
                    // pp = total xp / 1.1

                    totalXPGranted = remainingXP;
                    pp = (uint)Math.Round(totalXPGranted / 1.1f);
                }

                // if skill is maxed out, but player is below MaxLevel,
                // not sure if retail granted 0%, 10%, or 110% of the pp to TotalExperience here
                // since pp is such a miniscule system at the higher levels,
                // going to just naturally add it to TotalXP for now..

                pp = Math.Min(pp, skill.ExperienceLeft);

                //Console.WriteLine($"Earned {pp} PP ({skill.Skill})");

                // send CP to player as unassigned XP
                player.GrantXP(totalXPGranted, XpType.Proficiency, ShareType.None, $"{skill.Skill.ToSentence()} skill");

                // send PP to player as skill XP, which gets spent from the CP sent
                if (pp > 0)
                {
                    // GrantXP credits the XP on the next action, so the raise waits a tick like AwardSkillXP.
                    var raiseChain = new ActionChain();
                    raiseChain.AddDelayForOneTick();
                    raiseChain.AddAction(player, () =>
                    {
                        var raise = Math.Min(pp, skill.ExperienceLeft);
                        if (raise > 0)
                            player.HandleActionRaiseSkill(skill.Skill, raise);
                    });
                    raiseChain.EnqueueChain();
                }
            }
        }

        public static void OnSuccessUse(Player player, CreatureSkill skill, int difficulty)
        {
            if (difficulty < 0)
            {
                log.LogError("Proficiency.OnSuccessUse({Name}, {Skill}, {Difficulty}) - difficulty cannot be negative", player.Name, skill.Skill, difficulty);
                return;
            }
            OnSuccessUse(player, skill, (uint)difficulty);
        }
    }
}
