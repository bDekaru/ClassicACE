using System;
using System.Collections.Generic;
using System.Numerics;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Pathfinding;
using ACE.Server.Pathfinding.Geometry;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// The flights on a route: a flyer crosses a drop, a flight up or a jump's pit in straight legs with gravity off, its
    /// velocity set towards one point after another. Nothing else happens until it arrives.
    /// </summary>
    partial class Creature
    {
        /// <summary>
        /// How much longer than its legs take a flight is given to arrive, in seconds.
        /// </summary>
        private const double FlightTimeout = 3.0;

        /// <summary>
        /// How far from the landing a flight may end, seen from above and in height, and still have made it.
        /// </summary>
        private const float FlightLandingRadius = 1.5f;
        private const float FlightLandingHeight = 1.0f;

        /// <summary>
        /// How far above the upper floor a flight between floors turns.
        /// </summary>
        private const float FlightCornerRise = 0.5f;

        /// <summary>
        /// The points of the flight in progress, the landing last; null without one.
        /// </summary>
        private List<Position> FlightPath;

        private int FlightIndex;

        private float FlightSpeed;

        /// <summary>
        /// The velocity of the leg being flown.
        /// </summary>
        private Vector3 FlightVelocity;

        /// <summary>
        /// Set when a flight ends: physics goes on until the creature is on the ground.
        /// </summary>
        private bool IsSettlingFromFlight;

        /// <summary>
        /// When to give the flight up.
        /// </summary>
        private double FlightEndTime;

        /// <summary>
        /// The route the flight in progress is on.
        /// </summary>
        private List<Position> FlightRoute;

        private bool? GravityBeforeFlight;

        public bool IsFlyer => (AiOptions & (int)AiOption.Flies) != 0;

        public bool IsRouteFlying => FlightPath != null;

        /// <summary>
        /// True while flying, and while coming down from a flight: its physics then runs every server tick.
        /// </summary>
        public bool IsFlightAirborne => IsRouteFlying || IsSettlingFromFlight && !PhysicsObj.TransientState.HasFlag(TransientStateFlags.OnWalkable);

        /// <summary>
        /// Takes off towards the route's waypoint after the one the creature is at, a link's start.
        /// </summary>
        private void BeginFlight()
        {
            var takeoff = (RoutePosition)CurrentRoute[CurrentRouteIndex - 1];
            var landing = CurrentRoute[CurrentRouteIndex];

            CancelRouteStep();

            // the way was only tested clear from the takeoff
            if (IsOffTakeoff(takeoff))
            {
                ReturnToTakeoff(takeoff);
                return;
            }

            JumpTakeoffTries = 0;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).BeginFlight()");

            FlightPath = GetFlightPath(takeoff, landing);
            FlightIndex = 0;
            FlightRoute = CurrentRoute;

            var length = 0.0f;
            var from = Location;
            foreach (var point in FlightPath)
            {
                length += from.GetOffset(point).Length();
                from = point;
            }
            FlightSpeed = GetFullRunSpeed();
            FlightEndTime = Time.GetUnixTime() + length / FlightSpeed + FlightTimeout;

            // the property too, which a client that comes into range mid-flight is created from
            GravityBeforeFlight = GravityStatus;
            GravityStatus = false;
            EnqueueBroadcastPhysicsState();

            TakeOff();
            FlyTowards(FlightPath[0]);
            EnqueueBroadcastMotion(new Motion(this, MotionCommand.RunForward, FlightSpeed / MotionInterp.RunAnimSpeed));
        }

        /// <summary>
        /// The points a flight goes through after its takeoff. Between floors, it turns above or below the ledge, out from
        /// it over the lower floor (see LedgeDropFinder.GetFlightCorner). Over a jump's pit it keeps to what the jump's
        /// lowest arc was tested for: up to its height, level, and down.
        /// </summary>
        private static List<Position> GetFlightPath(RoutePosition takeoff, Position landing)
        {
            var way = takeoff.GetOffset(landing);

            if (takeoff.Link == RouteLink.Jump)
            {
                var height = JumpAbility.Unpack(takeoff.LinkData).minApex;
                var rise = new Vector3(way.X / 3.0f, way.Y / 3.0f, height);

                var across = rise + new Vector3(way.X / 3.0f, way.Y / 3.0f, 0.0f);

                return new List<Position> { new Position(takeoff) { Pos = takeoff.Pos + rise }, new Position(takeoff) { Pos = takeoff.Pos + across }, landing };
            }

            var (upper, toLower) = way.Z > 0 ? (landing, -way) : ((Position)takeoff, way);
            var outwards = Vector3.Normalize(new Vector3(toLower.X, toLower.Y, 0.0f)) * (takeoff.LinkData * 0.1f);

            // the corner is above the ledge's floor: a level leg along it would leave a client's creature on the ground,
            // where it stops short and never comes down
            outwards.Z = FlightCornerRise;

            return new List<Position> { new Position(upper) { Pos = upper.Pos + outwards }, landing };
        }

        private void FlyTowards(Position point)
        {
            var way = Location.GetOffset(point);

            if (way.X != 0.0f || way.Y != 0.0f)
            {
                Location.Rotate(new Vector3(way.X, way.Y, 0.0f));
                PhysicsObj.Position.Frame.Orientation = Location.Rotation;
            }

            // a client takes an airborne creature's heading only from a teleport; every leg heads the same way over the
            // ground, so the takeoff's is enough
            if (FlightIndex == 0)
                SendUpdatePosition(true);
            else
                UpdatePosition();

            FlightVelocity = way.LengthSquared() > 0.0001f ? Vector3.Normalize(way) * FlightSpeed : Vector3.Zero;
            PhysicsObj.set_velocity(FlightVelocity, false);
            EnqueueBroadcast(new GameMessageVectorUpdate(this));
        }

        /// <summary>
        /// Called after every physics step of a flight: turns at each point of its path once past it, and lands at the last.
        /// </summary>
        public void UpdateFlight()
        {
            if (!IsRouteFlying)
            {
                IsSettlingFromFlight &= IsFlightAirborne;
                return;
            }

            // a corpse falls
            if (IsDead)
            {
                CancelFlight();
                return;
            }

            var point = FlightPath[FlightIndex];
            if (Time.GetUnixTime() >= FlightEndTime)
                FinishFlight(false);
            else if (Vector3.Dot(Location.GetOffset(point), FlightVelocity) > 0.0f)
            {
                // a leg along a floor touches it again, and friction would stop the flight there
                LeaveGround();
                PhysicsObj.set_velocity(FlightVelocity, false);
            }
            else
            {
                if (++FlightIndex < FlightPath.Count)
                    FlyTowards(FlightPath[FlightIndex]);
                else
                    FinishFlight(Location.Distance2D(point) <= FlightLandingRadius && Math.Abs(Location.GetOffset(point).Z) <= FlightLandingHeight);
            }
        }

        /// <summary>
        /// Drops the flight in progress, if any: the creature falls from where it is.
        /// </summary>
        private void CancelFlight()
        {
            if (!IsRouteFlying)
                return;

            FlightPath = null;
            FlightRoute = null;
            EndFlightPhysics();
        }

        /// <summary>
        /// Ends the flight and takes its route on from the landing, as FinishJump does.
        /// </summary>
        private void FinishFlight(bool landed)
        {
            var landing = FlightPath[FlightPath.Count - 1];
            var route = FlightRoute;
            FlightPath = null;
            FlightRoute = null;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).FinishFlight() - {(landed ? "landed" : "missed the landing")} {Location.GetOffset(landing).Length():F2} m from the landing");

            EndFlightPhysics();
            EnqueueBroadcastMotion(new Motion(this, MotionCommand.Ready));

            // something in the way: on to the landing, rather than falling wherever it was stopped
            if (!landed && landing.Landblock == Location.Landblock)
                FakeTeleport(landing);

            FailedJumpCount = landed ? 0 : FailedJumpCount + 1;
            UpdatePosition();

            ContinueFromLanding(route, landing, landed);
        }

        private void EndFlightPhysics()
        {
            GravityStatus = GravityBeforeFlight ?? true;
            EnqueueBroadcastPhysicsState();
            IsSettlingFromFlight = true;

            PhysicsObj.calc_acceleration();
            // down, not zero: a client's creature still a little above the floor only touches it by moving, and ignores
            // later positions until it has
            PhysicsObj.set_velocity(-Vector3.UnitZ, false);
            EnqueueBroadcast(new GameMessageVectorUpdate(this));
        }
    }
}
