using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;

using HarmonyLib;

using ACE.DatLoader.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;

using Mag_ACClient;
using Mag_ACClient.Core;
using Mag_ACClient.UI;

namespace CustomDM.ClientMod.Patches
{
    internal static class AppraisalExtensions
    {
        public const DamageType AllPhysicalAndElementalDamage =
            DamageType.Slash | DamageType.Pierce | DamageType.Bludgeon | DamageType.Cold | DamageType.Fire | DamageType.Acid | DamageType.Electric;
    }

    // Added right after Armor Cleaving, as the retail property list does, so the client writes the Properties line even when it is the only one.
    [HarmonyPatch]
    internal static class ShieldCleavingPropertyPatch
    {
        private static readonly Type ItemExamineTextType = typeof(ItemAppraisalFormatter).Assembly.GetType("Mag_ACClient.UI.ItemExamineText");
        private static readonly FieldInfo FloatsField = AccessTools.Field(ItemExamineTextType, "floats");
        private static readonly MethodInfo AddMethod = AccessTools.Method(typeof(ShieldCleavingPropertyPatch), nameof(AddShieldCleaving));

        private static MethodBase TargetMethod() => AccessTools.Method(ItemExamineTextType, "SpecialProperties");

        public static void AddShieldCleaving(List<string> properties, Dictionary<PropertyFloat, double> floats)
        {
            if (Mod.Settings.ShowShieldCleavingProperty && floats.ContainsKey(PropertyFloat.IgnoreShield))
                properties.Add("Shield Cleaving");
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var at = code.FindIndex(i => i.opcode == OpCodes.Ldstr && Equals(i.operand, "Armor Cleaving"));
            if (at < 1)
                throw new InvalidOperationException("Armor Cleaving not found in ItemExamineText.SpecialProperties");

            // where the Armor Cleaving test jumps when it fails: the start of the next check
            var branch = code.FindLastIndex(at, i => i.opcode == OpCodes.Brfalse || i.opcode == OpCodes.Brfalse_S);
            var after = branch >= 0 ? code.FindIndex(at, i => i.labels.Contains((Label)code[branch].operand)) : -1;
            if (after < 0)
                throw new InvalidOperationException("End of the Armor Cleaving check not found in ItemExamineText.SpecialProperties");

            var insert = new List<CodeInstruction>
            {
                new CodeInstruction(code[at - 1].opcode, code[at - 1].operand),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, FloatsField),
                new CodeInstruction(OpCodes.Call, AddMethod)
            };
            insert[0].labels.AddRange(code[after].labels);
            code[after].labels.Clear();
            code.InsertRange(after, insert);
            return code;
        }
    }

    // Skill 43 is the server's "highest magic skill" requirement; the dat names it Void Magic or not at all.
    [HarmonyPatch(typeof(AppraisalSystem), nameof(AppraisalSystem.InqSkillName))]
    internal static class AnyMagicSkillNamePatch
    {
        private const int AnyMagicSkill = 43;

        public static void Postfix(int skill, ref string __result)
        {
            if (skill != AnyMagicSkill)
                return;

            if (Mod.Settings.AnyMagicSkillName)
                __result = "any Magic";
            else if (Mod.Settings.VoidMagicToAny)
                __result = "Any";
        }
    }

    [HarmonyPatch(typeof(LiveSessionController), nameof(LiveSessionController.ToAppraisalData))]
    internal static class ToAppraisalDataPatch
    {
        public static void Postfix(AppraisalData __result)
        {
            if (__result == null)
                return;

            var s = Mod.Settings;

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
        private static readonly MethodInfo IsApartmentGetter = AccessTools.PropertyGetter(typeof(HudSlumlordState), nameof(HudSlumlordState.IsApartment));
        private static readonly MethodInfo SkipsConfirmationMethod = AccessTools.Method(typeof(SlumlordBuyConfirmationPatch), nameof(SkipsConfirmation));

        public static string GetConfirmText() =>
            Mod.Settings.RemoveHouseRepurchaseWarning ? CustomConfirmText : RetailConfirmText;

        // Without the 30-day warning every house type, apartments too, asks the same confirmation.
        public static bool SkipsConfirmation(HudSlumlordState slumlord) =>
            !Mod.Settings.RemoveHouseRepurchaseWarning && slumlord.IsApartment;

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool textReplaced = false, apartmentReplaced = false;
            foreach (var inst in instructions)
            {
                if (inst.opcode == OpCodes.Ldstr && Equals(inst.operand, RetailConfirmText))
                {
                    inst.opcode = OpCodes.Call;
                    inst.operand = GetConfirmTextMethod;
                    textReplaced = true;
                }
                else if (inst.Calls(IsApartmentGetter))
                {
                    inst.opcode = OpCodes.Call;
                    inst.operand = SkipsConfirmationMethod;
                    apartmentReplaced = true;
                }
                yield return inst;
            }

            if (!textReplaced || !apartmentReplaced)
                throw new InvalidOperationException("House confirmation text or apartment test not found in HudController.ExecuteSlumlordBuy");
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
                else if (s.WholeIntegerWeaponDamage && data.Appraisal?.Weapon is { } weapon && DamageLabel(text) is { } label)
                {
                    // only the minimum has decimals; the client builds it as (1 - variance) * damage
                    var separator = text.IndexOf(" - ", label.Length, StringComparison.Ordinal);
                    if (separator > 0)
                    {
                        var minimum = (1.0 - weapon.DamageVariance) * (int)weapon.Damage;
                        text = label + Math.Round(minimum).ToString("0", CultureInfo.InvariantCulture) + text.Substring(separator);
                    }
                }
                else if (s.PklToHardcoreKillerText && text == "Player Killer Lite")
                    text = "Player Killer";
                else if (s.PklToHardcoreKillerText && text.Contains(LitePortalLimit, StringComparison.Ordinal))
                    text = text.Replace(LitePortalLimit, "Hardcore Killers may not use this portal.", StringComparison.Ordinal);
                else if (text.StartsWith("Properties: ", StringComparison.Ordinal))
                {
                    if (s.StripDefenseImbuePlusOne)
                        text = text.Replace("+1 Magic Defense", "Magic Defense", StringComparison.Ordinal)
                            .Replace("+1 Missile Defense", "Missile Defense", StringComparison.Ordinal)
                            .Replace("+1 Melee Defense", "Melee Defense", StringComparison.Ordinal);
                    if (s.NetherToResistanceRending)
                        text = text.Replace("Nether Rending", "Resistance Rending", StringComparison.Ordinal);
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
        }

        private const string LitePortalLimit = "Lite Player Killers may not use this portal.";

        private static string DamageLabel(string text) =>
            text.StartsWith("Damage: ", StringComparison.Ordinal) ? "Damage: "
            : text.StartsWith("Damage Bonus: ", StringComparison.Ordinal) ? "Damage Bonus: "
            : null;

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
    }
}
