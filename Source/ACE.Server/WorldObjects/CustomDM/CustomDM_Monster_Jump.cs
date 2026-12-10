using System;
using System.Collections.Generic;
using System.Numerics;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Pathfinding;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// The jumps on a route (see JumpFinder): the creature stops at the takeoff, turns to face the landing, pauses and
    /// leaps. Nothing else happens until it lands.
    /// </summary>
    partial class Creature
    {
        /// <summary>
        /// How close a creature walks up to a takeoff, and how far off it may be, seen from above, and still jump.
        /// </summary>
        private const float JumpTakeoffRadius = 0.2f;
        private const float MaxJumpTakeoffError = 0.35f;

        /// <summary>
        /// How much of the way to a takeoff is walked.
        /// </summary>
        private const float JumpWalkDistance = 3.0f;

        private const int MaxJumpTakeoffTries = 3;

        /// <summary>
        /// How far from a takeoff another creature has claimed this one waits.
        /// </summary>
        private const float JumpHoldDistance = 5.0f;

        private const double JumpWindUpSeconds = 0.75;

        /// <summary>
        /// How much longer than its arc takes a jump is given to land, in seconds.
        /// </summary>
        private const double JumpTimeout = 3.0;

        /// <summary>
        /// How far from the landing a jump may come down, seen from above and in height, and still have made it.
        /// </summary>
        private const float JumpLandingRadius = 1.5f;
        private const float JumpLandingHeight = 1.0f;

        /// <summary>
        /// The takeoff and landing of the jump in progress, null without one.
        /// </summary>
        private RoutePosition JumpTakeoff;
        private Position JumpLanding;

        private bool IsJumpLaunched;

        /// <summary>
        /// When to leap, and once in the air when to give up on landing.
        /// </summary>
        private double JumpTime;

        private int JumpTakeoffTries;

        // each once per wait for a claimed takeoff
        private bool HasReplannedForJump;
        private bool HasSteppedBackFromJump;

        /// <summary>
        /// The route the jump in progress is on.
        /// </summary>
        private List<Position> JumpRoute;

        /// <summary>
        /// Jumps that failed lately (see TickAwakeUpkeep for their decay). With MaxFailedJumps of them, routes take no jumps.
        /// </summary>
        private int FailedJumpCount;
        private const int MaxFailedJumps = 3;

        public bool IsRouteJumping => JumpTakeoff != null;

        public bool IsJumpInFlight => IsRouteJumping && IsJumpLaunched;

        /// <summary>
        /// True while in the air of a jump: its physics then runs every server tick (see UpdateObjectPhysics).
        /// </summary>
        public bool IsJumpAirborne => IsJumpLaunched && !PhysicsObj.TransientState.HasFlag(TransientStateFlags.OnWalkable);

        /// <summary>
        /// What this creature can jump, from its Jump and Run skills (CustomDM, which alone routes); null if it never jumps,
        /// or has failed too often lately. A flyer flies instead, whatever its jumping.
        /// </summary>
        public JumpAbility? GetJumpAbility()
        {
            var flies = IsFlyer;
            if (FailedJumpCount >= MaxFailedJumps || !flies && (AiOptions & (int)AiOption.NeverJumps) != 0)
                return null;

            var apex = MovementSystem.GetJumpHeight(0.0f, GetCreatureSkill(Skill.Jump).Current, 1.0f, 1.5f);

            return new JumpAbility(apex, GetFullRunSpeed(), Guid.Full, PhysicsObj.GetRadius(), flies);
        }

        private float GetFullRunSpeed() => MotionInterp.RunAnimSpeed * GetRunRate();

        private bool IsTakeoffClaimed(Position takeoff) => !IsFlyer && JumpClaims.IsClaimed(Guid.Full, takeoff, PhysicsObj.GetRadius());

        private void ClaimTakeoff(Position takeoff)
        {
            if (!IsFlyer)
                JumpClaims.Claim(Guid.Full, takeoff, PhysicsObj.GetRadius());
        }

        /// <summary>
        /// The step towards the takeoff the route heads for: sets how close to come and whether to walk. The takeoff is
        /// claimed for the walk up to it. While another creature has it, takes another jump if there is one, or else stands
        /// back and waits. False if there is no move to make here.
        /// </summary>
        private bool ApproachTakeoff(out float radius, out bool walk)
        {
            var takeoff = RoutePositionTarget;
            var distance = Location.DistanceTo(takeoff);

            // running would overshoot the takeoff: from farther off, run most of the way first
            radius = JumpWalkDistance;
            walk = false;

            if (IsLedgeDropping || !IsTakeoffClaimed(takeoff))
            {
                HasReplannedForJump = false;
                HasSteppedBackFromJump = false;

                if (!IsLedgeDropping && distance > JumpWalkDistance + 1.0f)
                    RewindToRouteTarget();
                else
                {
                    radius = JumpTakeoffRadius;
                    walk = true;
                    ClaimTakeoff(takeoff);
                }

                return true;
            }

            if (!HasReplannedForJump && CanPlanRouteThisTick)
            {
                HasReplannedForJump = true;
                LastRouteTime = Time.GetUnixTime();

                var route = PlanRoute(out var reachesTarget);
                var jump = route?.Find(p => RoutePosition.GetLink(p) == RouteLink.Jump);
                if (route?.Count > 0 && (jump != null ? !IsTakeoffClaimed(jump) : reachesTarget))
                {
                    if (DebugMove)
                        Console.WriteLine($"{Name} ({Guid}).ApproachTakeoff() - takeoff claimed, taking another way");

                    AdoptRoute(route, reachesTarget);
                    return false;
                }
            }

            // the same step again once there is a move to make or the takeoff is free
            RewindToRouteTarget();

            if (distance > JumpHoldDistance + 0.5f)
            {
                radius = JumpHoldDistance;
                return true;
            }

            if (distance < JumpHoldDistance - 1.0f && !HasSteppedBackFromJump)
            {
                HasSteppedBackFromJump = true;
                if (StepBackFrom(takeoff, JumpHoldDistance - distance))
                    return false;
            }

            // UpdateRoute doesn't get to this while a step is pending
            if (ShouldReplanRoute())
                ReplanRoute();

            PendingContinueRoute = true;
            return false;
        }

        /// <summary>
        /// Walks this far away from a takeoff, to leave it to another creature. False if there is no room to.
        /// </summary>
        private bool StepBackFrom(Position takeoff, float distance)
        {
            var offset = Location.ToGlobal() - takeoff.ToGlobal();
            var away = new Vector2(offset.X, offset.Y);
            if (away.Length() < 0.5f)
            {
                // a route can be cut off at a takeoff, without the landing
                if (CurrentRouteIndex + 1 >= CurrentRoute.Count)
                    return false;

                // on top of it: back from the ledge or pit
                var way = takeoff.ToGlobal() - CurrentRoute[CurrentRouteIndex + 1].ToGlobal();
                away = new Vector2(way.X, way.Y);
            }
            away = Vector2.Normalize(away) * distance;

            var back = new Position(Location);
            back.PositionX += away.X;
            back.PositionY += away.Y;
            back.SetLandblock();

            var agentSize = GetPathfindingAgentSize();
            var onMesh = Pathfinder.GetClosestPointOnMesh(back, agentSize);
            if (onMesh == null || !Pathfinder.HasWalkableLine(Location, onMesh, agentSize))
                return false;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).StepBackFrom() - making room at a claimed takeoff");

            IsRouteSteppingOut = true;
            MoveTo(onMesh, RouteWaypointRadius, 1.0f, false, useSpheres: false, walk: true, interruptAnimations: true);
            return true;
        }

        /// <summary>
        /// At the takeoff of a jump on the route, turns to face the landing. Walks up to the takeoff again first if too
        /// far from it.
        /// </summary>
        private void BeginJump()
        {
            var takeoff = (RoutePosition)CurrentRoute[CurrentRouteIndex - 1];
            var landing = CurrentRoute[CurrentRouteIndex];

            CancelRouteStep();

            if (IsOffTakeoff(takeoff))
            {
                ReturnToTakeoff(takeoff);
                return;
            }

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).BeginJump()");

            ClaimTakeoff(takeoff);

            JumpTakeoff = takeoff;
            JumpLanding = landing;
            JumpRoute = CurrentRoute;
            IsJumpLaunched = false;

            var facing = new Position(Location);
            var way = landing.ToGlobal() - Location.ToGlobal();
            facing.Rotate(new Vector3(way.X, way.Y, 0.0f));

            JumpTime = Time.GetUnixTime() + TurnTo(facing, interruptAnimations: true) + JumpWindUpSeconds;
        }

        private void CancelRouteStep()
        {
            CancelPendingMovement();

            // the cancelled move may have left a step pending
            PendingContinueRoute = false;
            PendingRetryRoute = false;
            PendingEndRoute = false;
        }

        private bool IsOffTakeoff(Position takeoff)
        {
            return Location.Distance2D(takeoff) > MaxJumpTakeoffError;
        }

        /// <summary>
        /// Walks to the takeoff again to line up anew (e.g. after being pushed off it), or gives the route up after too
        /// many tries.
        /// </summary>
        private void ReturnToTakeoff(Position takeoff)
        {
            if (++JumpTakeoffTries > MaxJumpTakeoffTries)
            {
                FailedJumpCount++;
                PendingEndRoute = true;
            }
            else
            {
                ClaimTakeoff(takeoff);
                MoveTo(takeoff, JumpTakeoffRadius, 1.0f, false, useSpheres: false, walk: true, interruptAnimations: true);
            }
        }

        /// <summary>
        /// Called by CustomDM_Monster_Tick instead of everything else while a jump is in progress.
        /// </summary>
        private void UpdateJump()
        {
            var currentTime = Time.GetUnixTime();

            if (!IsJumpLaunched)
            {
                if (currentTime >= JumpTime)
                    LaunchJump();
                return;
            }

            var airborne = IsJumpAirborne;
            if (airborne && currentTime < JumpTime)
                return;

            var offset = JumpLanding.ToGlobal() - Location.ToGlobal();
            var landed = !airborne && Location.Distance2D(JumpLanding) <= JumpLandingRadius && Math.Abs(offset.Z) <= JumpLandingHeight;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).UpdateJump() - {(landed ? "landed" : airborne ? "stuck in the air" : "missed the landing")} {offset.Length():F2} m from the landing");

            var takeoff = JumpTakeoff;

            PhysicsObj.set_velocity(Vector3.Zero, false); // no sliding or flying on
            FailedJumpCount = landed ? 0 : FailedJumpCount + 1;
            FinishJump(landed);

            // wedged somewhere it never lands from: back to the takeoff
            if (airborne)
                FakeTeleport(takeoff);
            UpdatePosition();
        }

        /// <summary>
        /// Drops the jump in progress, if any: the creature is being moved elsewhere.
        /// </summary>
        private void CancelJump()
        {
            CancelFlight();

            if (!IsRouteJumping)
                return;

            PhysicsObj.set_velocity(Vector3.Zero, false);
            FinishJump(false);
        }

        private void FinishJump(bool landed)
        {
            var (landing, route) = (JumpLanding, JumpRoute);

            JumpClaims.Release(Guid.Full);
            JumpTakeoff = null;
            JumpLanding = null;
            JumpRoute = null;
            IsJumpLaunched = false;

            ContinueFromLanding(route, landing, landed);
        }

        /// <summary>
        /// Takes the route of a jump or flight on from its landing, or has the route ended on its next step (so a route home
        /// is followed up as usual, see CustomDM_UpdateMoveToHome). A route that has replaced it is left alone.
        /// </summary>
        private void ContinueFromLanding(List<Position> route, Position landing, bool landed)
        {
            if (!IsRouting || CurrentRoute != route)
                return;

            PendingContinueRoute = landed;
            PendingRetryRoute = false;
            PendingEndRoute = !landed;

            if (landed)
            {
                RoutePositionTarget = landing;
                CurrentRouteIndex++;
            }
        }

        private void LaunchJump()
        {
            var way = JumpLanding.ToGlobal() - Location.ToGlobal();
            var across = new Vector3(way.X, way.Y, 0.0f);

            // between the link's two ends, which both sit a little above the floor
            var rise = JumpLanding.ToGlobal().Z - JumpTakeoff.ToGlobal().Z;

            // briefly off the ground (e.g. shoved): wait for it
            var onGround = PhysicsObj.TransientState.HasFlag(TransientStateFlags.OnWalkable);
            if (!onGround && Time.GetUnixTime() < JumpTime + JumpTimeout)
                return;

            // pushed or moved since it lined up: the arc is only known to be clear from the takeoff
            if (onGround && IsOffTakeoff(JumpTakeoff) && IsRouting && CurrentRoute == JumpRoute)
            {
                var takeoff = JumpTakeoff;
                JumpTakeoff = null;
                JumpLanding = null;
                JumpRoute = null;

                CancelRouteStep();
                ReturnToTakeoff(takeoff);
                return;
            }

            var apex = GetJumpAbility()?.GetLaunchApex(across.Length(), rise, JumpTakeoff.LinkData);
            if (apex == null || !onGround || IsOffTakeoff(JumpTakeoff))
            {
                FailedJumpCount++;
                FinishJump(false);
                return;
            }

            var duration = JumpAbility.GetDuration(rise, apex.Value);
            var velocity = across / duration;
            velocity.Z = MathF.Sqrt(-2.0f * PhysicsGlobals.Gravity * apex.Value);

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).LaunchJump() - {across.Length():F2} m across, {rise:F2} m up, apex {apex.Value:F2} m");

            TakeOff();
            PhysicsObj.set_velocity(velocity, false);

            IsJumpLaunched = true;
            JumpTakeoffTries = 0;
            JumpClaims.Release(Guid.Full);
            JumpTime = Time.GetUnixTime() + duration + JumpTimeout;

            EnqueueBroadcast(new GameMessageVectorUpdate(this));
        }

        /// <summary>
        /// Leaves the ground as a player's jump does (see Player.HandleActionJump); the caller sets the velocity.
        /// </summary>
        private void TakeOff()
        {
            PhysicsObj.UpdateTime = PhysicsTimer.CurrentTime;
            LeaveGround();
            PhysicsObj.RemoveLinkAnimations();
            PhysicsObj.MovementManager.MotionInterpreter.PendingMotions.Clear();
            PhysicsObj.IsAnimating = false;
        }

        private void LeaveGround()
        {
            PhysicsObj.TransientState &= ~(TransientStateFlags.Contact | TransientStateFlags.WaterContact);
            PhysicsObj.calc_acceleration();
            PhysicsObj.set_on_walkable(false);
        }
    }
}
