using System;
using System.Collections.Concurrent;
using System.Numerics;

using ACE.Common;
using ACE.DatLoader;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Network.Structure;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using ACE.Server.Physics.Extensions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Physics
{
    /// <summary>
    /// Infers the walk/run toggle that retail clients don't report while moving, for rulesets other than CustomDM.
    /// </summary>
    public class RunWalkInference
    {
        public const double MinRunWalkInferenceInterval = 0.25;
        public const double MaxRunWalkInferenceInterval = 2.5;
        public const float MinRunWalkSpeedSeparation = 0.45f;
        public const float SinglePacketSpeedSeparation = 1.25f;
        public const float MaxRunWalkTurnRadians = 2.60f;
        public const float MinRunWalkDirectionCos = 0.85f;
        public const float WalkObstacleMinProbeDistance = 0.55f;
        public const float WalkObstacleProbeClearance = 0.20f;
        public const float WalkObstacleProbeMinProgressRatio = 0.80f;

        private static readonly ConcurrentDictionary<(uint TableId, uint Style, uint Motion, byte Kind), Vector2> MotionVelocityCache =
            new ConcurrentDictionary<(uint TableId, uint Style, uint Motion, byte Kind), Vector2>();

        private readonly PlayerMovementValidator validator;

        private bool hasRunWalkAnchor;
        private ACE.Entity.Position runWalkAnchorPos;
        private double runWalkAnchorTime;
        private double runWalkAnchorPhysicsTime;
        private Physics.Common.Position lastSimulatedPhysPos;
        private double lastControlChangeTime;
        private double lastRunRateChangeTime;
        private float lastInferenceRunRate;
        private int narrowGapToggleVotes;

        public RunWalkInference(PlayerMovementValidator validator)
        {
            this.validator = validator;
        }

        public void OnControlChanged(double now)
        {
            lastControlChangeTime = now;
            Reset();
        }

        public void OnRunRateChanged(double now)
        {
            lastRunRateChangeTime = now;
            narrowGapToggleVotes = 0;
        }

        public void Reset()
        {
            hasRunWalkAnchor = false;
            runWalkAnchorPos = null;
            lastSimulatedPhysPos = null;
            narrowGapToggleVotes = 0;
        }

        public void RecordPreSnapSimulatedPosition(PhysicsObj physObj)
        {
            lastSimulatedPhysPos = physObj?.Position != null ? new Physics.Common.Position(physObj.Position) : null;
        }

        private void SeedRunWalkAnchor(ACE.Entity.Position position, double now, bool preserveVotes = false)
        {
            hasRunWalkAnchor = true;
            runWalkAnchorPos = new ACE.Entity.Position(position);
            runWalkAnchorTime = now;
            runWalkAnchorPhysicsTime = PhysicsTimer.CurrentTime;
            if (!preserveVotes)
                narrowGapToggleVotes = 0;
        }

        public void ProcessStationarySample(
            Player player,
            ACE.Entity.Position newPosition,
            double now,
            bool clientContact,
            bool isAutonomousPosition)
        {
            if (ConfigManager.Config.Server.WorldRuleset == Ruleset.CustomDM)
                return;

            if (now < lastControlChangeTime)
                return;

            if (!IsCleanGroundedLocomotion(player, clientContact, SupportKind.Walkable, now))
            {
                Reset();
                return;
            }

            // A 0-distance MoveToState when starting movement from rest seeds the initial anchor; a 0-distance AutoPos means pinned against an obstacle.
            if (!isAutonomousPosition || !hasRunWalkAnchor)
                SeedRunWalkAnchor(newPosition, now);
            else
            {
                runWalkAnchorTime = now;
                runWalkAnchorPhysicsTime = PhysicsTimer.CurrentTime;
                narrowGapToggleVotes = 0;
            }
        }

        /// <summary>
        /// Retail acclient omits 0xF61C MoveToState when Shift (ToggleRunWalk) or Caps Lock (ToggleRun_PlayerOption)
        /// flips CurrentHoldKey while moving. Infers the toggle from accepted 0xF753 AutonomousPosition intervals
        /// using stance-exact MotionTable 2D velocities and obstacle/turn guards.
        /// </summary>
        public bool ProcessAcceptedSample(
            Player player,
            ObjCell requestCell,
            ACE.Entity.Position newPosition,
            double now,
            bool clientContact,
            SupportKind supportKind,
            bool isAutonomousPosition)
        {
            // CustomDM clients send 0xF61C MoveToState directly when Shift or Caps Lock flips CurrentHoldKey.
            if (ConfigManager.Config.Server.WorldRuleset == Ruleset.CustomDM)
                return false;

            var currentRunRate = player.GetRunRate();
            if (lastInferenceRunRate > 0.0f && MathF.Abs(currentRunRate - lastInferenceRunRate) > 0.02f)
            {
                lastRunRateChangeTime = now;
                narrowGapToggleVotes = 0;
            }
            lastInferenceRunRate = currentRunRate;

            if (!IsCleanGroundedLocomotion(player, clientContact, supportKind, now))
            {
                Reset();
                return false;
            }

            if (now < lastControlChangeTime)
                return false;

            if (!isAutonomousPosition || !hasRunWalkAnchor || runWalkAnchorPos == null || PhysicsObj.GetBlockDist(runWalkAnchorPos.Cell, newPosition.Cell) > 1)
            {
                SeedRunWalkAnchor(newPosition, now);
                return false;
            }

            var dt = now - runWalkAnchorTime;
            if (dt < MinRunWalkInferenceInterval)
                return false;

            if (dt > MaxRunWalkInferenceInterval)
            {
                SeedRunWalkAnchor(newPosition, now);
                return false;
            }

            var physObj = player.PhysicsObj;
            var minterp = physObj.get_minterp();
            var anchorPhys = runWalkAnchorPos.PhysPosition();
            var newPhys = newPosition.PhysPosition();
            var offset = anchorPhys.GetOffset(newPhys);
            var horizDist = (float)offset.Length2D();

            if (MathF.Abs(offset.Z) > horizDist * PlayerMovementValidator.WalkableSlopeMaxTan + physObj.GetStepUpHeight() + 0.15f)
            {
                SeedRunWalkAnchor(newPosition, now);
                return false;
            }

            var vWalk = ComputeExpectedLocalGroundVelocity(player.MotionTableId, minterp.RawState, currentRunRate, physObj.Scale, HoldKey.None);
            var vRun = ComputeExpectedLocalGroundVelocity(player.MotionTableId, minterp.RawState, currentRunRate, physObj.Scale, HoldKey.Run);

            var angle0 = GetHeadingAngleRadians(runWalkAnchorPos.Rotation);
            var angle1 = GetHeadingAngleRadians(newPosition.Rotation);
            var deltaYaw = MathF.IEEERemainder(angle1 - angle0, 2.0f * MathF.PI);
            var absYaw = MathF.Abs(deltaYaw);
            var chordFactor = absYaw > 0.02f ? MathF.Sin(0.5f * absYaw) / (0.5f * absYaw) : 1.0f;

            var expWalkVel = vWalk * chordFactor;
            var expRunVel = vRun * chordFactor;
            var walkSpeed = expWalkVel.Length();
            var runSpeed = expRunVel.Length();
            var speedGap = runSpeed - walkSpeed;

            if (walkSpeed < 0.1f || speedGap < MinRunWalkSpeedSeparation)
            {
                SeedRunWalkAnchor(newPosition, now);
                return false;
            }

            var midAngle = angle0 + 0.5f * deltaYaw;
            var midFwd = new Vector2(MathF.Sin(midAngle), MathF.Cos(midAngle));
            var midRight = new Vector2(midFwd.Y, -midFwd.X);

            var worldVel = new Vector2(offset.X, offset.Y) / (float)dt;
            var obsLocalVel = new Vector2(Vector2.Dot(worldVel, midRight), Vector2.Dot(worldVel, midFwd));
            var obsSpeed = obsLocalVel.Length();

            var isRunning = player.CheckIsRunning();
            var inRunRateGrace = (lastRunRateChangeTime > 0.0 && now - lastRunRateChangeTime < PlayerMovementValidator.RunRateGraceSeconds) ||
                                 validator.IsRunRateDropping(now);
            var midpoint = 0.5f * (walkSpeed + runSpeed);
            var hysteresis = Math.Max(0.18f, 0.12f * speedGap);
            var wantToggle = false;

            if (isRunning)
            {
                if (!inRunRateGrace && absYaw <= MaxRunWalkTurnRadians && obsSpeed >= 0.65f * walkSpeed && obsSpeed <= midpoint - hysteresis)
                {
                    var simElapsed = PhysicsTimer.CurrentTime - runWalkAnchorPhysicsTime;
                    var simUnobstructed = true;
                    if (lastSimulatedPhysPos != null && simElapsed >= 0.80 * dt)
                    {
                        var simOffset = anchorPhys.GetOffset(lastSimulatedPhysPos);
                        var simHorizSpeed = (float)simOffset.Length2D() / (float)simElapsed;
                        simUnobstructed = simHorizSpeed >= 0.78f * runSpeed;
                    }

                    var dirCos = Vector2.Dot(obsLocalVel, expWalkVel) / (obsSpeed * walkSpeed);
                    if (simUnobstructed && dirCos >= MinRunWalkDirectionCos)
                    {
                        var expWorldVec = midRight * expWalkVel.X + midFwd * expWalkVel.Y;
                        var expWorldDir = Vector2.Normalize(expWorldVec);
                        if (!IsBlockedAheadInDirection(physObj, requestCell, newPhys, expWorldDir))
                            wantToggle = true;
                    }
                }
            }
            else
            {
                if (obsSpeed >= midpoint + hysteresis && obsSpeed <= 1.35f * runSpeed && obsSpeed > PhysicsGlobals.EPSILON)
                {
                    var dirCos = Vector2.Dot(obsLocalVel, expRunVel) / (obsSpeed * runSpeed);
                    if (dirCos >= MinRunWalkDirectionCos)
                        wantToggle = true;
                }
            }

            SeedRunWalkAnchor(newPosition, now, preserveVotes: true);

            if (!wantToggle)
            {
                narrowGapToggleVotes = 0;
                return false;
            }

            if (speedGap < SinglePacketSpeedSeparation)
            {
                narrowGapToggleVotes++;
                if (narrowGapToggleVotes < 2)
                    return false;
            }

            narrowGapToggleVotes = 0;
            return ApplyInferredRunWalkState(player, !isRunning);
        }

        private bool IsCleanGroundedLocomotion(Player player, bool clientContact, SupportKind supportKind, double now)
        {
            if (player.Teleporting || player.PKLogout || player.IsDead)
                return false;

            if (validator.IsAirborne || !clientContact || supportKind != SupportKind.Walkable)
                return false;

            if (player.IsJumping || player.IsMoving || player.IsPlayerMovingTo || player.IsPlayerMovingTo2)
                return false;

            if (player.MagicState != null && player.MagicState.IsCasting)
                return false;

            if (validator.IsChargingOrSticky(now))
                return false;

            var physObj = player.PhysicsObj;
            if (physObj == null || physObj.TransientState.HasFlag(TransientStateFlags.Sliding))
                return false;

            var sticky = physObj.PositionManager?.StickyManager;
            if (sticky != null && sticky.TargetID != 0)
                return false;

            var minterp = physObj.get_minterp();
            var raw = minterp?.RawState;
            if (raw == null || player.CurrentMoveToState?.RawMotionState == null)
                return false;

            if (raw.Actions != null && raw.Actions.Count > 0)
                return false;

            if (minterp.PendingMotions != null)
                foreach (var node in minterp.PendingMotions)
                    if ((node.Motion & (uint)CommandMask.Action) != 0)
                        return false;

            if (physObj.PartArray?.Sequence != null && !physObj.PartArray.Sequence.is_first_cyclic())
                return false;

            var fwd = raw.ForwardCommand;
            var side = raw.SideStepCommand;
            var hasFwd = fwd == (uint)MotionCommand.WalkForward || fwd == (uint)MotionCommand.WalkBackwards;
            var hasSide = side == (uint)MotionCommand.SideStepRight || side == (uint)MotionCommand.SideStepLeft;

            if (!hasFwd && !hasSide)
                return false;

            if (!hasFwd && fwd != (uint)MotionCommand.Ready && fwd != 0)
                return false;

            return true;
        }

        private static bool ApplyInferredRunWalkState(Player player, bool shouldRun)
        {
            var minterp = player.PhysicsObj?.get_minterp();
            var moveToState = player.CurrentMoveToState;
            if (minterp?.RawState == null || moveToState?.RawMotionState == null)
                return false;

            var targetHoldKey = shouldRun ? HoldKey.Run : HoldKey.None;
            minterp.RawState.CurrentHoldKey = targetHoldKey;

            var netRaw = moveToState.RawMotionState;
            netRaw.CurrentHoldKey = targetHoldKey;
            if (shouldRun)
                netRaw.Flags |= Network.Enum.RawMotionFlags.CurrentHoldKey;
            else
                netRaw.Flags &= ~Network.Enum.RawMotionFlags.CurrentHoldKey;

            if (netRaw.CommandListLength > 0)
            {
                netRaw.Commands?.Clear();
                netRaw.CommandListLength = 0;
            }

            var allowJump = minterp.motion_allows_jump(minterp.InterpretedState.ForwardCommand) == WeenieError.None;
            minterp.apply_raw_movement(true, allowJump);

            if (player.Session?.Network != null && player.PhysicsObj?.ObjMaint != null)
                player.BroadcastMovement(moveToState);
            else
                player.CurrentMovementData = new MovementData(player, moveToState);

            return true;
        }

        private static float GetHeadingAngleRadians(Quaternion orientation)
        {
            var matrix = Matrix4x4.CreateFromQuaternion(orientation);
            return MathF.Atan2(matrix.M21, matrix.M22);
        }

        private static bool IsBlockedAheadInDirection(PhysicsObj physObj, ObjCell startCell, Physics.Common.Position startPos, Vector2 worldDirUnit)
        {
            if (physObj == null || startCell == null)
                return false;

            var livePhysics = PhysicsEngine.Instance != null;
            var startHasFloor = livePhysics &&
                                PlayerMovementValidator.DetermineSupport(physObj, startCell, startPos, null) == SupportKind.Walkable;

            var probe = Transition.MakeTransition();
            if (probe == null)
                return false;

            var probeDist = Math.Max(WalkObstacleMinProbeDistance, physObj.GetWallCollisionRadius() + WalkObstacleProbeClearance);
            var targetPos = new Physics.Common.Position(startPos);
            targetPos.Frame.Origin.X += worldDirUnit.X * probeDist;
            targetPos.Frame.Origin.Y += worldDirUnit.Y * probeDist;

            var objectInfo = physObj.get_object_info(probe, true);
            var state = (objectInfo.State & ~(ObjectInfoState.IgnoreCreatures | ObjectInfoState.EdgeSlide)) |
                        ObjectInfoState.Contact |
                        ObjectInfoState.OnWalkable |
                        ObjectInfoState.PathClipped;

            probe.InitObject(physObj, state);
            if (physObj.PartArray == null || physObj.PartArray.GetNumSphere() == 0)
                probe.InitSphere(1, PhysicsGlobals.DummySphere, 1.0f);
            else
                probe.InitSphere(physObj.PartArray.GetNumSphere(), physObj.PartArray.GetSphere(), physObj.Scale);

            probe.InitPath(startCell, startPos, targetPos);

            bool blocked;
            if (!livePhysics)
            {
                probe.SpherePath.SetCheckPos(targetPos, startCell);
                probe.SpherePath.CacheGlobalSphere(Vector3.Zero);
                probe.SpherePath.CacheGlobalCurrCenter();
                blocked = startCell.FindCollisions(probe) != TransitionState.OK;
            }
            else if (probe.FindValidPosition())
            {
                var moved = startPos.GetOffset(probe.SpherePath.CurPos);
                var forwardProgress = moved.X * worldDirUnit.X + moved.Y * worldDirUnit.Y;
                blocked = forwardProgress < probeDist * WalkObstacleProbeMinProgressRatio;

                if (!blocked && startHasFloor)
                    blocked = PlayerMovementValidator.DetermineSupport(physObj, probe.SpherePath.CurCell ?? startCell, probe.SpherePath.CurPos, probe) != SupportKind.Walkable;
            }
            else
                blocked = true;

            Transition.Release(probe);
            return blocked;
        }

        public static Vector2 ComputeExpectedLocalGroundVelocity(
            uint motionTableId,
            Physics.Animation.RawMotionState rawState,
            float runRate,
            float scale,
            HoldKey candidateHoldKey)
        {
            if (rawState == null)
                return Vector2.Zero;

            var style = rawState.CurrentStyle != 0 ? rawState.CurrentStyle : (uint)MotionCommand.NonCombat;
            var fwdCmd = rawState.ForwardCommand != 0 ? rawState.ForwardCommand : (uint)MotionCommand.Ready;
            var fwdSpeed = rawState.ForwardSpeed != 0.0f ? rawState.ForwardSpeed : 1.0f;
            var fwdHold = rawState.ForwardHoldKey != HoldKey.Invalid ? rawState.ForwardHoldKey : candidateHoldKey;

            if (fwdCmd == (uint)MotionCommand.WalkBackwards)
            {
                fwdCmd = (uint)MotionCommand.WalkForward;
                fwdSpeed *= -MotionInterp.BackwardsFactor;
            }

            if (fwdCmd == (uint)MotionCommand.WalkForward && fwdHold == HoldKey.Run)
            {
                if (fwdSpeed > 0.0f)
                    fwdCmd = (uint)MotionCommand.RunForward;

                fwdSpeed *= runRate;
            }

            var sideCmd = rawState.SideStepCommand;
            var sideSpeed = rawState.SideStepSpeed != 0.0f ? rawState.SideStepSpeed : 1.0f;
            if (sideCmd != 0)
            {
                var sideHold = rawState.SideStepHoldKey != HoldKey.Invalid ? rawState.SideStepHoldKey : candidateHoldKey;
                if (sideCmd == (uint)MotionCommand.SideStepLeft)
                {
                    sideCmd = (uint)MotionCommand.SideStepRight;
                    sideSpeed *= -1.0f;
                }

                sideSpeed *= MotionInterp.SidestepFactor * (MotionInterp.WalkAnimSpeed / MotionInterp.SidestepAnimSpeed);
                if (sideHold == HoldKey.Run)
                    sideSpeed = Math.Clamp(sideSpeed * runRate, -MotionInterp.MaxSidestepAnimRate, MotionInterp.MaxSidestepAnimRate);
            }

            Vector2 localVel;
            if (fwdCmd == (uint)MotionCommand.Ready)
            {
                localVel = sideCmd != 0
                    ? GetMotionBaseVelocity2D(motionTableId, style, sideCmd, isModifier: false) * sideSpeed
                    : Vector2.Zero;
            }
            else
            {
                localVel = GetMotionBaseVelocity2D(motionTableId, style, fwdCmd, isModifier: false) * fwdSpeed;
                if (sideCmd != 0)
                    localVel += GetMotionBaseVelocity2D(motionTableId, style, sideCmd, isModifier: true) * sideSpeed;
            }

            return localVel * Math.Max(0.1f, scale);
        }

        private static Vector2 GetMotionBaseVelocity2D(uint motionTableId, uint style, uint motion, bool isModifier)
        {
            var key = (motionTableId, style, motion & 0xFFFFFF, isModifier ? (byte)1 : (byte)0);
            return MotionVelocityCache.GetOrAdd(key, static k =>
            {
                var mtable = DatManager.PortalDat.ReadFromDat<ACE.DatLoader.FileTypes.MotionTable>(k.TableId);
                if (mtable == null)
                    return Vector2.Zero;

                ACE.DatLoader.Entity.MotionData motionData;
                if (k.Kind == 0)
                {
                    if (!mtable.Cycles.TryGetValue((k.Style << 16) | k.Motion, out motionData))
                        mtable.Cycles.TryGetValue((mtable.DefaultStyle << 16) | k.Motion, out motionData);
                }
                else
                {
                    if (!mtable.Modifiers.TryGetValue((k.Style << 16) | k.Motion, out motionData))
                        mtable.Modifiers.TryGetValue(k.Motion, out motionData);
                }

                return ComputeMotionDataVelocity2D(motionData);
            });
        }

        private static Vector2 ComputeMotionDataVelocity2D(ACE.DatLoader.Entity.MotionData motionData)
        {
            if (motionData == null)
                return Vector2.Zero;

            var vel = new Vector2(motionData.Velocity.X, motionData.Velocity.Y);
            if (motionData.Anims == null || motionData.Anims.Count == 0 || DatManager.PortalDat?.AllFiles == null)
                return vel;

            var totalOffset = Vector2.Zero;
            var totalDuration = 0.0f;
            foreach (var anim in motionData.Anims)
            {
                if (Math.Abs(anim.Framerate) <= PhysicsGlobals.EPSILON || !DatManager.PortalDat.AllFiles.ContainsKey(anim.AnimId))
                    continue;

                var animation = DatManager.PortalDat.ReadFromDat<ACE.DatLoader.FileTypes.Animation>(anim.AnimId);
                if (animation?.PosFrames == null || animation.PosFrames.Count == 0)
                    continue;

                var low = Math.Max(0, anim.LowFrame);
                var high = anim.HighFrame < 0 || anim.HighFrame >= animation.PosFrames.Count
                    ? animation.PosFrames.Count - 1
                    : anim.HighFrame;
                if (high < low)
                    continue;

                var dirSign = anim.Framerate >= 0.0f ? 1.0f : -1.0f;
                for (var i = low; i <= high; i++)
                {
                    var origin = animation.PosFrames[i].Origin;
                    totalOffset.X += dirSign * origin.X;
                    totalOffset.Y += dirSign * origin.Y;
                }

                totalDuration += (high - low + 1) / Math.Abs(anim.Framerate);
            }

            if (totalDuration > PhysicsGlobals.EPSILON)
                vel += totalOffset / totalDuration;

            return vel;
        }
    }
}
