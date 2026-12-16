using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Pathfinding;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// How a creature on the CustomDM AI reacts to being attacked: its threat table and who it turns on, and the retreat
    /// from an attacker it can't answer. Separate from DamageHistory, which is about loot rights and XP.
    /// </summary>
    partial class Creature
    {
        private class ThreatEntry
        {
            public double Amount;
            public double AmountTime;
            public double LastAttackTime;

            public double GetAmount(double currentUnixTime) => Amount * Math.Pow(0.5, (currentUnixTime - AmountTime) / ThreatHalfLife);
        }

        private const double ThreatHalfLife = 15;
        private const double MinThreat = 0.5;

        // damage gives 100 x damage / max health; healing someone it fights gives half of what that damage would
        private const double AttackThreat = 2;
        private const double HealThreatRate = 0.5;
        private const double RestoreThreatRate = 0.25;
        private const double BuffThreat = 3;
        private const double DebuffThreat = 3;  // on top of AttackThreat
        private const double ControlThreat = 8; // ensnare and mesmerize, on top of AttackThreat

        /// <summary>
        /// An attacker replaces a target that is as easy to answer only with more than this much threat of the target's.
        /// </summary>
        private const double CurrentTargetThreatMod = 1.3;
        private const double CurrentTargetThreatBonus = 10;
        private const double OutOfReachWeightMod = 0.25;

        private const double HitCheckInterval = 1;
        private const double LastAttackerWindow = 10;

        private Dictionary<uint, ThreatEntry> ThreatTable;
        private bool HitCheckPending;
        private double NextHitCheckTime;

        /// <summary>
        /// The player whose taunt holds this creature's attention, if any
        /// </summary>
        private Player TauntHolder;

        private bool IsHeldByTaunt => TauntHolder != null && TauntHolder == AttackTarget && TauntHolder.IsAttemptingToTaunt;

        private ThreatEntry AddThreat(WorldObject attacker, double amount)
        {
            var currentUnixTime = Time.GetUnixTime();

            ThreatTable ??= new Dictionary<uint, ThreatEntry>();
            if (!ThreatTable.TryGetValue(attacker.Guid.Full, out var entry))
                ThreatTable[attacker.Guid.Full] = entry = new ThreatEntry();

            entry.Amount = entry.GetAmount(currentUnixTime) + amount;
            entry.AmountTime = currentUnixTime;
            HitCheckPending = true;

            return entry;
        }

        private double GetThreat(WorldObject attacker, double currentUnixTime)
        {
            if (ThreatTable == null || !ThreatTable.TryGetValue(attacker.Guid.Full, out var entry))
                return 0;

            var amount = entry.GetAmount(currentUnixTime);
            if (amount >= MinThreat)
                return amount;

            ThreatTable.Remove(attacker.Guid.Full);
            return 0;
        }

        private double GetLastAttackTime(WorldObject attacker) => ThreatTable != null && ThreatTable.TryGetValue(attacker.Guid.Full, out var entry) ? entry.LastAttackTime : 0;

        /// <summary>
        /// Called for all damage this creature takes (see DamageHistory.Add)
        /// </summary>
        public void CustomDM_OnDamageTaken(WorldObject attacker, uint amount)
        {
            if (!UsesCustomDMAI || Guid.IsPlayer() || attacker == this || attacker is not Creature)
                return;

            AddThreat(attacker, 100.0 * amount / Health.MaxValue);
        }

        /// <summary>
        /// Called when someone's health, stamina or mana is restored: the creatures fighting them turn their attention to
        /// whoever did it.
        /// </summary>
        public static void CustomDM_OnVitalRestored(WorldObject helper, Creature helped, bool isHealth, float amount)
        {
            if (amount > 0)
                AddHelpThreat(helper, helped, creature => 100.0 * amount / creature.Health.MaxValue * (isHealth ? HealThreatRate : RestoreThreatRate));
        }

        /// <summary>
        /// Called when an enchantment spell lands: a buff counts as helping, a debuff as an attack on the creature
        /// </summary>
        public static void CustomDM_OnEnchantmentLanded(WorldObject caster, WorldObject target, Spell spell)
        {
            if (spell.IsBeneficial)
                AddHelpThreat(caster, target as Creature ?? target.Wielder as Creature, _ => BuffThreat);
            else if (target is Creature creature && creature.UsesCustomDMAI && !creature.Guid.IsPlayer() && caster is Creature && caster != creature)
                creature.AddThreat(caster, spell.Id == (uint)SpellId.Ensnare || spell.Id == (uint)SpellId.Mesmerize ? ControlThreat : DebuffThreat);
        }

        /// <summary>
        /// Adds threat for a player who helped someone, split among the creatures fighting the one helped
        /// </summary>
        private static void AddHelpThreat(WorldObject helper, Creature helped, Func<Creature, double> threat)
        {
            if (ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM || helper is not Player || helped?.PhysicsObj == null)
                return;

            // the creatures around a distant fellow may be ticking on another thread than the helper's
            if (helper.CurrentLandblock?.CurrentLandblockGroup != helped.CurrentLandblock?.CurrentLandblockGroup)
                return;

            var currentUnixTime = Time.GetUnixTime();

            // visible targets are only kept for monsters and combat pets
            var nearby = helped is Player ? helped.PhysicsObj.ObjMaint.GetVisibleObjectsValuesOfTypeCreature() : helped.PhysicsObj.ObjMaint.GetVisibleTargetsValuesOfTypeCreature();
            var helpedGroup = helped.CurrentLandblock?.CurrentLandblockGroup;
            var fighting = nearby.Where(c => c is not Player && !c.IsDead && c.IsAwake && c.UsesCustomDMAI && c.CurrentLandblock?.CurrentLandblockGroup == helpedGroup && (c.AttackTarget == helped || c.GetThreat(helped, currentUnixTime) > 0)).ToList();

            foreach (var creature in fighting)
                creature.AddThreat(helper, threat(creature) / fighting.Count);
        }

        /// <summary>
        /// The attackers this creature may turn on: the filters of GetAttackTargets, but anywhere within chase range, so one
        /// attacking from beyond sight range counts too
        /// </summary>
        private List<Creature> GetThreatTargets(double currentUnixTime)
        {
            var targets = new List<Creature>();

            foreach (var creature in PhysicsObj.ObjMaint.GetVisibleTargetsValuesOfTypeCreature())
            {
                if (GetThreat(creature, currentUnixTime) <= 0 || creature.IsDead)
                    continue;

                if (!creature.Attackable && creature.TargetingTactic == TargetingTactic.None || creature.Teleporting)
                    continue;

                var distSq = PhysicsObj.get_distance_sq_to_object(creature.PhysicsObj, true);
                if (distSq > MaxChaseRangeSq)
                    continue;

                if (SameFaction(creature) && !PhysicsObj.ObjMaint.RetaliateTargetsContainsKey(creature.Guid.Full))
                    continue;

                if (Tolerance.HasFlag(Tolerance.Target) && creature != AttackTarget)
                    continue;

                if (Tolerance.HasFlag(Tolerance.Monster) && (creature is Player || creature is CombatPet))
                    continue;

                if (creature is Player player && player.TestSneaking(this, distSq, $"{Name} sees you! You stop sneaking."))
                    continue;

                targets.Add(creature);
            }

            return targets;
        }

        /// <summary>
        /// The attack type last rolled: CurrentAttackType is empty between attacks
        /// </summary>
        private CombatType? LastAttackType;

        /// <summary>
        /// True if this creature can fight back at the other one as it is now
        /// </summary>
        private bool CanAnswer(Creature other)
        {
            if (AiIncapableOfAnyMotion)
                return true;

            if (IsRanged)
                return PhysicsObj.get_distance_to_object(other.PhysicsObj, true) <= GetMaxMissileRange() && IsDirectVisible(other, true) && HasClearShot(other);

            if ((CurrentAttackType ?? LastAttackType) == CombatType.Magic)
                return (CurrentSpell == null || PhysicsObj.get_distance_to_object(other.PhysicsObj, true) <= GetSpellMaxRange()) && IsDirectVisible(other, true);

            return IsRouting && RouteReachesTarget && RouteAttackTarget == other || IsMeleeVisible(other, true) && (PhysicsObj.get_distance_to_object(other.PhysicsObj, true) <= MaxMeleeRange || HasWalkableLineTo(other));
        }

        /// <summary>
        /// After being attacked, or someone helping its enemies, turns on another attacker if the current target can't be
        /// answered and they can, or if they have become much more of a threat
        /// </summary>
        private void CheckAttackers(double currentUnixTime)
        {
            if (!HitCheckPending || currentUnixTime < NextHitCheckTime)
                return;

            if (IsHeldByTaunt)
                return;

            HitCheckPending = false;
            NextHitCheckTime = currentUnixTime + HitCheckInterval;

            var attackers = GetThreatTargets(currentUnixTime);
            if (attackers.Count == 0 || attackers.Count == 1 && attackers[0] == AttackTarget)
                return;

            var ordered = CurrentTargetingTactic == TargetingTactic.LastDamager
                ? attackers.OrderByDescending(GetLastAttackTime).ToList()
                : attackers.OrderByDescending(c => GetThreat(c, currentUnixTime)).ToList();

            var attacker = ordered[0];

            if (AttackTarget is Creature current)
            {
                var canAnswerCurrent = CanAnswer(current);

                // an attacker within reach comes before a bigger threat that isn't
                var answerable = canAnswerCurrent ? null : ordered.FirstOrDefault(CanAnswer);
                attacker = answerable ?? attacker;

                if (attacker == current)
                    return;

                if (answerable == null)
                {
                    if (canAnswerCurrent && !CanAnswer(attacker) || CurrentTargetingTactic == TargetingTactic.Focused || IsOutOfReach(attacker) && !IsOutOfReach(current))
                        return;

                    if (GetThreat(attacker, currentUnixTime) <= GetThreat(current, currentUnixTime) * CurrentTargetThreatMod + CurrentTargetThreatBonus)
                        return;
                }
            }

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).CheckAttackers() - turning on {attacker.Name}");

            AttackTarget = attacker;
            SetNextTargetTime();
            CustomDM_OnNewTarget();
        }

        private Creature SelectTopThreat(List<Creature> targets, double currentUnixTime) =>
            targets.Where(c => GetThreat(c, currentUnixTime) > 0).MaxBy(c => GetThreat(c, currentUnixTime));

        private Creature SelectLastAttacker(List<Creature> targets, double currentUnixTime) =>
            targets.Where(c => currentUnixTime - GetLastAttackTime(c) <= LastAttackerWindow).MaxBy(GetLastAttackTime);

        /// <summary>
        /// SelectWeightedDistance with the share of the threat in the weights, a preference for the current target, and
        /// less weight for one out of reach
        /// </summary>
        private Creature SelectWeightedThreat(List<TargetDistance> targetDistances, double currentUnixTime)
        {
            if (targetDistances.Count == 1)
                return targetDistances[0].Target;

            var distSum = targetDistances.Sum(i => i.Distance);
            var threats = targetDistances.Select(i => GetThreat(i.Target, currentUnixTime)).ToList();
            var threatSum = threats.Sum();

            var weights = targetDistances.Select((i, index) =>
            {
                var weight = distSum > 0 ? 1.0 - i.Distance / distSum : 1.0;
                if (threatSum > 0)
                    weight += 2 * threats[index] / threatSum;

                if (i.Target == AttackTarget)
                    weight *= 1.5;

                return IsOutOfReach(i.Target) ? weight * OutOfReachWeightMod : weight;
            }).ToList();

            var roll = ThreadSafeRandom.Next(0.0f, 1.0f) * weights.Sum();
            for (var i = 0; i < weights.Count; i++)
            {
                roll -= weights[i];
                if (roll <= 0)
                    return targetDistances[i].Target;
            }

            return targetDistances[0].Target;
        }

        private static readonly float[] RetreatRadii = { 100, 60, 30, 15 };

        /// <summary>
        /// Directions to retreat in, in degrees from straight away from the attacker. Those leading back past it are
        /// tried only when no distance in the others will do.
        /// </summary>
        private static readonly float[][] RetreatAngles = { new float[] { 0, 45, -45, 90, -90 }, new float[] { 135, -135, 180 } };

        /// <summary>
        /// How far above or below this creature's height the floor of a retreat spot may be
        /// </summary>
        private const float RetreatFloorSearchHeight = 50;

        /// <summary>
        /// The attacker being retreated from, until the walk to the new home ends
        /// </summary>
        private Creature RetreatFrom;

        /// <summary>
        /// Retreat spots still to try, best first. Null once the new home is chosen.
        /// </summary>
        private Queue<Position> RetreatSpots;

        /// <summary>
        /// Moves this creature's home far from an attack target it can't answer, and sends it there. False if there is
        /// nowhere further from the target to try.
        /// </summary>
        private bool TryRetreat()
        {
            if (AttackTarget is not Creature attacker)
                return false;

            var spots = FindRetreatSpots(attacker, RetreatRadii, RetreatAngles);
            if (spots.Count == 0)
                return false;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).TryRetreat()");

            TryMoveToHome();
            RetreatFrom = attacker;
            RetreatSpots = spots;
            return true;
        }

        /// <summary>
        /// Spots on the mesh around the attacker, further from it than this creature is, the preferred ones first
        /// </summary>
        private Queue<Position> FindRetreatSpots(Creature attacker, float[] radii, IEnumerable<float[]> angleGroups)
        {
            var agentSize = GetPathfindingAgentSize();
            var offset = Location.ToGlobal() - attacker.Location.ToGlobal();
            var awayAngle = MathF.Atan2(offset.Y, offset.X);
            var currentDistance = Location.Distance2D(attacker.Location);
            var spots = new Queue<Position>();

            foreach (var angles in angleGroups)
            {
                foreach (var radius in radii)
                {
                    foreach (var degrees in angles)
                    {
                        var angle = awayAngle + degrees * MathF.PI / 180;
                        var wanted = new Position(Location);
                        wanted.PositionX += MathF.Cos(angle) * radius - offset.X;
                        wanted.PositionY += MathF.Sin(angle) * radius - offset.Y;
                        wanted.SetLandblock();

                        var spot = Pathfinder.GetClosestPointOnMesh(wanted, agentSize, RetreatFloorSearchHeight);
                        if (spot != null && spot.Distance2D(wanted) <= 2.0f && spot.Distance2D(attacker.Location) > currentDistance)
                            spots.Enqueue(spot);
                    }
                }
            }

            return spots;
        }

        /// <summary>
        /// Makes the first retreat spot with a complete route this creature's new home; with none, home stays where it
        /// is. False while out of route planning time, with spots still to try.
        /// </summary>
        private bool TrySetRetreatHome()
        {
            if (!TryTakeReachableSpot(RetreatSpots, out var spot))
                return false;

            if (spot != null)
                Home = spot;
            else
                RetreatFrom = null;

            RetreatSpots = null;
            return true;
        }

        /// <summary>
        /// Takes spots off the queue until one has a complete route no longer than maxRouteLength, null with none left.
        /// False while out of route planning time, with spots still to try.
        /// </summary>
        private bool TryTakeReachableSpot(Queue<Position> spots, out Position reachable, float maxRouteLength = float.MaxValue)
        {
            reachable = null;

            while (spots.TryDequeue(out var spot))
            {
                var route = PlanRoute(out var reachesSpot, spot);
                if (reachesSpot && Pathfinder.GetRouteLength(Location, route) <= maxRouteLength)
                {
                    reachable = spot;
                    return true;
                }

                if (!CanPlanRouteThisTick && spots.Count > 0)
                    return false;
            }

            return true;
        }
    }
}
