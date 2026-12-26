using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

using HarmonyLib;

using ACE.DatLoader.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Networking.Common.Messages.GameEvents;

using Mag_ACClient;
using Mag_ACClient.Core;
using Mag_ACClient.UI;

namespace CustomDM.ClientMod.Patches
{
    internal static class AppraisalExtensions
    {
        public const DamageType AllPhysicalAndElementalDamage =
            DamageType.Slash | DamageType.Pierce | DamageType.Bludgeon | DamageType.Cold | DamageType.Fire | DamageType.Acid | DamageType.Electric;

        private sealed class IgnoreShieldMarker
        {
        }

        private static readonly IgnoreShieldMarker Present = new IgnoreShieldMarker();
        private static readonly ConditionalWeakTable<AppraisalData, IgnoreShieldMarker> IgnoreShieldItems = new ConditionalWeakTable<AppraisalData, IgnoreShieldMarker>();

        public static void MarkIgnoreShield(AppraisalData data)
        {
            if (data != null)
                IgnoreShieldItems.AddOrUpdate(data, Present);
        }

        public static bool HasIgnoreShield(AppraisalData data) =>
            data != null && IgnoreShieldItems.TryGetValue(data, out _);

        public static string RewriteVoidMagicSkillText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            var replacement = Mod.Settings.AnyMagicSkillName ? "any Magic" : Mod.Settings.VoidMagicToAny ? "Any" : null;
            if (replacement == null)
                return text;

