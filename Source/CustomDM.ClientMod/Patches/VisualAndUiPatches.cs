using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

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
                    list.Add(new HudConfigOptionRow(HudConfigOptionKind.Bool, LandscapeDetailKey, "Landscape Detail Textures"));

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
            foreach (var inst in instructions)
            {
                if (inst.opcode == OpCodes.Ldsfld && Equals(inst.operand, ConfigRowsField))
                {
                    inst.opcode = OpCodes.Call;
                    inst.operand = GetRowsMethod;
                }
                yield return inst;
            }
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
        private static readonly FieldInfo BuilderField = AccessTools.Field(typeof(GameWindow), "builder");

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

            if (Mod.Settings.UseFourLevelTextureDetailMenus)
            {
                options.TextureDetail = TextureDetailOptionsSupport.ToTextureDetailIndex(prefs.LandscapeTextureDetail);
                if (BuilderField?.GetValue(__instance) is TerrainBuilder builder)
                    builder.TextureDetail = options.TextureDetail;
            }
        }
    }

    [HarmonyPatch(typeof(HudController), "DrawConfigOptionsList")]
    internal static class DrawConfigOptionsRowsPatch
    {
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            TextureDetailOptionsSupport.ReplaceConfigRowsField(instructions);
    }

    [HarmonyPatch(typeof(HudController), "HandleOptionsListClick")]
    internal static class ClickConfigOptionsRowsPatch
    {
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            TextureDetailOptionsSupport.ReplaceConfigRowsField(instructions);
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

    [HarmonyPatch(typeof(Inventory), "FindMainHandBlockingShield")]
    internal static class AllowShieldWithAnyWeaponPatch
    {
        public static bool Prefix(ref KnownObject __result)
        {
            if (!Mod.Settings.AllowShieldWithAnyWeapon)
                return true;

            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory), "FindBlockerForAutoEquip")]
    internal static class AllowWeaponWithShieldPatch
    {
        private const EquipMask WeaponSlot = EquipMask.MeleeWeapon | EquipMask.MissileWeapon | EquipMask.Held | EquipMask.TwoHanded;

        public static bool Prefix(KnownObject weapon, List<KnownObject> wielded, uint ignoreId, ref KnownObject __result)
        {
            if (!Mod.Settings.AllowShieldWithAnyWeapon)
                return true;

            KnownObject ammunition = null;
            for (var i = 0; i < wielded.Count; i++)
            {
                var worn = wielded[i];
                if (worn.Id == ignoreId)
                    continue;
                if ((worn.WieldLocation & WeaponSlot) != 0)
                {
                    __result = worn;
                    return false;
                }
                if ((worn.WieldLocation & EquipMask.MissileAmmo) != 0)
                    ammunition = worn;
            }

            var ammoType = weapon.Weenie.AmmoType ?? AmmoType.None;
            if (ammunition != null && ammoType != AmmoType.None && (ammunition.Weenie.AmmoType ?? AmmoType.None) != ammoType)
                __result = ammunition;
            else
                __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AutoEquipAsync))]
    internal static class AllowTrinketSwitchingPatch
    {
        private static readonly FieldInfo ObjectsField = AccessTools.Field(typeof(Inventory), "objects");

        public static void Prefix(Inventory __instance, uint itemId, ref EquipMask? targetSlot)
        {
            if (!Mod.Settings.AllowTrinketSwitching || targetSlot.HasValue || __instance == null)
                return;

            var objects = (ObjectTable)ObjectsField?.GetValue(__instance);
            if (objects != null && objects.TryGet(itemId, out var item)
                && ((item.Weenie.ValidLocations ?? EquipMask.None) & EquipMask.TrinketOne) != 0)
                targetSlot = EquipMask.TrinketOne;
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
        private static readonly FieldInfo HudField = AccessTools.Field(typeof(LiveSessionController), "hud");
        private static readonly FieldInfo LastQueriedManaField = AccessTools.Field(typeof(LiveSessionController), "lastQueriedManaTargetId");

        public static void Postfix(LiveSessionController __instance, uint objectId)
        {
            if (!Mod.Settings.QueryItemManaOnOverworldTargets || __instance == null || objectId == 0)
                return;

            var hud = (HudController)HudField?.GetValue(__instance);
            var client = (GameClient)ClientField?.GetValue(__instance);
            if (hud == null || client == null || hud.TargetHasHealthBar)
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
