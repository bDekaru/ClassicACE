using System;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Pathfinding;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        private int AttacksReceivedWithoutBeingAbleToCounter = 0;
        private double NextNoCounterResetTime = double.MaxValue;
        private static double NoCounterInterval = 60;
        private Position PreviousTickPosition = new Position();

        /// <summary>
        /// Primary dispatch for monster think
        /// </summary>
        private void CustomDM_Monster_Tick(double currentUnixTime)
        {
            var interruptTick = TickStatusEffects(currentUnixTime);

            // a jump runs undisturbed: no attacks and no re-planning until it lands. In the air it is seen through even if
            // the creature is stunned or put to sleep; before the leap it waits.
            if (IsRouteJumping && !IsDead && (IsJumpInFlight || !interruptTick && IsAwake))
            {
                UpdateJump();
                return;
            }

            if (interruptTick)
                return;

            if (!IsAwake)
            {
                if (MonsterState == State.Return)
                    MonsterState = State.Idle;

                if (IsFactionMob || HasFoeType)
                    FactionMob_CheckMonsters();

                return;
            }
            else if (!IsDead)
                TickAwakeUpkeep(currentUnixTime);
            else
                return;

            // a creature that has just been woken up waits a random number of ticks before it acts, this prevents creatures from acting in synch.
            if (WakeUpDelayTicks > 0)
            {
                WakeUpDelayTicks--;
                return;
            }

            if (MeshWaitTicks > 0)
            {
                if (Pathfinder.GetMeshLoadStatus(Location, GetPathfindingAgentSize()) != MeshLoadStatus.Loaded)
                {
                    // not loaded in time: this fight is fought with the classic AI
                    if (--MeshWaitTicks == 0)
                        UsesCustomDMAI = false;
                    return;
                }

                MeshWaitTicks = 0;
                TryRouteToTargetOutOfReach();
            }

            var combatPet = this as CombatPet;

            var creatureTarget = AttackTarget as Creature;
            var playerTarget = AttackTarget as Player;

            if (playerTarget != null && playerTarget.IsSneaking)
            {
                if (IsDirectVisible(playerTarget) && PlayerKillerStatus != PlayerKillerStatus.RubberGlue && PlayerKillerStatus != PlayerKillerStatus.Protected)
                    playerTarget.EndSneaking($"{Name} can still see you! You stop sneaking!");
            }

            if (IsAttacking)
            {
                if (PendingEndAttack)
                {
                    EndAttack(false);
                    if (PendingEndAttack)
                        return;
                }
                else if (!HasPendingAnimations && ACE.Server.Entity.Timers.RunningTime > NextMoveTime + StuckAttackGraceTime)
                {
                    // NextMoveTime is when the attack was due to end, so OnMotionDone (or the end of the missile attack's own chain) should have ended it
                    // by now. This is a failsafe that lets the creature attack again.
                    log.LogWarning($"[Monster_Tick] 0x{Guid.Full:X8} {Name}: Fixed stuck IsAttacking.");
                    EndAttack();
                }
            }

            if (EmoteManager.IsBusy)
                return;

            // a creature woken only to make way that has been given a target is now awake to fight
            if (AttackTarget != null)
                AwakeJustToGrantPassage = false;

            // moving home, a test route (see TryStartTestRoute) and a creature woken only to make way leave no room for
            // targets or attacks
            if (Activity is MonsterActivity.MoveHome or MonsterActivity.TestRoute || IsRequested(MonsterActivity.MoveHome) || AwakeJustToGrantPassage)
            {
                if (!UpdateActivity(MonsterActivity.GrantPassage, currentUnixTime) && AwakeJustToGrantPassage && currentUnixTime >= GrantPassageHomeTime)
                    TryMoveToHome();
                return;
            }

            CheckMissHome();    // tickrate?

            if (IsRequested(MonsterActivity.MoveHome))
                return;

            HandleFindTarget();

            if (IsRequested(MonsterActivity.MoveHome))
                return;

            if (AttackTarget == null)
            {
                TryMoveToHome();
                return;
            }

            if (creatureTarget != null && (creatureTarget.IsDead || (combatPet == null && !IsVisibleTarget(creatureTarget))) || (playerTarget != null && playerTarget.IsSneaking))
            {
                FindNextTarget();
                return;
            }

            if (firstUpdate)
            {
                if (CurrentMotionState.Stance == MotionStance.NonCombat)
                    DoAttackStance();

                if (IsAnimating)
                {
                    //PhysicsObj.ShowPendingMotions();
                    PhysicsObj.update_object();
                    return;
                }

                firstUpdate = false;
            }

            var distanceToTarget = GetDistanceToTarget();
            if (MonsterState == State.Awake && distanceToTarget >= MaxChaseRange)
            {
                CancelPendingMovement();
                FindNextTarget();
                return;
            }

            // a weapon switch comes before choosing and carrying out an attack
            if (Activity == MonsterActivity.WeaponSwitch || Activity == MonsterActivity.None && IsRequested(MonsterActivity.WeaponSwitch))
            {
                if (UpdateActivity(MonsterActivity.WeaponSwitch, currentUnixTime))
                    return;
            }

            // select a new weapon if missile launcher is out of ammo
            var weapon = GetEquippedWeapon();
            /*if (weapon != null && weapon.IsAmmoLauncher)
            {
                var ammo = GetEquippedAmmo();
                if (ammo == null)
                    SwitchToMeleeAttack();
            }*/

            if (weapon == null && CurrentAttackType != null && CurrentAttackType == CombatType.Missile)
            {
                EquipInventoryItems(true, false, true, false);
                DoAttackStance();
                CurrentAttackType = null;
            }

            // decide current type of attack
            if (CurrentAttackType == null)
            {
                CurrentAttackType = GetNextAttackType();
                if (CurrentAttackType != CombatType.Missile || !MissileCombatMeleeRangeMode)
                    MaxRange = GetMaxRange();
                else
                    MaxRange = MaxMeleeRange;

                if (AiIncapableOfAnyMotion && CurrentAttackType != CombatType.Magic)
                    CurrentAttackType = null;

                //if (CurrentAttack == AttackType.Magic)
                //MaxRange = MaxMeleeRange;   // FIXME: server position sync
            }

            var isMeleeVisible = true;
            var isDirectiVisible = true;
            var isInSight = true;
            var isMelee = CurrentAttackType == CombatType.Melee;
            var inRange = distanceToTarget < MaxRange;
            var inRangeToStop = distanceToTarget < MaxRange * 0.8f;

            if (!AiIncapableOfAnyMotion)
            {
                isMeleeVisible = IsMeleeVisible(AttackTarget, true);
                isDirectiVisible = IsDirectVisible(AttackTarget, true);

                // beyond reach, the straight run at the target has to be walkable too
                var isLineWalkable = inRange || !isMelee && !IsMoving || HasWalkableLineTo(AttackTarget);

                if (isMelee)
                    isInSight = isMeleeVisible && isLineWalkable;
                else
                    isInSight = isDirectiVisible;

                // a chase under way stops at once, short of the drop
                if (!isLineWalkable && IsMoving && !IsTurning && Activity == MonsterActivity.None)
                    CancelPendingMovement();

                if ((isMelee && isInSight) || (!isMelee && isInSight && inRange))
                {
                    FailedSightCount = 0;

                    // a wander alone is seen through: it may be the side step for a clear shot
                    if (((Activity | RequestedActivities) & (MonsterActivity.Emote | MonsterActivity.RouteToTarget)) != 0)
                    {
                        // If we can see our target abort everything and go for it.
                        if (DebugMove)
                            Console.WriteLine($"{Name} ({Guid}) Target in Sight!");

                        // An emote in progress is cut short rather than played out: ending it here lets the chase that follows start at once,
                        // and that move carries MotionFlags.AnimationBreak, which makes the clients drop the emote mid-play. This is only supported by the CustomDM client.
                        Interrupt(ActivityInterrupt.TargetInSight);
                    }
                    // Not necessary for melee as the range is close enough to the target that we never have to cancel the moveTo.
                    else if (!isMelee && isInSight && inRangeToStop && IsMoving && !IsTurning && Activity is not (MonsterActivity.Wander or MonsterActivity.GrantPassage))
                    {
                        if (DebugMove)
                            Console.WriteLine($"{Name} ({Guid}) Target in Range!");

                        CancelPendingMovement();
                    }
                }
                else if (!isMelee && isInSight && !inRange)
                {
                    if (DebugMove)
                        Console.WriteLine($"{Name} ({Guid}) Target Out of Range!");
                }
                else if (Activity == MonsterActivity.None && !IsAttacking)
                {
                    FailedSightCount++;
                    if (FailedSightCount >= FailedSightThreshold && HasPendingMovement)
                    {
                        if (DebugMove)
                            Console.WriteLine($"{Name} ({Guid}) Target Lost!");

                        CancelPendingMovement();
                    }
                }

                if (UpdateActivity(MonsterActivity.RouteToTarget, currentUnixTime))
                    return;

                if (NextNoCounterResetTime <= currentUnixTime)
                {
                    AttacksReceivedWithoutBeingAbleToCounter = 0;
                    NextNoCounterResetTime = double.MaxValue;
                }

                var distanceCovered = PreviousTickPosition?.SquaredDistanceTo(Location);
                PreviousTickPosition = new Position(Location);

                if (IsMoving && distanceCovered > 0.2)
                    AttacksReceivedWithoutBeingAbleToCounter = 0;

                if (AttackTarget != null && !Location.Indoors)
                {
                    var heightDifference = Math.Abs(Location.PositionZ - AttackTarget.Location.PositionZ);

                    if (heightDifference > 2.0 && AttacksReceivedWithoutBeingAbleToCounter > 2)
                    {
                        AttacksReceivedWithoutBeingAbleToCounter = 0;

                        if (HasRangedWeapon && CurrentAttackType == CombatType.Melee && !IsRequested(MonsterActivity.WeaponSwitch) && LastWeaponSwitchTime + 5 < currentUnixTime)
                        {
                            RequestWeaponSwitch(CombatType.Missile);
                            return;
                        }
                        else
                        {
                            FindNewHome(100, 260, 100);
                            TryMoveToHome();
                            return;
                        }
                    }
                }
            }

            if (CurrentAttackType != null)
            {
                var canStick = PhysicsObj.IsSticky && CurrentAttackType == CombatType.Melee && isMeleeVisible;

                if (!canStick && distanceToTarget > MaxRange || (!AiOmnidirectional && !IsFacing(AttackTarget) && !IsSelfCast()))
                {
                    bool failedThresholds = FailedMovementCount >= FailedMovementThreshold || FailedSightCount >= FailedSightThreshold;

                    if (!IsMoving && !failedThresholds && !AiIncapableOfAnyMotion)
                        CustomDM_StartMovement();
                    else if (failedThresholds)
                    {
                        FailedMovementCount = 0;
                        FailedSightCount = 0;

                        var currentTarget = AttackTarget;
                        FindNextTarget();

                        if (currentTarget == AttackTarget)
                        {
                            if (HasRangedWeapon && CurrentAttackType == CombatType.Melee && LastWeaponSwitchTime + MaxSwitchWeaponFrequency < currentUnixTime && isDirectiVisible)
                                RequestWeaponSwitch(CombatType.Missile);
                            else
                            {
                                if (LastEmoteTime + MaxEmoteFrequency < currentUnixTime && EmoteChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                                    TryEmoting();

                                if (LastWanderTime + MaxWanderFrequency < currentUnixTime && WanderChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                                {
                                    if (CanRoute && !LastRouteStartAttemptWasNullRoute)
                                        TryWandering(160, 200, 5);
                                    else
                                        TryWandering(100, 260, 7);
                                }

                                if (CanRoute)
                                    TryRoute();
                            }
                        }
                    }
                    else if (HasRangedWeapon && CurrentAttackType == CombatType.Melee && distanceToTarget > 20 && LastWeaponSwitchTime + MaxSwitchWeaponFrequency < currentUnixTime && isDirectiVisible)
                        RequestWeaponSwitch(CombatType.Missile);
                }
                else
                    Attack();
            }

            // pets drawing aggro
            if (combatPet != null)
                combatPet.PetCheckMonsters();
        }

        /// <summary>
        /// Counts the missile and magic hits from the attack target that this creature has not answered (see CustomDM_Monster_Tick)
        /// </summary>
        private void CustomDM_OnAttackReceived(WorldObject attacker, CombatType attackType)
        {
            // a creature still waiting to act, e.g. alerted by an ally, waits no longer than one woken by a hit
            WakeUpDelayTicks = Math.Min(WakeUpDelayTicks, MaxHitWakeUpDelayTicks);

            if (Guid.IsPlayer() || attacker != AttackTarget || (attackType != CombatType.Missile && attackType != CombatType.Magic))
                return;

            if (AttacksReceivedWithoutBeingAbleToCounter == 0)
                NextNoCounterResetTime = Time.GetFutureUnixTime(NoCounterInterval);
            AttacksReceivedWithoutBeingAbleToCounter++;
        }
    }
}
