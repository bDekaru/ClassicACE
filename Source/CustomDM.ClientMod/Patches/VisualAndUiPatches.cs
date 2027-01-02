using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

using HarmonyLib;

using ACE.Entity.Enum;
using ACE.Networking.Common.Messages.GameActions;

using Mag_ACClient;
using Mag_ACClient.Assets;
using Mag_ACClient.Core;
using Mag_ACClient.Core.Networking;
using Mag_ACClient.Render;
using Mag_ACClient.UI;

namespace CustomDM.ClientMod.Patches
{
    internal static class TextureDetailOptionsSupport
    {
        public const string LandscapeDetailKey = "LandscapeDetailTextures";
        public const string LandscapeDetailToken = "ID_Graphics_LandscapeDetailTextures";
        public static readonly string[] CustomTextureDetailChoices = { "1/8", "1/4", "1/2", "Full" };

        private static readonly FieldInfo ConfigRowsField = AccessTools.Field(typeof(HudOptionsState), nameof(HudOptionsState.ConfigOptionRows));
        private static readonly MethodInfo GetRowsMethod = AccessTools.Method(typeof(TextureDetailOptionsSupport), nameof(GetConfigOptionRows));
        private static HudConfigOptionRow[] cachedCustomRows;

        public static void ResetCache() => cachedCustomRows = null;

        public static HudConfigOptionRow[] GetConfigOptionRows()
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus && !Mod.Settings.LandscapeDetailTextures)
                return HudOptionsState.ConfigOptionRows;

            if (cachedCustomRows != null)
                return cachedCustomRows;

            var src = HudOptionsState.ConfigOptionRows;
            var list = new List<HudConfigOptionRow>(src.Length + 1);
            for (var i = 0; i < src.Length; i++)
            {
                var row = src[i];
                if (Mod.Settings.LandscapeDetailTextures && row.Key == "BuildingDetailTextures")
                    list.Add(new HudConfigOptionRow(HudConfigOptionKind.Bool, LandscapeDetailKey, Token: LandscapeDetailToken));

                if (Mod.Settings.UseFourLevelTextureDetailMenus
                    && (row.Key == "LandscapeTextureDetail" || row.Key == "EnvironmentTextureDetail"))
                    row = row with { Choices = CustomTextureDetailChoices };

                list.Add(row);
            }

