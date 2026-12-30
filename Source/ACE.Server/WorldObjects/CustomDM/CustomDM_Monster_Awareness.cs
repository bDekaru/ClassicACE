using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.CreatureGeneration;
using ACE.Server.Entity;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Pathfinding;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        /// <summary>
        /// Monster ticks a creature still waits, after its wake delay, for the mesh where it stands to load. Above zero,
        /// the CustomDM AI is only chosen for now (see CustomDM_Monster_Tick).
        /// </summary>
        private int MeshWaitTicks;

        /// <summary>
        /// A cached mesh loads within 0.4 s, one that has to be built takes seconds
        /// </summary>
        private const int MaxMeshWaitTicks = 3;

        private const int MaxHitWakeUpDelayTicks = 2;

        /// <summary>
        /// Chooses the monster AI of a creature that is waking up. The CustomDM one relies on the pathfinder, so without
        /// pathfinding, or a mesh where the creature stands, the classic one runs until it next wakes up.
        /// </summary>
        private void ChooseMonsterAI()
        {
            MeshWaitTicks = 0;
            UsesCustomDMAI = CanRoute;
            if (!UsesCustomDMAI)
                return;

            var status = Pathfinder.GetMeshLoadStatus(Location, GetPathfindingAgentSize());
            if (status == MeshLoadStatus.Loaded)
                return;

            // nothing if it is loading already; a failed build is retried after a while
            Pathfinder.TryLoadMesh(Location);

            if (status == MeshLoadStatus.NotLoaded || status == MeshLoadStatus.Loading)
                MeshWaitTicks = MaxMeshWaitTicks;
            else
                UsesCustomDMAI = false;
        }

        /// <summary>
        /// Transitions a monster from idle to awake state
        /// </summary>
        private void CustomDM_WakeUp(bool alertNearby, bool wasHit)
        {
            // only a creature that was really asleep waits; waking one that is already awake must not make it wait again.
            // In monster ticks: when an ally alerted it (alertNearby false) 0.4-1.6 s, when hit up to 0.4 s, else up to 0.6 s
            if (!IsAwake)
                WakeUpDelayTicks = !alertNearby ? ThreadSafeRandom.Next(2, 8) : ThreadSafeRandom.Next(0, wasHit ? MaxHitWakeUpDelayTicks : 3);

            MonsterState = State.Awake;
            IsAwake = true;
            //DoAttackStance();
            EmoteManager.OnWakeUp(AttackTarget as Creature);
            EmoteManager.OnNewEnemy(AttackTarget as Creature);
            //SelectTargetingTactic();

            if (alertNearby)
                CustomDM_AlertFriendly(true);

            if (MeshWaitTicks == 0)
                TryRouteToTargetOutOfReach();
        }

        private CreatureFaction faction;
        private bool hasFoundFaction;

        /// <summary>
        /// The creature's faction, by where its home is when it is first asked for; null when it is in none
        /// </summary>
        internal CreatureFaction Faction
        {
            get
            {
                if (!hasFoundFaction)
                {
                    faction = CreatureGenerationManager.FindFaction(this, Home ?? Location);
                    hasFoundFaction = true;
                }

                return faction;
            }
        }

        /// <summary>
        /// True if this creature helps the other one: as their factions say, and its FriendType unless they are foes; without a faction, also its own type
        /// </summary>
        private bool IsAllyOf(Creature other)
        {
            var hasFactions = Faction != null && other.Faction != null;
            if (hasFactions && Faction.Opposes.Contains(other.Faction))
                return false;

            return (hasFactions ? Faction.Helps.Contains(other.Faction) : CreatureType != null && CreatureType == other.CreatureType) || FriendType != null && FriendType == other.CreatureType;
        }

        private const double HelpCallInterval = 20;
        private double NextHelpCallTime;

        /// <summary>
        /// Calls the allies in earshot against the attack target: on waking up (once per AlertThreshold for each target),
        /// and for help later in the fight (once per HelpCallInterval). Those asleep, idle or walking home join in, those
        /// fighting someone else get threat for the target and decide for themselves. False if no call could be made.
        /// </summary>
        private bool CustomDM_AlertFriendly(bool wakingUp = false)
        {
            if (this is CombatPet || AttackTarget is not Creature attacker)
                return false;

            var currentUnixTime = Time.GetUnixTime();

            if (wakingUp)
            {
                if (Alerted != null && Alerted.TryGetValue(attacker.Guid.Full, out var lastAlertTime) && DateTime.UtcNow - lastAlertTime < AlertThreshold)
                    return false;
            }
            else
            {
                if (currentUnixTime < NextHelpCallTime)
                    return false;

                NextHelpCallTime = currentUnixTime + HelpCallInterval;
            }

            var threat = Math.Max(AttackThreat, GetThreat(attacker, currentUnixTime) / 2);
            var alerted = false;

            foreach (var obj in PhysicsObj.ObjMaint.GetVisibleObjects(PhysicsObj.CurCell))
            {
                if (obj.WeenieObj.WorldObject is not Creature ally || ally is Player || ally is CombatPet || ally == attacker || ally.IsDead)
                    continue;

                // the others may be ticking on another thread
                if (ally.CurrentLandblock?.CurrentLandblockGroup != CurrentLandblock?.CurrentLandblockGroup)
                    continue;

                if (!ally.Attackable && ally.TargetingTactic == TargetingTactic.None || (ally.Tolerance & AlertExclude) != 0)
                    continue;

                if (!IsAllyOf(ally))
                    continue;

                if (PhysicsObj.get_distance_sq_to_object(ally.PhysicsObj, true) > ally.AuralAwarenessRangeSq)
                    continue;

                // awake but idle is a creature only making way
                var isIdle = !ally.IsAwake || ally.MonsterState == State.Idle;
                var isGoingHome = !isIdle && ally.UsesCustomDMAI && (ally.Activity == MonsterActivity.MoveHome || ally.IsRequested(MonsterActivity.MoveHome));

                if (isGoingHome)
                {
                    // outside its home radius it would be sent straight back, and one that gave up on an attacker it can't
                    // answer stays on its way
                    if (ally.IsOutsideHomeRadius() || !ally.CanAnswer(attacker))
                        continue;
                }
                else if (!isIdle && (!ally.UsesCustomDMAI || ally.AttackTarget == attacker))
                    continue;

                if (ally.SameFaction(attacker))
                    ally.AddRetaliateTarget(attacker);

                if (PotentialFoe(attacker))
                {
                    if (!ally.PotentialFoe(attacker))
                        continue;

                    ally.AddRetaliateTarget(attacker);
                }

                if (DebugMove)
                    Console.WriteLine($"{Name} ({Guid}).CustomDM_AlertFriendly() - {ally.Name} ({ally.Guid}), {(isIdle ? "idle" : isGoingHome ? "going home" : "fighting")}");

                alerted = true;

                if (isIdle)
                {
                    ally.AttackTarget = attacker;
                    ally.WakeUp(false);
                }
                else if (isGoingHome)
                {
                    ally.AttackTarget = attacker;
                    ally.StopMovingHomeToFight();
                }

                if (ally.UsesCustomDMAI)
                    ally.AddThreat(attacker, threat);
            }

            if (wakingUp && alerted)
            {
                Alerted ??= new Dictionary<uint, DateTime>();
                Alerted[attacker.Guid.Full] = DateTime.UtcNow;
            }

            return true;
        }

        private const double UnreachableMemoryTime = 30;
        private const float UnreachableForgetDistance = 5;

        /// <summary>
        /// The targets this creature found no way to: where each stood then, and until when that is remembered
        /// </summary>
        private Dictionary<uint, (Position Location, double Until)> UnreachableTargets;

        private void MarkUnreachable(WorldObject target)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).MarkUnreachable() - {target.Name}");

            UnreachableTargets ??= new Dictionary<uint, (Position, double)>();
            UnreachableTargets[target.Guid.Full] = (new Position(target.Location), Time.GetUnixTime() + UnreachableMemoryTime);
        }

        /// <summary>
        /// True if this creature remembers finding no way to the target, and can't fight back at it from here either
        /// </summary>
        private bool IsOutOfReach(Creature target)
        {
            if (UnreachableTargets == null || !UnreachableTargets.TryGetValue(target.Guid.Full, out var mark))
                return false;

            // the height is checked even for a target in the air: a jump on a ledge brings it no nearer
            if (Time.GetUnixTime() >= mark.Until || target.Location.DistanceTo(mark.Location) > UnreachableForgetDistance || Pathfinder.HasWalkableLine(Location, target.Location, GetPathfindingAgentSize()))
            {
                UnreachableTargets.Remove(target.Guid.Full);
                return false;
            }

            // a bow or spells may still get to it
            return !CanAnswer(target);
        }

        /// <summary>
        /// Transitions a monster from awake to idle state
        /// </summary>
        private void CustomDM_Sleep()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).Sleep()");

            SetCombatMode(CombatMode.NonCombat);

            CurrentAttackType = null;
            firstUpdate = true;
            AttackTarget = null;
            IsAwake = false;
            MonsterState = State.Idle;
            AwakeJustToGrantPassage = false;

            StopCurrentActivity(false);

            ThreatTable = null;
            HitCheckPending = false;
            TauntHolder = null;
            LastAttackType = null;
            CalledForHelpWhenHurt = false;
            FleeCount = 0;
            FleeNeedsRecovery = false;
            FleeSpots = null;
            UnreachableTargets = null;
            ResetNoCounter();

            if (Activity == MonsterActivity.MoveHome)
                CustomDM_EndMoveToHome();
            else if (Activity == MonsterActivity.TestRoute)
                EndRoute();

            EndAttack();

            // a weapon switch under way ends by itself
            RequestedActivities = MonsterActivity.None;

            CancelPendingMovement();
            OnMovementStopped();

            ClearRetaliateTargets();

            var home = GetPosition(PositionType.Home);
            if (Location.DistanceTo(home) > 2.0f)
                ForceHome();
            else
                TurnTo(home);
        }

        public const int ActiveTauntKeepBonus = 30;

        public Creature CheckForTauntingTargets(List<TargetDistance> targetDistances)
        {
            if (targetDistances.Count <= 1)
                return null;

            var manaCost = 2; // Taunting uses mana!

            Player target = AttackTarget as Player;
            if (target != null && target.IsAttemptingToTaunt && IsDirectVisible(target, true))
            {
                // Current target is already trying to taunt and is visible, so he has priority over everyone else and we also skip the activation chance step.

                Entity.CreatureSkill skill = target.GetCreatureSkill(Skill.Deception);

                if (target.Mana.Current < manaCost)
                {
                    // Not enough mana, stop taunting, remove from targetDistances to incentivize the monster to switch targets.
                    target.Session.Network.EnqueueSend(new GameMessageSystemChat($"You falter in your attempt at taunting {Name}.", ChatMessageType.CombatSelf));
                    var entry = targetDistances.FirstOrDefault(r => r.Target == AttackTarget);
                    if (entry != default(TargetDistance))
                        targetDistances.Remove(entry);
                }
                else if (target.attacksReceivedPerSecond >= Math.Ceiling(skill.Current / 50.0f))
                {
                    // We're too busy to keep this taunt going, remove from targetDistances to incentivize the monster to switch targets.
                    target.Session.Network.EnqueueSend(new GameMessageSystemChat($"You're too busy to keep taunting {Name}!", ChatMessageType.CombatSelf));
                    var entry = targetDistances.FirstOrDefault(r => r.Target == AttackTarget);
                    if (entry != default(TargetDistance))
                        targetDistances.Remove(entry);
                }
                else
                {
                    var defenseSkill = GetCreatureSkill(Skill.AssessCreature);
                    var avoidChance = 1.0f - SkillCheck.GetSkillChance((int)skill.Current + ActiveTauntKeepBonus, (int)defenseSkill.Current);

                    if (avoidChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                    {
                        // The current taunter has lost the taunt! Give other taunters a shot, remove from targetDistances to incentivize the monster to switch targets.
                        target.Session.Network.EnqueueSend(new GameMessageSystemChat($"Your taunt loses its effect on {Name}!", ChatMessageType.CombatSelf));
                        var entry = targetDistances.FirstOrDefault(r => r.Target == AttackTarget);
                        if (entry != default(TargetDistance))
                            targetDistances.Remove(entry);
                    }
                    else
                    {
                        // The current taunter keeps the taunt.
                        target.UpdateVitalDelta(target.Mana, -manaCost);
                        return target;
                    }
                }
            }

            foreach (var targetDistance in targetDistances)
            {
                target = targetDistance.Target as Player;
                if (target == AttackTarget)
                    continue;
                else if (target != null && target.IsAttemptingToTaunt)
                {
                    if (target.Mana.Current < manaCost)
                        continue;
                    if (!IsDirectVisible(target, true))
                        continue;

                    Entity.CreatureSkill skill = target.GetCreatureSkill(Skill.Deception);

                    var activationChance = skill.AdvancementClass switch
                    {
                        SkillAdvancementClass.Specialized => 0.5f,
                        SkillAdvancementClass.Trained => 0.25f,
                        _ => 0.10f
                    };
                    if (ThreadSafeRandom.Next(0.0f, 1.0f) > activationChance)
                        continue;

                    if (target.attacksReceivedPerSecond >= Math.Ceiling(skill.Current / 50.0f))
                    {
                        target.Session.Network.EnqueueSend(new GameMessageSystemChat($"You're too busy with your current targets to attempt to taunt any others!", ChatMessageType.CombatSelf));
                        continue;
                    }

                    target.UpdateVitalDelta(target.Mana, -manaCost); // We're past the activation stage so no matter if we succeed or not we consume the mana.

                    Entity.CreatureSkill defenseSkill = GetCreatureSkill(Skill.AssessCreature);
                    var avoidChance = 1.0f - SkillCheck.GetSkillChance(skill.Current, defenseSkill.Current);

                    if (avoidChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                    {
                        target.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name} sees through your taunt and is having none of it!", ChatMessageType.CombatSelf));
                        continue;
                    }
                    else
                    {
                        target.Session.Network.EnqueueSend(new GameMessageSystemChat($"Your taunt successfully attracts the attention of {Name}!", ChatMessageType.CombatSelf));

                        Proficiency.OnSuccessUse(target, skill, defenseSkill.Current);
                        return target;
                    }
                }
            }

            return null;
        }

        private bool CustomDM_FindNextTarget()
        {
            //stopwatch.Restart();

            try
            {
                SelectTargetingTactic();
                SetNextTargetTime();

                var visibleTargets = GetAttackTargets();
                if (visibleTargets.Count == 0)
                {
                    TryMoveToHome();
                    return false;
                }

                // Generally, a creature chooses whom to attack based on:
                //  - who it was last attacking,
                //  - who attacked it last,
                //  - or who caused it damage last.

                // When players first enter the creature's detection radius, however, none of these things are useful yet,
                // so the creature chooses a target randomly, weighted by distance.

                // Players within the creature's detection sphere are weighted by how close they are to the creature --
                // the closer you are, the more chance you have to be selected to be attacked.

                var prevAttackTarget = AttackTarget;

                var targetDistances = BuildTargetDistance(visibleTargets);
                var tauntedBy = CheckForTauntingTargets(targetDistances); // We use the sorted by distance list here so closer targets roll first and thus have higher chance of taunting the monster.
                var currentUnixTime = Time.GetUnixTime();
                TauntHolder = tauntedBy as Player;

                if (tauntedBy != null)
                {
                    // We've been taunted! Ignore our default tactic and attack this target!
                    AttackTarget = tauntedBy;
                }
                else
                {
                    var currentTargetValid = AttackTarget is Creature currentCreature && visibleTargets.Contains(currentCreature);

                    switch (CurrentTargetingTactic)
                    {
                        case TargetingTactic.None:

                            Console.WriteLine($"{Name}.FindNextTarget(): TargetingTactic.None");
                            break; // same as focused?

                        case TargetingTactic.Random:

                            // this is a very common tactic with monsters,
                            // although it is not truly random, it is weighted by distance and threat
                            AttackTarget = SelectWeightedThreat(targetDistances, currentUnixTime);
                            break;

                        case TargetingTactic.Focused:

                            if (!currentTargetValid)
                                AttackTarget = targetDistances[0].Target;
                            break; // always stick with original target?

                        case TargetingTactic.LastDamager:

                            AttackTarget = SelectLastAttacker(visibleTargets, currentUnixTime) ?? (currentTargetValid ? AttackTarget : targetDistances[0].Target);
                            break;

                        case TargetingTactic.TopDamager:

                            AttackTarget = SelectTopThreat(visibleTargets, currentUnixTime) ?? (currentTargetValid ? AttackTarget : targetDistances[0].Target);
                            break;

                        // these below don't seem to be used in PY16 yet...

                        case TargetingTactic.Weakest:

                            // should probably shuffle the list beforehand,
                            // in case a bunch of levels of same level are in a group,
                            // so the same player isn't always selected
                            var lowestLevel = visibleTargets.OrderBy(p => p.Level).FirstOrDefault();
                            AttackTarget = lowestLevel;
                            break;

                        case TargetingTactic.Strongest:

                            var highestLevel = visibleTargets.OrderByDescending(p => p.Level).FirstOrDefault();
                            AttackTarget = highestLevel;
                            break;

                        case TargetingTactic.Nearest:

                            var nearest = BuildTargetDistance(visibleTargets);
                            AttackTarget = nearest[0].Target;
                            break;
                    }

                    // these tactics don't weigh reach: another target is taken by the tactic's own measure, else the nearest
                    if (CurrentTargetingTactic is TargetingTactic.Focused or TargetingTactic.TopDamager or TargetingTactic.LastDamager or TargetingTactic.Nearest && AttackTarget is Creature picked && IsOutOfReach(picked))
                    {
                        var reachable = targetDistances.Select(i => i.Target).Where(c => !IsOutOfReach(c)).ToList();
                        if (reachable.Count > 0)
                            AttackTarget = CurrentTargetingTactic switch
                            {
                                TargetingTactic.TopDamager => SelectTopThreat(reachable, currentUnixTime),
                                TargetingTactic.LastDamager => SelectLastAttacker(reachable, currentUnixTime),
                                _ => null
                            } ?? reachable[0];
                    }

                    // the roll doesn't trade a target it can answer for one it can't (see CheckAttackers)
                    if (AttackTarget != prevAttackTarget && prevAttackTarget is Creature prev && AttackTarget is Creature next && visibleTargets.Contains(prev) && CanAnswer(prev) && !CanAnswer(next))
                        AttackTarget = prev;
                }

                //Console.WriteLine($"{Name}.FindNextTarget = {AttackTarget.Name}");

                Player player = AttackTarget as Player;
                if (player != null && !Visibility && player.AddTrackedObject(this))
                    log.LogError($"Fixed invisible attacker on player {player.Name}. (Landblock:{CurrentLandblock.Id} - {Name} ({Guid})");

                if (AttackTarget == null)
                    TryMoveToHome();
                else if (AttackTarget != null && AttackTarget != prevAttackTarget)
                    CustomDM_OnNewTarget();

                return AttackTarget != null;
            }
            finally
            {
                //ServerPerformanceMonitor.AddToCumulativeEvent(ServerPerformanceMonitor.CumulativeEventHistoryType.Monster_Awareness_FindNextTarget, stopwatch.Elapsed.TotalSeconds);
            }
        }

        /// <summary>
        /// Hands over to a new attack target: what was being done about the old one ends, and a route to the new one is
        /// planned if it is out of reach
        /// </summary>
        private void CustomDM_OnNewTarget()
        {
            EmoteManager.OnNewEnemy(AttackTarget);

            ResetNoCounter();
            FleeSpots = null;
            Interrupt(ActivityInterrupt.NewTarget);

            FailedMovementCount = 0;
            FailedSightCount = 0;

            // a chase of the old target
            if (Activity == MonsterActivity.None && !IsAttacking)
                CancelPendingMovement();

            TryRouteToTargetOutOfReach();
        }
    }
}
