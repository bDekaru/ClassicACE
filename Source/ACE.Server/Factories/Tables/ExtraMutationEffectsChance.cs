using System.Collections.Generic;

using ACE.Server.Factories.Entity;
using ACE.Database.Models.World;
using ACE.Entity.Enum;

namespace ACE.Server.Factories.Tables
{
    public static class ExtraMutationEffects
    {
        private static float GetSpecialChanceForTier(int tier)
        {
            switch (tier)
            {
                case 1:
                default:
                    return 0.010f;
                case 2:
                    return 0.015f;
                case 3:
                    return 0.020f;
                case 4:
                    return 0.025f;
                case 5:
                    return 0.030f;
                case 6:
                case 7:
                case 8:
                    return 0.035f;
            }
        }

        public static float GetCrushingBlowChanceForTier(int tier) => GetSpecialChanceForTier(tier);
        public static float GetBitingStrikeChanceForTier(int tier) => GetSpecialChanceForTier(tier);
        public static float GetArmorCleavingChanceForTier(int tier) => GetSpecialChanceForTier(tier);
        public static float GetShieldCleavingChanceForTier(int tier) => GetSpecialChanceForTier(tier);
        public static float GetResistanceCleavingChanceForTier(int tier) => GetSpecialChanceForTier(tier);

        public static float GetCasterEffectChanceForTier(int tier)
        {
            switch (tier)
            {
                case 1:
                default:
                    return 0.030f;
                case 2:
                    return 0.045f;
                case 3:
                    return 0.060f;
                case 4:
                    return 0.075f;
                case 5:
                    return 0.085f;
                case 6:
                case 7:
                case 8:
                    return 0.090f;
            }
        }
    }
}
