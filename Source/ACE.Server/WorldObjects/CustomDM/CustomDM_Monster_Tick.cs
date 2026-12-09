using System;
using System.Linq;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Pathfinding;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        /// <summary>
        /// What a creature has tried against an attack target it can't answer, in the order it tries them
        /// </summary>
        private enum NoCounterSteps
        {
            None,
            Missile,
            Magic,
            Route,
            Retreat,
        }

        private NoCounterSteps NoCounterStep;

        /// <summary>
        /// Missile and magic hits from the attack target that this creature was not answering
        /// </summary>
        private int UnansweredHits;

        private double UnansweredHitsResetTime = double.MaxValue;
        private const int MaxUnansweredHits = 3;
        private const double UnansweredHitsInterval = 60;

        private double LastAttackOnTargetTime;
        private const double AnsweringAfterAttackTime = 5;

        /// <summary>
        /// Set by a missile or magic hit from the attack target, for the next tick
        /// </summary>
        private bool HitByTarget;

        private double NextSpellRerollTime;

        private bool CalledForHelpWhenHurt;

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

            // pets keep their own targeting
            if (combatPet == null)
            {
                CheckAttackers(currentUnixTime);
                creatureTarget = AttackTarget as Creature;
                playerTarget = AttackTarget as Player;
            }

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

            if (!CalledForHelpWhenHurt && Health.Current * 2 < Health.MaxValue)
                CalledForHelpWhenHurt = CustomDM_AlertFriendly();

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
                LastAttackType = CurrentAttackType = GetNextAttackType();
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
            var leavingSpot = false;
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
                    // a missile has no arc beyond its range, which is the stand-off's to close, not a lost target
                    isInSight = isDirectiVisible && (CurrentAttackType != CombatType.Missile || !inRange || HasClearShot(AttackTarget));

                // a chase under way stops at once, short of the drop
                if (!isLineWalkable && IsMoving && !IsTurning && Activity == MonsterActivity.None)
                    CancelPendingMovement();

                if ((isMelee && isInSight) || (!isMelee && isInSight && inRange))
                {
                    FailedSightCount = 0;

                    // a bad spot to shoot from is not stopped at
                    leavingSpot = !isMelee && LeavesFiringSpot(currentUnixTime);

                    // a wander alone is seen through: it may be the side step for a clear shot
                    if (!leavingSpot && ((Activity | RequestedActivities) & (MonsterActivity.Emote | MonsterActivity.RouteToTarget)) != 0)
                    {
                        // If we can see our target abort everything and go for it.
                        if (DebugMove)
                            Console.WriteLine($"{Name} ({Guid}) Target in Sight!");

                        // An emote in progress is cut short rather than played out: ending it here lets the chase that follows start at once,
                        // and that move carries MotionFlags.AnimationBreak, which makes the clients drop the emote mid-play. This is only supported by the CustomDM client.
                        Interrupt(ActivityInterrupt.TargetInSight);
                    }
                    // Not necessary for melee as the range is close enough to the target that we never have to cancel the moveTo,
                    // nor for a stand-off move, which ends at the distance it was rolled for.
                    else if (!leavingSpot && !isMelee && isInSight && inRangeToStop && IsMoving && !LastMoveStandOff && !IsTurning && Activity is not (MonsterActivity.Wander or MonsterActivity.GrantPassage))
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

                if (combatPet == null && HandleUnansweredAttacks(currentUnixTime, isDirectiVisible))
                    return;

                if (UpdateActivity(MonsterActivity.RouteToTarget, currentUnixTime))
                    return;
            }

            UpdateTargetClose(currentUnixTime, distanceToTarget);

            if (CurrentAttackType != null)
            {
                var canStick = PhysicsObj.IsSticky && CurrentAttackType == CombatType.Melee && isMeleeVisible;

                // no shot from here with the bow or thrown weapon: close in until there is one, as far as it can
                var noShot = CurrentAttackType == CombatType.Missile && !isInSight && !AiImmobile && distanceToTarget > MaxMeleeRange;

                if (!canStick && distanceToTarget > MaxRange || noShot || (!AiOmnidirectional && !IsFacing(AttackTarget) && !IsSelfCast()))
                {
                    bool failedThresholds = FailedMovementCount >= FailedMovementThreshold || FailedSightCount >= FailedSightThreshold;

                    if (!IsMoving && !failedThresholds && !AiIncapableOfAnyMotion)
                        CustomDM_StartMovement(noShot);
                    else if (failedThresholds)
                    {
                        FailedMovementCount = 0;
                        FailedSightCount = 0;

                        var currentTarget = AttackTarget;
                        FindNextTarget();

                        if (currentTarget == AttackTarget)
                        {
                            if (HasRangedWeapon && CurrentAttackType == CombatType.Melee && LastWeaponSwitchTime + MaxSwitchWeaponFrequency < currentUnixTime && isDirectiVisible && HasClearShot(AttackTarget))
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
                    else if (HasRangedWeapon && CurrentAttackType == CombatType.Melee && distanceToTarget > 20 && LastWeaponSwitchTime + MaxSwitchWeaponFrequency < currentUnixTime && isDirectiVisible && HasClearShot(AttackTarget))
                        RequestWeaponSwitch(CombatType.Missile);
                }
                else if (!leavingSpot)
                    Attack();
            }

            // pets drawing aggro
            if (combatPet != null)
                combatPet.PetCheckMonsters();
        }

        /// <summary>
        /// Adds the attacker to the threat table, and counts the missile and magic hits from the attack target that this
        /// creature is not answering (see HandleUnansweredAttacks)
        /// </summary>
        private void CustomDM_OnAttackReceived(WorldObject attacker, CombatType attackType)
        {
            // a creature still waiting to act, e.g. alerted by an ally, waits no longer than one woken by a hit
            WakeUpDelayTicks = Math.Min(WakeUpDelayTicks, MaxHitWakeUpDelayTicks);

            if (Guid.IsPlayer() || attacker == this)
                return;

            var currentUnixTime = Time.GetUnixTime();
            AddThreat(attacker, AttackThreat).LastAttackTime = currentUnixTime;

            if (attacker != AttackTarget || (attackType != CombatType.Missile && attackType != CombatType.Magic))
                return;

            HitByTarget = true;

            var isAnswering = currentUnixTime - LastAttackOnTargetTime < AnsweringAfterAttackTime
                || IsRouting && RouteReachesTarget && RouteAttackTarget == AttackTarget
                || IsMoving && Activity == MonsterActivity.None && HasWalkableLineTo(AttackTarget);

            if (isAnswering)
                return;

            if (UnansweredHits == 0)
                UnansweredHitsResetTime = currentUnixTime + UnansweredHitsInterval;
            UnansweredHits++;
        }

        /// <summary>
        /// Forgets the unanswered hits and what was tried against them: the creature attacked, or has a new target
        /// </summary>
        private void ResetNoCounter()
        {
            NoCounterStep = NoCounterSteps.None;
            UnansweredHits = 0;
            UnansweredHitsResetTime = double.MaxValue;
            HitByTarget = false;
            LastAttackOnTargetTime = 0;
        }

        /// <summary>
        /// Called when this creature attacks its target
        /// </summary>
        private void OnAttackTargetAnswered()
        {
            // an attack already given up (a door in the way, no mana) or a spell on itself answers nothing
            if (!IsAttacking || IsSelfCast())
                return;

            ResetNoCounter();
            LastAttackOnTargetTime = Time.GetUnixTime();
        }

        /// <summary>
        /// Reacts to an attack target that hurts this creature from where it can't answer: with a bow or spells if it has
        /// them, else by finding a way there, or retreating. True if that takes up this tick.
        /// </summary>
        private bool HandleUnansweredAttacks(double currentUnixTime, bool isDirectVisible)
        {
            var wasHit = HitByTarget;
            HitByTarget = false;

            // shot at on the way to the target: shoot back if it can, else carry on
            if (wasHit && IsRouting && RouteAttackTarget == AttackTarget)
            {
                if (TrySwitchToMissile(currentUnixTime, isDirectVisible))
                {
                    EndRoute();
                    return true;
                }

                TryRerollForSpell(currentUnixTime, isDirectVisible);
            }

            if (UnansweredHitsResetTime <= currentUnixTime)
            {
                UnansweredHits = 0;
                UnansweredHitsResetTime = double.MaxValue;
            }

            // no route, or one still short of the target when planned again, is no way to answer. The first plan may stop
            // short at outdoor tiles that are still loading.
            var noRoute = NoCounterStep == NoCounterSteps.Route && UnansweredHits > 0 && (IsRouting ? !RouteReachesTarget && PartialRouteReplanCount > 0
                : !IsRequested(MonsterActivity.RouteToTarget) && AttackTarget is Creature target && !CanAnswer(target));

            if (UnansweredHits < MaxUnansweredHits && !noRoute)
            {
                if (NoCounterStep == NoCounterSteps.Magic)
                    TryRerollForSpell(currentUnixTime, isDirectVisible);

                return false;
            }

            UnansweredHits = 0;
            UnansweredHitsResetTime = double.MaxValue;

            if (noRoute)
                MarkUnreachable(AttackTarget);

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).HandleUnansweredAttacks() - after {NoCounterStep}");

            // allies with a bow or spells may be able to answer what this creature can't
            if (NoCounterStep == NoCounterSteps.None)
                CustomDM_AlertFriendly();

            if (NoCounterStep < NoCounterSteps.Missile)
            {
                NoCounterStep = NoCounterSteps.Missile;
                if (TrySwitchToMissile(currentUnixTime, isDirectVisible))
                    return true;
            }

            if (NoCounterStep < NoCounterSteps.Magic)
            {
                NoCounterStep = NoCounterSteps.Magic;
                if (isDirectVisible && HasOffensiveSpells)
                {
                    TryRerollForSpell(currentUnixTime, isDirectVisible);
                    return false;
                }
            }

            if (AiImmobile || !CanRoute)
                return false;

            if (NoCounterStep < NoCounterSteps.Route)
            {
                NoCounterStep = NoCounterSteps.Route;
                Interrupt(ActivityInterrupt.NewTarget);
                TryRoute();
                return false;
            }

            if (!CanPlanRouteThisTick)
            {
                UnansweredHits = MaxUnansweredHits; // the same step again on the next tick
                return false;
            }

            NoCounterStep = NoCounterSteps.Retreat;
            if (!TryRetreat())
                TryMoveToHome();

            return true;
        }

        private bool TrySwitchToMissile(double currentUnixTime, bool isDirectVisible)
        {
            if (!HasRangedWeapon || IsRanged || IsRequested(MonsterActivity.WeaponSwitch) || LastWeaponSwitchTime + MaxSwitchWeaponFrequency >= currentUnixTime)
                return false;

            if (!isDirectVisible || GetDistanceToTarget() > GetMaxMissileRange() || !HasClearShot(AttackTarget))
                return false;

            RequestWeaponSwitch(CombatType.Missile);
            return true;
        }

        /// <summary>
        /// Has the attack type rolled again, for a spell, as often as a creature fighting in melee gets to
        /// </summary>
        private void TryRerollForSpell(double currentUnixTime, bool isDirectVisible)
        {
            if (!isDirectVisible || IsAttacking || CurrentAttackType == CombatType.Magic || currentUnixTime < NextSpellRerollTime || !SpellCastReady() || !HasOffensiveSpells)
                return;

            NextSpellRerollTime = currentUnixTime + (AiUseMagicDelay ?? 3.0);
            CurrentAttackType = null;
        }

        private bool? HasOffensiveSpellsCache;

        private bool HasOffensiveSpells => HasOffensiveSpellsCache ??= HasKnownSpells && Biota.PropertiesSpellBook.Keys.Any(id => new Spell(id) is { NotFound: false, IsHarmful: true });
    }
}
