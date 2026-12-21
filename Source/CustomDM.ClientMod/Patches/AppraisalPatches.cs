using System;
using System.Collections.Generic;
using System.Globalization;

using HarmonyLib;

using ACE.Entity.Enum;

using Mag_ACClient.UI;

namespace CustomDM.ClientMod.Patches
{
    [HarmonyPatch(typeof(ItemAppraisalFormatter), nameof(ItemAppraisalFormatter.FormatSkillName))]
    internal static class FormatSkillNamePatch
    {
        public static void Postfix(int skillId, string datName, ref string __result)
        {
            if (skillId == ItemAppraisalFormatter.VoidMagicSkillId && string.IsNullOrEmpty(datName) && Mod.Settings.AnyMagicSkillName)
                __result = "any Magic";
            else if (Mod.Settings.VoidMagicToAny && string.Equals(datName, "Void Magic", StringComparison.Ordinal))
                __result = "Any";
        }
    }

    [HarmonyPatch(typeof(ItemAppraisalFormatter), nameof(ItemAppraisalFormatter.FormatHousePurchaseConfirmation))]
    internal static class HousePurchaseConfirmationPatch
    {
        public static void Postfix(ref string __result)
        {
            if (Mod.Settings.RemoveHouseRepurchaseWarning)
                __result = "Are you sure you want to buy this house?";
        }
    }

    [HarmonyPatch(typeof(ItemAppraisalFormatter), nameof(ItemAppraisalFormatter.FormatPklPortalMessage))]
    internal static class PklPortalMessagePatch
    {
        public static void Postfix(bool interaction, ref string __result)
        {
            if (Mod.Settings.PklToHardcoreKillerText)
                __result = interaction
                    ? "Hardcore Killers may not interact with that portal!"
                    : "Hardcore Killers may not use this portal.";
        }
    }

    [HarmonyPatch(typeof(ItemAppraisalFormatter), nameof(ItemAppraisalFormatter.FormatPklCommandMessage))]
    internal static class PklCommandMessagePatch
    {
        public static void Postfix(ref string __result)
        {
            if (Mod.Settings.PklToHardcoreKillerText)
                __result = "Only Hardcore Killer characters may use this command!";
        }
    }

    [HarmonyPatch(typeof(ItemAppraisalFormatter), nameof(ItemAppraisalFormatter.FormatSkillFormula))]
    internal static class SkillFormulaTextPatch
    {
        public static void Postfix(ref string __result)
        {
            if (Mod.Settings.HideClientSkillFormula)
                __result = string.Empty;
        }
    }

    [HarmonyPatch(typeof(ItemAppraisalFormatter), nameof(ItemAppraisalFormatter.Format))]
    internal static class AppraisalFormatPatch
    {
        public static void Postfix(AppraisalData data, List<AppraisalLine> __result)
        {
            if (data == null || __result == null)
                return;

            var s = Mod.Settings;
            for (var i = __result.Count - 1; i >= 0; i--)
            {
                var line = __result[i];
                var text = line.Text;

                if (s.HideUnenchantableLegend && text == "* = Unenchantable")
                {
                    __result.RemoveAt(i);
                    continue;
                }

                if (s.UnknownBurdenQuestionMarks && text == "Burden: Unknown")
                    text = "Burden: ???";
                else if (data.IsShield && text.StartsWith("Shield Level:", StringComparison.Ordinal))
                {
                    if (s.ShieldLevelCoversFront)
                        text = "Covers Front";
                    else if (s.HideBaseShieldLevel)
                    {
                        __result.RemoveAt(i);
                        continue;
                    }
                }
                else if (s.WholeIntegerWeaponDamage && data.MaxDamage.HasValue && data.MaxDamage.Value > 0 && text.StartsWith("Damage: ", StringComparison.Ordinal))
                {
                    var max = (double)data.MaxDamage.Value;
                    var min = max * (1.0 - Math.Clamp(data.DamageVariance ?? 0.0, 0.0, 1.0));
                    var minStr = Math.Round(min, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
                    var maxStr = Math.Round(max, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
                    var parenIdx = text.IndexOf(" (", StringComparison.Ordinal);
                    var suffix = parenIdx >= 0 ? text.Substring(parenIdx) : string.Empty;
                    text = $"Damage: {minStr} - {maxStr}{suffix}";
                }
                else if (s.PklToHardcoreKillerText && text == "Player Killer Lite")
                    text = "Player Killer";
                else if (text.StartsWith("Properties: ", StringComparison.Ordinal))
                {
                    if (s.StripDefenseImbuePlusOne)
                    {
                        text = text.Replace("+1 Magic Defense", "Magic Defense", StringComparison.Ordinal)
                            .Replace("+1 Missile Defense", "Missile Defense", StringComparison.Ordinal)
                            .Replace("+1 Melee Defense", "Melee Defense", StringComparison.Ordinal);
                    }
                    if (s.NetherToResistanceRending)
                        text = text.Replace("Nether Rending", "Resistance Rending", StringComparison.Ordinal);
                    if (s.ShowShieldCleavingProperty && data.HasIgnoreShield && !text.Contains("Shield Cleaving", StringComparison.Ordinal))
                        text += ", Shield Cleaving";
                    if (s.ShortAllResistanceCleaving && (data.ResistanceCleaving & ItemAppraisalFormatter.AllPhysicalAndElementalDamage) == ItemAppraisalFormatter.AllPhysicalAndElementalDamage)
                    {
                        var rcIdx = text.IndexOf("Resistance Cleaving: ", StringComparison.Ordinal);
                        if (rcIdx >= 0)
                        {
                            var endIdx = text.IndexOf(", ", rcIdx, StringComparison.Ordinal);
                            text = endIdx >= 0
                                ? text.Substring(0, rcIdx) + "Resistance Cleaving" + text.Substring(endIdx)
                                : text.Substring(0, rcIdx) + "Resistance Cleaving";
                        }
                    }
                }

                if (!ReferenceEquals(text, line.Text))
                    __result[i] = new AppraisalLine(text, line.Tone);
            }

            if (s.ShowShieldCleavingProperty && data.HasIgnoreShield && !HasPropertiesLine(__result))
                __result.Add(new AppraisalLine("Properties: Shield Cleaving"));
        }

        private static bool HasPropertiesLine(List<AppraisalLine> lines)
        {
            for (var i = 0; i < lines.Count; i++)
                if (lines[i].Text.StartsWith("Properties: ", StringComparison.Ordinal))
                    return true;
            return false;
        }
    }
}
