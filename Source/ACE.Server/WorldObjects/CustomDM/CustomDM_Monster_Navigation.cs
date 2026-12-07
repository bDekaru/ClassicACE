using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using ACE.Common;
using ACE.DatLoader;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Physics.Animation;
using ACE.Server.Pathfinding;
using ACE.Server.Physics.Extensions;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        List<MotionCommand> IdleMotionsList = null;

        public void BuildIdleMotionsList()
        {
            IdleMotionsList = new List<MotionCommand>();

            if (MotionTableId != 0)
            {
                var motionTable = DatManager.PortalDat.ReadFromDat<DatLoader.FileTypes.MotionTable>(MotionTableId);
                if (motionTable != null && Biota != null && Biota.PropertiesEmote != null)
                {
                    var heartbeatEmotes = Biota.PropertiesEmote.Where(e => e.Category == EmoteCategory.HeartBeat);
                    foreach (var emote in heartbeatEmotes)
                    {
                        foreach (var emoteAction in emote.PropertiesEmoteAction)
                        {
                            if (emoteAction.Type == 5 && emoteAction.Motion != null)
                            {
                                MotionCommand motion = (MotionCommand)emoteAction.Motion;
                                if (emoteAction.Type == (int)EmoteType.Motion && !IdleMotionsList.Contains(motion))
                                    IdleMotionsList.Add(motion);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Starts the process of monster turning and moving towards target
        /// </summary>
        private void CustomDM_StartMovement()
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
                TurnTo(AttackTarget, interruptAnimations: true);
            else if (!HasWalkableLineTo(AttackTarget))
            {
                if (Time.GetUnixTime() - LastRouteTime >= RouteReplanMinInterval)
                    TryRoute();
                else if (!IsFacing(AttackTarget))
                    TurnTo(AttackTarget, interruptAnimations: true);
            }
            else
                MoveTo(AttackTarget, MaxMeleeRange - 0.05f, interruptAnimations: true);
        }

        private void CustomDM_OnMotionDone(uint motionID, bool success)
        {
            MotionCommand motion = (MotionCommand)motionID;

            //if (DebugMove)
            //    Console.WriteLine($"{Name} ({Guid}).OnMotionDone({motion} {success})");

            if (motion == DesiredEmote)
                PendingEndEmoting = true;
            else if (motion == CurrentAttackMotionCommand)
                PendingEndAttack = true;
        }

        /// <summary>
        /// Called when the MoveTo process has completed
        /// </summary>
        private void CustomDM_OnMoveComplete(WeenieError status)
        {
            //if (DebugMove)
            //    Console.WriteLine($"{Name} ({Guid}).OnMoveComplete({status})");

            OnMovementStopped();

            // a route home goes on to its next waypoint (see CustomDM_UpdateMoveToHome)
            if (IsMovingToHome && !IsRouting)
                PendingEndMoveToHome = true;

            if (IsGrantingPassage)
                PendingEndGrantPassage = true;

            if (IsWandering)
                PendingEndWandering = true;

            var wasSteppingOut = IsRouteSteppingOut;
            IsRouteSteppingOut = false;

            switch (status)
            {
                case WeenieError.ObjectGone:
                    FailedMovementCount = 0;
                    return;
                case WeenieError.None:
                    if (!wasSteppingOut)
                        FailedMovementCount = 0;

                    if (IsRouting)
                    {
                        PendingContinueRoute = true;
                        CourseReplanCount = 0; // the leg got somewhere
                        return;
                    }
                    return;
                default:
                    FailedMovementCount++;

                    if (IsRouting)
                    {
                        if (FailedMovementCount >= FailedRoutingThreshold)
                            PendingEndRoute = true;
                        else
                            PendingRetryRoute = true;
                    }
                    return;
            }
        }

        public const int FailedRoutingThreshold = 3;
        public const int FailedSightThreshold = 10;

        /// <summary>
        /// When the current move home started (unix time).
        /// </summary>
        private double MoveToHomeStartTime = 0;

        /// <summary>
        /// A creature moving home that has been given an attack target (by being attacked on the
        /// way) turns to fight once it has been moving home this long, in seconds.
        /// </summary>
        private const double MinMoveToHomeTimeBeforeFighting = 10.0;

        private void CustomDM_MoveToHome()
        {
            if (!MoveReady(true))
                return;

            // Planning the route home takes route planning time like any other plan (see CanPlanRouteThisTick): without
            // any left this tick the move home stays pending, and the monster tick tries it again on the next one.
            if (UsesPathfinding && !CanPlanRouteThisTick)
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).MoveToHome()");

            if (IsMovingToHome)
                return;

            CancelPendingMovement();

            IsMoveToHomePending = false;
            IsMovingToHome = true;
            MoveToHomeStartTime = Time.GetUnixTime();

            var prevAttackTarget = AttackTarget;

            MonsterState = State.Return;
            AttackTarget = null;

            var home = GetPosition(PositionType.Home);

            FailedMovementCount = 0;
            FailedSightCount = 0;

            // follow a route home where there is one, else head straight home
            if (!TryStartRouteTo(home))
                MoveToHomeDirectly();

            EmoteManager.OnHomeSick(prevAttackTarget);
        }

        /// <summary>
        /// Runs the steps of moving home, from the monster tick: the route home while there is one, then the last stretch
        /// straight home, then the end of the move.
        /// </summary>
        private void CustomDM_UpdateMoveToHome()
        {
            if (ShouldStopMovingHomeToFight())
            {
                StopMovingHomeToFight();
                return;
            }

            if (IsRouting)
            {
                UpdateRoute();

                // the route is over: done, or given up after failing to move
                if (!IsRouting && IsMovingToHome)
                    MoveToHomeDirectly();

                return;
            }

            if (PendingEndMoveToHome)
                CustomDM_EndMoveToHome();
        }

        /// <summary>
        /// True if this creature should stop moving home to fight the attack target it was given on the way (being
        /// attacked by a player sets one): after MinMoveToHomeTimeBeforeFighting, and only within its
        /// home radius, as outside it CheckMissHome would send it straight back home.
        /// </summary>
        private bool ShouldStopMovingHomeToFight()
        {
            if (!IsMovingToHome || AttackTarget == null)
                return false;

            if (Time.GetUnixTime() - MoveToHomeStartTime < MinMoveToHomeTimeBeforeFighting)
                return false;

            return !IsOutsideHomeRadius();
        }

        /// <summary>
        /// True while this creature ignores being attacked: with the CustomDM ruleset, for its first
        /// MinMoveToHomeTimeBeforeFighting of moving home. Attacks then don't give it an attack target or wake it up
        /// (see Player.OnAttackMonster), so only attacks after that make it turn to fight.
        /// </summary>
        public bool IgnoresAttacksWhileMovingHome => UsesCustomDMAI && IsMovingToHome && Time.GetUnixTime() - MoveToHomeStartTime < MinMoveToHomeTimeBeforeFighting;

        /// <summary>
        /// Stops moving home and stays awake, so the rest of the monster tick takes on the attack target.
        /// </summary>
        private void StopMovingHomeToFight()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).StopMovingHomeToFight({AttackTarget?.Name})");

            // no longer moving home first, so cancelling the move doesn't mark the move home as ended
            IsMovingToHome = false;
            IsMoveToHomePending = false;

            // a creature woken just to grant passage is now awake to fight
            AwakeJustToGrantPassage = false;

            if (IsRouting && RouteDestination != null)
                EndRoute();

            CancelPendingMovement();

            PendingEndMoveToHome = false;
            FailedMovementCount = 0;
            FailedSightCount = 0;

            MonsterState = State.Awake;
        }

        private void CustomDM_EndMoveToHome(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndMoveToHome()");

            PendingEndMoveToHome = false;

            if (IsRouting && RouteDestination != null)
                EndRoute();

            CancelPendingMovement();

            IsMoveToHomePending = false;
            IsMovingToHome = false;

            if (IsAwake)
                Sleep();
        }

        /// <summary>
        /// Drops what this creature is doing or about to do (emoting, wandering, routing, optionally attacking) and
        /// stops its movement, for a change that takes over its behavior, such as a stun or heading home.
        /// </summary>
        private void CustomDM_StopCurrentActivity(bool includingAttack)
        {
            IsEmotePending = false;
            IsWanderingPending = false;
            IsRouteStartPending = false;

            if (IsEmoting)
                EndEmoting();

            if (IsWandering)
                EndWandering();

            if (IsRouting)
                EndRoute();

            if (includingAttack && IsAttacking)
                EndAttack();

            CancelPendingMovement();
        }

        public void FindNewHome(float directionMinAngle, float directionMaxAngle, float distance)
        {
            var offsetPosition = new Position(Location);
            offsetPosition.Rotation = new Quaternion(0, 0, offsetPosition.RotationZ, offsetPosition.RotationW) * Quaternion.CreateFromYawPitchRoll(0, 0, (float)ThreadSafeRandom.Next(directionMinAngle.ToRadians(), directionMaxAngle.ToRadians()));
            offsetPosition = offsetPosition.InFrontOf(distance);
            offsetPosition.SetLandblock();

            Home = PlaceOnFloor(offsetPosition);
        }

        /// <summary>
        /// Puts a point found by stepping away from the creature on the flat (it keeps the creature's height) onto the
        /// floor there: on the creature's navmesh when there is one within reach, otherwise on the landscape when
        /// outdoors. MoveTo checks arrival in 3D, so a point left above or below the floor (on a slope) is never
        /// reached.
        /// </summary>
        private Position PlaceOnFloor(Position position)
        {
            if (UsesPathfinding)
            {
                var onMesh = Pathfinder.GetClosestPointOnMesh(position, GetPathfindingAgentSize());
                if (onMesh != null)
                {
                    onMesh.Rotation = position.Rotation;
                    return onMesh;
                }
            }

            if (!position.Indoors)
                position.AdjustMapCoords();

            return position;
        }

        private Position WanderTarget = null;
        private double LastWanderTime = 0;
        private bool IsWanderingPending = false;
        private bool IsWandering = false;
        private const double MaxWanderFrequency = 5;
        private const double WanderChance = 0.5;
        private bool PendingEndWandering = false;

        public void TryWandering(float directionMinAngle, float directionMaxAngle, float distance)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryWandering()");

            if (IsWandering)
                return;

            WanderTarget = PlaceOnFloor(Location.GetRandomOffset(directionMinAngle, directionMaxAngle, distance));
            IsWanderingPending = true;
        }

        private void Wander()
        {
            if (!MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).Wander()");

            if (AttackTarget == null || WanderTarget == null)
            {
                EndWandering();
                return;
            }

            if (IsWandering)
                return;

            CancelPendingMovement();
            FailedMovementCount = 0;
            FailedSightCount = 0;

            LastWanderTime = Time.GetUnixTime();
            IsWanderingPending = false;
            IsWandering = true;

            MoveTo(WanderTarget, 2.0f, 1.0f, false, useSpheres: false, interruptAnimations: true);
        }

        private void EndWandering(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndWandering()");

            PendingEndWandering = false;

            CancelPendingMovement();

            IsWanderingPending = false;
            IsWandering = false;
            WanderTarget = null;
        }

        private MotionCommand DesiredEmote = MotionCommand.Invalid;
        private double LastEmoteTime = 0;
        private double ExpectedEmoteEndTime = 0;
        private bool IsEmotePending = false;
        private bool IsEmoting = false;
        private bool PendingEndEmoting = false;
        private const double MaxEmoteFrequency = 30;
        private const double EmoteChance = 0.5;

        public void TryEmoting(MotionCommand motion = MotionCommand.Invalid)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryEmoting()");

            if (IsEmoting)
                return;

            if (motion == MotionCommand.Invalid)
            {
                if (IdleMotionsList == null)
                    BuildIdleMotionsList();

                if (IdleMotionsList.Count() > 0)
                    DesiredEmote = IdleMotionsList.ElementAt(ThreadSafeRandom.Next(0, IdleMotionsList.Count() - 1));
                else
                    return;
            }
            else
                DesiredEmote = motion;
            IsEmotePending = true;
        }

        private void Emote()
        {
            if (!MoveReady())
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).Emote()");

            if (AttackTarget == null || DesiredEmote == MotionCommand.Invalid)
            {
                EndEmoting();
                return;
            }

            if (IsEmoting)
                return;

            CancelPendingMovement();

            LastEmoteTime = Time.GetUnixTime();
            IsEmotePending = false;
            IsEmoting = true;

            var combatStance = GetCombatStance();
            EnqueueBroadcastMotion(new Motion(MotionStance.NonCombat, DesiredEmote), null, true);
            EnqueueBroadcastMotion(new Motion(combatStance, MotionCommand.Ready), null, true);

            ExpectedEmoteEndTime = Time.GetFutureUnixTime(MotionTable.GetAnimationLength(MotionTableId, MotionStance.NonCombat, DesiredEmote));
        }

        private void EndEmoting(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndEmoting()");

            PendingEndEmoting = false;

            IsEmotePending = false;
            IsEmoting = false;
            DesiredEmote = MotionCommand.Invalid;
            ExpectedEmoteEndTime = 0;
        }

        private double LastRequestPassageTime = 0;
        private const double MaxRequestPassageFrequency = 5;

        public void TryRequestPassage(Creature target)
        {
            if (LastRequestPassageTime + MaxRequestPassageFrequency > Time.GetUnixTime())
                return;

            if (target == null || target.IsMoving || target.IsRouting)
                return;

            var angle = GetAngle(target);
            if (Math.Abs(angle) > 90)
                return;

            if (target.IsAwake && !target.IsRanged)
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryRequestPassage({target.Name} ({target.Guid}))");

            LastRequestPassageTime = Time.GetUnixTime();
            target.TryGrantPassage(this);
        }

        private Position GrantPassageTarget = null;
        private double LastGrantPassageTime = 0;
        private bool IsGrantPassagePending = false;
        private bool IsGrantingPassage = false;
        private const double MaxGrantPassageFrequency = 5;
        private bool PendingEndGrantPassage = false;
        private bool AwakeJustToGrantPassage = false;

        public void TryGrantPassage(Creature requester)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryGrantPassage()");

            if (IsGrantingPassage || requester == null)
                return;

            if (LastGrantPassageTime + MaxGrantPassageFrequency > Time.GetUnixTime())
                return;

            if (AttackTarget != null)
            {
                if (GetDistanceToTarget() < 2.0f)
                    return;
            }

            if (!IsAwake)
                ChooseMonsterAI();

            // only the CustomDM AI moves aside, and not while it still waits for its mesh
            if (!UsesCustomDMAI || MeshWaitTicks > 0)
                return;

            var angle = 0f;
            if (ThreadSafeRandom.Next(0.0f, 1.0f) > 0.5f)
                angle += 45;
            else
                angle -= 45;

            var offsetPosition = new Position(Location);
            offsetPosition.Rotation = new Quaternion(0, 0, offsetPosition.RotationZ, offsetPosition.RotationW) * Quaternion.CreateFromYawPitchRoll(0, 0, angle.ToRadians());
            offsetPosition = offsetPosition.InFrontOf(5);
            offsetPosition.SetLandblock();

            LastGrantPassageTime = Time.GetUnixTime();
            GrantPassageTarget = offsetPosition;
            IsGrantPassagePending = true;

            if (!IsAwake)
            {
                AwakeJustToGrantPassage = true;

                MonsterState = State.Awake;
                IsAwake = true;
            }
        }

        private void GrantPassage()
        {
            if (!MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).GrantPassage()");

            if (GrantPassageTarget == null)
            {
                EndGrantPassage();
                return;
            }

            if (IsGrantingPassage)
                return;

            CancelPendingMovement();
            FailedMovementCount = 0;
            FailedSightCount = 0;

            LastGrantPassageTime = Time.GetUnixTime();
            IsGrantPassagePending = false;
            IsGrantingPassage = true;

            MoveTo(GrantPassageTarget, 2.0f, 1.0f, false, useSpheres: false, interruptAnimations: true);
        }

        private void EndGrantPassage(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndGrantPassage()");

            PendingEndGrantPassage = false;

            CancelPendingMovement();

            IsGrantPassagePending = false;
            IsGrantingPassage = false;
            GrantPassageTarget = null;

            if (AwakeJustToGrantPassage)
                TryMoveToHome();
        }
    }
}
