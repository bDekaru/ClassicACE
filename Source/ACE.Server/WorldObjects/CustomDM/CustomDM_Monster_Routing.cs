using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Pathfinding;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        /// <summary>
        /// Runs the next step of the current route, from the monster tick: a route chasing the attack target, a route
        /// home, or a test route (see TryStartTestRoute). It ends, retries or continues as the last move left it, or is
        /// planned again if the target moved away (see ShouldReplanRoute).
        /// </summary>
        private void UpdateRoute()
        {
            // A move cancelled from outside (e.g. UpdateMoveSpeed when a spell changes the move speed, or the chase range
            // check) completes with ObjectGone, which leaves no step pending: head for the waypoint it was interrupted on
            // again. ContinueRoute ends the route if its target is gone or changed.
            if (!PendingEndRoute && !PendingRetryRoute && !PendingContinueRoute && !HasPendingMovement && MoveReady(true))
            {
                if (DebugMove)
                    Console.WriteLine($"{Name} ({Guid}).UpdateRoute() - resuming the interrupted route");

                RewindToRouteTarget();
                PendingContinueRoute = true;
            }

            if (PendingEndRoute)
                EndRoute(false);
            else if (PendingRetryRoute)
                RetryRoute();
            else if (PendingContinueRoute)
                ContinueRoute();
            else if (ShouldReplanRoute())
                ReplanRoute(); // the target moved away from where the route leads
            else if (IsRouteOffCourse())
            {
                CourseReplanCount++;
                ReplanRoute();
            }
        }

        /// <summary>
        /// How far the navmesh floor found for a spawn home may be from it horizontally. The mesh keeps an agent radius
        /// from walls, so a creature placed against one finds the floor that much further out; past it, the point is
        /// not the floor under the home.
        /// </summary>
        private const float SpawnHomeFloorMargin = 0.25f;

        /// <summary>
        /// Indoors, a scatter spawn keeps the generator's height (see PhysicsObj.SetScatterPositionInternal), so on a
        /// ramp or stairs the home can be above or below the floor, and MoveTo, which checks arrival in 3D, never gets
        /// there. The home takes the floor height of the dungeon's navmesh under it, which is loaded by now when cached
        /// (see BeforeEnterWorld). Outdoors, spawns are already placed on the landscape. Set from OnGeneration: scatter
        /// spawns always come from a generator.
        /// </summary>
        protected Position AdjustHomePosition()
        {
            var home = new Position(Location);

            if (!UsesPathfinding || !home.Indoors)
                return home;

            var agentSize = GetPathfindingAgentSize();
            var floor = Pathfinder.GetClosestPointOnMesh(home, agentSize);
            if (floor == null)
                return home;

            var horizontal = new Vector2(floor.PositionX - home.PositionX, floor.PositionY - home.PositionY).Length();
            if (horizontal <= Pathfinder.GetAgentRadius(agentSize) + SpawnHomeFloorMargin)
                home.PositionZ = floor.PositionZ;

            return home;
        }

        private static bool UsesPathfinding => Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && Pathfinder.PathfindingEnabled;
        private double LastRouteTime = 0;
        private WorldObject RouteAttackTarget = null;

        /// <summary>
        /// The fixed position the current route leads to, e.g. home. Null when the route chases the attack target.
        /// </summary>
        private Position RouteDestination = null;

        private Position RoutePositionTarget;
        private List<Position> CurrentRoute;
        private int CurrentRouteIndex;
        private bool IsRouting = false;
        private bool LastRouteStartAttemptWasNullRoute = false;
        private bool PendingEndRoute = false;
        private bool PendingRetryRoute = false;
        private bool PendingContinueRoute = false;

        /// <summary>
        /// True while a retry steps the creature away from the wall it got stuck on (see ContinueRoute).
        /// </summary>
        private bool IsRouteSteppingOut = false;

        /// <summary>
        /// Where the attack target was when the current route was planned.
        /// </summary>
        private Position RoutePlannedTargetLocation;

        /// <summary>
        /// A route is re-planned once the target has moved this far from where it was planned to...
        /// </summary>
        private const float RouteReplanTargetMovedDistance = 10.0f;

        /// <summary>
        /// ...but no more often than this, in seconds.
        /// </summary>
        private const double RouteReplanMinInterval = 5.0;

        /// <summary>
        /// Where the move to RoutePositionTarget started: a creature pushed this far from the leg is off its route (see
        /// IsRouteOffCourse). Walking past a corner takes it about 1 m off.
        /// </summary>
        private Position RouteLegStart;

        private const float RouteOffCourseDistance = 2.5f;

        /// <summary>
        /// A route is planned again for being off course, or for an object in the way, no more often than this, in
        /// seconds, and MaxCourseReplans times in a row without a leg getting anywhere. Creatures pushing each other,
        /// then, can't keep a pack planning routes.
        /// </summary>
        private const double RouteCourseReplanMinInterval = 1.0;

        private const int MaxCourseReplans = 3;
        private int CourseReplanCount = 0;

        /// <summary>
        /// How often the legs ahead are checked against the objects in the way, in seconds (the check runs on the
        /// tick of every routing creature).
        /// </summary>
        private const double RouteObstacleCheckInterval = 0.5;

        private const double RouteObstacleReplanMinInterval = 2.0;
        private double LastObstacleCheckTime = 0;

        /// <summary>
        /// The longest a planned route that falls short of the target (e.g. while outdoor tiles ahead are still
        /// loading) is planned again on reaching its end, before routing gives up.
        /// </summary>
        private const int MaxPartialRouteReplans = 5;

        /// <summary>
        /// How close (3D, from the creature's centre) a route waypoint counts as reached.
        /// </summary>
        private const float RouteWaypointRadius = 0.6f;

        /// <summary>
        /// True if the current planned route leads all the way to the attack target, false if it ends short of it.
        /// </summary>
        private bool RouteReachesTarget = false;

        private int PartialRouteReplanCount = 0;

        /// <summary>
        /// True while heading from the start of a ledge drop to its landing (see RoutePosition.IsLedgeDrop).
        /// </summary>
        private bool IsLedgeDropping = false;

        /// <summary>
        /// How many times in a row the current route's ledge drop has failed (see ContinueRoute). Kept apart from
        /// FailedMovementCount, which the successful move back to the ledge drop's start resets each time.
        /// </summary>
        private int FailedLedgeDropCount = 0;

        /// <summary>
        /// True if this creature routes with the pathfinder where it stands: indoors and on the landscape alike.
        /// </summary>
        public bool CanRoute => UsesPathfinding && Location != null;

        /// <summary>
        /// False if running straight at the target would end at a wall, a ledge or a pit (see Pathfinder.HasWalkableLine).
        /// </summary>
        private bool HasWalkableLineTo(WorldObject target) => !CanRoute || Pathfinder.HasWalkableLine(Location, target.Location, GetPathfindingAgentSize(), target is Player { IsJumping: true } or Creature { IsJumpInFlight: true } or Creature { IsRouteFlying: true });

        /// <summary>
        /// Routes to the attack target if it can't be reached in a straight line: a melee attacker that can't touch it,
        /// or a missile attacker that has no line to it or is out of range.
        /// </summary>
        private void TryRouteToTargetOutOfReach()
        {
            if (!CanRoute || IsImmobile || AttackTarget == null)
                return;

            if ((!IsRanged && (!IsMeleeVisible(AttackTarget, true) || !HasWalkableLineTo(AttackTarget))) || (IsRanged && (!IsDirectVisible(AttackTarget, true) || GetDistanceToTarget() > GetMaxMissileRange() || !HasClearShot(AttackTarget))))
                TryRoute();
        }

        public void TryRoute()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryRoute()");

            if (!CanRoute || IsImmobile || AttackTarget == null || IsRouting)
                return;

            RequestActivity(MonsterActivity.RouteToTarget);

            RouteAttackTarget = AttackTarget;
            RouteDestination = null;
            RoutePositionTarget = null;
            CurrentRoute = null;
            CurrentRouteIndex = 0;
            LastRouteStartAttemptWasNullRoute = false;
        }

        /// <summary>
        /// Starts a route to a fixed position, e.g. home, that this creature follows like a route to an attack target,
        /// but without chasing or re-planning for a moving target. Returns false if no route was found.
        /// </summary>
        private bool TryStartRouteTo(Position destination)
        {
            if (!CanRoute || IsImmobile || destination == null || IsRouting)
                return false;

            RouteAttackTarget = null;
            RouteDestination = new Position(destination);
            RoutePositionTarget = null;
            CurrentRoute = null;
            CurrentRouteIndex = 0;

            StartRoute();

            return IsRouting;
        }

        /// <summary>
        /// True while the current route is walked rather than run (a test route, see TryStartTestRoute). Cleared when
        /// the route ends.
        /// </summary>
        private bool IsRouteWalking = false;

        /// <summary>
        /// Sends this creature along a route to a fixed position, to test the pathfinder (see @pathtome), running, or
        /// walking with walk. Whatever it was doing gives way, including its attack target and a move home, and it
        /// wakes if it was asleep. Until the route ends it only follows the route: it doesn't look for targets or head
        /// home. Afterwards it carries on as an awake creature without a target, which heads home. Returns false if it
        /// couldn't start: pathfinding off, no route, or busy (e.g. mid-animation).
        /// </summary>
        public bool TryStartTestRoute(Position destination, bool walk = false)
        {
            if (!CanRoute || destination == null || Activity == MonsterActivity.WeaponSwitch)
                return false;

            // the route needs the CustomDM AI, whatever a fight it is in was fought with
            UsesCustomDMAI = true;
            MeshWaitTicks = 0;

            // a creature woken just to grant passage is not to head home from this
            AwakeJustToGrantPassage = false;
            Interrupt(ActivityInterrupt.TestRoute);

            // a move home of the classic AI
            IsMoveToHomePending = false;
            IsMovingToHome = false;
            PendingEndMoveToHome = false;

            AttackTarget = null;

            MonsterState = State.Awake;
            IsAwake = true;

            if (!TryStartRouteTo(destination))
                return false;

            BeginActivity(MonsterActivity.TestRoute);
            IsRouteWalking = walk;
            return true;
        }

        /// <summary>
        /// The position the current route leads to: its fixed destination, or else the attack target.
        /// </summary>
        private Position GetRouteGoal()
        {
            return RouteDestination ?? AttackTarget?.Location;
        }

        /// <summary>
        /// A route to a position that may leave this building or cave and enter another one through their openings,
        /// chaining one route per navmesh (see Pathfinder.FindRouteLegs).
        /// </summary>
        private List<Position> FindRouteThroughOpenings(Position goal, AgentSize agentSize, out bool reachesTarget)
        {
            List<Position> Find(bool blockImpassable, out bool reaches) =>
                Pathfinder.FindRouteLegs(Location, goal, agentSize, out reaches, doors: new DoorRules(CanOpenDoors, blockImpassable), jumps: GetJumpAbility())?.SelectMany(leg => leg).ToList();

            var route = Find(false, out reachesTarget);

            var blocked = route?.FindIndex(p => RoutePosition.GetDoors(p).Any(door => !Pathfinder.CanPassDoor(door, CanOpenDoors))) ?? -1;
            if (blocked < 0)
                return route;

            // a door this creature can't pass is on the way: take another way if it isn't much longer, else walk up to the door
            var detour = Find(true, out var detourReaches);
            if (detour != null && detourReaches &&
                (!reachesTarget || Pathfinder.GetRouteLength(Location, detour) <= Pathfinder.GetRouteLength(Location, route) + MaxDoorDetourDistance))
            {
                reachesTarget = true;
                return detour;
            }

            reachesTarget = false;
            return route.GetRange(0, blocked + 1);
        }

        /// <summary>
        /// How many metres longer than the way through a door the creature can't pass a way around it may be.
        /// </summary>
        private const float MaxDoorDetourDistance = 40.0f;

        /// <summary>
        /// The mesh this creature routes on, by its size: the smallest mesh it fits, as a smaller mesh's routes lead
        /// through gaps and under openings it can't pass. Sized by the collision spheres, which are what collide with
        /// walls and ceilings, and by the ledges it steps up and down.
        /// </summary>
        public AgentSize GetPathfindingAgentSize()
        {
            if (PhysicsObj == null)
                return AgentSize.Small;

            // a ledge is climbed when the foot sphere hits it and its top is within 1.5 x StepUpHeight
            var footRadius = PhysicsObj.PartArray != null && PhysicsObj.PartArray.GetNumSphere() > 0 ? PhysicsObj.PartArray.GetSphere()[0].Radius * PhysicsObj.Scale : Physics.PhysicsGlobals.DummySphere.Radius;
            var climb = Math.Min(footRadius, 1.5f * PhysicsObj.GetStepUpHeight());

            return Pathfinder.GetAgentSize(PhysicsObj.GetWallCollisionRadius(), PhysicsObj.GetWallCollisionHeight(), climb, PhysicsObj.GetStepDownHeight());
        }

        /// <summary>
        /// Plans a route to a goal, by default the route's own (see GetRouteGoal), on this creature's mesh (see
        /// GetPathfindingAgentSize).
        /// </summary>
        private List<Position> PlanRoute(out bool reachesTarget, Position goal = null)
        {
            reachesTarget = false;

            goal ??= GetRouteGoal();
            if (goal == null)
                return null;

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                return FindRouteThroughOpenings(goal, GetPathfindingAgentSize(), out reachesTarget);
            }
            finally
            {
                var landblock = CurrentLandblock;
                if (landblock != null)
                    landblock.RoutePlanningTime += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            }
        }

        /// <summary>
        /// The time a landblock's monster ticks may spend planning routes in one tick (see Landblock.RoutePlanningTime).
        /// A route can take tens of ms, so a pack woken at once plans a few routes per tick instead of all of them.
        /// </summary>
        private static readonly long MaxRoutePlanningTimePerTick = System.Diagnostics.Stopwatch.Frequency / 50; // 20 ms

        /// <summary>
        /// True if this creature's landblock has route planning time left this tick. A plan that can wait (starting a
        /// route, re-planning) waits for the creature's next tick otherwise.
        /// </summary>
        private bool CanPlanRouteThisTick => CurrentLandblock == null || CurrentLandblock.RoutePlanningTime < MaxRoutePlanningTimePerTick;

        /// <summary>
        /// True if the attack target has moved far enough from where the current route was planned to that the route
        /// should be planned again.
        /// </summary>
        private bool ShouldReplanRoute()
        {
            // a fixed destination doesn't move
            if (RouteDestination != null || AttackTarget == null || AttackTarget != RouteAttackTarget || RoutePlannedTargetLocation == null)
                return false;

            if (Time.GetUnixTime() - LastRouteTime < RouteReplanMinInterval)
                return false;

            // finish the ledge drop first: a new route planned from the ledge may lead another way
            if (IsLedgeDropping)
                return false;

            if (!CanPlanRouteThisTick)
                return false;

            return AttackTarget.Location.DistanceTo(RoutePlannedTargetLocation) > RouteReplanTargetMovedDistance;
        }

        /// <summary>
        /// True if the creature has been pushed off the leg it is walking, or an object has moved into the leg or the
        /// next one: the route is planned again from where it stands. The distance check goes first, as it is cheap.
        /// </summary>
        private bool IsRouteOffCourse()
        {
            if (CourseReplanCount >= MaxCourseReplans || RoutePositionTarget == null || RouteLegStart == null || (RouteDestination == null && (AttackTarget == null || AttackTarget != RouteAttackTarget)))
                return false;

            // a ledge drop or jump has its own course; one in the air (knocked off a ledge too) plans from where it lands
            if (IsLedgeDropping || IsRouteSteppingOut || IsRouteJumping || IsRouteFlying || RoutePosition.GetLink(RoutePositionTarget) is RouteLink.Jump or RouteLink.Flight || !PhysicsObj.TransientState.HasFlag(Physics.TransientStateFlags.OnWalkable))
                return false;

            if (PendingEndRoute || PendingRetryRoute || PendingContinueRoute || !CanPlanRouteThisTick)
                return false;

            var now = Time.GetUnixTime();
            if (now - LastRouteTime < RouteCourseReplanMinInterval)
                return false;

            // the leg from where it started to the waypoint, relative to the creature
            var start = Location.GetOffset(RouteLegStart);
            var leg = Location.GetOffset(RoutePositionTarget) - start;
            var along = leg.LengthSquared() < 0.0001f ? 0f : Math.Clamp(-Vector3.Dot(start, leg) / leg.LengthSquared(), 0f, 1f);
            if ((start + leg * along).LengthSquared() > RouteOffCourseDistance * RouteOffCourseDistance)
                return true;

            // a leg the planner can't bend round an object stays blocked: it is planned again slowly, not each second
            if (now - LastRouteTime < RouteObstacleReplanMinInterval || now - LastObstacleCheckTime < RouteObstacleCheckInterval)
                return false;

            LastObstacleCheckTime = now;

            var agentSize = GetPathfindingAgentSize();

            // the next leg is not checked from a link's start: it is a drop or a jump, not walked
            return Pathfinder.IsLegBlockedByObstacle(Location, RoutePositionTarget, agentSize) ||
                (RoutePosition.GetLink(RoutePositionTarget) == RouteLink.None && CurrentRouteIndex < CurrentRoute.Count && Pathfinder.IsLegBlockedByObstacle(RoutePositionTarget, CurrentRoute[CurrentRouteIndex], agentSize));
        }

        /// <summary>
        /// Plans the route again towards the route's goal from here. If no route is found the current one is kept, e.g.
        /// while the target stands somewhere off the mesh for a moment.
        /// </summary>
        private void ReplanRoute()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).ReplanRoute()");

            LastRouteTime = Time.GetUnixTime();
            if (RouteDestination == null)
                RoutePlannedTargetLocation = new Position(AttackTarget.Location);

            var route = PlanRoute(out var reachesTarget);
            if (route == null || route.Count == 0)
                return;

            AdoptRoute(route, reachesTarget);

            // the creature is on a move to a waypoint of the old route: ContinueRoute waits for it to end
            CancelPendingMovement();
        }

        /// <summary>
        /// Follows a newly planned route from its first waypoint, which this creature heads for on its next tick.
        /// </summary>
        private void AdoptRoute(List<Position> route, bool reachesTarget)
        {
            RouteReachesTarget = reachesTarget;
            CurrentRoute = route;
            CurrentRouteIndex = 0;
            PendingContinueRoute = true;

            if (reachesTarget && RouteAttackTarget != null)
                UnreachableTargets?.Remove(RouteAttackTarget.Guid.Full);

            // the mesh runs to the edge of a deep drop (see ObstacleErosion), so a routing creature needs EdgeSlide
            SetEdgeSlide(true);
        }

        /// <summary>
        /// Clients are told too: one that disagrees about EdgeSlide holds the creature on a ledge, or lets it off one,
        /// while its position updates say otherwise.
        /// </summary>
        private void SetEdgeSlide(bool edgeSlide)
        {
            if (PhysicsObj == null || PhysicsObj.State.HasFlag(PhysicsState.EdgeSlide) == edgeSlide)
                return;

            PhysicsObj.State ^= PhysicsState.EdgeSlide;
            EnqueueBroadcastPhysicsState();
        }

        private void StartRoute()
        {
            if (!MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).StartRoute()");

            if (IsRouting)
                return;

            LastRouteTime = Time.GetUnixTime();

            RequestedActivities &= ~MonsterActivity.RouteToTarget;
            IsRouting = true;

            var toDestination = RouteDestination != null;

            RoutePlannedTargetLocation = toDestination ? null : new Position(AttackTarget.Location);

            PartialRouteReplanCount = 0;
            CourseReplanCount = 0;
            var route = PlanRoute(out var reachesTarget);
            if (route == null || route.Count == 0)
            {
                EndRoute();

                // after EndRoute, which clears it; only about chasing the attack target
                if (!toDestination)
                {
                    LastRouteStartAttemptWasNullRoute = true;
                    MarkUnreachable(AttackTarget);
                }
                return;
            }

            LastRouteStartAttemptWasNullRoute = false;

            CancelPendingMovement();
            FailedMovementCount = 0;
            FailedSightCount = 0;

            RouteAttackTarget = toDestination ? null : AttackTarget;
            RoutePositionTarget = null;
            AdoptRoute(route, reachesTarget);
        }

        private void ContinueRoute(bool retry = false)
        {
            if (!MoveReady(true))
                return;

            if (DebugMove && !retry)
                Console.WriteLine($"{Name} ({Guid}).ContinueRoute()");

            if (retry)
                PendingRetryRoute = false;
            else
                PendingContinueRoute = false;

            // landed, or the ledge drop failed
            var wasLedgeDropping = IsLedgeDropping;
            EndLedgeDrop();

            // A failed ledge drop (e.g. stuck on the lip) is tried again from its start, rather than heading for the waypoint
            // after the landing along the edge. Reaching the start again resets FailedMovementCount, so the ledge drop's own
            // failures are counted, and FailedRoutingThreshold of them in a row end the route.
            if (retry && wasLedgeDropping && CurrentRouteIndex >= 2 && RoutePosition.IsLedgeDrop(CurrentRoute?[CurrentRouteIndex - 2]))
            {
                if (++FailedLedgeDropCount >= FailedRoutingThreshold)
                {
                    if (DebugMove)
                        Console.WriteLine($"{Name} ({Guid}).ContinueRoute() - the ledge drop failed {FailedLedgeDropCount} times, giving up the route");

                    EndRoute();
                    return;
                }

                CurrentRouteIndex -= 2;
                retry = false;
            }
            else if (wasLedgeDropping && !retry)
                FailedLedgeDropCount = 0; // landed

            var toDestination = RouteDestination != null;

            // a route chasing the attack target ends when the target is gone or changed
            if (CurrentRoute == null || (!toDestination && (AttackTarget == null || AttackTarget != RouteAttackTarget)))
            {
                EndRoute();
                return;
            }

            if (!retry)
            {
                if (!PassDoorAtWaypoint())
                    return;

                if (CurrentRoute != null && CurrentRouteIndex >= CurrentRoute.Count)
                {
                    if (!TryContinuePartialRoute())
                    {
                        if (!toDestination && !RouteReachesTarget)
                            MarkUnreachable(AttackTarget);
                        EndRoute();
                    }
                    return;
                }

                if (!toDestination && GetDistanceToTarget() >= MaxChaseRange)
                {
                    EndRoute();
                    FindNextTarget();
                    return;
                }

                // At the start of a ledge drop, the next waypoint is where it lands: head straight for it, off the ledge.
                var atLedgeDropStart = CurrentRouteIndex > 0 && RoutePosition.IsLedgeDrop(CurrentRoute[CurrentRouteIndex - 1]);

                var link = CurrentRouteIndex > 0 ? RoutePosition.GetLink(CurrentRoute[CurrentRouteIndex - 1]) : RouteLink.None;
                // a flyer flies jumps too; it only walks off a drop with no flight up beside it
                if (link == RouteLink.Flight || link == RouteLink.Jump && IsFlyer)
                {
                    BeginFlight();
                    return;
                }
                if (link == RouteLink.Jump)
                {
                    BeginJump();
                    return;
                }

                RoutePositionTarget = CurrentRoute[CurrentRouteIndex];
                CurrentRouteIndex++;

                if (atLedgeDropStart)
                    BeginLedgeDrop();
            }
            else
            {
                // attempt to step away from the nearest wall or drop, hopefully that will get us past the point we got stuck.
                var agentSize = GetPathfindingAgentSize();
                var nearbyWallPos = Pathfinder.GetNearestEdgePosition(Location, 1.0f, agentSize, true);
                if (nearbyWallPos != null)
                {
                    // A mesh edge can also be a ledge or one side of a narrow corridor, so stepping out from it can
                    // leave the mesh: bring the point back onto it.
                    var wallAvoidingPos = Pathfinder.GetClosestPointOnMesh(nearbyWallPos.InFrontOf(1.2f), agentSize);
                    if (wallAvoidingPos != null)
                    {
                        CancelPendingMovement();
                        FailedSightCount = 0;

                        // after the step, the route heads for the waypoint that failed again
                        RewindToRouteTarget();
                        IsRouteSteppingOut = true;

                        RouteMoveTo(wallAvoidingPos, RouteWaypointRadius, IsRouteWalking);
                        return;
                    }
                }
            }

            CancelPendingMovement();
            FailedSightCount = 0;

            // Measured from the centre: a waypoint counts as reached where it is, not a body radius early, except a door's
            // entry, so the body doesn't run into the closed door. A ledge drop is walked off, so the creature comes down
            // where LedgeDropFinder tested: running, it would land further out.
            var radius = RoutePosition.GetDoors(RoutePositionTarget).Length > 0 ? RouteWaypointRadius + PhysicsObj.GetRadius() : RouteWaypointRadius;

            // a jump's takeoff has its own approach (see ApproachTakeoff)
            var walkToTakeoff = false;
            var targetLink = RoutePosition.GetLink(RoutePositionTarget);
            if ((targetLink == RouteLink.Jump || targetLink == RouteLink.Flight) && !ApproachTakeoff(out radius, out walkToTakeoff))
                return;

            RouteLegStart = new Position(Location);
            RouteMoveTo(RoutePositionTarget, radius, IsRouteWalking || IsLedgeDropping || walkToTakeoff);
        }

        /// <summary>
        /// One leg of a walk along a route (or a step to the side of it): measured from the centre of the body, and run from 1 m
        /// (a leg is part of a chase, so it does not take the walk within 15 m of the position moves a creature makes on its own)
        /// </summary>
        private void RouteMoveTo(Position position, float radius, bool walk = false)
        {
            MoveTo(position, radius, 1.0f, false, useSpheres: false, walk: walk, interruptAnimations: true, walkShort: false);
        }

        /// <summary>
        /// At a door's entry on the route, opens the door and waits for it to swing open. False while waiting (the same
        /// step runs again on the next tick). A door this creature can't open ends the route there, to be planned again.
        /// </summary>
        private bool PassDoorAtWaypoint()
        {
            if (CurrentRoute == null || CurrentRouteIndex <= 0)
                return true;

            var opening = false;
            foreach (var guid in RoutePosition.GetDoors(CurrentRoute[CurrentRouteIndex - 1]))
            {
                var door = Pathfinder.GetDoor(guid);
                if (door == null)
                    continue;

                if (!door.IsOpen)
                {
                    if (!CanOpenDoors || !door.CanBeOpenedByCreatures)
                    {
                        if (CurrentRouteIndex < CurrentRoute.Count)
                        {
                            CurrentRoute.RemoveRange(CurrentRouteIndex, CurrentRoute.Count - CurrentRouteIndex);
                            RouteReachesTarget = false;
                        }
                        return true;
                    }

                    door.ActOnUse(this);
                }

                opening |= door.IsBusy;
            }

            if (!opening)
                return true;

            PendingContinueRoute = true;
            return false;
        }

        /// <summary>
        /// At the end of a planned route that fell short of the target, plans again from here: the route may have
        /// ended at the edge of what was loaded (outdoor tiles load in the background). Returns false if there is
        /// nothing more to follow: no new route, or one that gets no further than here. Without route planning time
        /// left this tick (see CanPlanRouteThisTick) it returns true and tries again on the next tick, which doesn't
        /// count as an attempt.
        /// </summary>
        private bool TryContinuePartialRoute()
        {
            var toDestination = RouteDestination != null;

            if (RouteReachesTarget || (!toDestination && AttackTarget == null) || PartialRouteReplanCount >= MaxPartialRouteReplans)
                return false;

            if (!CanPlanRouteThisTick)
            {
                PendingContinueRoute = true; // the same step again on the creature's next tick
                return true;
            }

            PartialRouteReplanCount++;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryContinuePartialRoute() - attempt {PartialRouteReplanCount}");

            LastRouteTime = Time.GetUnixTime();
            if (!toDestination)
                RoutePlannedTargetLocation = new Position(AttackTarget.Location);

            var route = PlanRoute(out var reachesTarget);
            if (route == null || route.Count == 0)
                return false;

            // a route that ends where we already are leads nowhere
            if (!reachesTarget && Location.DistanceTo(route[route.Count - 1]) <= 2.0f)
                return false;

            AdoptRoute(route, reachesTarget);
            return true;
        }

        /// <summary>
        /// Lets this creature walk off the ledge at the start of a ledge drop: EdgeSlide would keep it on the edge.
        /// MoveTo waits while it falls and goes on when it lands. The move to the landing walks (see ContinueRoute).
        /// </summary>
        private void BeginLedgeDrop()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).BeginLedgeDrop()");

            IsLedgeDropping = true;
            SetEdgeSlide(false);
        }

        private void EndLedgeDrop()
        {
            if (!IsLedgeDropping)
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndLedgeDrop()");

            IsLedgeDropping = false;
            SetEdgeSlide(true);
        }

        /// <summary>
        /// Points the route back at the waypoint it is heading for, so the next ContinueRoute heads for it again. Does
        /// nothing if it already does (e.g. after an earlier rewind).
        /// </summary>
        private void RewindToRouteTarget()
        {
            if (RoutePositionTarget != null && CurrentRouteIndex > 0 && CurrentRoute?[CurrentRouteIndex - 1] == RoutePositionTarget)
                CurrentRouteIndex--;
        }

        private void RetryRoute()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).RetryRoute()");

            ContinueRoute(true);
        }

        private void EndRoute(bool forced = true)
        {
            if (!forced && !MoveReady(true))
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndRoute()");

            PendingEndRoute = false;
            PendingContinueRoute = false;
            PendingRetryRoute = false;
            IsRouteSteppingOut = false;

            CancelPendingMovement();

            EndLedgeDrop();

            // a jump not yet leapt is called off; one in the air still lands (see UpdateJump)
            if (!IsJumpLaunched)
            {
                JumpTakeoff = null;
                JumpLanding = null;
            }
            JumpTakeoffTries = 0;
            HasReplannedForJump = false;
            HasSteppedBackFromJump = false;
            JumpClaims.Release(Guid.Full);

            // back to the creature's own setting for its other moves
            if (IsRouting)
                SetEdgeSlide(AllowEdgeSlide ?? false);

            IsRouting = false;
            FinishActivity(MonsterActivity.RouteToTarget);
            FinishActivity(MonsterActivity.TestRoute);
            IsRouteWalking = false;
            FailedLedgeDropCount = 0;
            RoutePositionTarget = null;
            RouteAttackTarget = null;
            RouteDestination = null;
            CurrentRoute = null;
            CurrentRouteIndex = 0;
            LastRouteStartAttemptWasNullRoute = false;
            RoutePlannedTargetLocation = null;
            RouteReachesTarget = false;
            RouteLegStart = null;
            PartialRouteReplanCount = 0;
        }
    }
}
