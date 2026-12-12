using System;
using System.Collections.Generic;
using System.Text;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;

namespace ACE.Server.WorldObjects
{
    public class SkillFormula
    {
        // everything else: melee weapons (including finesse), thrown weapons, atlatls
        public const float DefaultMod = 0.011f;

        // bows and crossbows
        public const float BowMod = 0.008f;

        public const float UnarmedMod = 0.004f; // Infiltration Ruleset: Unarmed combat gets str scaling but with the lower factor as a test to see if this is closer to retail values.

        public const float ArmorMod = 200.0f / 3.0f;
        public const float CustomDMArmorMod = 40.0f;
        public const float CustomDMFlatDRDivisor = 135.0f;
        public const float CustomDMFlatDRMinFloor = 0.20f;
        public const float CustomDMBaseEvadeCap = 0.75f;
        public const float CustomDMMediumEvadeCapPenaltyPerSlot = 0.025f;
        public const float CustomDMHeavyEvadeCapPenaltyPerSlot = 0.045f;

        public static float GetAttributeMod(int currentAttribute, ACE.Entity.Enum.Skill skill = ACE.Entity.Enum.Skill.None)
        {
            float factor = 0.0f;

            switch(skill)
            {
                case ACE.Entity.Enum.Skill.Bow:
                    factor = BowMod;
                    break;
                case ACE.Entity.Enum.Skill.UnarmedCombat:
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.Infiltration)
                        factor = UnarmedMod;
                    break;
                default:
                    factor = DefaultMod;
                    break;
            }

            return Math.Max(1.0f + (currentAttribute - 55) * factor, 1.0f);
        }

        /// <summary>
        /// Converts AL from an additive linear value
        /// to a scaled damage multiplier
        /// </summary>
        public static float CalcArmorMod(float armorLevel)
        {
            var armorMod = Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM ? CustomDMArmorMod : ArmorMod;
            return CalcArmorMod(armorLevel, armorMod);
        }

        public static float CalcArmorMod(float armorLevel, float armorMod)
        {
            if (armorLevel > 0)
                return armorMod / (armorLevel + armorMod);
            else if (armorLevel < 0)
                return 1.0f - armorLevel / armorMod;
            else
                return 1.0f;
        }

        public static float CalcArmorFlatDR(float effectiveAL)
        {
            if (effectiveAL <= 0)
                return 0.0f;

            var scaled = effectiveAL / CustomDMFlatDRDivisor;
            return scaled * scaled;
        }

        public static float GetArmorCategoryEvadeCapPenaltyPerSlot(ArmorCategory? category)
        {
            switch (category)
            {
                case ArmorCategory.Medium:
                    return CustomDMMediumEvadeCapPenaltyPerSlot;
                case ArmorCategory.Heavy:
                    return CustomDMHeavyEvadeCapPenaltyPerSlot;
                default:
                    return 0.0f;
            }
        }

        public static float GetArmorItemEvadeCapPenalty(WorldObject armor)
        {
            if (armor == null || armor.IsShield)
                return 0.0f;

            var perSlot = GetArmorCategoryEvadeCapPenaltyPerSlot(armor.ArmorCategory);
            if (perSlot <= 0.0f)
                return 0.0f;

            var coverage = armor.ClothingPriority ?? 0;
            if (coverage == 0)
                return 0.0f;

            var slots = 0;
            foreach (var bodyPart in BodyParts.Indices.Keys)
                if ((coverage & BodyParts.GetCoverageMask(bodyPart)) != 0)
                    slots++;

            return slots * perSlot;
        }
    }
}