            cachedCustomRows = list.ToArray();
            return cachedCustomRows;
        }

        public static IEnumerable<CodeInstruction> ReplaceConfigRowsField(IEnumerable<CodeInstruction> instructions)
        {
            var replaced = false;
            foreach (var inst in instructions)
            {
                if (inst.opcode == OpCodes.Ldsfld && Equals(inst.operand, ConfigRowsField))
                {
                    inst.opcode = OpCodes.Call;
                    inst.operand = GetRowsMethod;
                    replaced = true;
                }
                yield return inst;
            }

            if (!replaced)
                throw new InvalidOperationException("HudOptionsState.ConfigOptionRows not read in HudController.BuildConfigOptionList");
        }

        public static string NormalizeFourLevelDetail(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Full";

            return raw.Trim().Replace(" ", string.Empty).ToLowerInvariant() switch
            {
                "4" or "1/8" or "verylow" => "1/8",
                "3" or "1/4" or "low" => "1/4",
                "2" or "1/2" or "medium" => "1/2",
                "1" or "0" or "full" or "high" or "veryhigh" => "Full",
                _ => "Full"
            };
        }

        public static int ToTextureDetailIndex(string label) => NormalizeFourLevelDetail(label) switch
        {
            "1/8" => 3,
            "1/4" => 2,
            "1/2" => 1,
            _ => 0
        };
    }

    // 2005 ImgTex::TileCSI and MergeTexture sampling: a merge smaller than tiling x texture steps through the texture instead of showing
    // a corner of it, and its last row and column take the texture's last ones so neighbouring cells meet. With a step of 1 the client's copy is the same.
    internal static class TerrainSampling2005
    {
        public static bool TryGetSteps(int size, int width, int height, int tiling, out int stepX, out int stepY)
        {
            stepX = stepY = 1;
            if (!Mod.Settings.Use2005TextureRescaling)
                return false;

            // a tiling that does not divide the merge becomes as many whole textures as fit
            if (tiling * height % size != 0)
                tiling = size / height;
            if (tiling * width % size != 0)
                tiling = size / width;
            stepY = Math.Max(1, tiling * height / size);
            stepX = Math.Max(1, tiling * width / size);
            return stepX != 1 || stepY != 1;
        }

        public static int Texel(int i, int size, int extent, int step) =>
            i == size - 1 ? extent - 1 : i * step % extent;
    }

    [HarmonyPatch(typeof(TerrainBuilder), "Tile")]
    internal static class TerrainTileRescalePatch
    {
        public static bool Prefix(byte[] merged, int size, byte[] rgba, int width, int height, int tiling)
        {
            if (!TerrainSampling2005.TryGetSteps(size, width, height, Math.Max(tiling, 1), out var stepX, out var stepY))
                return true;

            var srcPixels = MemoryMarshal.Cast<byte, uint>(rgba.AsSpan());
            var dstPixels = MemoryMarshal.Cast<byte, uint>(merged.AsSpan(0, size * size * 4));
            for (var y = 0; y < size; y++)
            {
                var srcRow = TerrainSampling2005.Texel(y, size, height, stepY) * width;
                for (var x = 0; x < size; x++)
                    dstPixels[y * size + x] = srcPixels[srcRow + TerrainSampling2005.Texel(x, size, width, stepX)];
            }
            return false;
        }
    }

    // The alpha map is read as the client does, which matches the 2005 lookup tables for square maps; the overlay image is sampled as TileCSI.
    [HarmonyPatch(typeof(TerrainBuilder), "MergeOverlay")]
    internal static class TerrainOverlayRescalePatch
    {
        public static bool Prefix(byte[] merged, int size, (byte[] alpha, int width, int height) alpha, int rotation, (byte[] rgba, int width, int height, float tiling) overlay)
        {
            if (!TerrainSampling2005.TryGetSteps(size, overlay.width, overlay.height, Math.Max((int)overlay.tiling, 1), out var stepX, out var stepY))
                return true;

            var alphaW = alpha.width;
            var alphaH = alpha.height;
            var colStride = rotation switch
            {
                0 => 1,
                1 => alphaW,
                2 => -1,
                _ => -alphaW
            };

            for (var y = 0; y < size; y++)
            {
                var alphaY = y * alphaH / size;
                var rowBase = rotation switch
                {
                    0 => alphaY * alphaW,
                    1 => alphaW - 1 - alphaY,
                    2 => alphaW * alphaH - 1 - alphaY * alphaW,
                    _ => (alphaH - 1) * alphaW + alphaY
                };
                var sourceRow = TerrainSampling2005.Texel(y, size, overlay.height, stepY) * overlay.width;
                var dstRow = y * size;
                for (var x = 0; x < size; x++)
                {
                    var a = alpha.alpha[rowBase + (x * alphaW / size) * colStride];
                    if (a == 255)
                        continue;

                    var weight = a > 128 ? a + 1 : a;
                    var invWeight = 256 - weight;
                    var source = (sourceRow + TerrainSampling2005.Texel(x, size, overlay.width, stepX)) * 4;
                    var target = (dstRow + x) * 4;
                    merged[target] = (byte)((overlay.rgba[source] * invWeight + merged[target] * weight) >> 8);
                    merged[target + 1] = (byte)((overlay.rgba[source + 1] * invWeight + merged[target + 1] * weight) >> 8);
                    merged[target + 2] = (byte)((overlay.rgba[source + 2] * invWeight + merged[target + 2] * weight) >> 8);
                }
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(GameWindow), MethodType.Constructor, typeof(GameWindowOptions))]
    internal static class GameWindowOptionsPatch
    {
        public static void Prefix(GameWindowOptions options)
        {
            if (options != null && Mod.Settings.LandscapeDetailTextures)
                options.LandscapeDetail = true;
        }
    }

    [HarmonyPatch(typeof(GameWindow), "ApplyPreferences")]
    internal static class GameWindowApplyPreferencesPatch
    {
        private static readonly FieldInfo OptionsField = AccessTools.Field(typeof(GameWindow), "options");
        private static readonly FieldInfo HasDetailField = AccessTools.Field(typeof(GameWindow), "hasDetail");
        private static readonly FieldInfo DetailTextureField = AccessTools.Field(typeof(GameWindow), "detailTexture");

        public static void Postfix(GameWindow __instance, ClientPreferencesStore prefs)
        {
            if (__instance == null || prefs == null)
                return;

            var options = (GameWindowOptions)OptionsField?.GetValue(__instance);
            if (options == null)
                return;

            if (Mod.Settings.LandscapeDetailTextures)
            {
                options.LandscapeDetail = prefs.GetBool("Render", TextureDetailOptionsSupport.LandscapeDetailKey, true);
                var detailTex = DetailTextureField != null ? (uint)DetailTextureField.GetValue(__instance) : 0u;
                HasDetailField?.SetValue(__instance, options.LandscapeDetail && detailTex != 0);
            }
        }
    }

    [HarmonyPatch(typeof(HudController), "BuildConfigOptionList")]
    internal static class BuildConfigOptionRowsPatch
    {
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            TextureDetailOptionsSupport.ReplaceConfigRowsField(instructions);
    }

    [HarmonyPatch(typeof(HudController), "OptionText")]
    internal static class LandscapeDetailOptionTextPatch
    {
        public static bool Prefix(string token, ref string __result)
        {
            if (token != TextureDetailOptionsSupport.LandscapeDetailToken)
                return true;

            __result = UiElement.FindStringTableText(DatIds.PreferenceStrings, CharGenController.ComputeRetailStringHash(token)) ?? "Landscape Detail Textures";
            return false;
        }
    }

    [HarmonyPatch(typeof(HudController), "GetConfigBool")]
    internal static class GetLandscapeDetailConfigBoolPatch
    {
        public static void Postfix(ClientPreferencesStore p, string key, ref bool __result)
        {
            if (Mod.Settings.LandscapeDetailTextures && key == TextureDetailOptionsSupport.LandscapeDetailKey)
                __result = p.GetBool("Render", TextureDetailOptionsSupport.LandscapeDetailKey, true);
        }
    }

    [HarmonyPatch(typeof(HudController), "SetConfigBool")]
    internal static class SetLandscapeDetailConfigBoolPatch
    {
        public static void Postfix(ClientPreferencesStore p, string key, bool val)
        {
            if (Mod.Settings.LandscapeDetailTextures && key == TextureDetailOptionsSupport.LandscapeDetailKey)
                p.SetBool("Render", TextureDetailOptionsSupport.LandscapeDetailKey, val);
        }
    }

    [HarmonyPatch(typeof(HudOptionsState), nameof(HudOptionsState.ApplyConfigToPreferences))]
    internal static class ApplyLandscapeDetailPreferencePatch
    {
        public static void Postfix(HudOptionsState __instance)
        {
            if (__instance == null)
                return;

            if (Mod.Settings.LandscapeDetailTextures)
            {
                var enabled = __instance.PendingPreferences.GetBool("Render", TextureDetailOptionsSupport.LandscapeDetailKey, true);
                __instance.SavedPreferences.SetBool("Render", TextureDetailOptionsSupport.LandscapeDetailKey, enabled);
            }

            if (Mod.Settings.UseFourLevelTextureDetailMenus)
            {
                __instance.SavedPreferences.LandscapeTextureDetail = __instance.PendingPreferences.LandscapeTextureDetail;
                __instance.SavedPreferences.EnvironmentTextureDetail = __instance.PendingPreferences.EnvironmentTextureDetail;
            }
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.LandscapeTextureDetail), MethodType.Getter)]
    internal static class LandscapeTextureDetailGetterPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, ref string __result)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __result = TextureDetailOptionsSupport.NormalizeFourLevelDetail(__instance.GetString("Render", "LandscapeTextureDetail", "Full"));
            return false;
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.LandscapeTextureDetail), MethodType.Setter)]
    internal static class LandscapeTextureDetailSetterPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, string value)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __instance.SetString("Render", "LandscapeTextureDetail", TextureDetailOptionsSupport.NormalizeFourLevelDetail(value));
            return false;
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.EnvironmentTextureDetail), MethodType.Getter)]
    internal static class EnvironmentTextureDetailGetterPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, ref string __result)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __result = TextureDetailOptionsSupport.NormalizeFourLevelDetail(__instance.GetString("Render", "EnvironmentTextureDetail", "Full"));
            return false;
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.EnvironmentTextureDetail), MethodType.Setter)]
    internal static class EnvironmentTextureDetailSetterPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, string value)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __instance.SetString("Render", "EnvironmentTextureDetail", TextureDetailOptionsSupport.NormalizeFourLevelDetail(value));
            return false;
        }
    }

    // The menu shows the stored four-level value, and the client turns it into its merge shift and mip skip (Full 0 to 1/8 3) and rebuilds the terrain itself.
    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.LandscapeTextureDetailLabel), MethodType.Getter)]
    internal static class LandscapeTextureDetailLabelPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, ref string __result)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __result = __instance.LandscapeTextureDetail;
            return false;
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.EnvironmentTextureDetailLabel), MethodType.Getter)]
    internal static class EnvironmentTextureDetailLabelPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, ref string __result)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __result = __instance.EnvironmentTextureDetail;
            return false;
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.LandscapeTextureDetailShift), MethodType.Getter)]
    internal static class LandscapeTextureDetailShiftPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, ref int __result)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __result = TextureDetailOptionsSupport.ToTextureDetailIndex(__instance.LandscapeTextureDetail);
            return false;
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.EnvironmentTextureDetailShift), MethodType.Getter)]
    internal static class EnvironmentTextureDetailShiftPatch
    {
        public static bool Prefix(ClientPreferencesStore __instance, ref int __result)
        {
            if (!Mod.Settings.UseFourLevelTextureDetailMenus)
                return true;

            __result = TextureDetailOptionsSupport.ToTextureDetailIndex(__instance.EnvironmentTextureDetail);
            return false;
        }
    }

    [HarmonyPatch(typeof(ClientPreferencesStore), nameof(ClientPreferencesStore.ResetConfigDefaults))]
    internal static class ResetConfigDefaultsPatch
    {
        public static void Postfix(ClientPreferencesStore __instance)
        {
            if (__instance == null)
                return;

            if (Mod.Settings.LandscapeDetailTextures)
                __instance.SetBool("Render", TextureDetailOptionsSupport.LandscapeDetailKey, true);

            if (Mod.Settings.UseFourLevelTextureDetailMenus)
            {
                __instance.LandscapeTextureDetail = "Full";
                __instance.EnvironmentTextureDetail = "Full";
            }
        }
    }

    [HarmonyPatch]
    internal static class AllowShieldWithAnyWeaponPatch
    {
        private static MethodBase TargetMethod() => AccessTools.Method("Mag_ACClient.Core.WieldRules:NeedsBothHands");

        public static bool Prefix(ref bool __result)
        {
            if (!Mod.Settings.AllowShieldWithAnyWeapon)
                return true;

            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.EquipAsync))]
    internal static class AllowTrinketSwitchingPatch
    {
        private static readonly FieldInfo ObjectsField = AccessTools.Field(typeof(Inventory), "objects");

        public static void Prefix(Inventory __instance, uint itemId, ref EquipMask? slot)
        {
            if (!Mod.Settings.AllowTrinketSwitching || slot.HasValue || __instance == null)
                return;

            var objects = (ObjectTable)ObjectsField?.GetValue(__instance);
            if (objects != null && objects.TryGet(itemId, out var item)
                && ((item.Weenie.ValidLocations ?? EquipMask.None) & EquipMask.TrinketOne) != 0)
                slot = EquipMask.TrinketOne;
        }
    }

    [HarmonyPatch(typeof(HudController), nameof(HudController.RecklessnessTrained), MethodType.Setter)]
    internal static class DisableRecklessnessIndicatorPatch
    {
        public static void Prefix(ref bool value)
        {
            if (Mod.Settings.DisableRecklessnessIndicator)
                value = false;
        }
    }

    [HarmonyPatch(typeof(LiveSessionController), "SelectTarget")]
    internal static class OverworldQueryItemManaPatch
    {
        private static readonly FieldInfo ClientField = AccessTools.Field(typeof(LiveSessionController), "client");
        private static readonly FieldInfo LastQueriedHealthField = AccessTools.Field(typeof(LiveSessionController), "lastQueriedHealthTargetId");
        private static readonly FieldInfo LastQueriedManaField = AccessTools.Field(typeof(LiveSessionController), "lastQueriedManaTargetId");

        public static void Postfix(LiveSessionController __instance, uint objectId)
        {
            if (!Mod.Settings.QueryItemManaOnOverworldTargets || __instance == null || objectId == 0)
                return;

            // SelectTarget keeps the last health query's id for a health target: those ask for health, not mana
            var client = (GameClient)ClientField?.GetValue(__instance);
            if (client == null || LastQueriedHealthField?.GetValue(__instance) is uint lastHealth && lastHealth == objectId)
                return;

            var lastQueried = LastQueriedManaField != null ? (uint)LastQueriedManaField.GetValue(__instance) : 0u;
            if (lastQueried != objectId)
            {
                LastQueriedManaField?.SetValue(__instance, objectId);
                client.Session.SendAction(new GameActionQueryItemMana(objectId));
            }
        }
    }

    /// <summary>
    /// Suppresses clearing QueryItemMana(0) when QueryItemManaResponse returns Success=false (retail 0x4BDD66), keeping the server's target active.
    /// </summary>
    [HarmonyPatch(typeof(LiveSessionController), "DrainInboundMessages")]
    internal static class DrainInboundMessagesGuardPatch
    {
        [ThreadStatic]
        public static LiveSessionController ActiveController;

        public static void Prefix(LiveSessionController __instance) => ActiveController = __instance;
        public static void Finalizer() => ActiveController = null;
    }

    [HarmonyPatch]
    internal static class SuppressFailedManaClearTargetPatch
    {
        private static readonly FieldInfo SelectedTargetField = AccessTools.Field(typeof(LiveSessionController), "selectedTargetId");
        private static readonly FieldInfo LastQueriedManaField = AccessTools.Field(typeof(LiveSessionController), "lastQueriedManaTargetId");

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod() =>
            typeof(ClientSession).GetMethod(nameof(ClientSession.SendAction), BindingFlags.Instance | BindingFlags.Public)?.MakeGenericMethod(typeof(GameActionQueryItemMana));

        public static bool Prefix(in GameActionQueryItemMana action)
        {
            var ctrl = DrainInboundMessagesGuardPatch.ActiveController;
            if (ctrl == null || !Mod.Settings.QueryItemManaOnOverworldTargets || action.ObjectId != 0)
                return true;

            var selected = SelectedTargetField != null ? (uint)SelectedTargetField.GetValue(ctrl) : 0u;
            if (selected != 0)
                LastQueriedManaField?.SetValue(ctrl, selected);
            return false;
        }
    }

    [HarmonyPatch(typeof(LiveSessionController), "NotifyEnchantmentExpired")]
    internal static class SuppressClientSpellExpiredPatch
    {
        public static bool Prefix() => !Mod.Settings.SuppressClientSpellExpiredMessage;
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

            var others = pool.Where(h => h != __instance.HeritageGroup).ToList();
            var pick = others.Count > 0 ? others[rng.Next(others.Count)] : pool[0];
            __instance.SetHeritage(pick, rng);
            return false;
        }
    }

    [HarmonyPatch(typeof(CharGenController), "BuildSkillInfoBody")]
    internal static class CharGenHideSkillBonusTextPatch
    {
        public static void Postfix(ref string __result)
        {
            if (!Mod.Settings.HideChargenSkillBonusText || string.IsNullOrEmpty(__result))
                return;

            __result = __result
                .Replace("\nSpecialization Bonus  +10", string.Empty, StringComparison.Ordinal)
                .Replace("\nTraining Bonus  +5", string.Empty, StringComparison.Ordinal);
        }
    }
}
