using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using System;
using System.Numerics;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        /// <summary>
        /// Return to home if target distance exceeds this range
        /// </summary>
        public const float MaxChaseRange = 96.0f;
        public const float MaxChaseRangeSq = MaxChaseRange * MaxChaseRange;

        /// <summary>
        /// Determines if a monster is within melee range of target
        /// </summary>
        //public const float MaxMeleeRange = 1.5f;
        public const float MaxMeleeRange = 0.75f;
        //public const float MaxMeleeRange = 1.5f + 0.6f + 0.1f;    // max melee range + distance from + buffer

        /// <summary>
        /// The maximum range for a monster missile attack
        /// </summary>
        //public const float MaxMissileRange = 80.0f;
        //public const float MaxMissileRange = 40.0f;   // for testing

        /// <summary>
        /// The distance per second from running animation
        /// </summary>
        public float MoveSpeed;

        /// <summary>
        /// The run skill via MovementSystem GetRunRate()
        /// </summary>
        public float RunRate;

        /// <summary>
        /// Flag indicates monster is moving and/or turning towards target
        /// </summary>
        public bool IsMoving = false;

        /// <summary>
        /// Flag indicates monster is turning *in place* towards target
        /// </summary>
        public bool IsTurning = false;

        /// <summary>
        /// The last time a movement tick was processed
        /// </summary>
        public double LastMoveTime;

        public bool DebugMove;

        public double NextMoveTime;

        public int FailedMovementCount;
        public const int FailedMovementThreshold = 3;

        public int FailedSightCount;

        /// <summary>
        /// Starts the process of monster turning and moving towards target
        /// </summary>
        public void StartMovement()
        {
            if (!MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).StartMovement({IsRanged})");

            if (MoveSpeed == 0.0f)
                UpdateMovementSpeed();

            // send network actions
            var targetDist = GetDistanceToTarget();
            var turnTo = (IsRanged && targetDist <= MaxRange) || (CurrentAttackType == CombatType.Magic && targetDist <= GetSpellMaxRange()) || AiImmobile;
            if (turnTo)
                TurnTo(AttackTarget);
            else if (TryGetStandOffDistance(false, out var standOffDistance))
                MoveTo(AttackTarget, standOffDistance, standOff: true);
            else
                MoveTo(AttackTarget, GetChaseDistance());
        }

        /// <summary>
        /// Retail sent a random 1 to 2 times the creature's scale on every chase (a gap to the target, measured from retail captures). The
        /// move ends there and sticky closes in to attack range, so without sticky the creature has to come all the way in.
        /// </summary>
        protected float GetChaseDistance()
        {
            if (IsSnared || !PropertyManager.GetBool("sticky_melee").Item)
                return MaxMeleeRange - 0.05f;

            return (ObjScale ?? 1.0f) * (float)ThreadSafeRandom.Next(1.0f, 2.0f);
        }

        /// <summary>
        /// Magic and missile attacks stood off instead of chasing (from retail captures): the move ends at a random 2/3 to 16/15 of the
        /// attack's reach, rolled for each move (the shortest spell range in the spellbook, or the missile range), and sends no sticky
        /// (see GetMoveToMotion for its word). False, with the chase to take instead, for melee, a snared creature, an archer fighting at
        /// melee range, one with no reach to stand off at, and closeIn (CustomDM: an archer without a clear shot closes in as for melee).
        /// </summary>
        protected bool TryGetStandOffDistance(bool closeIn, out float distance)
        {
            distance = 0.0f;

            if (closeIn || IsSnared || CurrentAttackType == CombatType.Missile && MissileCombatMeleeRangeMode)
                return false;

            var reach = CurrentAttackType switch
            {
                CombatType.Magic => GetShortestSpellRange(),
                CombatType.Missile => GetMaxMissileRange(),
                _ => float.PositiveInfinity
            };

            if (float.IsInfinity(reach))
                return false;

            distance = reach * (float)ThreadSafeRandom.Next(2.0f / 3.0f, 16.0f / 15.0f);
            return true;
        }

        protected void OnMovementStarted(bool isTurn = false)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).OnMovementStarted()");

            IsMoving = true;
            IsTurning = isTurn;

            LastMoveTime = Timers.RunningTime;
        }

        protected void OnMovementStopped()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).OnMovementStopped()");

            IsMoving = false;
            IsTurning = false;

            MonsterMovementLock.EnterWriteLock();
            try
            {
                LastMoveTo = null;
            }
            finally
            {
                MonsterMovementLock.ExitWriteLock();
            }

            //PhysicsObj.CachedVelocity = Vector3.Zero;
        }

        public override void OnMotionDone(uint motionID, bool success)
        {
            if (UsesCustomDMAI)
            {
                CustomDM_OnMotionDone(motionID, success);
                return;
            }

            MotionCommand motion = (MotionCommand)motionID;

            //if (DebugMove)
            //    Console.WriteLine($"{Name} ({Guid}).OnMotionDone({motion} {success})");

            if (motion == CurrentAttackMotionCommand)
                PendingEndAttack = true;
        }

        /// <summary>
        /// Called when the MoveTo process has completed
        /// </summary>
        public override void OnMoveComplete(WeenieError status)
        {
            if (UsesCustomDMAI)
            {
                CustomDM_OnMoveComplete(status);
                return;
            }

            //if (DebugMove)
            //    Console.WriteLine($"{Name} ({Guid}).OnMoveComplete({status})");

            OnMovementStopped();

            if (IsMovingToHome)
                PendingEndMoveToHome = true;
        }

        /// <summary>
        /// Returns TRUE if monster in range for current attack type
        /// </summary>
        public bool IsAttackRange()
        {
            var distanceToTarget = GetDistanceToTarget();

            if (distanceToTarget <= MaxRange || PhysicsObj.IsSticky)
                return true;
            return false;
        }

        /// <summary>
        /// Gets the distance to target, with radius excluded
        /// </summary>
        public float GetDistanceToTarget()
        {
            if (AttackTarget == null)
                return float.MaxValue;

            //var matchIndoors = Location.Indoors == AttackTarget.Location.Indoors;
            //var targetPos = matchIndoors ? AttackTarget.Location.ToGlobal() : AttackTarget.Location.Pos;
            //var sourcePos = matchIndoors ? Location.ToGlobal() : Location.Pos;

            //var dist = (targetPos - sourcePos).Length();
            //var radialDist = dist - (AttackTarget.PhysicsObj.GetRadius() + PhysicsObj.GetRadius());

            // always use spheres?
            var cylDist = (float)Physics.Common.Position.CylinderDistance(PhysicsObj.GetRadius(), PhysicsObj.GetHeight(), PhysicsObj.Position,
                AttackTarget.PhysicsObj.GetRadius(), AttackTarget.PhysicsObj.GetHeight(), AttackTarget.PhysicsObj.Position);

            //if (DebugMove)
            //    Console.WriteLine($"{Name}.DistanceToTarget: {cylDist}");

            //return radialDist;
            return cylDist;
        }

        public void UpdatePosition(bool netSend = true, bool adminMove = false)
        {
            //stopwatch.Restart();
            //ServerPerformanceMonitor.AddToCumulativeEvent(ServerPerformanceMonitor.CumulativeEventHistoryType.Monster_Navigation_UpdatePosition_PUO, stopwatch.Elapsed.TotalSeconds);
            UpdatePosition_SyncLocation();

            if (netSend)
                SendUpdatePosition(adminMove);

            //if (DebugMove)
            //    //Console.WriteLine($"{Name} ({Guid}) - UpdatePosition (velocity: {PhysicsObj.CachedVelocity.Length()})");
            //    Console.WriteLine($"{Name} ({Guid}) - UpdatePosition: {Location.ToLOCString()}");

            //if (MonsterState == State.Awake && IsMoving && !HasPendingMovement && !PhysicsObj.IsSticky)
            //    OnMovementStopped();
        }

        /// <summary>
        /// Synchronizes the WorldObject Location with the Physics Location
        /// </summary>
        private void UpdatePosition_SyncLocation()
        {
            // was the position successfully moved to?
            // use the physics position as the source-of-truth?
            var newPos = PhysicsObj.Position;

            if (Location.LandblockId.Raw != newPos.ObjCellID)
            {
                var prevBlockCell = Location.LandblockId.Raw;
                var prevBlock = Location.LandblockId.Raw >> 16;
                var prevCell = Location.LandblockId.Raw & 0xFFFF;

                var newBlockCell = newPos.ObjCellID;
                var newBlock = newPos.ObjCellID >> 16;
                var newCell = newPos.ObjCellID & 0xFFFF;

                Location.LandblockId = new LandblockId(newPos.ObjCellID);

                if (prevBlock != newBlock)
                {
                    LandblockManager.RelocateObjectForPhysics(this, true);
                    //Console.WriteLine($"Relocating {Name} from {prevBlockCell:X8} to {newBlockCell:X8}");
                    //Console.WriteLine("Old position: " + Location.Pos);
                    //Console.WriteLine("New position: " + newPos.Frame.Origin);
                }
                //else
                    //Console.WriteLine("Moving " + Name + " to " + Location.LandblockId.Raw.ToString("X8"));
            }

            // skip ObjCellID check when updating from physics
            // TODO: update to newer version of ACE.Entity.Position
            Location.PositionX = newPos.Frame.Origin.X;
            Location.PositionY = newPos.Frame.Origin.Y;
            Location.PositionZ = newPos.Frame.Origin.Z;

            Location.Rotation = newPos.Frame.Orientation;

            //if (DebugMove)
            //    DebugDistance();
        }

        private void DebugDistance()
        {
            if (AttackTarget == null) return;

            var dist = GetDistanceToTarget();
            var angle = GetAngle(AttackTarget);
            //Console.WriteLine("Dist: " + dist);
            //Console.WriteLine("Angle: " + angle);
        }

        public void UpdateMovementSpeed()
        {
            var moveSpeed = MotionTable.GetRunSpeed(MotionTableId);
            if (moveSpeed == 0)
                moveSpeed = 2.5f;
            var scale = ObjScale ?? 1.0f;

            RunRate = GetRunRate();

            MoveSpeed = moveSpeed * RunRate * scale;

            //Console.WriteLine(Name + " - Run: " + runSkill + " - RunRate: " + RunRate + " - Move: " + MoveSpeed + " - Scale: " + scale);
        }

        /// <summary>
        /// Returns the RunRate that is sent to the client as myRunRate
        /// </summary>
        public float GetRunRate()
        {
            var burden = 0.0f;

            // assuming burden only applies to players...
            if (this is Player player)
            {
                var strength = Strength.Current;

                var capacity = EncumbranceSystem.EncumbranceCapacity((int)strength, player.AugmentationIncreasedCarryingCapacity);
                burden = EncumbranceSystem.GetBurden(capacity, EncumbranceVal ?? 0);

                // TODO: find this exact formula in client
                // technically this would be based on when the player releases / presses the movement key after stamina > 0
                if (player.IsExhausted)
                    burden = 3.0f;
            }

            var runSkill = GetCreatureSkill(Skill.Run).Current;
            var runRate = MovementSystem.GetRunRate(burden, (int)runSkill, ACE.Common.ConfigManager.Config.Server.WorldRuleset == ACE.Common.Ruleset.CustomDM ? 1.5f : 1.0f);

            return (float)runRate;
        }

        /// <summary>
        /// Returns TRUE if monster is facing towards the target
        /// </summary>
        public bool IsFacing(WorldObject target)
        {
            if (target?.Location == null) return false;

            var angle = GetAngle(target);
            var dist = Math.Max(0, GetDistanceToTarget());

            // rotation accuracy?
            var threshold = 5.0f;

            var minDist = 10.0f;

            if (dist < minDist)
                threshold += (minDist - dist) * 1.5f;

            //if (DebugMove)
            //    Console.WriteLine($"{Name}.IsFacing({target.Name}): Angle={angle}, Dist={dist}, Threshold={threshold}, {angle < threshold}");

            return angle < threshold;
        }

        /// <summary>
        /// The maximum distance a monster can travel outside of its home position
        /// </summary>
        public double? HomeRadius
        {
            get => GetProperty(PropertyFloat.HomeRadius);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.HomeRadius); else SetProperty(PropertyFloat.HomeRadius, value.Value); }
        }

        public static float DefaultHomeRadius = 192.0f;
        public static float DefaultHomeRadiusSq = DefaultHomeRadius * DefaultHomeRadius;

        private float? homeRadiusSq;

        public float HomeRadiusSq
        {
            get
            {
                if (homeRadiusSq == null)
                {
                    var homeRadius = HomeRadius ?? DefaultHomeRadius;
                    homeRadiusSq = (float)(homeRadius * homeRadius);
                }
                return homeRadiusSq.Value;
            }
        }

        public void CheckMissHome()
        {
            if (MonsterState == State.Return)
                return;

            if (IsOutsideHomeRadius())
                TryMoveToHome();
        }

        /// <summary>
        /// True if this creature is further from home than its HomeRadius, so CheckMissHome sends it home.
        /// </summary>
        private bool IsOutsideHomeRadius()
        {
            var homePosition = GetPosition(PositionType.Home);
            //var matchIndoors = Location.Indoors == homePosition.Indoors;

            //var globalPos = matchIndoors ? Location.ToGlobal() : Location.Pos;
            //var globalHomePos = matchIndoors ? homePosition.ToGlobal() : homePosition.Pos;
            var globalPos = Location.ToGlobal();
            var globalHomePos = homePosition.ToGlobal();

            var homeDistSq = Vector3.DistanceSquared(globalHomePos, globalPos);

            return homeDistSq > HomeRadiusSq;
        }

        private bool IsMoveToHomePending = false;
        private bool IsMovingToHome = false;
        private bool PendingEndMoveToHome = false;

        public void TryMoveToHome()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryMoveToHome()");

            if (UsesCustomDMAI)
            {
                CustomDM_TryMoveToHome();
                return;
            }

            if (IsMovingToHome)
                return;

            StopCurrentActivity(false);

            IsMoveToHomePending = true;
        }

        public void MoveToHome()
        {
            if (!MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).MoveToHome()");

            if (IsMovingToHome)
                return;

            CancelPendingMovement();

            IsMoveToHomePending = false;
            IsMovingToHome = true;

            var prevAttackTarget = AttackTarget;

            MonsterState = State.Return;
            AttackTarget = null;

            var home = GetPosition(PositionType.Home);

            FailedMovementCount = 0;
            FailedSightCount = 0;

            MoveToHomeDirectly();

            EmoteManager.OnHomeSick(prevAttackTarget);
        }

        /// <summary>
        /// Heads straight for home: the whole way when there is no route, or the last stretch after one (from where the
        /// route ended, which may be short of home if it got stuck). EndMoveToHome follows when this move completes.
        /// </summary>
        private void MoveToHomeDirectly()
        {
            CancelPendingMovement();

            // cancelling the previous move reports it completed, which must not end the move home
            PendingEndMoveToHome = false;

            MoveTo(GetPosition(PositionType.Home), 0.6f, useSpheres: false, interruptAnimations: Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM);
        }

        /// <summary>
        /// Ends the move home once the move there has completed, from the monster tick.
        /// </summary>
        private void UpdateMoveToHome()
        {
            if (PendingEndMoveToHome)
                EndMoveToHome();
        }

        private void EndMoveToHome(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndMoveToHome()");

            PendingEndMoveToHome = false;

            CancelPendingMovement();

            IsMoveToHomePending = false;
            IsMovingToHome = false;

            if (IsAwake)
                Sleep();
        }

        public void UpdateMoveSpeed()
        {
            var previousMoveSpeed = MoveSpeed;
            UpdateMovementSpeed();

            if (!IsMoving || previousMoveSpeed == MoveSpeed)
                return;

            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && LastMoveTo != null)
                SendMoveSpeedUpdate();
            else
                CancelMoveTo(WeenieError.ObjectGone);
        }

        /// <summary>
        /// CustomDM: sends the move this creature is on again with its new run rate and MotionFlags.SpeedUpdate, so the clients
        /// change its speed without stopping it. A client that is not running to the target yet just starts the move afresh.
        /// The server's own move keeps going: it reads the run rate each step.
        /// </summary>
        private void SendMoveSpeedUpdate()
        {
            Motion speedUpdate;

            MonsterMovementLock.EnterWriteLock();
            try
            {
                // later observers get the move with the new rate too (BroadcastMoveTo)
                LastMoveTo.RunRate = RunRate;

                speedUpdate = new Motion(LastMoveTo);
            }
            finally
            {
                MonsterMovementLock.ExitWriteLock();
            }

            speedUpdate.MotionFlags |= MotionFlags.SpeedUpdate;
            speedUpdate.MotionFlags &= ~MotionFlags.AnimationBreak;

            EnqueueBroadcastMotion(speedUpdate);
        }

        /// <summary>
        /// CustomDM: when this creature is running to its attack target, sends that move again with the walk or run parameters it
        /// should have now (see GetMoveToMotion; it changes when the creature is snared or freed) and MotionFlags.SpeedUpdate, so the
        /// clients carry on without stopping it, and starts the same move on the server's own physics. False (nothing done) if the
        /// creature is not on such a move: the caller stops it instead.
        /// </summary>
        private bool TrySendChaseUpdate()
        {
            if (!IsMoving || AttackTarget == null)
                return false;

            Motion lastMoveTo;

            MonsterMovementLock.EnterReadLock();
            try
            {
                lastMoveTo = LastMoveTo;
            }
            finally
            {
                MonsterMovementLock.ExitReadLock();
            }

            if (lastMoveTo == null || lastMoveTo.MovementType != MovementType.MoveToObject || lastMoveTo.TargetGuid != AttackTarget.Guid)
                return false;

            // the clients only carry on if the creature is walking or running to the target, not turning
            var moveToManager = PhysicsObj.MovementManager?.MoveToManager;
            if (moveToManager == null || moveToManager.MovementType != MovementType.MoveToObject
                || (moveToManager.CurrentCommand != (uint)MotionCommand.WalkForward && moveToManager.CurrentCommand != (uint)MotionCommand.RunForward))
                return false;

            var motion = GetMoveToMotion(AttackTarget, lastMoveTo.MoveToParameters.DistanceToObject, lastMoveTo.MoveToParameters.Speed, LastMoveStandOff);

            // late observers get the move as it is now, without the update flag
            MonsterMovementLock.EnterWriteLock();
            try
            {
                LastMoveTo = motion;
            }
            finally
            {
                MonsterMovementLock.ExitWriteLock();
            }
            CurrentMotionState = motion;

            var speedUpdate = new Motion(motion);
            speedUpdate.MotionFlags |= MotionFlags.SpeedUpdate;

            EnqueueBroadcastMotion(speedUpdate);

            // the server's own move changes the same way as the clients' (a new move would stop the creature and start it again)
            var mvp = new MovementParameters(motion);
            moveToManager.MovementParams.Flags = mvp.Flags;
            moveToManager.MovementParams.Speed = mvp.Speed;
            moveToManager.BeginMoveForward();

            return true;
        }

        public void CancelMoveTo(WeenieError error = WeenieError.ActionCancelled)
        {
            //Console.WriteLine($"{Name}.CancelMoveTo()");

            PhysicsObj.MovementManager.MoveToManager.CancelMoveTo(error);

            EnqueueBroadcastMotion(new Motion(CurrentMotionState.Stance, MotionCommand.Ready), null, true);
        }

        /// <summary>
        /// Stops the movement this creature is on its way through, if any. Unlike CancelMoveTo, it does nothing (and
        /// broadcasts no Ready motion) when no movement is pending.
        /// </summary>
        private void CancelPendingMovement()
        {
            if (HasPendingMovement)
                CancelMoveTo(WeenieError.ObjectGone);
        }

        /// <summary>
        /// Drops what this creature is doing (optionally attacking too) and
        /// stops its movement, for a change that takes over its behavior, such as a stun or heading home.
        /// </summary>
        private void StopCurrentActivity(bool includingAttack)
        {
            if (UsesCustomDMAI)
            {
                CustomDM_StopCurrentActivity(includingAttack);
                return;
            }

            if (includingAttack && IsAttacking)
                EndAttack();

            CancelPendingMovement();
        }

        public void ForceHome()
        {
            var homePos = GetPosition(PositionType.Home);

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).ForceHome({homePos.ToLOCString()})");

            CancelJump();

            var setPos = new SetPosition();
            setPos.Pos = new Physics.Common.Position(homePos);
            setPos.Flags = SetPositionFlags.Teleport;

            PhysicsObj.SetPosition(setPos);

            UpdatePosition(true, true);
        }

        public bool HasPendingMovement
        {
            get => PhysicsObj.MovementManager?.MoveToManager?.PendingActions?.Count > 0;
        }

        public bool HasPendingAnimations
        {
            get => PhysicsObj.PartArray?.MotionTableManager?.PendingAnimations?.Count > 0;
        }
    }
}
