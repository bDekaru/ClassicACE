using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

using HarmonyLib;

using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;
using ACE.Physics.Client;
using ACE.Physics.Common;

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

    [HarmonyPatch(typeof(EncumbranceSystem), nameof(EncumbranceSystem.EncumbranceCapacity))]
    internal static class AceEncumbranceCapacityPatch
    {
        public static void Prefix(ref int strength)
        {
            var bonus = Mod.Settings.EncumbranceStrengthBonus;
            if (bonus != 0)
                strength += bonus;
        }
    }

    [HarmonyPatch(typeof(MovementSystem), nameof(MovementSystem.GetRunRate))]
    internal static class AceRunRatePatch
    {
        public static void Prefix(int runSkill, ref float scaling)
        {
            var div = Mod.Settings.RunRateDivisor;
            if (runSkill != 800 && div > 0f && MathF.Abs(div - 1f) > 1e-6f)
                scaling *= div;
        }
    }

    [HarmonyPatch(typeof(MovementSystem), nameof(MovementSystem.GetJumpHeight))]
    internal static class AceJumpHeightPatch
    {
        public static void Prefix(ref float scaling)
        {
            var div = Mod.Settings.JumpHeightDivisor;
            if (div > 0f && MathF.Abs(div - 1f) > 1e-6f)
                scaling *= div;
        }
    }

    [HarmonyPatch(typeof(CommandInterpreter), nameof(CommandInterpreter.UseTime))]
    internal static class CommandInterpreterLiveRunRatePatch
    {
        private sealed class RateState
        {
            public int LastRateBits;
        }

        private static readonly ConditionalWeakTable<CommandInterpreter, RateState> States = new ConditionalWeakTable<CommandInterpreter, RateState>();
        private static readonly FieldInfo SubstateListField = AccessTools.Field(typeof(CommandInterpreter), "substateList");
        private static readonly FieldInfo TurnListField = AccessTools.Field(typeof(CommandInterpreter), "turnList");
        private static readonly FieldInfo SidestepListField = AccessTools.Field(typeof(CommandInterpreter), "sidestepList");
        private static readonly PropertyInfo IsEmptyProp = SubstateListField?.FieldType.GetProperty("IsEmpty", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo BeginMoveForwardMethod = AccessTools.Method(typeof(MoveToManager), "BeginMoveForward");

        private static bool HasHeldCommand(CommandInterpreter ci)
        {
            if (ci.AutoRun)
                return true;
            if (IsEmptyProp == null)
                return !ci.IsStandingStill();
            return !IsListEmpty(SubstateListField?.GetValue(ci))
                || !IsListEmpty(TurnListField?.GetValue(ci))
                || !IsListEmpty(SidestepListField?.GetValue(ci));
        }

        private static bool IsListEmpty(object list) =>
            list == null || (bool)IsEmptyProp.GetValue(list);

        public static void Prefix(CommandInterpreter __instance)
        {
            var player = __instance?.Player;
            var mm = player?.MovementManager;
            var interp = mm?.MotionInterpreter;
            if (interp == null)
                return;

            var rate = 0f;
            if (interp.WeenieObj == null || !interp.WeenieObj.InqRunRate(ref rate))
                rate = interp.MyRunRate;

            var bits = BitConverter.SingleToInt32Bits(rate);
            if (!States.TryGetValue(__instance, out var state))
            {
                States.Add(__instance, new RateState { LastRateBits = bits });
                return;
            }

            if (state.LastRateBits == bits)
                return;

            state.LastRateBits = bits;

            if (!__instance.ControlledByServer && !player.MotionsPending() && !player.IsMovingTo())
            {
                if (HasHeldCommand(__instance))
                    __instance.ApplyCurrentMovement();
                return;
            }

            var mtm = mm.MoveToManager;
            if (mtm != null
                && (mtm.MovementType == MovementType.MoveToObject || mtm.MovementType == MovementType.MoveToPosition)
                && (mtm.CurrentCommand == (uint)MotionCommand.WalkForward || mtm.CurrentCommand == (uint)MotionCommand.RunForward))
                BeginMoveForwardMethod?.Invoke(mtm, null);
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
