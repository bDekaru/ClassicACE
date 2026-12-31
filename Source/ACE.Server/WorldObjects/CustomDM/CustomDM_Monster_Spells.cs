using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Physics.Animation;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        // The numbers below are starting values, to judge in play.

        /// <summary>
        /// A creature heals itself below this share of its health, and an ally below HealOtherBelow.
        /// </summary>
        private const float HealSelfBelow = 0.5f;
        private const float HealOtherBelow = 0.6f;

        /// <summary>
        /// The chance for a heal spell of the book to roll while a heal is needed, where the book gives it less.
        /// </summary>
        internal const float HealNeededChance = 0.25f;

        /// <summary>
        /// The seconds before other creatures heal an ally again, however many of them could.
        /// </summary>
        private const double HealOtherInterval = 6;

        private double NextHealByAllyTime;

        /// <summary>
        /// The ally a heal or buff spell about to be cast is for; null for a spell on the creature itself or on its attack target.
        /// </summary>
        private Creature SpellAllyTarget;

        private Dictionary<int, bool> HealSpellCache;
        private HashSet<int> BuffOtherSpellCache;
        private List<Spell> SelfBuffSpellCache;

        /// <summary>
        /// The heal spells of the spellbook: spell id, and whether it is cast on the creature itself.
        /// </summary>
        private Dictionary<int, bool> HealSpells
        {
            get
            {
                if (HealSpellCache == null)
                    ClassifySupportSpells();

                return HealSpellCache;
            }
        }

        /// <summary>
        /// The spells of the spellbook that buff another creature.
        /// </summary>
        private HashSet<int> BuffOtherSpells
        {
            get
            {
                if (BuffOtherSpellCache == null)
                    ClassifySupportSpells();

                return BuffOtherSpellCache;
            }
        }

        /// <summary>
        /// The spells of the spellbook that buff the creature itself.
        /// </summary>
        private List<Spell> SelfBuffSpells
        {
            get
            {
                if (SelfBuffSpellCache == null)
                    ClassifySupportSpells();

                return SelfBuffSpellCache;
            }
        }

        /// <summary>
        /// The seconds that the animations of a cast take in this creature's combat stance, as MagicAttack plays them.
        /// They include lowering and raising what it holds, which takes long with a launcher; <paramref name="bareHanded"/> gives those of a cast without it
        /// </summary>
        internal float GetCastTime(Spell spell, bool bareHanded = false)
        {
            var resting = CurrentMotionState;
            CurrentMotionState = new Motion(bareHanded ? MotionStance.HandCombat : GetCombatStance());

            try
            {
                var preCast = 0.0f;
                if (AiUseHumanMagicAnimations)
                {
                    spell.Formula.GetMonsterFormula();
                    preCast = MotionTable.GetAnimationLength(MotionTableId, CurrentMotionState.Stance, spell.Formula.CastGesture, PreCastSpeed);
                    if (preCast > 0)
                        preCast += spell.Formula.WindupGestures.Sum(gesture => MotionTable.GetAnimationLength(MotionTableId, CurrentMotionState.Stance, gesture, PreCastSpeed));
                }

                if (preCast == 0)
                    preCast = MotionTable.GetAnimationLength(MotionTableId, CurrentMotionState.Stance, MotionCommand.CastSpell, PreCastSpeed);

                var postCast = GetPostCastTime(spell);
                if (bareHanded && IsRanged)
                    postCast *= PostCastSpeed_Ranged / PostCastSpeed;

                return preCast + postCast;
            }
            finally
            {
                CurrentMotionState = resting;
            }
        }

        private void ClassifySupportSpells()
        {
            // built in locals and assigned at the end, so a spell that fails to load leaves no half-filled cache
            var healSpells = new Dictionary<int, bool>();
            var buffOtherSpells = new HashSet<int>();
            var selfBuffSpells = new List<Spell>();

            if (Biota.PropertiesSpellBook != null)
            {
                foreach (var id in Biota.PropertiesSpellBook.Keys)
                {
                    var spell = new Spell(id);

                    if (spell.NotFound || !spell.IsBeneficial || spell.IsFellowshipSpell)
                        continue;

                    if (spell.MetaSpellType == SpellType.Boost && spell.VitalDamageType == DamageType.Health && Math.Min(spell.Boost, spell.MaxBoost) > 0)
                        healSpells[id] = spell.IsSelfTargeted;
                    else if (spell.MetaSpellType == SpellType.Enchantment && spell.School != MagicSchool.ItemEnchantment)
                    {
                        if (spell.IsSelfTargeted)
                            selfBuffSpells.Add(spell);
                        else
                            buffOtherSpells.Add(id);
                    }
                }
            }

            HealSpellCache = healSpells;
            BuffOtherSpellCache = buffOtherSpells;
            SelfBuffSpellCache = selfBuffSpells;
        }

        /// <summary>
        /// True if a heal spell is needed now: this creature is hurt, or an ally of its kind is, which becomes SpellAllyTarget.
        /// A creature that can heal itself does so before healing an ally. A heal needs no line to its target, as for players.
        /// </summary>
        private bool NeedsHeal(Spell spell, bool onSelf)
        {
            if (onSelf)
                return Health.Percent < HealSelfBelow;

            if (Health.Percent < HealSelfBelow && HealSpells.ContainsValue(true))
                return false;

            SpellAllyTarget = FindAlly(GetSpellMaxRange(spell), (ally, _) => ally.Health.Percent < HealOtherBelow && Timers.RunningTime >= ally.NextHealByAllyTime ? ally.Health.Percent : (double?)null);

            if (SpellAllyTarget == null)
                return false;

            SpellAllyTarget.NextHealByAllyTime = Timers.RunningTime + HealOtherInterval;
            return true;
        }

        /// <summary>
        /// True if a buff spell on another creature is needed now. A creature buffs itself first: the spell waits while the book has a self buff
        /// of its category that the creature lacks. Then an awake ally of its kind that lacks it, the nearest of which becomes SpellAllyTarget.
        /// A creature flagged AiCastsBeneficialSpellsOnPlayers (the Deru trees) buffs its attack target, a player, instead of allies.
        /// </summary>
        private bool NeedsBuffOther(Spell spell)
        {
            foreach (var selfBuff in SelfBuffSpells)
            {
                if (selfBuff.Category == spell.Category && !HasBuff(selfBuff))
                    return false;
            }

            // a player of another landblock group may be ticking on another thread, so that is checked first
            if (AiCastsBeneficialSpellsOnPlayers)
                return AttackTarget is Player target && target.CurrentLandblock?.CurrentLandblockGroup == CurrentLandblock?.CurrentLandblockGroup && !target.HasBuff(spell);

            SpellAllyTarget = FindAlly(GetSpellMaxRange(spell), (ally, distance) => ally.IsAwake && !ally.HasBuff(spell) ? distance : (double?)null);

            return SpellAllyTarget != null;
        }

        /// <summary>
        /// True if the creature has an enchantment of the spell's category at least as strong as the spell, with more than a third of its duration left.
        /// </summary>
        private bool HasBuff(Spell spell)
        {
            foreach (var enchantment in EnchantmentManager.GetEnchantments(spell.Category))
            {
                if (enchantment.PowerLevel >= spell.Power && (enchantment.Duration < 0 || enchantment.Duration - Math.Abs(enchantment.StartTime) > spell.Duration / 3))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// The ally of this creature's kind within range with the lowest rank, which gives null for an ally that needs nothing.
        /// </summary>
        private Creature FindAlly(float range, Func<Creature, double, double?> rank)
        {
            Creature best = null;
            var bestRank = double.MaxValue;

            foreach (var ally in GetVisibleAllies())
            {
                var distance = PhysicsObj.get_distance_to_object(ally.PhysicsObj, true);
                if (distance > range)
                    continue;

                if (rank(ally, distance) is double allyRank && allyRank < bestRank)
                {
                    best = ally;
                    bestRank = allyRank;
                }
            }

            return best;
        }

        /// <summary>
        /// The living creatures of this one's kind that it sees, in its own landblock group
        /// </summary>
        private IEnumerable<Creature> GetVisibleAllies() => GetVisibleMonsters().Where(ally => (SameFaction(ally) || IsAllyOf(ally)) && !PotentialFoe(ally));

        /// <summary>
        /// The other living monsters this one sees, in its own landblock group
        /// </summary>
        private IEnumerable<Creature> GetVisibleMonsters()
        {
            foreach (var obj in PhysicsObj.ObjMaint.GetVisibleObjects(PhysicsObj.CurCell))
            {
                // a creature of another landblock group may be ticking on another thread, so that is checked first
                if (obj.WeenieObj.WorldObject is not Creature other || other.CurrentLandblock?.CurrentLandblockGroup is not { } group || group != CurrentLandblock?.CurrentLandblockGroup)
                    continue;

                if (other == this || other is Player or CombatPet || other.IsDead)
                    continue;

                yield return other;
            }
        }
    }
}
