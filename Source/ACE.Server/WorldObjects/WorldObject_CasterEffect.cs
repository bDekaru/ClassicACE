using System;
using System.Collections.Generic;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories.Tables;

namespace ACE.Server.WorldObjects
{
    public enum CasterEffect
    {
        None = 0,
        ExtraSpellIntensity = 1,
        LessManaUsage = 2,
        MirrorSpell = 3,
        CastExtraSpellSelf = 4,
        LowerFizzleChance = 5,
        LowerResistChance = 6,
    }

    partial class WorldObject
    {
        public const double CasterEffectTriggerInterval = 8.0;
        public const float CasterEffectIntensityMod = 1.12f;
        public const float CasterEffectLessManaMod = 0.70f;
        public const float CasterEffectLowerFizzleMod = 1.25f;
        public const float CasterEffectCastSpeedMod = 1.08f;
        public const float CasterEffectLowerResistMod = 0.75f;
        public const float CasterEffectLowerCompBurnMod = 0.50f;
        public const double CasterEffectMirrorChance = 0.30;
        public const double CasterEffectExtraSpellChance = 0.30;

        public int? CasterEffectSchool
        {
            get => GetProperty(PropertyInt.CasterEffectSchool);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.CasterEffectSchool); else SetProperty(PropertyInt.CasterEffectSchool, value.Value); }
        }

        public int? CasterEffectId
        {
            get => GetProperty(PropertyInt.CasterEffectId);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.CasterEffectId); else SetProperty(PropertyInt.CasterEffectId, value.Value); }
        }

        public uint? CasterEffectCastSpellId
        {
            get => GetProperty(PropertyDataId.CasterEffectCastSpellId);
            set { if (!value.HasValue) RemoveProperty(PropertyDataId.CasterEffectCastSpellId); else SetProperty(PropertyDataId.CasterEffectCastSpellId, value.Value); }
        }

        public double? CasterEffectTriggerChance
        {
            get => GetProperty(PropertyFloat.CasterEffectTriggerChance);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.CasterEffectTriggerChance); else SetProperty(PropertyFloat.CasterEffectTriggerChance, value.Value); }
        }

        public double NextCasterEffectTriggerTime;

        public CasterEffect ActiveCasterEffect => (CasterEffect)(CasterEffectId ?? 0);

        public bool MatchesCasterEffectSpell(Spell spell)
        {
            if (ActiveCasterEffect == CasterEffect.None || spell == null || spell.IsMetaspell || spell.IsFellowshipSpell || spell.IsCasterEffectProc)
                return false;

            if ((MagicSchool)(CasterEffectSchool ?? 0) == MagicSchool.WarMagic && W_DamageType != DamageType.Undef && W_DamageType != DamageType.Elemental)
                return spell.School == MagicSchool.WarMagic && (spell.DamageType & W_DamageType) != 0;

            return spell.School == (MagicSchool)(CasterEffectSchool ?? 0);
        }

        public bool CanTriggerCasterEffectProc(Spell spell, WorldObject target, out SpellId procLevel1SpellId, out bool procOnSelf)
        {
            procLevel1SpellId = SpellId.Undef;
            procOnSelf = false;

            var effect = ActiveCasterEffect;
            if (!MatchesCasterEffectSpell(spell))
                return false;

            switch (effect)
            {
                case CasterEffect.MirrorSpell:
                    if (spell.MetaSpellType != SpellType.Projectile &&
                        spell.MetaSpellType != SpellType.LifeProjectile &&
                        spell.MetaSpellType != SpellType.Boost &&
                        spell.MetaSpellType != SpellType.Transfer)
                        return false;
                    procOnSelf = spell.IsSelfTargeted;
                    if (!procOnSelf && target == null)
                        return false;
                    procLevel1SpellId = SpellLevelProgression.GetLevel1SpellId((SpellId)spell.Id);
                    return procLevel1SpellId != SpellId.Undef;

                case CasterEffect.CastExtraSpellSelf:
                    if (spell.MetaSpellType != SpellType.Projectile &&
                        spell.MetaSpellType != SpellType.LifeProjectile &&
                        spell.MetaSpellType != SpellType.Boost &&
                        spell.MetaSpellType != SpellType.Transfer &&
                        spell.MetaSpellType != SpellType.Enchantment)
                        return false;
                    procLevel1SpellId = (SpellId)(CasterEffectCastSpellId ?? 0);
                    procOnSelf = true;
                    return procLevel1SpellId != SpellId.Undef;

                default:
                    return false;
            }
        }

        public string GetCasterEffectAppraiseText()
        {
            var effect = ActiveCasterEffect;
            if (effect == CasterEffect.None)
                return null;

            string scope;
            if ((MagicSchool)(CasterEffectSchool ?? 0) == MagicSchool.WarMagic && W_DamageType != DamageType.Undef && W_DamageType != DamageType.Elemental)
                scope = $"{W_DamageType.GetName()} spells";
            else
                scope = (MagicSchool)(CasterEffectSchool ?? 0) == MagicSchool.LifeMagic ? "Life Magic spells" : "War Magic spells";

            var procChance = (int)Math.Round((CasterEffectTriggerChance ?? CasterEffectExtraSpellChance) * 100);

            switch (effect)
            {
                case CasterEffect.ExtraSpellIntensity:
                    return $"Spell Resonance: +{(int)Math.Round((CasterEffectIntensityMod - 1.0f) * 100)}% spell intensity on {scope}.";

                case CasterEffect.LessManaUsage:
                    return $"Spell Efficiency: -{(int)Math.Round((1.0f - CasterEffectLessManaMod) * 100)}% mana cost and -{(int)Math.Round((1.0f - CasterEffectLowerCompBurnMod) * 100)}% component burn chance on {scope}.";

                case CasterEffect.MirrorSpell:
                    return $"Spell Echo: {procChance}% chance on {scope} to cast a lower-level copy ({CasterEffectTriggerInterval:0}s cooldown).";

                case CasterEffect.CastExtraSpellSelf:
                    return $"Spell Ward: {procChance}% chance on {scope} to cast a lower-level {GetCasterEffectSpellBaseName()} on yourself ({CasterEffectTriggerInterval:0}s cooldown).";

                case CasterEffect.LowerFizzleChance:
                    return $"Spell Focus: +{(int)Math.Round((CasterEffectLowerFizzleMod - 1.0f) * 100)}% cast success chance and +{(int)Math.Round((CasterEffectCastSpeedMod - 1.0f) * 100)}% cast speed on {scope}.";

                case CasterEffect.LowerResistChance:
                    return $"Spell Penetration: -{(int)Math.Round((1.0f - CasterEffectLowerResistMod) * 100)}% target resist chance on {scope}.";

                default:
                    return null;
            }
        }

        /// <summary>
        /// The spells a player's caster multiplies: War and Life projectiles and Life health harms, which also pay its mana multiplier
        /// </summary>
        public static bool IsCasterMultipliedSpell(Spell spell)
        {
            if (spell.School == MagicSchool.WarMagic)
                return spell.IsProjectile;

            return spell.School == MagicSchool.LifeMagic && (spell.IsProjectile || IsLifeHarm(spell));
        }

        /// <summary>
        /// A Life magic spell that takes health from its target
        /// </summary>
        public static bool IsLifeHarm(Spell spell)
        {
            return spell.School == MagicSchool.LifeMagic && spell.MetaSpellType == SpellType.Boost
                && Math.Min(spell.Boost, spell.MaxBoost) < 0 && spell.VitalDamageType == DamageType.Health;
        }

        /// <summary>
        /// The caster's damage, mana and cast speed multipliers: the client shows the damage multiplier only on a single-element caster
        /// </summary>
        public string GetCasterMultipliersAppraiseText(double spellDamageMod)
        {
            var lines = new List<string>();

            lines.Add($"Bonus to Spell Damage: {FormatModAsPercent(spellDamageMod)}.");

            if (SpellManaCostMod is double manaCostMod)
                lines.Add($"Damage Spell Mana Cost: {FormatModAsPercent(manaCostMod)}.");

            if (SpellGestureSpeedMod is double castSpeedMod)
                lines.Add($"Bonus to Cast Speed: {FormatModAsPercent(castSpeedMod)}.");

            return string.Join("\n", lines);
        }

        private static string FormatModAsPercent(double mod)
        {
            var percent = Math.Round((mod - 1.0) * 100.0, 1);
            return $"{(percent >= 0 ? "+" : "")}{percent:0.#}%";
        }

        private string GetCasterEffectSpellBaseName()
        {
            var spellId = CasterEffectCastSpellId ?? 0;
            if (spellId == 0 || !ACE.DatLoader.DatManager.PortalDat.SpellTable.Spells.TryGetValue(spellId, out var spellBase) || string.IsNullOrEmpty(spellBase.Name))
                return "spell";

            var name = spellBase.Name;
            if (name.EndsWith(" III"))
                return name.Substring(0, name.Length - 4);
            if (name.EndsWith(" I"))
                return name.Substring(0, name.Length - 2);
            return name;
        }
    }

    partial class Player
    {
        /// <summary>
        /// The wand's base type sets the cast speed of every spell; Spell Focus adds to the spells it covers
        /// </summary>
        private void ApplyWandCastSpeed(Spell spell, bool isWeaponSpell)
        {
            var wand = GetEquippedWand();
            if (wand == null || isWeaponSpell)
                return;

            CastSpeed *= (float)(wand.SpellGestureSpeedMod ?? 1.0);

            if (wand.ActiveCasterEffect == CasterEffect.LowerFizzleChance && wand.MatchesCasterEffectSpell(spell))
                CastSpeed *= CasterEffectCastSpeedMod;
        }

        /// <summary>
        /// Boosts the spell, or queues the caster's extra proc spell, on a successful cast
        /// </summary>
        private void ApplyCasterEffect(WorldObject caster, Spell spell, WorldObject target)
        {
            if (caster.ActiveCasterEffect == CasterEffect.ExtraSpellIntensity && caster.MatchesCasterEffectSpell(spell))
            {
                spell.IntensityMod *= CasterEffectIntensityMod;
                return;
            }

            var now = Time.GetUnixTime();
            if (caster.NextCasterEffectTriggerTime > now || !caster.CanTriggerCasterEffectProc(spell, target, out var procLevel1SpellId, out var procOnSelf))
                return;

            if (ThreadSafeRandom.Next(0.0f, 1.0f) >= (caster.CasterEffectTriggerChance ?? CasterEffectExtraSpellChance))
                return;

            caster.NextCasterEffectTriggerTime = now + CasterEffectTriggerInterval;

            var procSpellId = SpellLevelProgression.GetSpellAtLevel(procLevel1SpellId, Math.Max(1, (int)spell.Level - 1), true);
            if (procSpellId == SpellId.Undef)
                return;

            var procSpell = new Spell(procSpellId) { IsCasterEffectProc = true };
            var procTarget = procOnSelf ? this : target;

            var extraSpellChain = new ActionChain();
            extraSpellChain.AddDelaySeconds(0.3);
            extraSpellChain.AddAction(this, () =>
            {
                if (IsDead || IsDestroyed || procTarget == null || procTarget.IsDestroyed || (procTarget is Creature procCreature && procCreature.IsDead))
                    return;
                if (procTarget != this && CheckPKStatusVsTarget(procTarget, procSpell) != null)
                    return;
                CreatePlayerSpell(procTarget, procSpell, false);
            });
            extraSpellChain.EnqueueChain();
        }
    }
}
