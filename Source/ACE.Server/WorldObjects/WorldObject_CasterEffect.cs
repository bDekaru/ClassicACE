using System;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Factories.Tables;

namespace ACE.Server.WorldObjects
{
    public enum CasterEffect
    {
        None = 0,
        ExtraSpellIntensity = 1,
        LessManaUsage = 2,
        MirrorSpell = 3,
        CastExtraSpellOther = 4,
        CastExtraSpellSelf = 5,
        LowerFizzleChance = 6,
        LowerCompBurnChanceAllSpells = 7,
        LowerResistChance = 8,
    }

    partial class WorldObject
    {
        public const double CasterEffectTriggerInterval = 10.0;
        public const float CasterEffectIntensityMod = 1.15f;
        public const float CasterEffectLessManaMod = 0.75f;
        public const float CasterEffectLowerFizzleMod = 1.25f;
        public const float CasterEffectLowerResistMod = 0.75f;
        public const float CasterEffectLowerCompBurnMod = 0.50f;
        public const double CasterEffectMirrorChance = 0.25;
        public const double CasterEffectExtraSpellChance = 0.25;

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

                case CasterEffect.CastExtraSpellOther:
                    if (target == null)
                        return false;
                    procLevel1SpellId = (SpellId)(CasterEffectCastSpellId ?? 0);
                    if (procLevel1SpellId == SpellId.Undef)
                        return false;
                    var extraOther = new Spell(procLevel1SpellId);
                    if (extraOther.NotFound)
                        return false;
                    return extraOther.IsHarmful ? spell.IsHarmful : (spell.IsBeneficial && !spell.IsSelfTargeted);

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
                    return $"Spell Efficiency: -{(int)Math.Round((1.0f - CasterEffectLessManaMod) * 100)}% mana cost on {scope}.";

                case CasterEffect.MirrorSpell:
                    return $"Spell Echo: {procChance}% chance on {scope} to cast a lower-level copy ({CasterEffectTriggerInterval:0}s cooldown).";

                case CasterEffect.CastExtraSpellOther:
                    return $"Spell Surge: {procChance}% chance on {scope} to cast a lower-level {GetCasterEffectSpellBaseName()} on your target ({CasterEffectTriggerInterval:0}s cooldown).";

                case CasterEffect.CastExtraSpellSelf:
                    return $"Spell Ward: {procChance}% chance on {scope} to cast a lower-level {GetCasterEffectSpellBaseName()} on yourself ({CasterEffectTriggerInterval:0}s cooldown).";

                case CasterEffect.LowerFizzleChance:
                    return $"Spell Focus: +{(int)Math.Round((CasterEffectLowerFizzleMod - 1.0f) * 100)}% cast success chance on {scope}.";

                case CasterEffect.LowerCompBurnChanceAllSpells:
                    return $"Component Conservation: -{(int)Math.Round((1.0f - CasterEffectLowerCompBurnMod) * 100)}% component burn chance on {scope}.";

                case CasterEffect.LowerResistChance:
                    return $"Spell Penetration: -{(int)Math.Round((1.0f - CasterEffectLowerResistMod) * 100)}% target resist chance on {scope}.";

                default:
                    return null;
            }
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
}
