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
        private void CustomDM_StartMovement(bool closeIn = false)
        {
            if (!MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).StartMovement({IsRanged})");

            if (MoveSpeed == 0.0f)
                UpdateMovementSpeed();

            // send network actions
            var targetDist = GetDistanceToTarget();
            var turnTo = (IsRanged && targetDist <= MaxRange && !closeIn) || (CurrentAttackType == CombatType.Magic && targetDist <= GetSpellMaxRange()) || AiImmobile;
            if (turnTo)
                TurnTo(AttackTarget, interruptAnimations: true);
            else if (!HasWalkableLineTo(AttackTarget))
            {
                if (Time.GetUnixTime() - LastRouteTime >= RouteReplanMinInterval)
                    TryRoute();
                else if (!IsFacing(AttackTarget))
                    TurnTo(AttackTarget, interruptAnimations: true);
            }
            else if (TryGetStandOffDistance(closeIn, out var standOffDistance))
                MoveTo(AttackTarget, standOffDistance, interruptAnimations: true, standOff: true);
            else
                MoveTo(AttackTarget, GetChaseDistance(), interruptAnimations: true);
        }

        private void CustomDM_OnMotionDone(uint motionID, bool success)
        {
            MotionCommand motion = (MotionCommand)motionID;

            //if (DebugMove)
            //    Console.WriteLine($"{Name} ({Guid}).OnMotionDone({motion} {success})");

            if (motion == DesiredEmote && Activity == MonsterActivity.Emote)
                ActivityEndRequested = true;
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

            // a route home goes on to its next waypoint, and a cancelled walk home is taken up again (see CustomDM_UpdateMoveToHome)
            if (Activity is MonsterActivity.Wander or MonsterActivity.GrantPassage
                || Activity == MonsterActivity.MoveHome && !IsRouting && status != WeenieError.ObjectGone)
                ActivityEndRequested = true;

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

        private void CustomDM_TryMoveToHome()
        {
            if (Activity == MonsterActivity.MoveHome)
                return;

            StopCurrentActivity(false);

            // a plain move home, unless TryRetreat makes it a retreat
            RetreatFrom = null;
            RetreatSpots = null;

            RequestActivity(MonsterActivity.MoveHome);
        }

        private void CustomDM_MoveToHome()
        {
            if (!MoveReady(true))
                return;

            // Planning the route home takes route planning time like any other plan (see CanPlanRouteThisTick): without
            // any left this tick the move home stays requested, and the monster tick tries it again on the next one.
            if (UsesPathfinding && !CanPlanRouteThisTick)
                return;

            if (RetreatSpots != null && !TrySetRetreatHome())
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).MoveToHome()");

            CancelPendingMovement();

            BeginActivity(MonsterActivity.MoveHome);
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
                if (!IsRouting && Activity == MonsterActivity.MoveHome)
                    MoveToHomeDirectly();

                return;
            }

            if (ActivityEndRequested)
                CustomDM_EndMoveToHome();
            else if (!HasPendingMovement && MoveReady(true))
                MoveToHomeDirectly(); // the walk home was cancelled, e.g. by a stun
        }

        /// <summary>
        /// True if this creature should stop moving home to fight the attack target it was given on the way (being
        /// attacked by a player sets one): after MinMoveToHomeTimeBeforeFighting (a retreat: at once), and only within
        /// its home radius, as outside it CheckMissHome would send it straight back home.
        /// </summary>
        private bool ShouldStopMovingHomeToFight()
        {
            if (Activity != MonsterActivity.MoveHome || AttackTarget == null)
                return false;

            if (RetreatFrom == null && Time.GetUnixTime() - MoveToHomeStartTime < MinMoveToHomeTimeBeforeFighting)
                return false;

            return !IsOutsideHomeRadius();
        }

        /// <summary>
        /// True if this creature ignores being attacked: with the CustomDM ruleset, for its first
        /// MinMoveToHomeTimeBeforeFighting of moving home, or while retreating by an attacker it still can't answer.
        /// Attacks then don't give it an attack target or wake it up (see Player.OnAttackMonster).
        /// </summary>
        public bool IgnoresAttacksWhileMovingHome(Creature attacker) => UsesCustomDMAI && Activity == MonsterActivity.MoveHome
            && (RetreatFrom != null ? !CanAnswer(attacker) : Time.GetUnixTime() - MoveToHomeStartTime < MinMoveToHomeTimeBeforeFighting);

        /// <summary>
        /// Stops moving home and stays awake, so the rest of the monster tick takes on the attack target.
        /// </summary>
        private void StopMovingHomeToFight()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).StopMovingHomeToFight({AttackTarget?.Name})");

            DropMoveToHome();

            // a new fight: the next target it can't answer is tried from the first step again
            ResetNoCounter();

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

            DropMoveToHome();

            if (IsAwake)
                Sleep();
        }

        /// <summary>
        /// Ends the move home where the creature stands, without putting it to sleep.
        /// </summary>
        private void DropMoveToHome()
        {
            // no longer moving home first, so cancelling the move doesn't mark the move home as ended
            FinishActivity(MonsterActivity.MoveHome);
            RetreatFrom = null;

            if (IsRouting && RouteDestination != null)
                EndRoute();

            CancelPendingMovement();
        }

        /// <summary>
        /// Cuts short what this creature is doing or about to do (see InterruptedBy), optionally its attack too, and stops its
        /// movement, for a change that takes over its behavior, such as a stun or heading home.
        /// </summary>
        private void CustomDM_StopCurrentActivity(bool includingAttack)
        {
            // only what disables a creature stops its attack as well
            Interrupt(includingAttack ? ActivityInterrupt.Disabled : ActivityInterrupt.GoHome);

            if (includingAttack && IsAttacking)
                EndAttack();

            CancelPendingMovement();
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
        private const double MaxWanderFrequency = 5;
        private const double WanderChance = 0.5;

        public void TryWandering(float directionMinAngle, float directionMaxAngle, float distance)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryWandering()");

            if (Activity == MonsterActivity.Wander || FiringSpotWander)
                return;

            WanderTarget = PlaceOnFloor(Location.GetRandomOffset(directionMinAngle, directionMaxAngle, distance));
            RequestActivity(MonsterActivity.Wander);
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

            CancelPendingMovement();
            FailedMovementCount = 0;
            FailedSightCount = 0;

            LastWanderTime = Time.GetUnixTime();
            BeginActivity(MonsterActivity.Wander);

            // the step to a firing spot gets all the way there
            MoveTo(WanderTarget, FiringSpotWander ? RouteWaypointRadius : 2.0f, 1.0f, false, useSpheres: false, interruptAnimations: true);
        }

        private void EndWandering(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndWandering()");

            CancelPendingMovement();

            FinishActivity(MonsterActivity.Wander);
            WanderTarget = null;
            FiringSpotWander = false;
        }

        private MotionCommand DesiredEmote = MotionCommand.Invalid;
        private double LastEmoteTime = 0;
        private double ExpectedEmoteEndTime = 0;
        private const double MaxEmoteFrequency = 8;
        private const double EmoteChance = 0.5;

        public void TryEmoting(MotionCommand motion = MotionCommand.Invalid)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryEmoting()");

            if (Activity == MonsterActivity.Emote)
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
            RequestActivity(MonsterActivity.Emote);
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

            CancelPendingMovement();

            LastEmoteTime = Time.GetUnixTime();
            BeginActivity(MonsterActivity.Emote);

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

            FinishActivity(MonsterActivity.Emote);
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
        private const double MaxGrantPassageFrequency = 5;
        private bool AwakeJustToGrantPassage = false;
        private double GrantPassageHomeTime = 0;

        /// <summary>
        /// How long, in seconds, a creature woken only to make way stays aside before heading home.
        /// </summary>
        private const double GrantPassageHomeDelay = 3.0;

        /// <summary>
        /// How far to the side of the requester's way, and on along it, a creature steps to let it by.
        /// </summary>
        private const float GrantPassageSideStep = 2.5f;
        private const float GrantPassageForwardStep = 1.0f;

        public void TryGrantPassage(Creature requester)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryGrantPassage()");

            if (Activity is MonsterActivity.GrantPassage or MonsterActivity.Flee || requester == null)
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

            var spot = FindGrantPassageSpot(requester);
            if (spot == null)
                return;

            // making way comes before wandering
            if (Activity == MonsterActivity.Wander)
                EndWandering();

            LastGrantPassageTime = Time.GetUnixTime();
            GrantPassageTarget = spot;
            RequestActivity(MonsterActivity.GrantPassage);

            if (!IsAwake)
            {
                AwakeJustToGrantPassage = true;

                // awake to be ticked, but idle: being attacked or approached wakes it to fight as from sleep
                MonsterState = State.Idle;
                IsAwake = true;
            }
        }

        /// <summary>
        /// A spot out of the requester's way: to a side of where it is heading, first the side this creature already is on.
        /// Null if neither side can be walked to.
        /// </summary>
        private Position FindGrantPassageSpot(Creature requester)
        {
            var heading = requester.Location.GetCurrentDir();
            var forward = Vector2.Normalize(new Vector2(heading.X, heading.Y));
            var right = new Vector2(forward.Y, -forward.X);
            var offset = Location.ToGlobal() - requester.Location.ToGlobal();
            var side = Vector2.Dot(new Vector2(offset.X, offset.Y), right) < 0 ? -right : right;
            var agentSize = GetPathfindingAgentSize();

            foreach (var toSide in new[] { side, -side })
            {
                var step = forward * GrantPassageForwardStep + toSide * GrantPassageSideStep;
                var wanted = new Position(Location);
                wanted.PositionX += step.X;
                wanted.PositionY += step.Y;
                wanted.SetLandblock();

                // a point the mesh pulls far back means a wall or a drop on that side
                var spot = Pathfinder.GetClosestPointOnMesh(wanted, agentSize);
                if (spot != null && spot.Distance2D(wanted) <= GrantPassageSideStep / 2 && Pathfinder.HasWalkableLine(Location, spot, agentSize))
                    return spot;
            }

            return null;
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

            CancelPendingMovement();
            FailedMovementCount = 0;
            FailedSightCount = 0;

            LastGrantPassageTime = Time.GetUnixTime();
            BeginActivity(MonsterActivity.GrantPassage);

            RouteMoveTo(GrantPassageTarget, RouteWaypointRadius);
        }

        private void EndGrantPassage(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndGrantPassage()");

            CancelPendingMovement();

            FinishActivity(MonsterActivity.GrantPassage);
            GrantPassageTarget = null;

            if (AwakeJustToGrantPassage)
                GrantPassageHomeTime = Time.GetFutureUnixTime(GrantPassageHomeDelay);
        }
    }
}
