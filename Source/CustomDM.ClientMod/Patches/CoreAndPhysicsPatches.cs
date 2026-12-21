using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

using HarmonyLib;

using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Networking.Common.Messages;
using ACE.Networking.Common.Messages.GameMessages;
using ACE.Networking.Common.Messages.Structures;
using ACE.Physics.Client;
using ACE.Physics.Common;

using DatFrame = ACE.DatLoader.Entity.Frame;

using Mag_ACClient;
using Mag_ACClient.Assets;
using Mag_ACClient.Core.Networking;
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
        public static void Prefix(ref float scale)
        {
            var div = Mod.Settings.JumpHeightDivisor;
            if (div > 0f && MathF.Abs(div - 1f) > 1e-6f)
                scale = scale <= 0f ? div : scale * div;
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

    /// <summary>
    /// Shared 10-update nlerp pose crossfade table matching ACE.ClientPatcher (0.70 down to 0.07 old-pose weight).
    /// </summary>
    internal static class PartCrossfadeTable
    {
        private const int CrossfadeUpdates = 10;
        private const float WeightPerUpdate = 0.07f;

        private sealed class CrossfadeState
        {
            public DatFrame[] OldFrames;
            public int Remaining;
        }

        private static readonly ConditionalWeakTable<Sequence, CrossfadeState> Active = new ConditionalWeakTable<Sequence, CrossfadeState>();

        [ThreadStatic]
        private static bool suppressBlend;

        public static void Register(PartArray partArray, AnimationFrame oldFrame = null)
        {
            var seq = partArray?.Sequence;
            if (seq == null)
                return;

            if (oldFrame == null)
            {
                suppressBlend = true;
                try
                {
                    oldFrame = seq.GetCurrAnimFrame();
                }
                finally
                {
                    suppressBlend = false;
                }
            }

            if (oldFrame?.Frames == null || oldFrame.Frames.Count == 0)
                return;

            var snapshot = new DatFrame[oldFrame.Frames.Count];
            for (var i = 0; i < snapshot.Length; i++)
            {
                var f = oldFrame.Frames[i];
                snapshot[i] = new DatFrame(f.Origin, f.Orientation);
            }

            if (!Active.TryGetValue(seq, out var state))
            {
                state = new CrossfadeState();
                Active.Add(seq, state);
            }

            state.OldFrames = snapshot;
            state.Remaining = CrossfadeUpdates;
        }

        public static void Advance(Sequence seq)
        {
            if (seq == null || !Active.TryGetValue(seq, out var state) || state.Remaining <= 0)
                return;

            state.Remaining--;
            if (state.Remaining <= 0)
                Active.Remove(seq);
        }

        public static AnimationFrame TryBlend(Sequence seq, AnimationFrame current)
        {
            if (suppressBlend || seq == null || current?.Frames == null || !Active.TryGetValue(seq, out var state) || state.Remaining <= 0)
                return current;

            var oldFrames = state.OldFrames;
            var count = current.Frames.Count;
            if (oldFrames == null || oldFrames.Length != count)
                return current;

            var oldWeight = state.Remaining * WeightPerUpdate;
            // Fresh AnimationFrame per blend so PrevAnimFrame and StaticAnimFrame stay distinct across threads.
            var blended = new AnimationFrame { Hooks = current.Hooks };
            for (var i = 0; i < count; i++)
            {
                var cur = current.Frames[i];
                var old = oldFrames[i];
                blended.Frames.Add(new DatFrame(
                    Vector3.Lerp(cur.Origin, old.Origin, oldWeight),
                    Quaternion.Normalize(Quaternion.Lerp(cur.Orientation, old.Orientation, oldWeight))));
            }

            return blended;
        }
    }

    [HarmonyPatch(typeof(PartArray), nameof(PartArray.Update))]
    internal static class PartArrayCrossfadeTickPatch
    {
        public static void Postfix(PartArray __instance)
        {
            if (Mod.Settings.EnableCustomMovementPatches && __instance != null)
                PartCrossfadeTable.Advance(__instance.Sequence);
        }
    }

    [HarmonyPatch(typeof(Sequence), nameof(Sequence.GetCurrAnimFrame))]
    internal static class SequenceCrossfadeBlendPatch
    {
        public static void Postfix(Sequence __instance, ref AnimationFrame __result)
        {
            if (Mod.Settings.EnableCustomMovementPatches && __result != null)
                __result = PartCrossfadeTable.TryBlend(__instance, __result);
        }
    }

    /// <summary>
    /// Reads custom MotionFlags bits 0x4 (AnimationBreak, wire 0x400) and 0x8 (SpeedUpdate, wire 0x800) from raw movement packets.
    /// </summary>
    [HarmonyPatch]
    internal static class CharacterWorldMotionFlagsPatch
    {
        private const byte FlagAnimationBreak = 0x04;
        private const byte FlagSpeedUpdate = 0x08;

        private static readonly Action<MoveToManager> BeginMoveForwardDelegate =
            AccessTools.MethodDelegate<Action<MoveToManager>>(AccessTools.Method(typeof(MoveToManager), "BeginMoveForward"));

        [ThreadStatic]
        private static byte currentMotionFlags;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod() =>
            AccessTools.Method("Mag_ACClient.Core.Movement.CharacterWorld:Dispatch", new[] { typeof(ArrivedMessage), typeof(double) });

        public static void Prefix(ArrivedMessage message)
        {
            currentMotionFlags = 0;
            if (!Mod.Settings.EnableCustomMovementPatches)
                return;

            var span = message.Data;
            switch ((GameMessageOpcode)message.Opcode)
            {
                case GameMessageOpcode.Motion:
                    if (span.Length >= 18)
                        currentMotionFlags = span[17];
                    break;

                case GameMessageOpcode.PositionAndMovement:
                    if (span.Length > 4)
                    {
                        var reader = new MessageReader(span.Slice(4));
                        if (GameMessageUpdatePosition.TryRead(ref reader, out _))
                        {
                            reader.ReadUInt16();
                            reader.ReadUInt16();
                            reader.ReadByte();
                            reader.Align();
                            reader.ReadByte();
                            var flags = reader.ReadByte();
                            if (!reader.Failed)
                                currentMotionFlags = flags;
                        }
                    }
                    break;
            }
        }

        public static void Finalizer()
        {
            currentMotionFlags = 0;
        }

        public static byte ConsumeFlags()
        {
            var flags = currentMotionFlags;
            currentMotionFlags = 0;
            return flags;
        }

        public static bool HasAnimationBreak(byte flags) => (flags & FlagAnimationBreak) != 0;
        public static bool HasSpeedUpdate(byte flags) => (flags & FlagSpeedUpdate) != 0;

        public static void InvokeBeginMoveForward(MoveToManager mtm) =>
            BeginMoveForwardDelegate?.Invoke(mtm);
    }

    [HarmonyPatch]
    internal static class MotionConversionCustomFlagsPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod() =>
            AccessTools.Method("Mag_ACClient.Core.Movement.MotionConversion:Apply");

        public static bool Prefix(PhysicsObj body, in MovementData movement)
        {
            var flags = CharacterWorldMotionFlagsPatch.ConsumeFlags();
            if (!Mod.Settings.EnableCustomMovementPatches || body == null || flags == 0)
                return true;

            if (CharacterWorldMotionFlagsPatch.HasAnimationBreak(flags))
                body.RemoveLinkAnimations();

            if (CharacterWorldMotionFlagsPatch.HasSpeedUpdate(flags)
                && (movement.Type == MovementType.MoveToObject || movement.Type == MovementType.MoveToPosition))
            {
                var mm = body.MovementManager;
                var mtm = mm?.MoveToManager;
                if (mtm != null
                    && mtm.MovementType == movement.Type
                    && (mtm.CurrentCommand == (uint)MotionCommand.WalkForward || mtm.CurrentCommand == (uint)MotionCommand.RunForward))
                {
                    mm.MotionInterpreter.MyRunRate = movement.RunRate;
                    mtm.MovementParams.Flags = movement.Parameters;
                    mtm.MovementParams.Speed = movement.Speed;
                    mtm.MovementParams.WalkRunThreshold = movement.WalkRunThreshold;
                    mtm.MovementParams.DistanceToObject = movement.DistanceToObject;
                    mtm.MovementParams.MinDistance = movement.MinDistance;
                    mtm.MovementParams.FailDistance = movement.FailDistance;
                    mtm.MovementParams.DesiredHeading = movement.DesiredHeading;

                    if (movement.Type == MovementType.MoveToPosition)
                    {
                        var targetPos = new WorldPosition(movement.TargetCell, movement.TargetOrigin, WorldFrame.Identity.Orientation);
                        mtm.CurrentTargetPosition = targetPos;
                        mtm.SoughtPosition = targetPos;
                    }

                    PartCrossfadeTable.Register(body.PartArray);
                    CharacterWorldMotionFlagsPatch.InvokeBeginMoveForward(mtm);
                    return false;
                }
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(MoveToManager), nameof(MoveToManager.MoveToPosition))]
    internal static class MoveToPositionFlagsPatch
    {
        public static void Prefix(MoveToManager __instance, in MovementParameters movementParams)
        {
            if (Mod.Settings.EnableCustomMovementPatches && __instance != null)
                __instance.MovementParams.Flags = movementParams.Flags;
        }
    }

    [HarmonyPatch(typeof(StickyManager), nameof(StickyManager.StickTo))]
    internal static class StickyClearInterpolationPatch
    {
        public static void Postfix(StickyManager __instance)
        {
            if (Mod.Settings.EnableCustomMovementPatches)
                __instance?.PhysicsObj?.StopInterpolating();
        }
    }

    [HarmonyPatch(typeof(PhysicsObj), nameof(PhysicsObj.SetInitialFrame))]
    internal static class FailedTransitionClearSlidingPatch
    {
        public static void Prefix(PhysicsObj __instance)
        {
            if (Mod.Settings.EnableCustomMovementPatches && __instance != null)
                __instance.TransientState &= ~TransientStateFlags.Sliding;
        }
    }

    [HarmonyPatch(typeof(MoveToManager), "HandleMoveToPosition")]
    internal static class ChaseArrivalAnimationBreakPatch
    {
        public static void Prefix(MoveToManager __instance, out (bool WasChaseMoving, AnimationFrame OldFrame) __state)
        {
            if (Mod.Settings.EnableCustomMovementPatches
                && __instance != null
                && __instance.MovementType == MovementType.MoveToObject
                && __instance.CurrentCommand != 0
                && !__instance.PhysicsObj.IsPlayer)
            {
                __state = (true, __instance.PhysicsObj.PartArray?.Sequence?.GetCurrAnimFrame());
                return;
            }

            __state = default;
        }

        public static void Postfix(MoveToManager __instance, (bool WasChaseMoving, AnimationFrame OldFrame) __state)
        {
            if (!__state.WasChaseMoving || __instance == null || __instance.CurrentCommand != 0)
                return;

            PartCrossfadeTable.Register(__instance.PhysicsObj.PartArray, __state.OldFrame);
            __instance.PhysicsObj.RemoveLinkAnimations();
        }
    }

    [HarmonyPatch(typeof(InterpolationManager), nameof(InterpolationManager.AdjustOffset))]
    internal static class InterpolationKeepHeadingPatch
    {
        public static void Prefix(in WorldFrame frame, out Quaternion __state)
        {
            __state = frame.Orientation;
        }

        public static void Postfix(InterpolationManager __instance, ref WorldFrame frame, Quaternion __state)
        {
            if (Mod.Settings.EnableCustomMovementPatches && __instance != null && __instance.KeepHeading)
                frame.Orientation = __state;
        }
    }

    [HarmonyPatch(typeof(TargetManager), nameof(TargetManager.HandleTargetting))]
    internal static class TargetManagerNoThrottlePatch
    {
        public static void Prefix(TargetManager __instance)
        {
            if (Mod.Settings.EnableCustomMovementPatches
                && __instance != null
                && __instance.VoyeurTable != null
                && __instance.VoyeurTable.Count > 0)
                __instance.LastUpdateTime = __instance.PhysicsObj.World.CurrentTime - 1.0;
        }
    }

    [HarmonyPatch(typeof(CommandInterpreter), nameof(CommandInterpreter.SetHoldRun))]
    internal static class SetHoldRunSyncPatch
    {
        public static void Prefix(CommandInterpreter __instance, out HoldKey __state)
        {
            __state = __instance?.Player?.GetMotionInterp()?.RawState.CurrentHoldKey ?? HoldKey.Invalid;
        }

        public static void Postfix(CommandInterpreter __instance, HoldKey __state)
        {
            if (!Mod.Settings.EnableCustomMovementPatches || __instance?.Player == null)
                return;

            if (__instance.AutonomyLevel == 0 || __instance.ControlledByServer)
                return;

            var minterp = __instance.Player.GetMotionInterp();
            if (minterp != null && minterp.RawState.CurrentHoldKey != __state && !minterp.IsStandingStill())
                __instance.SendMovementEvent();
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
            if (!Mod.Settings.EnableCustomMovementPatches)
                return;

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
                CharacterWorldMotionFlagsPatch.InvokeBeginMoveForward(mtm);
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
            if (formula == null)
                return new List<uint>();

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