            return text.Replace("VoidMagic", replacement, StringComparison.Ordinal)
                .Replace("Void Magic", replacement, StringComparison.Ordinal);
        }
    }

    [HarmonyPatch(typeof(LiveSessionController), nameof(LiveSessionController.ToAppraisalData))]
    internal static class ToAppraisalDataPatch
    {
        public static void Postfix(GameEventIdentifyObjectResponse appraisal, AppraisalData __result)
        {
            if (__result == null)
                return;

            var s = Mod.Settings;

            if (s.ShowShieldCleavingProperty && appraisal.Floats != null)
                foreach (var entry in appraisal.Floats)
                    if (entry.Property == PropertyFloat.IgnoreShield && entry.Value > 0)
                    {
                        AppraisalExtensions.MarkIgnoreShield(__result);
                        break;
                    }

            if (s.HideUnenchantableLegend)
                __result.CreatureRows.RemoveAll(r => r.Label == "* = Unenchantable");

            if (s.PklToHardcoreKillerText && __result.PkStatusText == "Player Killer Lite")
                __result.PkStatusText = "Player Killer";
        }
    }

    [HarmonyPatch(typeof(FailureMessages), nameof(FailureMessages.TryGet))]
    internal static class PklWeenieErrorPatch
    {
        public static void Postfix(uint code, ref string text)
        {
            if (!Mod.Settings.PklToHardcoreKillerText)
                return;

            if (code == (uint)WeenieError.PKLiteMayNotUsePortal)
                text = "Hardcore Killers may not interact with that portal!";
            else if (code == (uint)WeenieError.OnlyPKLiteMayUseCommand)
                text = "Only Hardcore Killer characters may use this command!";
        }
    }

    [HarmonyPatch(typeof(HudController), "ExecuteSlumlordBuy")]
    internal static class SlumlordBuyConfirmationPatch
    {
        private const string RetailConfirmText = "When you buy a landscape house like this one, you are restricted from buying another for 30 days. Are you sure you want to buy this house?";
        private const string CustomConfirmText = "Are you sure you want to buy this house?";

        private static readonly MethodInfo GetConfirmTextMethod = AccessTools.Method(typeof(SlumlordBuyConfirmationPatch), nameof(GetConfirmText));

        public static string GetConfirmText() =>
            Mod.Settings.RemoveHouseRepurchaseWarning ? CustomConfirmText : RetailConfirmText;

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var inst in instructions)
            {
                if (inst.opcode == OpCodes.Ldstr && Equals(inst.operand, RetailConfirmText))
                {
                    inst.opcode = OpCodes.Call;
                    inst.operand = GetConfirmTextMethod;
                }
                yield return inst;
            }
        }
    }

    [HarmonyPatch(typeof(LiveSessionController), "FormatSkillFormula", typeof(SkillFormula))]
    internal static class LiveSkillFormulaTextPatch
    {
        public static bool Prefix(ref string __result)
        {
            if (!Mod.Settings.HideClientSkillFormula)
                return true;

            __result = string.Empty;
            return false;
        }
    }

    [HarmonyPatch(typeof(CharGenController), "FormatSkillFormula", typeof(SkillFormula))]
    internal static class CharGenSkillFormulaTextPatch
    {
        public static bool Prefix(ref string __result)
        {
            if (!Mod.Settings.HideClientSkillFormula)
                return true;

            __result = string.Empty;
            return false;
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
            var hasIgnoreShield = s.ShowShieldCleavingProperty && AppraisalExtensions.HasIgnoreShield(data);
            var hasPropertiesLine = false;

            for (var i = __result.Count - 1; i >= 0; i--)
            {
                var line = __result[i];
                var text = line.Text;

                if (s.UnknownBurdenQuestionMarks && text == "Burden: Unknown")
                    text = "Burden: ???";
                else if (IsShieldLevel(text) && (s.ShieldLevelCoversFront || s.HideBaseShieldLevel))
                {
                    if (s.ShieldLevelCoversFront && !text.StartsWith("Effective", StringComparison.Ordinal))
                        text = "Covers Front";
                    else
                    {
                        __result.RemoveAt(i);
                        continue;
                    }
                }
                else if (s.WholeIntegerWeaponDamage && data.Appraisal?.Weapon is { } weapon && weapon.Damage > 0 && text.StartsWith("Damage: ", StringComparison.Ordinal))
                {
                    var max = (double)weapon.Damage;
                    var min = max * (1.0 - Math.Clamp(weapon.DamageVariance, 0.0, 1.0));
                    var minStr = Math.Round(min, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
                    var maxStr = Math.Round(max, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
                    var typeIdx = text.IndexOf(", ", StringComparison.Ordinal);
                    var suffix = typeIdx >= 0 ? text.Substring(typeIdx) : string.Empty;
                    text = $"Damage: {minStr} - {maxStr}{suffix}";
                }
                else if (text.StartsWith("Wield requires ", StringComparison.Ordinal) || text.StartsWith("Activation requires ", StringComparison.Ordinal))
                    text = AppraisalExtensions.RewriteVoidMagicSkillText(text);
                else if (s.PklToHardcoreKillerText && text == "Player Killer Lite")
                    text = "Player Killer";
                else if (text.StartsWith("Properties: ", StringComparison.Ordinal))
                {
                    hasPropertiesLine = true;
                    if (s.StripDefenseImbuePlusOne)
                        text = text.Replace("+1 Magic Defense", "Magic Defense", StringComparison.Ordinal)
                            .Replace("+1 Missile Defense", "Missile Defense", StringComparison.Ordinal)
                            .Replace("+1 Melee Defense", "Melee Defense", StringComparison.Ordinal);
                    if (s.NetherToResistanceRending)
                        text = text.Replace("Nether Rending", "Resistance Rending", StringComparison.Ordinal);
                    if (hasIgnoreShield && !text.Contains("Shield Cleaving", StringComparison.Ordinal))
                        text = InsertShieldCleaving(text);
                    if (s.ShortAllResistanceCleaving && (CleavedDamage(data) & AppraisalExtensions.AllPhysicalAndElementalDamage) == AppraisalExtensions.AllPhysicalAndElementalDamage)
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

            if (hasIgnoreShield && !hasPropertiesLine)
                __result.Add(new AppraisalLine("Properties: Shield Cleaving"));
        }

        private static bool IsShieldLevel(string text) =>
            text.StartsWith("Base Shield Level:", StringComparison.Ordinal)
            || text.StartsWith("Effective Shield Level", StringComparison.Ordinal)
            || text.StartsWith("Shield Level:", StringComparison.Ordinal);

        private static DamageType CleavedDamage(AppraisalData data)
        {
            foreach (var entry in data.Appraisal?.Ints ?? [])
                if (entry.Property == PropertyInt.ResistanceModifierType)
                    return (DamageType)entry.Value;
            return DamageType.Undef;
        }

        private static string InsertShieldCleaving(string propertiesLine)
        {
            const string ArmorCleaving = "Armor Cleaving";
            var idx = propertiesLine.IndexOf(ArmorCleaving, StringComparison.Ordinal);
            if (idx >= 0)
            {
                var insertAt = idx + ArmorCleaving.Length;
                return propertiesLine.Substring(0, insertAt) + ", Shield Cleaving" + propertiesLine.Substring(insertAt);
            }
            return propertiesLine + ", Shield Cleaving";
        }
    }
}
