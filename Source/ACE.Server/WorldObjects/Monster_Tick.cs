using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Network.GameMessages.Messages;
using System;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        protected const double monsterTickInterval = 0.2;

        public double NextMonsterTickTime;

        /// <summary>
        /// How long an awake creature goes without a position broadcast before Monster_Tick sends one anyway, in seconds
        /// </summary>
        private const double PositionKeepAliveInterval = 1.0;

        /// <summary>
        /// True while the physics step broadcasts this creature's position when it moves or turns. A position broadcast from Monster_Tick would
        /// be up to a whole physics step old (the two run on unrelated timers), and a client chases each position it receives, so the creature
        /// would be pulled back by however old it was. Creatures that tick elsewhere (pets, game pieces) and sticky creatures send none here.
        /// </summary>
        public bool BroadcastsPositionAfterPhysics => IsAwake && !IsDead && !IsChessPiece && !IsPassivePet && !PhysicsObj.IsSticky;

        /// <summary>
        /// The least time between position broadcasts while a creature is on a move or turn, in seconds. A retail client can't turn a creature
        /// while it is correcting it toward a position, so one at every physics step leaves it facing the wrong way. Retail sent about 1.5 a second.
        /// </summary>
        private const double MovingPositionInterval = 0.55;

        private bool HasUnsentPosition;

        public void BroadcastPositionAfterPhysics(bool hasChanged)
        {
            if (!BroadcastsPositionAfterPhysics || !(hasChanged || HasUnsentPosition))
                return;

            var isDue = !PhysicsObj.IsMovingTo() || (DateTime.UtcNow - LastUpdatePosition).TotalSeconds >= MovingPositionInterval;
            HasUnsentPosition = !isDue;
            UpdatePosition(isDue);
        }

        public double NextFailureCountersDecayTime;

        private bool firstUpdate = true;

        /// <summary>
        /// How long after the time an attack was due to end, in seconds, it is still given to end before it is ended by force (see IsAttacking)
        /// </summary>
        private const double StuckAttackGraceTime = 5.0;

        /// <summary>
        /// Primary dispatch for monster think
        /// </summary>
        public void Monster_Tick(double currentUnixTime)
        {
            if (IsChessPiece && this is GamePiece gamePiece)
            {
                // faster than vtable?
                gamePiece.Tick(currentUnixTime);
                return;
            }

            if (IsPassivePet && this is Pet pet)
            {
                pet.Tick(currentUnixTime);
                return;
            }

            if (UsesCustomDMAI)
            {
                CustomDM_Monster_Tick(currentUnixTime);
                return;
            }

            if (TickStatusEffects(currentUnixTime))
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

            if (IsMoveToHomePending)
                MoveToHome();
            if (IsMovingToHome || IsMoveToHomePending)
            {
                UpdateMoveToHome();
                return;
            }

            CheckMissHome();    // tickrate?

            if (IsMoveToHomePending)
                return;

            HandleFindTarget();

            if (IsMoveToHomePending)
                return;

            creatureTarget = AttackTarget as Creature;
            playerTarget = AttackTarget as Player;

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

            if (IsSwitchingWeapons && ACE.Server.Entity.Timers.RunningTime > SwitchWeaponsStartTime + MaxSwitchWeaponsTime)
            {
                // a creature that is switching weapons does nothing else until EndSwitchWeapons runs: this is a failsafe for it never running
                log.LogWarning($"[Monster_Tick] 0x{Guid.Full:X8} {Name}: Fixed stuck IsSwitchingWeapons.");
                EndSwitchWeapons();
            }

            if (IsSwitchWeaponsPending)
                SwitchWeapons();
            if (IsSwitchingWeapons || IsSwitchWeaponsPending)
                return;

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
                MaxRange = GetMaxRange();

                if (AiIncapableOfAnyMotion && CurrentAttackType != CombatType.Magic)
                    CurrentAttackType = null;

                //if (CurrentAttack == AttackType.Magic)
                //MaxRange = MaxMeleeRange;   // FIXME: server position sync
            }

            if (CurrentAttackType != null)
            {
                if (CurrentAttackType != CombatType.Missile)
                {
                    var canStick = PhysicsObj.IsSticky && CurrentAttackType == CombatType.Melee;

                    if (!canStick && distanceToTarget > MaxRange || (!AiOmnidirectional && !IsFacing(AttackTarget) && !IsSelfCast()))
                    {
                        if (!IsMoving && !AiIncapableOfAnyMotion)
                            StartMovement();
                    }
                    else
                        Attack();
                }
                else
                {
                    if (IsMoving)
                        return;

                    if (!IsFacing(AttackTarget))
                        StartMovement();
                    else if (distanceToTarget <= MaxRange)
                        Attack();
                    else
                    {
                        // monster switches to melee combat immediately,
                        // if target is beyond max range?

                        // should ranged mobs only get CurrentTargets within MaxRange?
                        //Console.WriteLine($"{Name}.MissileAttack({AttackTarget.Name}): targetDist={targetDist}, MaxRange={MaxRange}, switching to melee");
                        TrySwitchToMeleeAttack();
                    }
                }
            }

            // pets drawing aggro
            if (combatPet != null)
                combatPet.PetCheckMonsters();
        }

        /// <summary>
        /// The start of both monster ticks: damage and healing over time, the next tick time and the stun, mesmerize and snare effects.
        /// True if this creature is stunned or mesmerized, so it doesn't act this tick.
        /// </summary>
        private bool TickStatusEffects(double currentUnixTime)
        {
            DoTHotTick(currentUnixTime);

            NextMonsterTickTime = currentUnixTime + ThreadSafeRandom.Next((float)monsterTickInterval * 0.5f, (float)monsterTickInterval * 1.5f); // Add some randomization here to keep creatures from acting in perfect synch.

            var interruptTick = false;
            if (StunnedUntilTimestamp != 0)
            {
                if (StunnedUntilTimestamp >= currentUnixTime)
                {
                    if (NextStunEffectTimestamp <= currentUnixTime)
                    {
                        EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.SplatterUpLeftBack), new GameMessageScript(Guid, PlayScript.SplatterUpRightBack), new GameMessageScript(Guid, PlayScript.SplatterUpLeftFront), new GameMessageScript(Guid, PlayScript.SplatterUpRightFront));
                        NextStunEffectTimestamp = currentUnixTime + StunEffectFrequency;
                    }
                    interruptTick = true;
                }
                else
                {
                    StunnedUntilTimestamp = 0;
                    PerfectBlockStunnedBy = ACE.Entity.ObjectGuid.Invalid;
                }
            }

            if (IsMesmerized)
            {
                if (NextMesmerizeEffectTimestamp <= currentUnixTime)
                {
                    EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.SplatterMidLeftBack), new GameMessageScript(Guid, PlayScript.SplatterMidRightBack), new GameMessageScript(Guid, PlayScript.SplatterMidLeftFront), new GameMessageScript(Guid, PlayScript.SplatterMidRightFront));
                    NextMesmerizeEffectTimestamp = currentUnixTime + MesmerizeEffectFrequency;
                }
                interruptTick = true;
            }
            else if(MesmerizeCooldown)
            {
                if (NextMesmerizeEffectTimestamp <= currentUnixTime)
                {
                    EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.SplatterMidRightBack));
                    NextMesmerizeEffectTimestamp = currentUnixTime + MesmerizeEffectFrequency;
                }
            }

            if (IsSnared)
            {
                if (NextSnareEffectTimestamp <= currentUnixTime)
                {
                    EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.SplatterLowLeftBack), new GameMessageScript(Guid, PlayScript.SplatterLowRightBack), new GameMessageScript(Guid, PlayScript.SplatterLowLeftFront), new GameMessageScript(Guid, PlayScript.SplatterLowRightFront));
                    NextSnareEffectTimestamp = currentUnixTime + SnareEffectFrequency;
                }
            }
            if (SnareCooldown)
            {
                if (NextSnareEffectTimestamp <= currentUnixTime)
                {
                    EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.SplatterLowRightBack));
                    NextSnareEffectTimestamp = currentUnixTime + SnareEffectFrequency;
                }
            }

            return interruptTick;
        }

        /// <summary>
        /// What an awake, living creature does every tick, whatever it is up to
        /// </summary>
        private void TickAwakeUpkeep(double currentUnixTime)
        {
            if (NextFailureCountersDecayTime < currentUnixTime)
            {
                if (FailedMovementCount > 0)
                    FailedMovementCount--;

                if (PhysicsObj?.MovementManager?.MoveToManager?.FailProgressCount > 0)
                    PhysicsObj.MovementManager.MoveToManager.FailProgressCount--;

                if (MonsterProjectile_OnCollideEnvironment_Counter > 0)
                    MonsterProjectile_OnCollideEnvironment_Counter--;

                if (FailedJumpCount > 0)
                    FailedJumpCount--;

                NextFailureCountersDecayTime = currentUnixTime + 10;
            }

            if (PhysicsObj?.MovementManager?.MoveToManager?.FailProgressCount >= 5)
                CancelMoveTo(WeenieError.ActionCancelled);

            // the physics step sends the position when it changes (see BroadcastsPositionAfterPhysics): this only syncs the location, and
            // sends one now and then, so a creature that stands still is still refreshed on the clients
            UpdatePosition(!PhysicsObj.IsSticky && (DateTime.UtcNow - LastUpdatePosition).TotalSeconds >= PositionKeepAliveInterval);
        }

        private double StunnedUntilTimestamp;
        private double NextStunEffectTimestamp;
        private static double StunEffectFrequency = 0.5;
        private ACE.Entity.ObjectGuid PerfectBlockStunnedBy = ACE.Entity.ObjectGuid.Invalid;

        public void StunFor(double seconds, ACE.Entity.ObjectGuid? perfectBlockBy = null)
        {
            StopCurrentActivity(true);

            StunnedUntilTimestamp = Time.GetFutureUnixTime(seconds);
            NextStunEffectTimestamp = 0;

            if (perfectBlockBy.HasValue)
                PerfectBlockStunnedBy = perfectBlockBy.Value;
        }

        public bool HasPerfectBlockCrit(ACE.Entity.ObjectGuid attackerGuid)
        {
            return PerfectBlockStunnedBy == attackerGuid && StunnedUntilTimestamp >= Time.GetUnixTime();
        }

        public void ClearPerfectBlockCrit(ACE.Entity.ObjectGuid attackerGuid)
        {
            if (PerfectBlockStunnedBy == attackerGuid)
                PerfectBlockStunnedBy = ACE.Entity.ObjectGuid.Invalid;
        }

        private double NextSnareEffectTimestamp;
        private static double SnareEffectFrequency = 0.5;

        public bool IsSnared { get; private set; }
        public bool IsRooted { get; private set; }
        public bool IsImmobile => AiImmobile || IsRooted;
        public bool SnareCooldown { get; set; }
        public void Ensnare()
        {
            var isCustomDM = Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM;

            if (!isCustomDM)
                StopCurrentActivity(true);

            IsSnared = true;
            NextSnareEffectTimestamp = 0;

            if (isCustomDM && !TrySendChaseUpdate())
                StopCurrentActivity(true);
        }

        public void Root()
        {
            StopCurrentActivity(true);

            IsSnared = true;
            IsRooted = true;
            NextSnareEffectTimestamp = 0;
        }

        public void RemoveSnare()
        {
            if (IsSnared || IsRooted)
            {
                var wasRooted = IsRooted;
                var isCustomDM = Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM;

                if (!isCustomDM || wasRooted)
                    StopCurrentActivity(true);

                IsSnared = false;
                IsRooted = false;

                if (isCustomDM && !wasRooted && !TrySendChaseUpdate())
                    StopCurrentActivity(true);
            }
        }

        private double NextMesmerizeEffectTimestamp;
        private static double MesmerizeEffectFrequency = 0.5;

        public bool IsMesmerized { get; private set; }
        public bool MesmerizeCooldown { get; set; }

        public void Mesmerize()
        {
            StopCurrentActivity(true);

            IsMesmerized = true;
            NextMesmerizeEffectTimestamp = 0;
        }

        public void RemoveMesmerize()
        {
            if(IsMesmerized)
                IsMesmerized = false;
        }
    }
}
