using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        private static readonly float[] FleeRadii = { 30, 20, 15 };

        private const float MaxFleeRouteLength = 45;
        private const float FleeAllyDistance = 10;
        private const double MaxFleeHoldTime = 15;
        private const int MaxFlees = 2;

        private int FleeCount;

        /// <summary>
        /// Set by a flee: the next one needs health back above half first
        /// </summary>
        private bool FleeNeedsRecovery;

        private Queue<Position> FleeSpots;
        private Position FleeSpot;

        /// <summary>
        /// When holding at the flee spot ends. 0 on the way there.
        /// </summary>
        private double FleeHoldEndTime;

        /// <summary>
        /// A creature that flees (AiOption.Flees) runs from its attack target when badly hurt. True once it is on its way.
        /// </summary>
        private bool TryStartFlee(double currentUnixTime)
        {
            if (FleeNeedsRecovery && Health.Current * 2 > Health.MaxValue)
                FleeNeedsRecovery = false;

            if ((AiOptions & (int)AiOption.Flees) == 0 || FleeCount >= MaxFlees || FleeNeedsRecovery || Health.Current * 4 >= Health.MaxValue
                || AttackTarget is not Creature attacker || IsHeldByTaunt || AiImmobile || AiIncapableOfAnyMotion || !CanRoute)
            {
                FleeSpots = null;
                return false;
            }

            // not in the middle of an attack or a weapon switch
            if (IsAttacking || Activity == MonsterActivity.WeaponSwitch || Timers.RunningTime < NextMoveTime || !CanPlanRouteThisTick)
                return false;

            FleeSpots ??= FindFleeSpots(attacker);
            if (!TryTakeReachableSpot(FleeSpots, out var spot, MaxFleeRouteLength))
                return false;

            FleeSpots = null;
            if (spot == null)
            {
                // cornered: it fights on, and doesn't look again
                FleeCount = MaxFlees;
                return false;
            }

            StopCurrentActivity(false);
            if (!TryStartRouteTo(spot))
                return false;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryStartFlee() - from {attacker.Name}");

            BeginActivity(MonsterActivity.Flee);
            FleeSpot = spot;
            FleeHoldEndTime = 0;
            FleeCount++;
            FleeNeedsRecovery = true;

            CustomDM_AlertFriendly();
            return true;
        }

        /// <summary>
        /// Spots away from the attacker, none back past it, within this creature's home radius and landblock, those near an ally first
        /// </summary>
        private Queue<Position> FindFleeSpots(Creature attacker)
        {
            var allies = GetVisibleAllies().ToList();
            var home = GetPosition(PositionType.Home);

            return new Queue<Position>(FindRetreatSpots(attacker, FleeRadii, RetreatAngles.Take(1))
                .Where(spot => spot.Landblock == Location.Landblock && spot.SquaredDistanceTo(home) <= HomeRadiusSq)
                .OrderByDescending(spot => allies.Any(ally => spot.DistanceTo(ally.Location) <= FleeAllyDistance)));
        }

        /// <summary>
        /// Runs to the flee spot, then holds there facing the attacker until it has recovered or has waited long enough.
        /// One whose attacker comes within melee reach there turns to fight, and flees no more.
        /// </summary>
        private void UpdateFlee(double currentUnixTime)
        {
            if (AttackTarget is not Creature attacker || attacker.IsDead || !IsVisibleTarget(attacker) || attacker is Player { IsSneaking: true })
            {
                EndFlee();
                return;
            }

            if (IsRouting)
            {
                UpdateRoute();
                return;
            }

            if (GetDistanceToTarget() <= MaxMeleeRange)
            {
                FleeCount = MaxFlees;
                EndFlee();
                return;
            }

            if (FleeHoldEndTime == 0)
            {
                // a route that gave up short of the spot
                if (Location.DistanceTo(FleeSpot) > 2.0f)
                {
                    EndFlee();
                    return;
                }

                FleeHoldEndTime = currentUnixTime + MaxFleeHoldTime;
            }

            if (currentUnixTime >= FleeHoldEndTime || Health.Current * 2 > Health.MaxValue)
                EndFlee();
            else if (MoveReady(true) && !IsFacing(attacker))
                TurnTo(attacker, interruptAnimations: true);
        }

        private void EndFlee()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndFlee()");

            if (IsRouting)
                EndRoute();

            CancelPendingMovement();
            FinishActivity(MonsterActivity.Flee);

            FailedMovementCount = 0;
            FailedSightCount = 0;
        }
    }
}
