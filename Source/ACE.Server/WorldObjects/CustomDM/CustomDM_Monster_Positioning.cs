using System;
using System.Numerics;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Pathfinding;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        // The numbers below are starting values, to judge in play.

        /// <summary>
        /// A spot is bad to shoot from when a ledge drop or a jump starts within this distance (see IsBadFiringSpot).
        /// </summary>
        private const float BadSpotLinkRadius = 2.0f;

        /// <summary>
        /// ...when the floor ends within this distance on both sides of it.
        /// </summary>
        private const float BadSpotConfinedReach = 2.5f;

        /// <summary>
        /// ...or when another creature's route passes within its own radius and this much more of it, in its next stretch of this length.
        /// </summary>
        private const float BadSpotRouteClearance = 1.0f;
        private const float BadSpotRouteLookAhead = 6.0f;

        /// <summary>
        /// How often, in seconds, a creature that holds its place to shoot asks whether it is a bad spot; and how long after
        /// it has moved to a better one.
        /// </summary>
        private const double FiringSpotCheckInterval = 2.0;
        private const double FiringSpotMovedInterval = 4.0;

        /// <summary>
        /// How long, in seconds, a creature with no better spot nearby keeps to the route to its target rather than stop on
        /// a bad one.
        /// </summary>
        private const double SkipHoldTime = 10.0;

        private static readonly float[] FiringSpotRadii = { 3.0f, 6.0f, 10.0f };
        private const int FiringSpotAngles = 16;

        /// <summary>
        /// How near a spot to shoot from may be to the target: an archer's half of its range, a caster's this much.
        /// </summary>
        private const float CasterMinFiringDistance = 4.0f;

        /// <summary>
        /// A creature with a melee weapon that has had its missile target this close, in seconds, rolls every
        /// CloseTargetRollInterval for a chance to switch to it.
        /// </summary>
        private const double CloseTargetDelay = 5.0;
        private const double CloseTargetRollInterval = 3.0;
        private const float CloseTargetSwitchChance = 0.25f;

        /// <summary>
        /// How long, in seconds, a creature that found no firing spot does not look again.
        /// </summary>
        private const double NoFiringSpotDelay = 5.0;

        private double NextFiringSpotCheckTime;
        private double SkipHoldUntil;
        private double NoFiringSpotUntil;

        /// <summary>
        /// True while the Wander activity requested or running is the step to a firing spot.
        /// </summary>
        private bool FiringSpotWander;

        /// <summary>
        /// When the next roll for a switch to melee is due, once the target has been close; 0 while it is not.
        /// </summary>
        private double NextCloseTargetRollTime;

        /// <summary>
        /// For a ranged or magic attacker with its target in sight and in range: true if it is not to stop and shoot here now. It
        /// is stepping to a better spot, or has none and keeps to the route to its target, down a drop, for the time being. It
        /// asks whether where it stands is a bad spot at most every FiringSpotCheckInterval.
        /// </summary>
        private bool LeavesFiringSpot(double currentUnixTime)
        {
            const MonsterActivity route = MonsterActivity.RouteToTarget;

            if (FiringSpotWander && ((Activity | RequestedActivities) & MonsterActivity.Wander) == 0)
                FiringSpotWander = false;

            if (FiringSpotWander)
                return true;

            var skipping = currentUnixTime < SkipHoldUntil && ((Activity | RequestedActivities) & route) != 0;

            if (currentUnixTime < NextFiringSpotCheckTime || AiImmobile || PhysicsObj == null || !CanRoute || !CanPlanRouteThisTick || Activity is not (MonsterActivity.None or route or MonsterActivity.Emote))
                return skipping;

            NextFiringSpotCheckTime = currentUnixTime + FiringSpotCheckInterval;

            if (!IsBadFiringSpot(Location))
            {
                SkipHoldUntil = 0;
                return false;
            }

            if (skipping)
                return true;

            if (TryMoveToFiringSpot(currentUnixTime))
                return true;

            // nowhere better close by: on towards the target, down the drop, and shoot from below
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).LeavesFiringSpot() - no better spot, keeping to the route");

            SkipHoldUntil = currentUnixTime + SkipHoldTime;
            TryRoute();

            return ((Activity | RequestedActivities) & route) != 0;
        }

        /// <summary>
        /// Sends this creature to the nearest spot with a shot at its target that is not a bad one (see TryFindFiringSpot) as a
        /// wander, which a target in sight does not cut short. False if there is none.
        /// </summary>
        private bool TryMoveToFiringSpot(double currentUnixTime)
        {
            // a wander under way, or asked for, is not replaced
            if (AiImmobile || !CanRoute || !CanPlanRouteThisTick || currentUnixTime < NoFiringSpotUntil || ((Activity | RequestedActivities) & MonsterActivity.Wander) != 0)
                return false;

            if (!TryFindFiringSpot(out var spot))
            {
                NoFiringSpotUntil = currentUnixTime + NoFiringSpotDelay;
                return false;
            }

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryMoveToFiringSpot({spot.ToLOCString()})");

            // a route to the target ends first, once the creature is ready to move
            Interrupt(ActivityInterrupt.TargetInSight);

            FiringSpotWander = true;
            WanderTarget = spot;
            RequestActivity(MonsterActivity.Wander);
            NextFiringSpotCheckTime = currentUnixTime + FiringSpotMovedInterval;

            return true;
        }

        /// <summary>
        /// Looks on rings around the creature for the nearest spot, from the smallest ring up, that it can walk to, within the
        /// weapon's band from the target and not a bad one, with a shot at the target.
        /// </summary>
        private bool TryFindFiringSpot(out Position spot)
        {
            spot = null;

            if (AttackTarget == null || PhysicsObj == null)
                return false;

            var agentSize = GetPathfindingAgentSize();
            var targetLocation = AttackTarget.Location;
            var isArcher = CurrentAttackType == CombatType.Missile;
            var minDistance = isArcher ? MaxRange / 2 : CasterMinFiringDistance;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();

            foreach (var radius in FiringSpotRadii)
            {
                var nearestDistance = float.MaxValue;

                for (var i = 0; i < FiringSpotAngles; i++)
                {
                    var angle = i * 2 * MathF.PI / FiringSpotAngles;
                    var candidate = GetMeshPointBeside(Location, MathF.Cos(angle) * radius, MathF.Sin(angle) * radius, 2.0f, agentSize);
                    if (candidate == null)
                        continue;

                    var distance = candidate.Distance2D(Location);
                    var targetDistance = candidate.DistanceTo(targetLocation);
                    if (distance >= nearestDistance || targetDistance >= MaxRange || targetDistance < minDistance)
                        continue;

                    // the costly tests last
                    if (!Pathfinder.HasWalkableLine(Location, candidate, agentSize) || IsBadFiringSpot(candidate))
                        continue;

                    // a caster's spell has no arc to check: a line it could walk to the target will do
                    if (!(isArcher ? HasClearShot(AttackTarget, candidate) : Pathfinder.HasWalkableLine(candidate, targetLocation, agentSize)))
                        continue;

                    spot = candidate;
                    nearestDistance = distance;
                }

                // each ring takes route planning time like a route does, and the next one waits for a tick with some left
                if (CurrentLandblock != null)
                {
                    var now = System.Diagnostics.Stopwatch.GetTimestamp();
                    CurrentLandblock.RoutePlanningTime += now - started;
                    started = now;
                }

                if (spot != null)
                    return true;

                if (!CanPlanRouteThisTick)
                    return false;
            }

            return false;
        }

        /// <summary>
        /// The mesh point at this offset from the origin. Null if the mesh pulls it further than the tolerance away: a
        /// wall or a drop is in between.
        /// </summary>
        private static Position GetMeshPointBeside(Position origin, float x, float y, float tolerance, AgentSize agentSize)
        {
            var wanted = new Position(origin);
            wanted.PositionX += x;
            wanted.PositionY += y;
            wanted.SetLandblock();

            var point = Pathfinder.GetClosestPointOnMesh(wanted, agentSize);
            return point != null && point.Distance2D(wanted) <= tolerance ? point : null;
        }

        /// <summary>
        /// True if a creature that stops at this spot to shoot gets in the way: it stands where a ledge drop or a jump starts
        /// (or a takeoff claimed by a creature about to jump), in a doorway or corridor, or on the way another creature is heading.
        /// </summary>
        private bool IsBadFiringSpot(Position spot)
        {
            return Pathfinder.IsLinkStartOrConfined(spot, BadSpotLinkRadius, BadSpotConfinedReach, GetPathfindingAgentSize()) || IsTakeoffClaimed(spot) || IsOnOthersRoute(spot);
        }

        /// <summary>
        /// True if another awake creature of this one's kind has a route whose next stretch passes the spot too close for this
        /// one to stand there.
        /// </summary>
        private bool IsOnOthersRoute(Position spot)
        {
            var clearance = PhysicsObj.GetRadius() + BadSpotRouteClearance;
            var spotGlobal = spot.ToGlobal();
            var spotPoint = new RcVec3f(spotGlobal.X, 0, spotGlobal.Y);
            var landblockGroup = CurrentLandblock?.CurrentLandblockGroup;
            if (landblockGroup == null)
                return false;

            foreach (var other in PhysicsObj.ObjMaint.GetVisibleTargetsValuesOfTypeCreature())
            {
                // creatures of one landblock group tick one after another, so only theirs hold still while this one looks
                if (other == this || other is Player || !other.IsAwake || !other.UsesCustomDMAI || !other.IsRouting || !SameFaction(other) && other.CreatureType != CreatureType || other.CurrentLandblock?.CurrentLandblockGroup != landblockGroup)
                    continue;

                var route = other.CurrentRoute;
                if (route == null)
                    continue;

                var from = other.Location.ToGlobal();
                var left = BadSpotRouteLookAhead;

                // the index is already past the waypoint the creature is walking to
                for (var i = Math.Max(other.CurrentRouteIndex - 1, 0); i < route.Count && left > 0; i++)
                {
                    var to = route[i].ToGlobal();
                    var leg = new Vector2(to.X - from.X, to.Y - from.Y);
                    var length = leg.Length();
                    var reach = length > left ? left / length : 1.0f;
                    var legStart = new RcVec3f(from.X, 0, from.Y);
                    var legEnd = new RcVec3f(from.X + leg.X * reach, 0, from.Y + leg.Y * reach);

                    if (DtUtils.DistancePtSegSqr2D(spotPoint, legStart, legEnd, out _) < clearance * clearance)
                        return true;

                    left -= length;
                    from = to;
                }
            }

            return false;
        }

        /// <summary>
        /// An attacker with a missile weapon, and a melee weapon too, that has had its target close for a while, now and then
        /// switches to melee.
        /// </summary>
        private void UpdateTargetClose(double currentUnixTime, float distanceToTarget)
        {
            if (CurrentAttackType != CombatType.Missile || !HasMeleeWeapon || distanceToTarget > MaxMeleeRange + 1.0f)
            {
                NextCloseTargetRollTime = 0;
                return;
            }

            if (NextCloseTargetRollTime == 0)
                NextCloseTargetRollTime = currentUnixTime + CloseTargetDelay;

            if (currentUnixTime < NextCloseTargetRollTime)
                return;

            NextCloseTargetRollTime = currentUnixTime + CloseTargetRollInterval;

            if (LastWeaponSwitchTime + MaxSwitchWeaponFrequency < currentUnixTime && ThreadSafeRandom.Next(0.0f, 1.0f) < CloseTargetSwitchChance)
                RequestWeaponSwitch(CombatType.Melee);
        }
    }
}
