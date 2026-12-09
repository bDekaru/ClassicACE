using System;

using Microsoft.Extensions.Logging;

using ACE.Server.Entity;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        /// <summary>
        /// What a creature on the CustomDM AI is doing besides plain chasing and attacking (None). One at a time; requests are
        /// taken up in this order.
        /// </summary>
        [Flags]
        private enum MonsterActivity
        {
            None = 0,
            MoveHome = 0x01,
            TestRoute = 0x02,
            WeaponSwitch = 0x04,
            Emote = 0x08,
            GrantPassage = 0x10,
            Wander = 0x20,
            RouteToTarget = 0x40,
            Hold = 0x80,
            Flee = 0x100,
        }

        private enum ActivityInterrupt
        {
            TargetInSight,
            NewTarget,
            Disabled, // stunned, mesmerized, or a speed change that stops it
            GoHome,   // also going to sleep
            TestRoute,
        }

        private MonsterActivity Activity;
        private MonsterActivity RequestedActivities;

        /// <summary>
        /// The current activity's own move or animation is over: it ends once the creature is ready to move.
        /// </summary>
        private bool ActivityEndRequested;

        private void RequestActivity(MonsterActivity activity) => RequestedActivities |= activity;

        private bool IsRequested(MonsterActivity activity) => (RequestedActivities & activity) != 0;

        private void BeginActivity(MonsterActivity activity)
        {
            RequestedActivities &= ~activity;
            Activity = activity;
            ActivityEndRequested = false;
        }

        /// <summary>
        /// Drops the request for an activity, and ends it if it is the current one.
        /// </summary>
        private void FinishActivity(MonsterActivity activity)
        {
            RequestedActivities &= ~activity;

            if (Activity != activity)
                return;

            Activity = MonsterActivity.None;
            ActivityEndRequested = false;
        }

        /// <summary>
        /// When no activity is running, starts the first one requested among those up to last in their order, then runs the
        /// current one. True while that takes up this tick.
        /// </summary>
        private bool UpdateActivity(MonsterActivity last, double currentUnixTime)
        {
            var upToLast = (MonsterActivity)(((int)last << 1) - 1);

            // a request that can't be carried out drops itself, which brings up the next one
            while (Activity == MonsterActivity.None && (RequestedActivities & upToLast) != 0)
            {
                var next = (MonsterActivity)((int)RequestedActivities & -(int)RequestedActivities);
                StartActivity(next);
                if (IsRequested(next))
                    return true; // not ready for it yet
            }

            if (Activity != MonsterActivity.None)
                RunActivity(currentUnixTime);

            return Activity != MonsterActivity.None || (RequestedActivities & upToLast) != 0;
        }

        private void StartActivity(MonsterActivity activity)
        {
            switch (activity)
            {
                case MonsterActivity.MoveHome:
                    CustomDM_MoveToHome();
                    break;
                case MonsterActivity.WeaponSwitch:
                    CustomDM_SwitchWeapons();
                    break;
                case MonsterActivity.Emote:
                    Emote();
                    break;
                case MonsterActivity.GrantPassage:
                    GrantPassage();
                    break;
                case MonsterActivity.Wander:
                    Wander();
                    break;
                case MonsterActivity.RouteToTarget:
                    // without planning time left this tick, the route starts on a later one
                    if (CanPlanRouteThisTick)
                        StartRoute();
                    if (IsRouting)
                        BeginActivity(activity);
                    break;
                case MonsterActivity.Hold:
                    BeginActivity(activity);
                    break;
            }
        }

        private void RunActivity(double currentUnixTime)
        {
            switch (Activity)
            {
                case MonsterActivity.MoveHome:
                    CustomDM_UpdateMoveToHome();
                    break;
                case MonsterActivity.TestRoute:
                case MonsterActivity.RouteToTarget:
                    UpdateRoute();
                    break;
                case MonsterActivity.Hold:
                    UpdateHold(currentUnixTime);
                    break;
                case MonsterActivity.Flee:
                    UpdateFlee(currentUnixTime);
                    break;
                case MonsterActivity.WeaponSwitch:
                    if (Timers.RunningTime > SwitchWeaponsStartTime + MaxSwitchWeaponsTime)
                    {
                        // a creature that is switching weapons does nothing else until the switch ends: this is a failsafe for it never ending
                        log.LogWarning($"[Monster_Tick] 0x{Guid.Full:X8} {Name}: Fixed stuck weapon switch.");
                        CustomDM_EndSwitchWeapons();
                    }
                    break;
                case MonsterActivity.Emote:
                    if (!HasPendingAnimations && (ExpectedEmoteEndTime + 5) < currentUnixTime)
                    {
                        // In rare cases it seems OnMotionDone for an emote never gets triggered. This is a failsafe that gets the creature moving again.
                        log.LogWarning($"[Monster_Tick] 0x{Guid.Full:X8} {Name}: Fixed stuck emote.");
                        EndEmoting();
                    }
                    else if (ActivityEndRequested)
                        EndEmoting(false);
                    break;
                case MonsterActivity.Wander:
                    if (ActivityEndRequested)
                        EndWandering(false);
                    break;
                case MonsterActivity.GrantPassage:
                    if (ActivityEndRequested)
                        EndGrantPassage(false);
                    break;
            }
        }

        /// <summary>
        /// The activities each cause cuts short; the others carry on through it. A weapon switch always runs to its end, and
        /// a disabled creature takes its move home up again when it can move.
        /// </summary>
        private static MonsterActivity InterruptedBy(ActivityInterrupt cause)
        {
            const MonsterActivity chaseSide = MonsterActivity.Emote | MonsterActivity.Wander | MonsterActivity.RouteToTarget | MonsterActivity.Hold;

            return cause switch
            {
                ActivityInterrupt.TargetInSight or ActivityInterrupt.NewTarget => chaseSide,
                ActivityInterrupt.Disabled => chaseSide | MonsterActivity.GrantPassage | MonsterActivity.TestRoute | MonsterActivity.Flee,
                ActivityInterrupt.GoHome => chaseSide | MonsterActivity.GrantPassage | MonsterActivity.Flee,
                ActivityInterrupt.TestRoute => chaseSide | MonsterActivity.GrantPassage | MonsterActivity.TestRoute | MonsterActivity.MoveHome | MonsterActivity.Flee,
                _ => MonsterActivity.None,
            };
        }

        /// <summary>
        /// Drops the requests the cause cuts short and ends the current activity if it is one of them: at once, or for a
        /// target in sight once the creature is ready to move.
        /// </summary>
        private void Interrupt(ActivityInterrupt cause)
        {
            var interrupted = InterruptedBy(cause);
            RequestedActivities &= ~interrupted;

            if ((Activity & interrupted) == 0)
                return;

            if (cause == ActivityInterrupt.TargetInSight)
            {
                if (Activity == MonsterActivity.RouteToTarget)
                    PendingEndRoute = true;
                else
                    ActivityEndRequested = true;
                return;
            }

            switch (Activity)
            {
                case MonsterActivity.Emote:
                    EndEmoting();
                    break;
                case MonsterActivity.Wander:
                    EndWandering();
                    break;
                case MonsterActivity.GrantPassage:
                    EndGrantPassage();
                    break;
                case MonsterActivity.RouteToTarget:
                case MonsterActivity.TestRoute:
                    EndRoute();
                    break;
                case MonsterActivity.Hold:
                    EndHold();
                    break;
                case MonsterActivity.Flee:
                    EndFlee();
                    break;
                case MonsterActivity.MoveHome:
                    DropMoveToHome();
                    break;
            }
        }
    }
}
