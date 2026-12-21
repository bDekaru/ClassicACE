using System;
using System.Collections.Generic;

using HarmonyLib;

using ACE.DatLoader.FileTypes;

using Mag_ACClient;
using Mag_ACClient.Assets;
using Mag_ACClient.Physics;

namespace CustomDM.ClientMod.Patches
{
    [HarmonyPatch(typeof(LiveSessionController), MethodType.Constructor, typeof(LiveSessionOptions))]
    internal static class LiveSessionVersionPatch
    {
        public static void Prefix(LiveSessionOptions options)
        {
            if (options != null && !string.IsNullOrWhiteSpace(Mod.Settings.ClientVersion))
                options.ClientVersion = Mod.Settings.ClientVersion;
        }
    }

    [HarmonyPatch(typeof(MovementRules), nameof(MovementRules.GetBurdenCapacity))]
    internal static class BurdenCapacityPatch
    {
        public static void Prefix(ref uint strength)
        {
            var bonus = Mod.Settings.EncumbranceStrengthBonus;
            if (bonus != 0)
                strength = (uint)Math.Max(0L, (long)strength + bonus);
        }
    }

    [HarmonyPatch(typeof(MovementRules), nameof(MovementRules.GetRunRate))]
    internal static class RunRatePatch
    {
        public static void Postfix(uint runSkill, ref float __result)
        {
            var div = Mod.Settings.RunRateDivisor;
            if (runSkill != 800u && div > 0f && MathF.Abs(div - 1f) > 1e-6f)
                __result /= div;
        }
    }

    [HarmonyPatch(typeof(MovementRules), nameof(MovementRules.GetJumpHeight))]
    internal static class JumpHeightPatch
    {
        public static bool Prefix(float load, uint jumpSkill, float extent, float scale, ref double __result)
        {
            var div = Mod.Settings.JumpHeightDivisor;
            if (div <= 0f || MathF.Abs(div - 1f) <= 1e-6f)
                return true;

            if (scale <= 0f)
                scale = 1f;

            var clampedExtent = Math.Clamp((double)extent, 0.001, 1.0);
            var s = (double)jumpSkill;
            var h = ((s / (s + 1300.0)) * 22.2 + 0.05) * MovementRules.GetLoadMod(load) * clampedExtent / (scale * div);
            __result = Math.Max(h, 0.35);
            return false;
        }
    }

    [HarmonyPatch(typeof(SpellFormulaResolver), nameof(SpellFormulaResolver.Resolve))]
    internal static class SpellFormulaV4Patch
    {
        private const uint LowestTaperId = 63;

        public static bool Prefix(SpellTable spellTable, uint spellId, string accountName, ref List<uint> __result)
        {
            if (!Mod.Settings.EnableSpellFormulaV4 || spellTable == null || !spellTable.Spells.TryGetValue(spellId, out var spell))
                return true;

            if (spell.FormulaVersion != 4)
                return true;

            __result = RandomizeVersion4(spell.Formula, accountName ?? string.Empty);
            return false;
        }

        public static List<uint> RandomizeVersion4(IReadOnlyList<uint> formula, string accountName)
        {
            var comps = new List<uint>(formula);
            if (comps.Count < 7)
                return comps;

            var key = SpellTable.ComputeHash(accountName ?? string.Empty);
            var seed1 = key % 0x13D573u;
            var seed2 = key % 0x4AEFDu;
            var seed3 = key % 0x96A7Fu;

            var scarab = comps[0];
            var herb = comps[3];
            var powder = comps[4];
            var talisman = comps[6];

            comps[1] = (seed1 + herb + 2u * powder + talisman + scarab) % 0xCu + LowestTaperId;
            comps[2] = (seed2 + 2u * herb + powder + scarab * talisman) % 0xCu + LowestTaperId;
            comps[5] = (seed3 + herb * powder + 2u * scarab + talisman) % 0xCu + LowestTaperId;
            return comps;
        }
    }
}
