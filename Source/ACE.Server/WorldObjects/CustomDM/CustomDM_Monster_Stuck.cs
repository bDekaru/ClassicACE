using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        /// <summary>
        /// How far a creature stuck on its attack target has got in what it tries (see TakeStuckStep)
        /// </summary>
        private enum StuckSteps
        {
            None,
            Route,
            RangedOrMagic,
            Hold,
        }

        private StuckSteps StuckStep;

        /// <summary>
        /// A creature that has been neither stuck nor holding until then starts over
        /// </summary>
        private double StuckResetTime;
        private const double StuckMemoryTime = 30;

        private int UnstickTries;
        private double UnstickTriesResetTime;
        private const int MaxUnstickTries = 2;
        private const double UnstickTriesInterval = 20;

        /// <summary>
        /// When holding at the current target is given up, counted from the first hold. 0 before it.
        /// </summary>
        private double HoldGiveUpTime;

        private const double MaxHoldTime = 30;
        private const double HoldCheckInterval = 2;
        private const double HoldRouteInterval = 10;
        private double NextHoldCheckTime;
        private double NextHoldRouteTime;

        /// <summary>
        /// The nearest point to the target the last route found, still to be walked to while holding
        /// </summary>
        private Position HoldSpot;

        /// <summary>
        /// The next thing to try when the creature keeps failing to move or to see its attack target: a side step if the way
        /// looks open, a route, a bow or spells, holding as near as it can get, and in the end going home.
        /// </summary>
        private void TakeStuckStep(double currentUnixTime, bool isDirectVisible)
        {
            // a pet changes target on its own, without the reset
            if (currentUnixTime >= StuckResetTime || this is CombatPet)
            {
                StuckStep = StuckSteps.None;
                HoldGiveUpTime = 0;
            }

            StuckResetTime = currentUnixTime + StuckMemoryTime;

            // with an open line it is likely a small obstacle that the pathfinder and the physics disagree about
            if (!AiImmobile && HasWalkableLineTo(AttackTarget))
            {
                if (currentUnixTime >= UnstickTriesResetTime)
                {
                    UnstickTries = 0;
                    UnstickTriesResetTime = currentUnixTime + UnstickTriesInterval;
                }

                if (UnstickTries < MaxUnstickTries)
                {
                    UnstickTries++;
                    TryWandering(160, 200, 5);
                    return;
                }
            }

            if (StuckStep < StuckSteps.Route && !AiImmobile && CanRoute)
            {
                if (!CanPlanRouteThisTick)
                    return; // the same step again once the failure counts fill

                StuckStep = StuckSteps.Route;
                if (FindsRouteOrHoldSpot())
                {
                    TryRoute();
                    return;
                }

                MarkUnreachable(AttackTarget);
            }

            if (StuckStep < StuckSteps.RangedOrMagic)
            {
                StuckStep = StuckSteps.RangedOrMagic;

                if (TrySwitchToMissile(currentUnixTime, isDirectVisible))
                    return;

                if (CurrentAttackType != CombatType.Magic && isDirectVisible && HasOffensiveSpells)
                {
                    TryRerollForSpell(currentUnixTime, isDirectVisible);
                    return;
                }
            }

            // a pet stays with its own targeting
            if (this is CombatPet)
                return;

            if (HoldGiveUpTime == 0)
                HoldGiveUpTime = currentUnixTime + MaxHoldTime;
            else if (currentUnixTime >= HoldGiveUpTime)
            {
                TryMoveToHome();
                return;
            }

            StuckStep = StuckSteps.Hold;
            NextHoldRouteTime = currentUnixTime + HoldRouteInterval;
            RequestActivity(MonsterActivity.Hold);
        }

        /// <summary>
        /// True if a route reaches the attack target. If not, the end of what was found is the spot to hold at.
        /// </summary>
        private bool FindsRouteOrHoldSpot()
        {
            var route = PlanRoute(out var reachesTarget, AttackTarget.Location);
            if (!reachesTarget)
                HoldSpot = route is { Count: > 0 } && Location.DistanceTo(route[^1]) > 2.0f ? route[^1] : null;

            return reachesTarget;
        }

        /// <summary>
        /// Walks to the nearest point to the target and faces it from there, looking for a way to it now and then. A
        /// target that can be answered ends the hold (see ActivityInterrupt.TargetInSight).
        /// </summary>
        private void UpdateHold(double currentUnixTime)
        {
            StuckResetTime = currentUnixTime + StuckMemoryTime;

            if (ActivityEndRequested || AttackTarget == null)
            {
                EndHold();
                return;
            }

            if (currentUnixTime >= HoldGiveUpTime)
            {
                EndHold();
                TryMoveToHome();
                return;
            }

            // an emote, making way or a weapon switch comes first, and the hold goes on after it
            if (RequestedActivities != MonsterActivity.None)
            {
                // the walk cut short is taken up again
                if (IsRouting)
                    HoldSpot = RouteDestination;

                EndHold();
                RequestActivity(MonsterActivity.Hold);
                return;
            }

            if (currentUnixTime >= NextHoldRouteTime && !AiImmobile && CanRoute && CanPlanRouteThisTick)
            {
                NextHoldRouteTime = currentUnixTime + HoldRouteInterval;

                if (FindsRouteOrHoldSpot())
                {
                    EndHold();
                    TryRoute();
                    return;
                }
            }

            if (IsRouting)
            {
                UpdateRoute();
                return;
            }

            if (!MoveReady(true))
                return;

            if (HoldSpot != null)
            {
                if (CanPlanRouteThisTick)
                {
                    TryStartRouteTo(HoldSpot);
                    HoldSpot = null;
                }
            }
            else if (currentUnixTime >= NextHoldCheckTime)
            {
                NextHoldCheckTime = currentUnixTime + HoldCheckInterval;

                if (!IsFacing(AttackTarget))
                    TurnTo(AttackTarget, interruptAnimations: true);
                else if (LastEmoteTime + MaxEmoteFrequency < currentUnixTime && EmoteChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                    TryEmoting();
            }
        }

        private void EndHold()
        {
            if (IsRouting)
                EndRoute();

            FinishActivity(MonsterActivity.Hold);

            FailedMovementCount = 0;
            FailedSightCount = 0;
        }
    }
}
