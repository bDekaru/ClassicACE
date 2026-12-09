using System;
using System.Collections.Generic;

using ACE.Entity.Enum;
using ACE.Server.Entity;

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
        private const float HealNeededChance = 0.25f;

        /// <summary>
        /// The ally a heal spell about to be cast is for; null for a spell on the creature itself or on its attack target.
        /// </summary>
        private Creature SpellAllyTarget;

        private Dictionary<int, bool> _healSpells;

        /// <summary>
        /// The heal spells of the spellbook: spell id, and whether it is cast on the creature itself.
        /// </summary>
        private Dictionary<int, bool> HealSpells => _healSpells ??= GetHealSpells();

        private Dictionary<int, bool> GetHealSpells()
        {
            var heals = new Dictionary<int, bool>();

            if (Biota.PropertiesSpellBook == null)
                return heals;

            foreach (var id in Biota.PropertiesSpellBook.Keys)
            {
                if (new Spell(id) is { NotFound: false, MetaSpellType: SpellType.Boost, IsBeneficial: true, VitalDamageType: DamageType.Health, IsFellowshipSpell: false } spell
                    && Math.Min(spell.Boost, spell.MaxBoost) > 0)
                    heals[id] = spell.IsSelfTargeted;
            }

            return heals;
        }

        /// <summary>
        /// True if a heal spell is needed now: this creature is hurt, or an ally of its kind is, which becomes SpellAllyTarget.
        /// A heal needs no line to its target, as for players.
        /// </summary>
        private bool NeedsHeal(Spell spell, bool onSelf)
        {
            if (onSelf)
                return Health.Percent < HealSelfBelow;

            var range = GetSpellMaxRange(spell);
            var lowest = HealOtherBelow;
            Creature hurtest = null;

            foreach (var obj in PhysicsObj.ObjMaint.GetVisibleObjects(PhysicsObj.CurCell))
            {
                // a creature of another landblock group may be ticking on another thread, so that is checked first
                if (obj.WeenieObj.WorldObject is not Creature ally || ally.CurrentLandblock?.CurrentLandblockGroup is not { } group || group != CurrentLandblock?.CurrentLandblockGroup)
                    continue;

                if (ally == this || ally is Player or CombatPet || ally.IsDead || !IsFriendlyKind(ally) || PotentialFoe(ally) || ally.Health.Percent >= lowest || PhysicsObj.get_distance_to_object(ally.PhysicsObj, true) > range)
                    continue;

                hurtest = ally;
                lowest = ally.Health.Percent;
            }

            SpellAllyTarget = hurtest;

            return hurtest != null;
        }

        private bool IsFriendlyKind(Creature other)
        {
            return SameFaction(other) || CreatureType != null && CreatureType == other.CreatureType || FriendType != null && FriendType == other.CreatureType;
        }
    }
}
