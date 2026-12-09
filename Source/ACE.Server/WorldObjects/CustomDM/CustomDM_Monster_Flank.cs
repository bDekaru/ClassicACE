using System;
using System.Collections.Generic;

using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Pathfinding;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        // Melee attackers of a player who stands and fights spread around them instead of crowding one side. Only a standing
        // player: a creature can chase an object or move to a fixed spot, not keep to one side of a moving one.

        private const float FlankMoveRange = 8.0f;
        private const float FlankEngagedRange = 3.0f;

        /// <summary>
        /// Between the surfaces of an attacker on its spot and the target, within melee reach
        /// </summary>
        private const float FlankRingGap = 0.4f;
        private const float FlankSideGap = 0.3f;

        private const float FlankAngleStep = MathF.PI / 12;
        private const int MaxFlankAngleSteps = 10; // 150 degrees to either side of the way in

        /// <summary>
        /// The straight run to a spot further round than this would go through the target, so it goes by a point
        /// halfway round, this much further out.
        /// </summary>
        private const float MaxStraightFlankAngle = MathF.PI / 2;
        private const float FlankViaMargin = 1.0f;

        private const double FlankStandingTime = 1.0;
        private const double MaxFlankMoveTime = 4.0;
        private const double FlankRetryInterval = 1.0;
        private const double MaxFlankCheckGap = 3.0;

        /// <summary>
        /// Where this creature moved to beside its attack target, until that moves. One move per standing target.
        /// </summary>
        private Position FlankSpot;

        /// <summary>
        /// The point still to go by on the way to the flank spot, until the move to it is on its way
        /// </summary>
        private Position FlankVia;

        private Player FlankTarget;
        private Position FlankTargetPosition;
        private double FlankTargetStandingSince;
        private double LastFlankCheckTime;
        private double NextFlankSearchTime;

        /// <summary>
        /// When the move to the flank spot is given up. 0 with none under way.
        /// </summary>
        private double FlankMoveEndTime;

        /// <summary>
        /// For a melee attacker: moves it to a free side of a standing player who others are already fighting. True while
        /// that move takes up the tick.
        /// </summary>
        private bool UpdateFlanking(double currentUnixTime)
        {
            if (AttackTarget is not Player target)
                return false;

            // unwatched for a while, the target may have been anywhere in between
            var startsStanding = target != FlankTarget || currentUnixTime - LastFlankCheckTime > MaxFlankCheckGap || target.Location.DistanceTo(FlankTargetPosition) > 1.0f;
            LastFlankCheckTime = currentUnixTime;

            if (startsStanding)
            {
                FlankTarget = target;
                FlankTargetPosition = new Position(target.Location);
                FlankTargetStandingSince = currentUnixTime;
                FlankSpot = null;
                EndFlankMove();
                return false;
            }

            if (FlankMoveEndTime > 0)
            {
                // the last bit is left to the chase and sticky melee
                if (currentUnixTime < FlankMoveEndTime && Location.DistanceTo(FlankSpot) > 1.0f)
                {
                    if (IsMoving)
                        return true;

                    if (FlankVia != null)
                    {
                        FlankVia = null;
                        RouteMoveTo(FlankSpot, RouteWaypointRadius);
                        return true;
                    }
                }

                EndFlankMove();
                return false;
            }

            if (FlankSpot != null || currentUnixTime < NextFlankSearchTime || currentUnixTime - FlankTargetStandingSince < FlankStandingTime
                || AiImmobile || !CanRoute || Timers.RunningTime < NextMoveTime)
                return false;

            var distance = GetDistanceToTarget();
            if (distance <= MaxMeleeRange || distance > FlankMoveRange)
                return false;

            if (!TryFindFlankSpot(target, out var spot, out var via))
            {
                NextFlankSearchTime = currentUnixTime + FlankRetryInterval;
                return false;
            }

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).UpdateFlanking({spot.ToLOCString()}{(via != null ? " by " + via.ToLOCString() : "")})");

            CancelPendingMovement();
            RouteMoveTo(via ?? spot, RouteWaypointRadius);

            FlankSpot = spot;
            FlankVia = via;
            FlankMoveEndTime = currentUnixTime + MaxFlankMoveTime;
            return true;
        }

        /// <summary>
        /// A move cut short ends the flank move; so does arriving, unless that was at the point on the way.
        /// </summary>
        private void OnFlankMoveComplete(WeenieError status)
        {
            if (status != WeenieError.None || FlankVia == null)
                FlankMoveEndTime = 0;
        }

        private void EndFlankMove()
        {
            if (FlankMoveEndTime == 0)
                return;

            FlankMoveEndTime = 0;
            CancelPendingMovement();
        }

        /// <summary>
        /// The spot beside the target nearest to the side this creature comes from that no other attacker has, and the
        /// point to go there by if the straight run would go through the target. False if its own side is free (or no one
        /// else is there yet), or there is no other it can walk to.
        /// </summary>
        private bool TryFindFlankSpot(Player target, out Position spot, out Position via)
        {
            spot = null;
            via = null;

            var center = target.Location.ToGlobal();
            float AngleOf(Position position)
            {
                var offset = position.ToGlobal() - center;
                return MathF.Atan2(offset.Y, offset.X);
            }

            var taken = new List<float>();
            foreach (var other in GetVisibleMonsters())
            {
                if (!other.IsAwake || other.AttackTarget != target)
                    continue;

                var position = other.FlankMoveEndTime > 0 ? other.FlankSpot : other.Location;
                if (position.DistanceTo(target.Location) <= FlankEngagedRange)
                    taken.Add(AngleOf(position));
            }

            var radius = target.PhysicsObj.GetRadius() + PhysicsObj.GetRadius() + FlankRingGap;
            var width = (2 * PhysicsObj.GetRadius() + FlankSideGap) / radius; // as an angle on the ring
            bool IsFree(float angle) => taken.TrueForAll(other => MathF.Abs(MathF.IEEERemainder(angle - other, MathF.Tau)) >= width);

            var ownAngle = AngleOf(Location);
            if (IsFree(ownAngle))
                return false;

            var agentSize = GetPathfindingAgentSize();
            Position PointAt(float angle, float distance) => GetMeshPointBeside(target.Location, MathF.Cos(angle) * distance, MathF.Sin(angle) * distance, 0.5f, agentSize);

            for (var i = 1; i <= MaxFlankAngleSteps; i++)
            {
                for (var side = -1; side <= 1; side += 2)
                {
                    var turn = side * i * FlankAngleStep;
                    if (!IsFree(ownAngle + turn))
                        continue;

                    var candidate = PointAt(ownAngle + turn, radius);
                    if (candidate == null || !Pathfinder.HasWalkableLine(target.Location, candidate, agentSize))
                        continue;

                    Position wayThere = null;
                    if (MathF.Abs(turn) > MaxStraightFlankAngle && (wayThere = PointAt(ownAngle + turn / 2, radius + FlankViaMargin)) == null)
                        continue;

                    if (!Pathfinder.HasWalkableLine(Location, wayThere ?? candidate, agentSize) || wayThere != null && !Pathfinder.HasWalkableLine(wayThere, candidate, agentSize))
                        continue;

                    spot = candidate;
                    via = wayThere;
                    return true;
                }
            }

            return false;
        }
    }
}
