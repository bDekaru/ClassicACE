using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using Mag_ACClient.Assets;
using Mag_ACClient.Core;
using Mag_ACClient.Render;
using Mag_ACClient.UI;

namespace CustomDM.ClientMod.Patches
{
    [HarmonyPatch(typeof(TerrainBuilder), "Tile")]
    internal static class TerrainTileRescalePatch
    {
        public static void Prefix(ref bool rescale)
        {
            if (Mod.Settings.Use2005TextureRescaling)
                rescale = true;
        }
    }

    [HarmonyPatch(typeof(TerrainBuilder), "MergeOverlay")]
    internal static class TerrainOverlayRescalePatch
    {
        public static void Prefix(ref bool rescale)
        {
            if (Mod.Settings.Use2005TextureRescaling)
                rescale = true;
        }
    }

    [HarmonyPatch(typeof(GameWindow), MethodType.Constructor, typeof(GameWindowOptions))]
    internal static class GameWindowOptionsPatch
    {
        public static void Prefix(GameWindowOptions options)
        {
            if (options == null)
                return;

            if (Mod.Settings.LandscapeDetailTextures)
                options.LandscapeDetail = true;
            if (Mod.Settings.BorderlessWorldWindow)
                options.BorderlessWindow = true;
        }
    }

    [HarmonyPatch(typeof(PaperdollRules), nameof(PaperdollRules.CanEquipShield))]
    internal static class CanEquipShieldPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (Mod.Settings.AllowShieldWithAnyWeapon)
                __result = true;
        }
    }

    [HarmonyPatch(typeof(PaperdollRules), nameof(PaperdollRules.CanAutoWieldTrinket))]
    internal static class CanAutoWieldTrinketPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (Mod.Settings.AllowTrinketSwitching)
                __result = true;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AutoEquipAsync))]
    internal static class AutoEquipRulesPatch
    {
        public static void Prefix(ref bool allowShieldWithAnyWeapon, ref bool allowTrinketSwitching)
        {
            if (Mod.Settings.AllowShieldWithAnyWeapon)
                allowShieldWithAnyWeapon = true;
            if (Mod.Settings.AllowTrinketSwitching)
                allowTrinketSwitching = true;
        }
    }

    [HarmonyPatch(typeof(CharGenModel), nameof(CharGenModel.GetStartAreaName))]
    internal static class CharGenStartAreaPatch
    {
        public static void Postfix(ref string __result)
        {
            if (!string.IsNullOrEmpty(Mod.Settings.StarterTownSanamarLabel) && string.Equals(__result, "Sanamar", StringComparison.Ordinal))
                __result = Mod.Settings.StarterTownSanamarLabel;
        }
    }

    [HarmonyPatch(typeof(CharGenModel), nameof(CharGenModel.RandomizeHeritageGroup))]
    internal static class CharGenRandomHeritagePatch
    {
        public static bool Prefix(CharGenModel __instance, Random rng)
        {
            if (!Mod.Settings.LimitRandomHeritageToOriginalThree)
                return true;

            rng ??= Random.Shared;
            var pool = __instance.AvailableHeritages.Where(h => h <= 3u).ToList();
            if (pool.Count == 0)
                return true;

            var pick = pool[rng.Next(pool.Count)];
            if (pool.Count > 1 && pick == __instance.HeritageGroup)
                pick = pool[(pool.IndexOf(pick) + 1) % pool.Count];
            __instance.SetHeritage(pick, rng);
            return false;
        }
    }

    [HarmonyPatch(typeof(PregameController), nameof(PregameController.FormatStarterTownName))]
    internal static class PregameStarterTownPatch
    {
        public static void Postfix(string datName, ref string __result)
        {
            if (!string.IsNullOrEmpty(Mod.Settings.StarterTownSanamarLabel) && string.Equals(datName, "Sanamar", StringComparison.Ordinal))
                __result = Mod.Settings.StarterTownSanamarLabel;
        }
    }

    [HarmonyPatch(typeof(PregameController), nameof(PregameController.PickRandomHeritage))]
    internal static class PregameRandomHeritagePatch
    {
        public static void Prefix(ref int totalHeritages)
        {
            if (Mod.Settings.LimitRandomHeritageToOriginalThree)
                totalHeritages = Math.Min(3, totalHeritages);
        }
    }

    [HarmonyPatch(typeof(PregameController), nameof(PregameController.ShouldShowChargenSkillBonusText), MethodType.Getter)]
    internal static class PregameSkillBonusTextPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (Mod.Settings.HideChargenSkillBonusText)
                __result = false;
        }
    }
}
