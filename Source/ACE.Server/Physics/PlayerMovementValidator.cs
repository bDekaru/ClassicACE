using System;
using System.Linq;
using System.Numerics;
using System.Threading;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Network.Sequence;
using ACE.Server.Network.Structure;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using ACE.Server.Physics.Extensions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Physics
{
    public enum SupportKind
    {
        None,
        SteepSlope,
        Walkable
    }

    public enum AirState
    {
        Grounded,
        Falling,
        Jumping
    }

    /// <summary>
    /// The extra sweeps TryAcceptMove falls back on, counted when one of them is what let a move through.
    /// </summary>
    public enum SweepRescue
    {
        CornerSlide,
        LedgeDrop,
        NoStepUp,
        FromLastValid,
        FromLastValidNoStepUp
    }

    public readonly struct MovementStamps
    {
        public readonly ushort Instance;
        public readonly ushort Teleport;
        public readonly ushort ForcePosition;

        public MovementStamps(ushort instance, ushort teleport, ushort forcePosition)
        {
            Instance = instance;
            Teleport = teleport;
            ForcePosition = forcePosition;
        }
    }

    public readonly struct PendingMoveSample
    {
        public readonly ACE.Entity.Position Position;
        public readonly double ReceiveTime;
        public readonly bool Broadcast;
        public readonly bool ClientContact;
        public readonly bool IsAutonomousPosition;

        public PendingMoveSample(ACE.Entity.Position position, double receiveTime, bool broadcast, bool clientContact, bool isAutonomousPosition = false)
        {
            Position = position;
            ReceiveTime = receiveTime;
            Broadcast = broadcast;
            ClientContact = clientContact;
            IsAutonomousPosition = isAutonomousPosition;
        }
    }

    public class PlayerMovementValidator
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const int MaxQueuedSamples = 8;
        public const int MaxSamplesPerTick = 3;

        public const double RunRateGraceSeconds = 2.0;
        public const double ChargeGraceSeconds = 0.5;
        public const double StickyGraceSeconds = 0.6;
        public const double SidestepGraceSeconds = 1.35;
        public const float StraightRunSpeedTolerance = 1.005f;

        public const double MaxJitterCreditSeconds = 3.2;
        public const double IdleCreditCapSeconds = 0.55;
        public const double MaxAllowedTimeDebtSeconds = 0.80;
        public const double RetransmissionBurstMaxGapSeconds = 0.25;
        public const double ReadyDecelGraceSeconds = 1.50;
        public const float MaxStationaryReadyDrift = 0.65f;

        public const double NormalSingleStepMaxSeconds = 1.35;
        public const double HitchSingleStepMaxSeconds = 2.05;
        public const double HitchElapsedThresholdSeconds = 1.75;
        public const double MaxAirborneStepSeconds = 8.0;
        public const float SingleStepStrideMargin = 0.65f;
        public const float MaxDownhillSlideSpeed = 35.0f;
        public const double PostLandingSlideSeconds = 2.0;

        public const float TransitionAcceptEpsilon = 0.06f;
        public const float MinSlideProgress = 0.02f;
        public const float SupportProbeDepth = 0.45f;
        public const float DoorPlaneExemptionRadius = 0.85f;
        public const float WalkableSlopeMaxTan = 1.15f;

        public const float JumpApexMargin = 0.40f;
        public const float LedgeAirMargin = 0.35f;
        public const double AirHoverGraceSeconds = 1.25;
        // Without a jump the fall starts at once, so a level float is flagged much sooner (about 1 m of drop by 0.45 s).
        public const double AirFallHoverGraceSeconds = 0.20;
        public const double AirFallHoverSampleInterval = 0.30;
        public const double AirHoverSampleInterval = 0.45;
        public const float AirMinDescentPerInterval = 0.15f;
        // Honest air samples report no ground contact; a cheat that floats the character keeps claiming it.
        public const double ContactClaimGraceSeconds = 0.20;
        public const float ContactClaimGroundDepth = 3.0f;

        // A grounded move longer than this is probed along its path for open air, which one long sample could otherwise cross without a jump.
        public const float PathGapMinMoveMeters = 1.5f;
        public const float PathGapProbeSpacing = 0.75f;
        public const float PathGapProbeDepth = 1.5f;
        public const float PathGapMaxMeters = 1.5f;

        public const float JumpVelocityClampTolerance = 0.05f;
        public const float JumpVelocityForceSyncThreshold = 0.15f;

        public const double LogCooldownSeconds = 4.0;

        private static readonly long[] sweepRescues = new long[Enum.GetValues<SweepRescue>().Length];
        private static long sweepCount;
        private static long sweepFailures;

        private readonly object queueLock = new object();
        private readonly PendingMoveSample[] pendingSamples = new PendingMoveSample[MaxQueuedSamples];
        private int queueHead;
        private int queueCount;

        public ACE.Entity.Position LastValidPosition { get; private set; }
        public ACE.Entity.Position LastValidGroundPosition { get; private set; }

        public double TimeDebt { get; private set; }
        public double LastSampleTime { get; private set; }

        public AirState Air { get; private set; }
        public bool IsAirborne => Air != AirState.Grounded;
        public bool HasActiveJump => Air == AirState.Jumping;
        public double AirStartTime { get; private set; }
        public float AirCeilingZ { get; private set; }
        public float JumpVz { get; private set; }

        // A landing on a steep slope turns the fall speed into a slide, so the fall height still counts for a moment.
        private double lastLandingTime = double.NegativeInfinity;
        private float lastLandingDrop;
        private double lastAirCheckTime;
        private float lastAirZ;
        private double contactClaimSince;

        private float trackedPeakRunRate;
        private double runRateDropTime;
        private uint lastChargeTargetId;
        private double lastChargeTime;
        private uint lastStickyTargetId;
        private double lastStickyTime;

        private uint onDoorGuid;
        private double onDoorSince;

        private bool wasEnforcing;
        private double lastWarningLogTime;
        private double lastActiveLocomotionTime;
        private double lastSidestepTime;
        private bool pendingIdleTakeoff;

        private RunWalkInference runWalk;
        /// <summary>Null on CustomDM, which does not infer run/walk.</summary>
        public RunWalkInference RunWalk => ConfigManager.Config.Server.WorldRuleset == Ruleset.CustomDM ? null : runWalk ??= new RunWalkInference(this);


        public bool HasPendingSamples
        {
            get
            {
                lock (queueLock)
                    return queueCount > 0;
            }
        }

        public static MovementStamps GetServerStamps(Player player)
        {
            var seq = player.Sequences;
            return new MovementStamps(
                GetUShortSequence(seq, SequenceType.ObjectInstance),
                GetUShortSequence(seq, SequenceType.ObjectTeleport),
                GetUShortSequence(seq, SequenceType.ObjectForcePosition));
        }

        private static ushort GetUShortSequence(SequenceManager sequences, SequenceType type)
        {
            if (sequences.GetSequence(type, 0) is UShortSequence ushortSeq)
                return ushortSeq.CurrentValue;

            return BitConverter.ToUInt16(sequences.GetCurrentSequence(type), 0);
        }

        public static bool AreControlStampsCurrent(MovementStamps packetStamps, MovementStamps serverStamps)
        {
            return packetStamps.Instance == serverStamps.Instance &&
                   packetStamps.Teleport == serverStamps.Teleport;
        }

        public static bool ArePositionStampsCurrent(MovementStamps packetStamps, MovementStamps serverStamps)
        {
            return packetStamps.Instance == serverStamps.Instance &&
                   packetStamps.Teleport == serverStamps.Teleport &&
                   packetStamps.ForcePosition == serverStamps.ForcePosition;
        }

        public static bool IsFinitePosition(ACE.Entity.Position pos)
        {
            if (pos == null)
                return false;

            var cellLow = pos.Cell & 0xFFFF;
            if (cellLow == 0 || (cellLow > 0x40 && cellLow < 0x100))
                return false;

            if (!float.IsFinite(pos.PositionX) ||
                !float.IsFinite(pos.PositionY) ||
                !float.IsFinite(pos.PositionZ) ||
                !float.IsFinite(pos.RotationX) ||
                !float.IsFinite(pos.RotationY) ||
                !float.IsFinite(pos.RotationZ) ||
                !float.IsFinite(pos.RotationW))
                return false;

            if (MathF.Abs(pos.PositionX) > 100000.0f ||
                MathF.Abs(pos.PositionY) > 100000.0f ||
                MathF.Abs(pos.PositionZ) > 100000.0f)
                return false;

            var qLenSq = pos.RotationX * pos.RotationX +
                         pos.RotationY * pos.RotationY +
                         pos.RotationZ * pos.RotationZ +
                         pos.RotationW * pos.RotationW;

            return float.IsFinite(qLenSq) && qLenSq >= 0.80f && qLenSq <= 1.20f;
        }

        public static bool IsConsistentOutdoorCellCoordinate(ACE.Entity.Position pos)
        {
            if (pos == null)
                return false;

            var cellLow = pos.Cell & 0xFFFF;
            if (cellLow == 0 || (cellLow > 0x40 && cellLow < 0x100))
                return false;

            if (cellLow >= 0x100)
                return true;

            var cellX = (cellLow - 1) / 8;
            var cellY = (cellLow - 1) % 8;
            var minX = cellX * 24.0f - 0.50f;
            var maxX = (cellX + 1) * 24.0f + 0.50f;
            var minY = cellY * 24.0f - 0.50f;
            var maxY = (cellY + 1) * 24.0f + 0.50f;

            return pos.PositionX >= minX && pos.PositionX <= maxX &&
                   pos.PositionY >= minY && pos.PositionY <= maxY;
        }

        public static bool AreCellsDirectlyConnected(ObjCell startCell, ObjCell targetCell)
        {
            if (startCell == null || targetCell == null)
                return false;

            if (startCell.ID == targetCell.ID)
                return true;

            var startIndoors = (startCell.ID & 0xFFFF) >= 0x100;
            var targetIndoors = (targetCell.ID & 0xFFFF) >= 0x100;

            if (!startIndoors && !targetIndoors)
                return PhysicsObj.GetBlockDist(startCell.ID, targetCell.ID) <= 1;

            if (startCell is EnvCell startEnv && startEnv.Portals != null)
            {
                var expectedPortalTarget = targetIndoors ? (ushort)(targetCell.ID & 0xFFFF) : ushort.MaxValue;
                foreach (var portal in startEnv.Portals)
                    if (portal.OtherCellId == expectedPortalTarget && (!targetIndoors || (startCell.ID >> 16) == (targetCell.ID >> 16)))
                        return true;
            }

            if (!startIndoors && targetCell is EnvCell targetEnv && targetEnv.Portals != null)
            {
                foreach (var portal in targetEnv.Portals)
                    if (portal.OtherCellId == ushort.MaxValue)
                        return true;
            }

            return false;
        }

        public static bool IsExempt(Player player)
        {
            return player.Teleporting ||
                   player.GodState != null ||
                   player.CloakStatus == CloakStatus.On ||
                   (player.IgnoreCollisions ?? false);
        }

        public void OnServerPositionSet(Player player, ACE.Entity.Position position, double? now = null)
        {
            if (position == null)
                return;

            var currentTime = now ?? Time.GetUnixTime();
            var copy = new ACE.Entity.Position(position);

            LastValidPosition = copy;
            LastValidGroundPosition = new ACE.Entity.Position(copy);
            player.SnapPos = LastValidGroundPosition;
            player.LastGroundPos = LastValidGroundPosition;

            TimeDebt = -IdleCreditCapSeconds;
            LastSampleTime = currentTime;
            Land();
            trackedPeakRunRate = 0.0f;
            runRateDropTime = 0.0;
            lastChargeTargetId = 0;
            lastChargeTime = 0.0;
            lastActiveLocomotionTime = 0.0;
            lastSidestepTime = 0.0;
            pendingIdleTakeoff = false;
            wasEnforcing = PropertyManager.GetBool("enforce_player_movement").Item && !IsExempt(player);
            RunWalk?.Reset();

            ClearQueue();
        }

        private void LeaveGround(AirState state, double now, float ceilingZ, float z, float takeoffVz = 0.0f)
        {
            Air = state;
            AirStartTime = now;
            AirCeilingZ = ceilingZ;
            JumpVz = takeoffVz;
            lastAirCheckTime = now;
            lastAirZ = z;
        }

        private void Land()
        {
            Air = AirState.Grounded;
            JumpVz = 0.0f;
            contactClaimSince = 0.0;
        }

        public void ClearQueue()
        {
            lock (queueLock)
            {
                queueHead = 0;
                queueCount = 0;
            }
        }

        public void EnqueueSample(ACE.Entity.Position position, double receiveTime, bool broadcast, bool clientContact, bool isAutonomousPosition = false)
        {
            if (!IsFinitePosition(position))
                return;

            var normalizedCopy = new ACE.Entity.Position(position);
            normalizedCopy.Rotation = Quaternion.Normalize(normalizedCopy.Rotation);
            var sample = new PendingMoveSample(normalizedCopy, receiveTime, broadcast, clientContact, isAutonomousPosition);

            lock (queueLock)
            {
                if (queueCount < MaxQueuedSamples)
                {
                    var tail = (queueHead + queueCount) % MaxQueuedSamples;
                    pendingSamples[tail] = sample;
                    queueCount++;
                    return;
                }

                // Queue full: coalesce the last entry if it stays in the same cell so portal/cell crossings stay intact.
                var lastIdx = (queueHead + queueCount - 1) % MaxQueuedSamples;
                var prev = pendingSamples[lastIdx];
                if (prev.Position.Cell == sample.Position.Cell)
                    pendingSamples[lastIdx] = new PendingMoveSample(
                        sample.Position,
                        sample.ReceiveTime,
                        prev.Broadcast || sample.Broadcast,
                        sample.ClientContact,
                        sample.IsAutonomousPosition);
                else
                {
                    queueHead = (queueHead + 1) % MaxQueuedSamples;
                    var tail = (queueHead + queueCount - 1) % MaxQueuedSamples;
                    pendingSamples[tail] = sample;
                }
            }
        }

        private bool TryDequeueSample(out PendingMoveSample sample)
        {
            lock (queueLock)
            {
                if (queueCount == 0)
                {
                    sample = default;
                    return false;
                }

                sample = pendingSamples[queueHead];
                queueHead = (queueHead + 1) % MaxQueuedSamples;
                queueCount--;
                return true;
            }
        }

        /// <summary>
        /// Validates the oldest queued samples. The rest wait for the next tick, so a packet burst or flood cannot stall one.
        /// </summary>
        public bool ProcessPendingSamples(Player player, int maxSamples = MaxSamplesPerTick)
        {
            var landblockUpdate = false;
            var startLandblock = player.Location?.Landblock;

            for (var i = 0; i < maxSamples && TryDequeueSample(out var sample); i++)
            {
                player.RequestedLocationBroadcast = sample.Broadcast;

                if (player.UpdatePlayerPosition(sample.Position, false, sample.ReceiveTime, sample.ClientContact, sample.IsAutonomousPosition))
                    landblockUpdate = true;

                if (player.Teleporting)
                {
                    ClearQueue();
                    break;
                }
            }

            // a rollback can also change landblock, and inside the landblock tick only this result relocates the player
            return landblockUpdate || player.Location?.Landblock != startLandblock;
        }

        public bool IsChargingOrSticky(double now)
        {
            return IsChargeActive(now) || IsStickyActive(now);
        }

        private bool IsChargeActive(double now) => lastChargeTime > 0.0 && now - lastChargeTime <= ChargeGraceSeconds;

        private bool IsStickyActive(double now) => lastStickyTargetId != 0 && now - lastStickyTime <= StickyGraceSeconds;

        public bool IsRunRateDropping(double now)
        {
            return runRateDropTime > 0.0 && now - runRateDropTime < RunRateGraceSeconds;
        }

        public float UpdateEffectiveRunRate(float currentRunRate, double now)
        {
            if (currentRunRate >= trackedPeakRunRate || trackedPeakRunRate <= 0.0f)
            {
                trackedPeakRunRate = currentRunRate;
                runRateDropTime = 0.0;
                return currentRunRate;
            }

            if (runRateDropTime <= 0.0)
                runRateDropTime = now;

            if (now - runRateDropTime <= RunRateGraceSeconds)
                return trackedPeakRunRate;

            trackedPeakRunRate = currentRunRate;
            runRateDropTime = 0.0;
            return currentRunRate;
        }

        public static float ComputeMaxGroundSpeed(float effectiveRunRate, bool isCharging, float scale, bool includeSidestep = true, bool isBackpedaling = false)
        {
            var chargeMult = isCharging ? 1.5f : 1.0f;
            var dirMult = isBackpedaling && !isCharging ? MotionInterp.BackwardsFactor : 1.0f;
            var forwardMax = Math.Max(MotionInterp.WalkAnimSpeed, MotionInterp.RunAnimSpeed * effectiveRunRate * chargeMult) * dirMult;
            var safeScale = Math.Max(0.1f, scale);

            if (!includeSidestep)
                return forwardMax * StraightRunSpeedTolerance * safeScale;

            var sidestepCap = MotionInterp.SidestepAnimSpeed * MotionInterp.MaxSidestepAnimRate;
            var walkSidestepSpeed = MotionInterp.WalkAnimSpeed * MotionInterp.SidestepFactor;
            var sidestepMax = Math.Min(sidestepCap, Math.Max(walkSidestepSpeed, walkSidestepSpeed * effectiveRunRate));

            return MathF.Sqrt(forwardMax * forwardMax + sidestepMax * sidestepMax) * safeScale;
        }

        public static float ComputeMaxJumpHorizontalSpeed(float effectiveRunRate, float scale)
        {
            var baseMax = Math.Max(MotionInterp.WalkAnimSpeed, MotionInterp.RunAnimSpeed * effectiveRunRate);
            return baseMax * Math.Max(0.1f, scale);
        }

        public static double ComputeFlightTime(float initialVz, float deltaZ)
        {
            var gravityMag = -PhysicsGlobals.Gravity;
            var vz = Math.Max(0.0f, initialVz);
            var drop = Math.Max(0.0f, -deltaZ);
            var discriminant = vz * vz + 2.0f * gravityMag * drop;
            return (vz + Math.Sqrt(discriminant)) / gravityMag;
        }

        public float GetEffectiveMaxGroundSpeed(Player player, double now, Physics.Common.Position oldPhys = null, Physics.Common.Position newPhys = null, bool isBackpedaling = false)
        {
            var effectiveRunRate = UpdateEffectiveRunRate(player.GetRunRate(), now);
            var isCharging = IsValidDirectionalCharge(player, oldPhys, newPhys, now);
            var scale = player.PhysicsObj?.Scale ?? 1.0f;
            var minterp = player.PhysicsObj?.get_minterp();

            bool includeSidestep;
            if (minterp?.RawState == null)
                includeSidestep = true;
            else
            {
                if (minterp.RawState.SideStepCommand != (uint)MotionCommand.Invalid)
                    lastSidestepTime = now;

                includeSidestep = isCharging || (lastSidestepTime > 0.0 && now - lastSidestepTime <= SidestepGraceSeconds);
            }

            return ComputeMaxGroundSpeed(effectiveRunRate, isCharging, scale, includeSidestep, isBackpedaling);
        }

        private bool IsValidDirectionalCharge(Player player, Physics.Common.Position oldPhys, Physics.Common.Position newPhys, double now)
        {
            var physObj = player.PhysicsObj;
            var moveTo = physObj?.MovementManager?.MoveToManager;
            if (player.IsMoving)
            {
                if (moveTo != null && moveTo.Initialized)
                {
                    if (moveTo.MovementParams != null && (moveTo.MovementParams.CanCharge || moveTo.MovementParams.Speed > 1.05f))
                    {
                        lastChargeTime = now;
                        lastChargeTargetId = moveTo.TopLevelObjectID != 0 ? moveTo.TopLevelObjectID : moveTo.SoughtObjectID;
                    }
                }
                else
                {
                    lastChargeTime = now;
                    lastChargeTargetId = 0;
                }
            }

            if (!IsChargeActive(now))
                return false;

            if (lastChargeTargetId == 0 || physObj == null || oldPhys == null || newPhys == null)
                return lastChargeTargetId == 0 && player.IsMoving;

            var targetObj = physObj.GetObjectA(lastChargeTargetId);
            if (targetObj == null)
                return false;

            var playerRadius = physObj.GetRadius();
            var targetRadius = targetObj.GetRadius();
            var cylBefore = Physics.Common.Position.CylinderDistanceNoZ(playerRadius, oldPhys, targetRadius, targetObj.Position);
            var cylAfter = Physics.Common.Position.CylinderDistanceNoZ(playerRadius, newPhys, targetRadius, targetObj.Position);

            // Melee charge only grants 1.5x speed while closing toward or inside melee range of the charge target, never fleeing away from it.
            return cylAfter <= cylBefore + 0.25f || cylAfter <= StickyManager.StickyRadius + 1.25f;
        }

        private static bool IsGroundedBackpedalStep(
            Player player,
            Physics.Common.Position oldPhys,
            Physics.Common.Position newPhys,
            Vector3 offset,
            float horizDist,
            bool airborneOrDropping,
            bool isCharging,
            bool hasActiveSticky)
        {
            if (airborneOrDropping || isCharging || hasActiveSticky)
                return false;

            var minterp = player.PhysicsObj?.get_minterp();
            if (minterp?.RawState != null && minterp.RawState.ForwardCommand == (uint)MotionCommand.WalkBackwards)
                return true;

            if (offset.Z < -0.35f || horizDist <= 0.75f || oldPhys == null || newPhys == null)
                return false;

            var ux = offset.X / horizDist;
            var uy = offset.Y / horizDist;
            var startFwd = Vector3.Transform(Vector3.UnitY, oldPhys.Frame.Orientation);
            var endFwd = Vector3.Transform(Vector3.UnitY, newPhys.Frame.Orientation);
            var dotStart = ux * startFwd.X + uy * startFwd.Y;
            var dotEnd = ux * endFwd.X + uy * endFwd.Y;

            return dotStart < -0.55f && dotEnd < -0.55f;
        }

        private float ApplyStickyMeleeAllowance(Player player, Physics.Common.Position oldPhys, Physics.Common.Position newPhys, float horizDist, float effectiveRunRate, double dt, double now)
        {
            var physObj = player.PhysicsObj;
            if (physObj == null)
                return horizDist;

            var sticky = physObj.PositionManager?.StickyManager;
            if (sticky != null && sticky.TargetID != 0 && sticky.Initialized)
            {
                lastStickyTargetId = sticky.TargetID;
                lastStickyTime = now;
            }

            if (lastStickyTargetId == 0 || now - lastStickyTime > StickyGraceSeconds)
                return horizDist;

            var targetObj = physObj.GetObjectA(lastStickyTargetId);
            if (targetObj == null)
                return horizDist;

            var playerRadius = physObj.GetRadius();
            var targetRadius = targetObj.GetRadius();
            var cylBefore = Physics.Common.Position.CylinderDistanceNoZ(playerRadius, oldPhys, targetRadius, targetObj.Position);
            var cylAfter = Physics.Common.Position.CylinderDistanceNoZ(playerRadius, newPhys, targetRadius, targetObj.Position);

            // Sticky melee only pulls the player toward or alongside the sticky target, never away from it.
            if (cylAfter > StickyManager.StickyRadius + 1.25f && cylAfter >= cylBefore)
                return horizDist;

            var stickySpeed = Math.Max(15.0f, 5.0f * MotionInterp.RunAnimSpeed * effectiveRunRate);
            var stickyAllowance = (float)(stickySpeed * Math.Clamp(dt, 0.05, NormalSingleStepMaxSeconds));
            return Math.Max(0.0f, horizDist - stickyAllowance);
        }

        public void EnsureInitialized(Player player, bool enforcing, double now)
        {
            if (!enforcing || IsExempt(player))
            {
                wasEnforcing = false;
                if (player.Location != null)
                {
                    LastValidPosition = new ACE.Entity.Position(player.Location);
                    LastValidGroundPosition = new ACE.Entity.Position(player.Location);
                    player.SnapPos = LastValidGroundPosition;
                    LastSampleTime = now;
                    TimeDebt = 0.0;
                }
                return;
            }

            if (!wasEnforcing || LastValidPosition == null)
            {
                var startPos = player.PhysicsObj?.Position != null && player.PhysicsObj.CurCell != null
                    ? player.PhysicsObj.Position.ACEPosition()
                    : player.Location;

                OnServerPositionSet(player, startPos, now);
                wasEnforcing = true;
            }
        }

        public bool CheckHorizontalBudget(
            Player player,
            ACE.Entity.Position newPosition,
            double now,
            bool clientContact,
            out Physics.Common.Position oldPhys,
            out Physics.Common.Position newPhys,
            out float maxAllowedPathDist,
            out double nextTimeDebt,
            out string failureReason)
        {
            failureReason = null;
            oldPhys = LastValidPosition.PhysPosition();
            newPhys = newPosition.PhysPosition();
            var offset = oldPhys.GetOffset(newPhys);
            var horizDist = (float)offset.Length2D();
            var deltaZ = offset.Z;

            var dt = Math.Clamp(now - LastSampleTime, 0.0, 10.0);
            UpdateEffectiveRunRate(player.GetRunRate(), now);
            var effectiveHorizDist = ApplyStickyMeleeAllowance(player, oldPhys, newPhys, horizDist, trackedPeakRunRate, dt, now);

            var airborneOrDropping = IsAirborne || !clientContact || deltaZ < -0.5f;
            var isCharging = IsValidDirectionalCharge(player, oldPhys, newPhys, now);
            var hasActiveSticky = IsStickyActive(now);
            var isBackpedaling = IsGroundedBackpedalStep(player, oldPhys, newPhys, offset, horizDist, airborneOrDropping, isCharging, hasActiveSticky);
            var maxGroundSpeed = GetEffectiveMaxGroundSpeed(player, now, oldPhys, newPhys, isBackpedaling);
            var currentlyStationaryReady = IsPlayerStationaryReady(player) && !airborneOrDropping && !isCharging && !hasActiveSticky;

            if (!currentlyStationaryReady)
                lastActiveLocomotionTime = now;

            var idleReady = currentlyStationaryReady && now - lastActiveLocomotionTime > ReadyDecelGraceSeconds;
            var stationaryIdle = idleReady || pendingIdleTakeoff;
            pendingIdleTakeoff = false;

            if (idleReady && deltaZ >= -0.15f && effectiveHorizDist > MaxStationaryReadyDrift)
            {
                maxAllowedPathDist = MaxStationaryReadyDrift;
                nextTimeDebt = TimeDebt;
                failureReason = $"stationary Ready move {effectiveHorizDist:F2}m > max {MaxStationaryReadyDrift:F2}m";
                return false;
            }

            var effectiveSpeed = maxGroundSpeed;
            if (deltaZ < -0.5f && airborneOrDropping)
            {
                // A long fall or slide keeps the speed it has gained, so size it by the drop since takeoff, not just this step's.
                var dropZ = -deltaZ;
                if (IsAirborne)
                    dropZ = Math.Max(dropZ, AirCeilingZ - newPosition.PositionZ);
                else if (now - lastLandingTime <= PostLandingSlideSeconds)
                    dropZ = Math.Max(dropZ, lastLandingDrop);
                var gravitySlideSpeed = Math.Min(MaxDownhillSlideSpeed, 0.65f * MathF.Sqrt(2.0f * (-PhysicsGlobals.Gravity) * dropZ));
                effectiveSpeed = Math.Max(maxGroundSpeed, gravitySlideSpeed);
            }

            return EvaluateHorizontalStep(
                effectiveHorizDist,
                effectiveSpeed,
                dt,
                airborneOrDropping,
                JumpVz,
                deltaZ,
                stationaryIdle,
                TimeDebt,
                out maxAllowedPathDist,
                out nextTimeDebt,
                out failureReason);
        }

        public static bool EvaluateHorizontalStep(
            float effectiveHorizDist,
            float effectiveSpeed,
            double dt,
            bool airborneOrDropping,
            float activeJumpVz,
            float deltaZ,
            bool stationaryIdle,
            double currentTimeDebt,
            out float maxAllowedPathDist,
            out double nextTimeDebt,
            out string failureReason)
        {
            failureReason = null;
            effectiveSpeed = Math.Max(0.1f, effectiveSpeed);

            var singleStepMaxTime = !stationaryIdle && dt >= HitchElapsedThresholdSeconds ? HitchSingleStepMaxSeconds : NormalSingleStepMaxSeconds;
            if (airborneOrDropping)
            {
                var flightTime = ComputeFlightTime(activeJumpVz, deltaZ) + NormalSingleStepMaxSeconds;
                var airWindow = Math.Min(MaxAirborneStepSeconds, Math.Max(NormalSingleStepMaxSeconds, Math.Min(dt + 0.25, flightTime)));
                singleStepMaxTime = Math.Max(singleStepMaxTime, airWindow);
            }

            maxAllowedPathDist = (float)(effectiveSpeed * singleStepMaxTime) + SingleStepStrideMargin;
            if (effectiveHorizDist > maxAllowedPathDist)
            {
                nextTimeDebt = currentTimeDebt;
                failureReason = $"step distance {effectiveHorizDist:F2}m > max {maxAllowedPathDist:F2}m (speed {effectiveSpeed:F2}m/s, dt {dt:F3}s)";
                return false;
            }

            var tReq = effectiveHorizDist / effectiveSpeed;
            var isNetworkStallGap = !stationaryIdle && dt >= HitchElapsedThresholdSeconds;
            if (stationaryIdle)
                nextTimeDebt = Math.Max(-IdleCreditCapSeconds, Math.Max(-IdleCreditCapSeconds, currentTimeDebt) + tReq - dt);
            else if (tReq >= dt || isNetworkStallGap)
                nextTimeDebt = Math.Max(-MaxJitterCreditSeconds, currentTimeDebt + tReq - dt);
            else if (currentTimeDebt < -IdleCreditCapSeconds && dt < RetransmissionBurstMaxGapSeconds)
                // Preserve stall credit across micro-spaced control packets arriving inside the same ordered retransmission burst.
                nextTimeDebt = currentTimeDebt;
            else
                // Ordered 0xF7B1 delivery guarantees no older packets remain stalled once normal-cadence packets arrive below max speed.
                nextTimeDebt = Math.Max(-IdleCreditCapSeconds, currentTimeDebt + tReq - dt);

            if (nextTimeDebt > MaxAllowedTimeDebtSeconds)
            {
                failureReason = $"time debt {nextTimeDebt:F3}s > max {MaxAllowedTimeDebtSeconds:F3}s (dist {effectiveHorizDist:F2}m, speed {effectiveSpeed:F2}m/s, dt {dt:F3}s)";
                return false;
            }

            return true;
        }

        public static bool IsPlayerStationaryReady(Player player)
        {
            var minterp = player.PhysicsObj?.get_minterp();
            if (minterp?.RawState == null)
                return false;

            return (minterp.RawState.ForwardCommand == (uint)MotionCommand.Ready || minterp.RawState.ForwardCommand == 0) &&
                   minterp.RawState.SideStepCommand == (uint)MotionCommand.Invalid &&
                   (minterp.RawState.Actions == null || minterp.RawState.Actions.Count == 0) &&
                   !player.IsMoving &&
                   !player.IsPlayerMovingTo2;
        }

        public bool StepAndValidatePhysics(
            Player player,
            ObjCell requestCell,
            ACE.Entity.Position newPosition,
            float maxAllowedPathDist,
            double now,
            out SupportKind supportKind,
            out string failureReason)
        {
            supportKind = SupportKind.None;
            failureReason = null;

            var physObj = player.PhysicsObj;
            if (physObj == null || physObj.Parent != null || physObj.CurCell == null || physObj.State.HasFlag(PhysicsState.Frozen))
            {
                failureReason = "physics object inactive or frozen";
                return false;
            }

            if (PhysicsObj.GetBlockDist(physObj.Position, physObj.RequestPos) > 1)
            {
                failureReason = $"landblock jump from 0x{physObj.Position.ObjCellID:X8} to 0x{physObj.RequestPos.ObjCellID:X8}";
                return false;
            }

            // Advance server 30 Hz physics up to current time so animations and jump arcs stay synchronized.
            physObj.PhysicsTimer_CurrentTime = physObj.UpdateTime;
            var deltaTime = PhysicsTimer.CurrentTime - physObj.UpdateTime;
            if (deltaTime > PhysicsGlobals.HugeQuantum)
            {
                physObj.UpdateTime = PhysicsTimer.CurrentTime;
                deltaTime = 0;
            }
            else if (deltaTime > 0)
            {
                Transition stepTransit = null;
                while (deltaTime > PhysicsGlobals.MaxQuantum)
                {
                    physObj.PhysicsTimer_CurrentTime += PhysicsGlobals.MaxQuantum;
                    Transition.Release(stepTransit);
                    stepTransit = physObj.UpdateObjectInternal(PhysicsGlobals.MaxQuantum, false);
                    deltaTime -= PhysicsGlobals.MaxQuantum;
                }

                if (deltaTime > PhysicsGlobals.MinQuantum)
                {
                    physObj.PhysicsTimer_CurrentTime += deltaTime;
                    Transition.Release(stepTransit);
                    stepTransit = physObj.UpdateObjectInternal(deltaTime, false);
                }

                Transition.Release(stepTransit);
                physObj.UpdateTime = physObj.PhysicsTimer_CurrentTime;
            }

            RunWalk?.RecordPreSnapSimulatedPosition(physObj);

            if (player.Teleporting)
                return true;

            physObj.RequestPos.ObjCellID = requestCell.ID;

            var exemptDoorId = GetLegitimateOverlappingClosedDoorId(player);

            var allowPrimaryStepUp = !IsAirborne;
            Interlocked.Increment(ref sweepCount);

            // Primary sweep: from current 30 Hz server-simulated physics position (preserves 3D jump arcs over low obstacles).
            var swept = TrySweepWithCornerSlide(physObj, physObj.CurCell, physObj.Position, physObj.RequestPos, maxAllowedPathDist, exemptDoorId, allowPrimaryStepUp, out var finalTransition);
            if (!swept && allowPrimaryStepUp)
            {
                swept = TrySweepWithCornerSlide(physObj, physObj.CurCell, physObj.Position, physObj.RequestPos, maxAllowedPathDist, exemptDoorId, false, out finalTransition);
                if (swept)
                    CountRescue(SweepRescue.NoStepUp);
            }

            // Grounded fallback sweep: from LastValidPosition, rescuing dead-reckoning drift from mouselook turn throttling or Shift-walk toggles.
            if (!swept && LastValidPosition != null)
            {
                var lastValidPhys = LastValidPosition.PhysPosition();
                var lastValidCell = LScape.get_landcell(LastValidPosition.Cell);
                if (lastValidCell != null && PhysicsObj.GetBlockDist(lastValidPhys, physObj.RequestPos) <= 1)
                {
                    swept = TrySweepWithCornerSlide(physObj, lastValidCell, lastValidPhys, physObj.RequestPos, maxAllowedPathDist, exemptDoorId, true, out finalTransition);
                    if (swept)
                        CountRescue(SweepRescue.FromLastValid);
                    else
                    {
                        swept = TrySweepWithCornerSlide(physObj, lastValidCell, lastValidPhys, physObj.RequestPos, maxAllowedPathDist, exemptDoorId, false, out finalTransition);
                        if (swept)
                            CountRescue(SweepRescue.FromLastValidNoStepUp);
                    }
                }
            }

            if (!swept)
            {
                Interlocked.Increment(ref sweepFailures);
                Transition.Release(finalTransition);
                failureReason = $"blocked 3D transition from {LastValidPosition?.ToLOCString()} (sim {physObj.Position}) to {newPosition.ToLOCString()}";
                return false;
            }

            supportKind = DetermineSupport(physObj, requestCell, physObj.RequestPos, finalTransition);

            var prevContact = (physObj.TransientState & TransientStateFlags.Contact) != 0;
            if (finalTransition != null)
                foreach (var collideObject in finalTransition.CollisionInfo.CollideObject)
                    physObj.track_object_collision(collideObject, prevContact);

            var contactValid = finalTransition != null && finalTransition.CollisionInfo.ContactPlaneValid;
            var contactPlane = contactValid ? finalTransition.CollisionInfo.ContactPlane : default;
            var contactCellId = contactValid ? finalTransition.CollisionInfo.ContactPlaneCellID : 0u;
            var contactWater = contactValid && finalTransition.CollisionInfo.ContactPlaneIsWater;

            UpdateDoorOverlapRecord(player, requestCell, physObj.RequestPos, finalTransition, now);
            Transition.Release(finalTransition);

            // A portal or trigger touched in track_object_collision may have started a teleport.
            if (player.Teleporting)
                return true;

            physObj.set_current_pos(physObj.RequestPos);

            if (contactValid)
            {
                physObj.ContactPlane = contactPlane;
                physObj.ContactPlaneCellID = contactCellId;
                physObj.TransientState |= TransientStateFlags.Contact;
                if (contactWater)
                    physObj.TransientState |= TransientStateFlags.WaterContact;
                if (contactWater || PhysicsObj.is_valid_walkable(contactPlane.Normal))
                    physObj.set_on_walkable(true);
            }
            else if (supportKind == SupportKind.Walkable)
            {
                physObj.TransientState |= TransientStateFlags.Contact | TransientStateFlags.OnWalkable;
                physObj.calc_acceleration();
            }

            physObj.TargetManager?.HandleTargetting(true);
            return true;
        }

        private static void CountRescue(SweepRescue rescue)
        {
            Interlocked.Increment(ref sweepRescues[(int)rescue]);
        }

        public static string GetSweepStatistics()
        {
            var rescues = string.Join(", ", Enum.GetValues<SweepRescue>().Select(r => $"{r} {Interlocked.Read(ref sweepRescues[(int)r])}"));
            return $"{Interlocked.Read(ref sweepCount)} sweeps, {Interlocked.Read(ref sweepFailures)} rejected, rescued by: {rescues}";
        }

        private bool TrySweepWithCornerSlide(
            PhysicsObj physObj,
            ObjCell startCell,
            Physics.Common.Position startPos,
            Physics.Common.Position targetPos,
            float maxAllowedPathDist,
            uint exemptDoorId,
            bool allowStepUp,
            out Transition acceptedTransition)
        {
            if (TryTwoSegmentSweep(physObj, startCell, startPos, targetPos, maxAllowedPathDist, exemptDoorId, allowStepUp, true, out acceptedTransition))
                return true;

            // Stepping off an elevated crate, table, or ledge moves horizontally across the top surface before dropping vertically;
            // a straight diagonal chord would cut downward through the solid platform top before clearing its edge.
            if (targetPos.Frame.Origin.Z < startPos.Frame.Origin.Z - 0.10f)
            {
                var lipPos = new Physics.Common.Position(targetPos);
                lipPos.Frame.Origin.Z = startPos.Frame.Origin.Z;

                if (TryTwoSegmentSweep(physObj, startCell, startPos, lipPos, maxAllowedPathDist, exemptDoorId, allowStepUp, false, out var horizTrans))
                {
                    var lipEndPos = new Physics.Common.Position(horizTrans.SpherePath.CurPos);
                    var lipCell = horizTrans.SpherePath.CurCell;
                    if (IsSweepDestinationReached(horizTrans, targetPos, true))
                    {
                        CountRescue(SweepRescue.LedgeDrop);
                        acceptedTransition = horizTrans;
                        return true;
                    }

                    if (lipCell != null)
                    {
                        var dropTrans = RunValidationTransition(physObj, lipCell, lipEndPos, targetPos, exemptDoorId, false);
                        if (dropTrans != null)
                        {
                            if (IsSweepDestinationReached(dropTrans, targetPos, true))
                            {
                                CountRescue(SweepRescue.LedgeDrop);
                                MergeCollideObjects(horizTrans, dropTrans);
                                Transition.Release(horizTrans);
                                acceptedTransition = dropTrans;
                                return true;
                            }

                            Transition.Release(dropTrans);
                        }
                    }

                    Transition.Release(horizTrans);
                }
            }

            return false;
        }

        private static bool IsSweepDestinationReached(Transition trans, Physics.Common.Position targetPos, bool requireIndoorCellMatch)
        {
            if (trans?.SpherePath?.CurPos == null || trans.SpherePath.CurPos.Distance(targetPos) > TransitionAcceptEpsilon)
                return false;

            if (!requireIndoorCellMatch)
                return true;

            var reachedCellId = trans.SpherePath.CurCell?.ID ?? 0;
            var targetIndoors = (targetPos.ObjCellID & 0xFFFF) >= 0x100;
            var reachedIndoors = (reachedCellId & 0xFFFF) >= 0x100;
            if (targetIndoors || reachedIndoors)
                return reachedCellId == targetPos.ObjCellID;

            return true;
        }

        private static bool TryTwoSegmentSweep(
            PhysicsObj physObj,
            ObjCell startCell,
            Physics.Common.Position startPos,
            Physics.Common.Position targetPos,
            float maxAllowedPathDist,
            uint exemptDoorId,
            bool allowStepUp,
            bool requireIndoorCellMatch,
            out Transition acceptedTransition)
        {
            acceptedTransition = null;
            if (startCell == null)
                return false;

            var seg1 = RunValidationTransition(physObj, startCell, startPos, targetPos, exemptDoorId, allowStepUp);
            if (seg1 == null)
                return false;

            if (IsSweepDestinationReached(seg1, targetPos, requireIndoorCellMatch))
            {
                acceptedTransition = seg1;
                return true;
            }

            var midPos = new Physics.Common.Position(seg1.SpherePath.CurPos);
            var midCell = seg1.SpherePath.CurCell;
            var progress1 = startPos.Distance(midPos);

            if (midCell == null || progress1 < MinSlideProgress)
            {
                Transition.Release(seg1);
                return false;
            }

            var seg2 = RunValidationTransition(physObj, midCell, midPos, targetPos, exemptDoorId, allowStepUp);
            if (seg2 == null)
            {
                Transition.Release(seg1);
                return false;
            }

            if (!IsSweepDestinationReached(seg2, targetPos, requireIndoorCellMatch))
            {
                Transition.Release(seg2);
                Transition.Release(seg1);
                return false;
            }

            var offset1 = startPos.GetOffset(midPos);
            var offset2 = midPos.GetOffset(targetPos);
            var horizPath = (float)(offset1.Length2D() + offset2.Length2D());

            if (horizPath > maxAllowedPathDist)
            {
                Transition.Release(seg2);
                Transition.Release(seg1);
                return false;
            }

            CountRescue(SweepRescue.CornerSlide);
            MergeCollideObjects(seg1, seg2);
            Transition.Release(seg1);
            acceptedTransition = seg2;
            return true;
        }

        private static void MergeCollideObjects(Transition source, Transition destination)
        {
            foreach (var obj in source.CollisionInfo.CollideObject)
                if (!destination.CollisionInfo.CollideObject.Contains(obj))
                    destination.CollisionInfo.CollideObject.Add(obj);
        }

        private static Transition RunValidationTransition(
            PhysicsObj physObj,
            ObjCell startCell,
            Physics.Common.Position oldPos,
            Physics.Common.Position newPos,
            uint exemptDoorId,
            bool allowStepUp)
        {
            var trans = Transition.MakeTransition();
            if (trans == null)
                return null;

            // Omit pre-seeded ContactPlane/SlidingNormal so stale single-tick planes or creature slide normals cannot distort a chord sweep.
            var objectInfo = physObj.get_object_info(trans, true);
            var state = objectInfo.State & ~ObjectInfoState.EdgeSlide;
            if (PropertyManager.GetBool("movement_validation_ignores_creatures").Item)
                state |= ObjectInfoState.IgnoreCreatures;
            if (allowStepUp)
                state |= ObjectInfoState.Contact | ObjectInfoState.OnWalkable;

            trans.InitObject(physObj, state);
            trans.ObjectInfo.ExemptObjectID = exemptDoorId;

            if (physObj.PartArray == null || physObj.PartArray.GetNumSphere() == 0)
                trans.InitSphere(1, PhysicsGlobals.DummySphere, 1.0f);
            else
                trans.InitSphere(physObj.PartArray.GetNumSphere(), physObj.PartArray.GetSphere(), physObj.Scale);

            // Sub-millimeter steps trigger a false step==0 abort in FindTransitionalPosition (< EPSILON); validate placement directly instead,
            // requiring a direct portal/grid connection and containment whenever the cell ID also changes.
            if (oldPos.Distance(newPos) <= 0.001f)
            {
                var targetCell = newPos.ObjCellID == startCell.ID ? startCell : LScape.get_landcell(newPos.ObjCellID);
                if (targetCell == null || !AreCellsDirectlyConnected(startCell, targetCell))
                {
                    Transition.Release(trans);
                    return null;
                }

                if (targetCell.ID != startCell.ID && targetCell is EnvCell targetEnv && !targetEnv.point_in_cell(newPos.Frame.Origin))
                {
                    Transition.Release(trans);
                    return null;
                }

                trans.InitPath(targetCell, newPos, newPos);
                trans.SpherePath.SetCheckPos(trans.SpherePath.CurPos, trans.SpherePath.CurCell);
                trans.SpherePath.InsertType = InsertType.InitialPlacement;

                if (trans.PlacementInsert() != TransitionState.OK)
                {
                    Transition.Release(trans);
                    return null;
                }

                trans.SpherePath.CurPos = new Physics.Common.Position(newPos);
                trans.SpherePath.CurCell = targetCell;
                return trans;
            }

            trans.InitPath(startCell, oldPos, newPos);

            if (!trans.FindValidPosition())
            {
                Transition.Release(trans);
                return null;
            }

            return trans;
        }

        public static SupportKind DetermineSupport(PhysicsObj physObj, ObjCell cell, Physics.Common.Position pos, Transition moveTransition, float? probeDepth = null)
        {
            if (moveTransition != null &&
                moveTransition.CollisionInfo.ContactPlaneValid &&
                moveTransition.SpherePath.EndPos.Frame.Origin.Z <= moveTransition.SpherePath.BeginPos.Frame.Origin.Z + 0.05f)
            {
                if (moveTransition.CollisionInfo.ContactPlaneIsWater || PhysicsObj.is_valid_walkable(moveTransition.CollisionInfo.ContactPlane.Normal))
                    return SupportKind.Walkable;
                if (moveTransition.CollisionInfo.ContactPlane.Normal.Z > 0.05f)
                    return SupportKind.SteepSlope;
            }

            if (physObj == null || cell == null)
                return SupportKind.None;

            var probeDrop = probeDepth ?? Math.Min(SupportProbeDepth, Math.Max(0.25f, physObj.GetStepDownHeight() * 0.5f));
            var downPos = new Physics.Common.Position(pos);
            downPos.Frame.Origin.Z -= probeDrop;

            var probe = Transition.MakeTransition();
            if (probe == null)
                return SupportKind.None;

            // Include solid creatures/NPCs/PKs in the downward probe so standing on a creature's head is recognized as valid support.
            probe.InitObject(physObj, ObjectInfoState.Default);
            if (physObj.PartArray == null || physObj.PartArray.GetNumSphere() == 0)
                probe.InitSphere(1, PhysicsGlobals.DummySphere, 1.0f);
            else
                probe.InitSphere(physObj.PartArray.GetNumSphere(), physObj.PartArray.GetSphere(), physObj.Scale);

            probe.InitPath(cell, pos, downPos);

            var kind = SupportKind.None;
            if (probe.FindValidPosition())
            {
                var ci = probe.CollisionInfo;
                if (ci.ContactPlaneValid)
                {
                    if (ci.ContactPlaneIsWater || PhysicsObj.is_valid_walkable(ci.ContactPlane.Normal))
                        kind = SupportKind.Walkable;
                    else if (ci.ContactPlane.Normal.Z > 0.05f)
                        kind = SupportKind.SteepSlope;
                }
                else if (ci.CollisionNormalValid)
                {
                    if (PhysicsObj.is_valid_walkable(ci.CollisionNormal))
                        kind = SupportKind.Walkable;
                    else if (ci.CollisionNormal.Z > 0.05f)
                        kind = SupportKind.SteepSlope;
                }
                else if (probe.SpherePath.CurPos.Distance(downPos) > 0.02f && probe.SpherePath.CurPos.Frame.Origin.Z > downPos.Frame.Origin.Z + 0.02f)
                    kind = SupportKind.Walkable;
            }

            Transition.Release(probe);
            return kind;
        }

        /// <summary>
        /// Probes a straight move between two supported points for open air in between.
        /// Returns the longest unsupported stretch in meters; 0 when the move is short or the probe cannot follow the path.
        /// </summary>
        public static float MeasurePathGap(PhysicsObj physObj, ObjCell startCell, Physics.Common.Position startPos, Physics.Common.Position endPos, uint exemptDoorId)
        {
            var offset = startPos.GetOffset(endPos);
            var horizDist = (float)offset.Length2D();
            if (startCell == null || horizDist < PathGapMinMoveMeters)
                return 0f;

            var steps = (int)Math.Ceiling(horizDist / PathGapProbeSpacing);
            var stepLength = horizDist / steps;
            var stepXY = new Vector3(offset.X, offset.Y, 0f) / steps;

            // The probe walks the ground: each step moves on along the last slope, then drops to the ground below, so terrain
            // that curves between the two ends does not read as open air.
            var slope = Math.Clamp(offset.Z / horizDist, -WalkableSlopeMaxTan, WalkableSlopeMaxTan);
            var cell = startCell;
            var pos = startPos;
            var run = 0f;
            var longest = 0f;
            for (var i = 0; i < steps; i++)
            {
                var target = new Physics.Common.Position(pos);
                target.Frame.Origin += stepXY + new Vector3(0f, 0f, slope * stepLength);

                var moved = RunValidationTransition(physObj, cell, pos, target, exemptDoorId, true);
                if (moved?.SpherePath.CurCell == null || pos.Distance(moved.SpherePath.CurPos) < stepLength * 0.5f)
                {
                    Transition.Release(moved);
                    return 0f;
                }

                var reachedCell = moved.SpherePath.CurCell;
                var reached = new Physics.Common.Position(moved.SpherePath.CurPos);
                Transition.Release(moved);

                var drop = new Physics.Common.Position(reached);
                drop.Frame.Origin.Z -= PathGapProbeDepth;
                var landed = RunValidationTransition(physObj, reachedCell, reached, drop, exemptDoorId, false);
                if (landed == null)
                    return 0f;

                if (landed.CollisionInfo.ContactPlaneValid)
                {
                    var groundPos = new Physics.Common.Position(landed.SpherePath.CurPos);
                    slope = Math.Clamp((groundPos.Frame.Origin.Z - pos.Frame.Origin.Z) / stepLength, -WalkableSlopeMaxTan, WalkableSlopeMaxTan);
                    cell = landed.SpherePath.CurCell ?? reachedCell;
                    pos = groundPos;
                    run = 0f;
                }
                else
                {
                    cell = reachedCell;
                    pos = reached;
                    longest = Math.Max(longest, run += stepLength);
                }

                Transition.Release(landed);
            }

            return longest;
        }

        public bool CheckVerticalAndSupport(
            Player player,
            ACE.Entity.Position newPosition,
            double now,
            SupportKind supportKind,
            out string failureReason,
            Physics.Common.Position oldPhys = null,
            Physics.Common.Position newPhys = null,
            bool clientContact = false)
        {
            failureReason = null;
            if (supportKind != SupportKind.None || !clientContact)
                contactClaimSince = 0.0;
            oldPhys ??= LastValidPosition.PhysPosition();
            newPhys ??= newPosition.PhysPosition();
            var offset = oldPhys.GetOffset(newPhys);
            var horizDist = (float)offset.Length2D();
            var deltaZ = offset.Z;
            var stepUpHeight = player.PhysicsObj?.GetStepUpHeight() ?? 0.6f;
            var newZ = newPosition.PositionZ;
            var oldZ = LastValidPosition.PositionZ;

            if (supportKind == SupportKind.Walkable)
            {
                var maxWalkClimb = WalkableSlopeMaxTan * horizDist + stepUpHeight + JumpApexMargin;
                if (deltaZ > maxWalkClimb && (!HasActiveJump || newZ > AirCeilingZ))
                {
                    failureReason = $"vertical climb {deltaZ:F2}m onto walkable exceeds max {maxWalkClimb:F2}m without jump apex (z={newZ:F2})";
                    return false;
                }

                return true;
            }

            // SteepSlope or open air
            var leavesGround = !IsAirborne;
            if (leavesGround)
                LeaveGround(AirState.Falling, now, oldZ + stepUpHeight + LedgeAirMargin, newZ);

            if (newZ > AirCeilingZ)
            {
                failureReason = supportKind == SupportKind.SteepSlope
                    ? $"unwalkable slope climb z {newZ:F2} > ceiling {AirCeilingZ:F2}"
                    : $"airborne z {newZ:F2} > ceiling {AirCeilingZ:F2}";
                return false;
            }

            if (supportKind == SupportKind.SteepSlope)
                return true;

            // A claim of ground contact with no ground well below is a float whatever the sample timing; honest air samples claim none.
            // A landing can report contact with a stale height from a few samples earlier, so only the sample that leaves the ground
            // is judged at once (a blink claims contact in its first air sample); later air samples keep to the timers, and jumps to their own ceiling.
            if (clientContact && leavesGround && !HasActiveJump && player.PhysicsObj != null && LScape.get_landcell(newPosition.Cell) is { } claimCell &&
                DetermineSupport(player.PhysicsObj, claimCell, newPhys, null, ContactClaimGroundDepth) == SupportKind.None)
            {
                failureReason = $"ground contact claimed with no ground within {ContactClaimGroundDepth:F1}m below z={newZ:F2} (air={Air})";
                return false;
            }

            if (clientContact)
            {
                if (contactClaimSince == 0.0)
                    contactClaimSince = now;
                else if (now - contactClaimSince > ContactClaimGraceSeconds)
                {
                    failureReason = $"ground contact claimed for {now - contactClaimSince:F2}s with no support at z={newZ:F2} (air={Air})";
                    return false;
                }
            }

            var apexTime = JumpVz / (-PhysicsGlobals.Gravity);
            var airElapsed = now - AirStartTime;

            if (airElapsed > apexTime + (HasActiveJump ? AirHoverGraceSeconds : AirFallHoverGraceSeconds))
            {
                var checkDt = now - lastAirCheckTime;
                if (checkDt >= (HasActiveJump ? AirHoverSampleInterval : AirFallHoverSampleInterval))
                {
                    if (newZ > lastAirZ - AirMinDescentPerInterval)
                    {
                        failureReason = $"mid-air hover detected at z={newZ:F2} (prevAirZ={lastAirZ:F2}, airElapsed={airElapsed:F2}s)";
                        return false;
                    }

                    lastAirCheckTime = now;
                    lastAirZ = newZ;
                }
            }
            else if (newZ < lastAirZ || HasActiveJump && newZ > lastAirZ)
            {
                lastAirCheckTime = now;
                lastAirZ = newZ;
            }

            return true;
        }

        public void CommitAcceptedMove(
            Player player,
            ACE.Entity.Position acceptedPosition,
            double now,
            double nextTimeDebt,
            SupportKind supportKind,
            bool clientContact = true)
        {
            var prevZ = LastValidPosition?.PositionZ ?? acceptedPosition.PositionZ;
            var ascendingTakeoff = HasActiveJump &&
                                   !clientContact &&
                                   acceptedPosition.PositionZ >= prevZ - 0.05f &&
                                   now - AirStartTime < Math.Min(1.5, Math.Max(0.15, JumpVz / (-PhysicsGlobals.Gravity)));
            LastValidPosition = new ACE.Entity.Position(acceptedPosition);
            LastSampleTime = now;
            TimeDebt = nextTimeDebt;

            if (supportKind == SupportKind.Walkable && !ascendingTakeoff)
            {
                if (IsAirborne)
                {
                    lastLandingDrop = Math.Max(0.0f, AirCeilingZ - acceptedPosition.PositionZ);
                    lastLandingTime = now;
                }

                Land();
                LastValidGroundPosition = new ACE.Entity.Position(acceptedPosition);
                player.SnapPos = LastValidGroundPosition;
                player.LastGroundPos = LastValidGroundPosition;
            }
            else if (supportKind == SupportKind.SteepSlope && !IsAirborne)
                LeaveGround(AirState.Falling, now, acceptedPosition.PositionZ + (player.PhysicsObj?.GetStepUpHeight() ?? 0.6f) + LedgeAirMargin, acceptedPosition.PositionZ);
        }

        /// <summary>
        /// Checks an enforced sample against the speed budget, collision and support, then commits it.
        /// Returns false after rolling the player back.
        /// </summary>
        public bool TryAcceptMove(Player player, ObjCell curCell, ACE.Entity.Position newPosition, double now, bool clientContact, bool isAutonomousPosition)
        {
            if (!CheckHorizontalBudget(player, newPosition, now, clientContact, out var oldPhys, out var newPhys, out var maxAllowedPathDist, out var nextTimeDebt, out var reason) ||
                !StepAndValidatePhysics(player, curCell, newPosition, maxAllowedPathDist, now, out var supportKind, out reason))
            {
                Rollback(player, useGroundPosition: false, reason, now);
                return false;
            }

            if (player.Teleporting)
                return true;

            if (!IsAirborne && supportKind == SupportKind.Walkable && clientContact)
            {
                var gap = MeasurePathGap(player.PhysicsObj, LScape.get_landcell(LastValidPosition.Cell), oldPhys, newPhys, GetLegitimateOverlappingClosedDoorId(player));
                if (gap > PathGapMaxMeters)
                {
                    Rollback(player, useGroundPosition: true, $"open air for {gap:F1}m along a grounded move to {newPosition.ToLOCString()}", now);
                    return false;
                }
            }

            if (!CheckVerticalAndSupport(player, newPosition, now, supportKind, out reason, oldPhys, newPhys, clientContact))
            {
                Rollback(player, useGroundPosition: true, reason, now);
                return false;
            }

            CommitAcceptedMove(player, newPosition, now, nextTimeDebt, supportKind, clientContact);
            RunWalk?.ProcessAcceptedSample(player, curCell, newPosition, now, clientContact, supportKind, isAutonomousPosition);
            return true;
        }

        /// <summary>
        /// The counterpart of TryAcceptMove for a sample that only turned or stood still.
        /// Returns false after rolling the player back.
        /// </summary>
        public bool TryAcceptStationary(Player player, ACE.Entity.Position newPosition, double now, bool clientContact)
        {
            // A jump that lands on the spot it left sends no moved sample to end it. The reported position is probed (the
            // simulated one may still be falling), and not before the apex, while the character may not have left the ground.
            var landed = false;
            if (IsAirborne)
            {
                if (clientContact && (!HasActiveJump || now - AirStartTime > JumpVz / (-PhysicsGlobals.Gravity)))
                {
                    var cell = LScape.get_landcell(newPosition.Cell);
                    landed = cell != null && DetermineSupport(player.PhysicsObj, cell, newPosition.PhysPosition(), null) == SupportKind.Walkable;
                }

                if (!CheckVerticalAndSupport(player, newPosition, now, landed ? SupportKind.Walkable : SupportKind.None, out var reason, clientContact: clientContact))
                {
                    Rollback(player, useGroundPosition: true, reason, now);
                    return false;
                }
            }

            RecordStationarySample(player, newPosition, now);

            if (landed)
                CommitAcceptedMove(player, newPosition, now, TimeDebt, SupportKind.Walkable, clientContact);

            return true;
        }

        public void RecordStationarySample(Player player, ACE.Entity.Position newPosition, double now)
        {
            var dt = Math.Clamp(now - LastSampleTime, 0.0, 10.0);
            var stationaryReady = IsPlayerStationaryReady(player);
            if (!stationaryReady)
                lastActiveLocomotionTime = now;

            var isNetworkStallGap = !stationaryReady && !pendingIdleTakeoff && dt >= HitchElapsedThresholdSeconds;
            pendingIdleTakeoff = false;
            if (isNetworkStallGap)
                TimeDebt = Math.Max(-MaxJitterCreditSeconds, TimeDebt - dt);
            else if (TimeDebt < -IdleCreditCapSeconds && !stationaryReady && dt < RetransmissionBurstMaxGapSeconds)
            {
            }
            else
                TimeDebt = Math.Max(-IdleCreditCapSeconds, TimeDebt - dt);

            LastSampleTime = now;

            if (LastValidPosition != null && newPosition != null)
                LastValidPosition.Rotation = newPosition.Rotation;
            if (LastValidGroundPosition != null && newPosition != null && !IsAirborne)
                LastValidGroundPosition.Rotation = newPosition.Rotation;
        }

        public bool ValidateAndClampJump(Player player, JumpPack jump, double now, out bool forceSyncClient)
        {
            forceSyncClient = false;
            RunWalk?.Reset();

            var gravityMag = -PhysicsGlobals.Gravity;
            var startZ = LastValidPosition?.PositionZ ?? player.Location?.PositionZ ?? 0.0f;
            var takeoffVz = Math.Max(0.0f, jump.Velocity.Z);
            var enforcing = PropertyManager.GetBool("enforce_player_movement").Item;
            if (!enforcing || IsExempt(player))
            {
                // No air state here: nothing validates the landing, so it would stay Jumping and stop run/walk inference.
                lastActiveLocomotionTime = now;
                pendingIdleTakeoff = false;
                return true;
            }

            EnsureInitialized(player, true, now);

            var physObj = player.PhysicsObj;
            if (physObj == null || physObj.CurCell == null)
                return false;

            // Block mid-air multi-jumping: require walkable/water contact or confirmed support beneath current position.
            var hasPhysicsGround = physObj.TransientState.HasFlag(TransientStateFlags.OnWalkable) ||
                                   physObj.TransientState.HasFlag(TransientStateFlags.WaterContact);
            var hasProbedGround = !hasPhysicsGround &&
                                  !HasActiveJump &&
                                  DetermineSupport(physObj, physObj.CurCell, physObj.Position, null) == SupportKind.Walkable;

            if (!hasPhysicsGround && !hasProbedGround)
            {
                Rollback(player, useGroundPosition: false, "mid-air jump rejected", now);
                return false;
            }

            if (!float.IsFinite(jump.Velocity.X) || !float.IsFinite(jump.Velocity.Y) || !float.IsFinite(jump.Velocity.Z) || !float.IsFinite(jump.Extent))
            {
                jump.Extent = 0.0f;
                jump.Velocity = Vector3.Zero;
                forceSyncClient = true;
            }

            var extent = Math.Clamp(jump.Extent, 0.0f, 1.0f);
            if (!physObj.WeenieObj.InqJumpVelocity(extent, out var maxVz))
                maxVz = 0.0f;

            var effectiveRunRate = UpdateEffectiveRunRate(player.GetRunRate(), now);
            var maxHoriz = ComputeMaxJumpHorizontalSpeed(effectiveRunRate, physObj.Scale);

            if (jump.Velocity.Z > maxVz + JumpVelocityClampTolerance)
            {
                if (jump.Velocity.Z > maxVz + JumpVelocityForceSyncThreshold)
                    forceSyncClient = true;

                jump.Velocity.Z = maxVz;
            }

            var horizSpeed = (float)jump.Velocity.Length2D();
            if (horizSpeed > maxHoriz + JumpVelocityClampTolerance && horizSpeed > PhysicsGlobals.EPSILON)
            {
                if (horizSpeed > maxHoriz + JumpVelocityForceSyncThreshold)
                    forceSyncClient = true;

                var scaleRatio = maxHoriz / horizSpeed;
                jump.Velocity.X *= scaleRatio;
                jump.Velocity.Y *= scaleRatio;
            }

            takeoffVz = Math.Max(0.0f, jump.Velocity.Z);
            LeaveGround(AirState.Jumping, now, startZ + takeoffVz * takeoffVz / (2.0f * gravityMag) + physObj.GetStepUpHeight() + JumpApexMargin, startZ, takeoffVz);
            lastActiveLocomotionTime = now;
            pendingIdleTakeoff = false;

            if (forceSyncClient)
                LogRateLimitedWarning(player, $"clamped oversized jump velocity to {jump.Velocity} (maxVz={maxVz:F2}, maxHoriz={maxHoriz:F2})", now);

            return true;
        }

        public void Rollback(Player player, bool useGroundPosition, string reason, double? now = null)
        {
            var currentTime = now ?? Time.GetUnixTime();
            var target = useGroundPosition
                ? (LastValidGroundPosition ?? LastValidPosition ?? player.Location)
                : (LastValidPosition ?? LastValidGroundPosition ?? player.Location);

            if (target == null)
                return;

            var rollbackPos = new ACE.Entity.Position(target);
            var physObj = player.PhysicsObj;

            if (physObj != null)
            {
                var targetCell = LScape.get_landcell(rollbackPos.Cell);
                if (targetCell == null && LastValidGroundPosition != null)
                {
                    rollbackPos = new ACE.Entity.Position(LastValidGroundPosition);
                    targetCell = LScape.get_landcell(rollbackPos.Cell);
                }

                if (targetCell != null)
                {
                    var physRollback = rollbackPos.PhysPosition();
                    physObj.set_current_pos(physRollback);

                    if (useGroundPosition)
                    {
                        physObj.set_velocity(Vector3.Zero, false);
                        physObj.TransientState |= TransientStateFlags.Contact | TransientStateFlags.OnWalkable;
                        physObj.calc_acceleration();
                    }
                }

                physObj.UpdateTime = PhysicsTimer.CurrentTime;
            }

            var landblockChanged = player.Location != null && player.Location.Landblock != rollbackPos.Landblock;
            player.Location = new ACE.Entity.Position(rollbackPos);
            LastValidPosition = new ACE.Entity.Position(rollbackPos);

            if (useGroundPosition)
                Land();

            TimeDebt = 0.0;
            LastSampleTime = currentTime;
            pendingIdleTakeoff = false;
            RunWalk?.Reset();
            ClearQueue();

            player.Sequences.GetNextSequence(SequenceType.ObjectForcePosition);
            player.SendUpdatePosition();

            if (!player.InUpdate && landblockChanged)
                LandblockManager.RelocateObjectForPhysics(player, true);

            LogRateLimitedWarning(player, $"rolled back to {rollbackPos.ToLOCString()} ({reason})", currentTime);
        }

        private uint GetLegitimateOverlappingClosedDoorId(Player player)
        {
            if (onDoorGuid == 0 || player.PhysicsObj == null || LastValidPosition == null)
                return 0;

            var doorObj = player.PhysicsObj.GetObjectA(onDoorGuid);
            if (doorObj?.WeenieObj?.WorldObject is not Door door || door.IsOpen || door.Ethereal == true || door.Location == null)
                return 0;

            if (door.CloseTimestamp > 0 && onDoorSince < door.CloseTimestamp)
            {
                var dist = LastValidPosition.PhysPosition().Distance(doorObj.Position);
                if (dist <= DoorPlaneExemptionRadius + doorObj.GetRadius())
                    return doorObj.ID;
            }

            return 0;
        }

        private void UpdateDoorOverlapRecord(Player player, ObjCell requestCell, Physics.Common.Position posPhys, Transition finalTransition, double now)
        {
            if (player.PhysicsObj == null || posPhys == null)
                return;

            uint candidateGuid = 0;

            if (onDoorGuid != 0)
            {
                var trackedObj = player.PhysicsObj.GetObjectA(onDoorGuid);
                if (trackedObj?.WeenieObj?.WorldObject is Door trackedDoor &&
                    trackedDoor.Location != null &&
                    posPhys.Distance(trackedObj.Position) <= DoorPlaneExemptionRadius + trackedObj.GetRadius())
                    candidateGuid = onDoorGuid;
            }

            if (candidateGuid == 0 && finalTransition != null)
            {
                foreach (var obj in finalTransition.CollisionInfo.CollideObject)
                {
                    if (obj.WeenieObj?.WorldObject is Door door &&
                        door.Location != null &&
                        posPhys.Distance(obj.Position) <= DoorPlaneExemptionRadius + obj.GetRadius())
                    {
                        candidateGuid = door.Guid.Full;
                        break;
                    }
                }
            }

            if (candidateGuid == 0 && requestCell?.ShadowObjectList != null)
            {
                var shadows = requestCell.ShadowObjectList;
                for (var i = shadows.Count - 1; i >= 0; i--)
                {
                    if (i >= shadows.Count)
                        continue;

                    var obj = shadows[i]?.PhysicsObj;
                    if (obj?.WeenieObj?.WorldObject is Door door &&
                        door.Location != null &&
                        posPhys.Distance(obj.Position) <= DoorPlaneExemptionRadius + obj.GetRadius())
                    {
                        candidateGuid = door.Guid.Full;
                        break;
                    }
                }
            }

            if (candidateGuid == 0)
                onDoorGuid = 0;
            else if (candidateGuid != onDoorGuid)
            {
                onDoorGuid = candidateGuid;
                onDoorSince = now;
            }
        }

        private void LogRateLimitedWarning(Player player, string detail, double now)
        {
            if (now - lastWarningLogTime < LogCooldownSeconds)
                return;

            lastWarningLogTime = now;
            log.LogWarning("[MOVEMENT] {PlayerName} (0x{PlayerGuid:X8}): {Detail}", player.Name, player.Guid.Full, detail);
        }

        public void OnMoveToState(double now, Player player = null, bool wasStationaryBefore = false, MoveToState moveToState = null)
        {
            RunWalk?.OnControlChanged(now);

            if (player == null)
                return;

            var isNowStationary = IsPlayerStationaryReady(player);
            var minterp = player.PhysicsObj?.get_minterp();
            if (minterp?.RawState != null && minterp.RawState.SideStepCommand != (uint)MotionCommand.Invalid ||
                moveToState?.RawMotionState != null && moveToState.RawMotionState.SidestepCommand != MotionCommand.Invalid)
                lastSidestepTime = now;

            var hasActionCommand = moveToState?.RawMotionState?.Commands != null && moveToState.RawMotionState.Commands.Count > 0;
            if (!wasStationaryBefore || hasActionCommand)
            {
                lastActiveLocomotionTime = now;
                pendingIdleTakeoff = false;
            }
            else if (!isNowStationary)
            {
                if (now - lastActiveLocomotionTime > ReadyDecelGraceSeconds)
                    pendingIdleTakeoff = true;

                lastActiveLocomotionTime = now;
            }
        }

        public void RecordUnenforcedMove(Player player, ACE.Entity.Position acceptedPosition, double now)
        {
            if (acceptedPosition == null)
                return;

            var copy = new ACE.Entity.Position(acceptedPosition);
            LastValidPosition = copy;
            LastValidGroundPosition = new ACE.Entity.Position(copy);
            player.SnapPos = LastValidGroundPosition;
            LastSampleTime = now;
            TimeDebt = 0.0;
        }
    }
}
