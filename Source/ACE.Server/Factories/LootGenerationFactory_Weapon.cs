using ACE.Common;
using ACE.Database.Models.World;
using ACE.Entity.Enum;
using ACE.Server.Factories.Enum;
using ACE.Server.Factories.Tables;
using ACE.Server.WorldObjects;

namespace ACE.Server.Factories
{
    public static partial class LootGenerationFactory
    {
        /// <summary>
        /// This is only called by /testlootgen command
        /// The actual lootgen system doesn't use this.
        /// </summary>
        private static WorldObject CreateWeapon(TreasureDeath profile, bool isMagical)
        {
            var weaponType = WeaponTypeChance.Roll(profile.Tier);

            if (weaponType.IsMeleeWeapon())
                return CreateMeleeWeapon(profile, isMagical);
            else if (weaponType.IsMissileWeapon())
                return CreateMissileWeapon(profile, isMagical);
            else
                return CreateCaster(profile, isMagical);
        }

        private static float RollWeaponSpeedMod(TreasureDeath treasureDeath)
        {
            var qualityLevel = QualityChance.Roll(treasureDeath);

            if (qualityLevel == 0)
                return 1.0f;    // no bonus

            var rng = (float)ThreadSafeRandom.Next(-0.025f, 0.025f);

            // min/max range: 67.5% - 100%
            var weaponSpeedMod = 1.0f - (qualityLevel * 0.025f + rng);

            //Console.WriteLine($"WeaponSpeedMod: {weaponSpeedMod}");

            return weaponSpeedMod;
        }

        private static float ApplyQualityModToExtraMutationChance(float chance, float lootQualityMod)
        {
            return chance * (1 + lootQualityMod);
        }

        private static bool RollCrushingBlow(TreasureDeath treasureDeath, WorldObject wo)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return false;

            var chance = ExtraMutationEffects.GetCrushingBlowChanceForTier(treasureDeath.Tier);
            chance = ApplyQualityModToExtraMutationChance(chance, treasureDeath.LootQualityMod);
            if (chance > ThreadSafeRandom.Next(0.0f, 1.0f))
            {
                float amount;
                if (wo.IsCaster)
                    amount = 1.5f;
                else
                    amount = 2.0f;

                wo.CriticalMultiplier = amount;
                wo.IconOverlayId = 0x06005EBC;
                return true;
            }
            else
                return false;
        }

        private static bool RollBitingStrike(TreasureDeath treasureDeath, WorldObject wo)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return false;

            var chance = ExtraMutationEffects.GetBitingStrikeChanceForTier(treasureDeath.Tier);
            chance = ApplyQualityModToExtraMutationChance(chance, treasureDeath.LootQualityMod);
            if (chance > ThreadSafeRandom.Next(0.0f, 1.0f))
            {
                float amount;
                if (wo.IsCaster)
                    amount = 0.10f;
                else
                    amount = 0.15f;
                wo.CriticalFrequency = amount;
                wo.IconOverlayId = 0x06005EBD;
                return true;
            }
            else
                return false;
        }

        private static bool RollSlayer(TreasureDeath treasureDeath, WorldObject wo)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return false;

            var chance = SlayerTypeChance.GetSlayerChanceForTier(treasureDeath.Tier);
            chance = ApplyQualityModToExtraMutationChance(chance, treasureDeath.LootQualityMod);
            if (chance > ThreadSafeRandom.Next(0.0f, 1.0f))
            {
                wo.SlayerCreatureType = SlayerTypeChance.Roll(treasureDeath);
                wo.SlayerDamageBonus = 1.5f;
                wo.IconOverlayId = 0x06005EC0;
                return true;
            }
            return false;
        }

        private static bool RollArmorCleaving(TreasureDeath treasureDeath, WorldObject wo)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return false;

            var chance = ExtraMutationEffects.GetArmorCleavingChanceForTier(treasureDeath.Tier);
            chance = ApplyQualityModToExtraMutationChance(chance, treasureDeath.LootQualityMod);
            if (chance > ThreadSafeRandom.Next(0.0f, 1.0f))
            {
                // 0.0 = ignore 100% of armor AL.
                wo.IgnoreArmor = 0.625f; // Equivalent to -75 at 200 AL armor.
                wo.IconOverlayId = 0x06005EBF;
                return true;
            }
            return false;
        }

        private static bool RollShieldCleaving(TreasureDeath treasureDeath, WorldObject wo)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return false;

            if (wo.IsTwoHanded)
                return false; // Two-handed weapons area always shield cleaving so this is unnecessary.

            var chance = ExtraMutationEffects.GetShieldCleavingChanceForTier(treasureDeath.Tier);
            chance = ApplyQualityModToExtraMutationChance(chance, treasureDeath.LootQualityMod);
            if (chance > ThreadSafeRandom.Next(0.0f, 1.0f))
            {
                // 1.0 = ignore 100% of shield AL.
                wo.IgnoreShield = 0.50f; // Equivalent of Brittlemail V for 300 AL shields.
                wo.IconOverlayId = 0x06005EC2;
                wo.Name = $"{wo.Name} of Shield Cleaving";
                return true;
            }
            return false;
        }

        private static bool RollResistanceCleaving(TreasureDeath treasureDeath, WorldObject wo)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return false;

            var chance = ExtraMutationEffects.GetResistanceCleavingChanceForTier(treasureDeath.Tier);
            chance = ApplyQualityModToExtraMutationChance(chance, treasureDeath.LootQualityMod);
            if (chance > ThreadSafeRandom.Next(0.0f, 1.0f))
            {
                wo.ResistanceModifierType = DamageType.Elemental;
                wo.ResistanceModifier = 0.6f; // This is used as the multiplier in the rending formula.
                wo.IconOverlayId = 0x06005EC1;
                return true;
            }
            return false;
        }

        private static readonly SpellId[] CasterEffectAllWarOffensiveSpells =
        {
            SpellId.FlameBolt1, SpellId.FrostBolt1, SpellId.AcidStream1, SpellId.ShockWave1,
            SpellId.LightningBolt1, SpellId.ForceBolt1, SpellId.WhirlingBlade1,
            SpellId.AcidStreak1, SpellId.FlameStreak1, SpellId.ForceStreak1, SpellId.FrostStreak1,
            SpellId.LightningStreak1, SpellId.ShockwaveStreak1, SpellId.WhirlingBladeStreak1,
            SpellId.AcidArc1, SpellId.ForceArc1, SpellId.FrostArc1, SpellId.LightningArc1,
            SpellId.FlameArc1, SpellId.ShockArc1, SpellId.BladeArc1,
            SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1,
        };

        private static readonly SpellId[] CasterEffectLifeOtherSpells =
        {
            SpellId.HealOther1, SpellId.RevitalizeOther1,
            SpellId.InfuseHealth1, SpellId.InfuseStamina1, SpellId.InfuseMana1,
            SpellId.DispelLifeBadOther1, SpellId.DispelCreatureBadOther1,
            SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.DrainStamina1, SpellId.DrainMana1, SpellId.HealthBolt1,
        };

        private static readonly SpellId[] CasterEffectBeneficialSelfSpells =
        {
            SpellId.HealSelf1, SpellId.RevitalizeSelf1, SpellId.ManaBoostSelf1,
            SpellId.HealthToManaSelf1, SpellId.AblativeArmorSelf1,
            SpellId.DispelLifeBadSelf1, SpellId.DispelCreatureBadSelf1,
        };

        private static readonly SpellId[] CasterEffectAcidOffensiveSpells =
            { SpellId.AcidStream1, SpellId.AcidStreak1, SpellId.AcidArc1, SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1 };
        private static readonly SpellId[] CasterEffectFireOffensiveSpells =
            { SpellId.FlameBolt1, SpellId.FlameStreak1, SpellId.FlameArc1, SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1 };
        private static readonly SpellId[] CasterEffectColdOffensiveSpells =
            { SpellId.FrostBolt1, SpellId.FrostStreak1, SpellId.FrostArc1, SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1 };
        private static readonly SpellId[] CasterEffectElectricOffensiveSpells =
            { SpellId.LightningBolt1, SpellId.LightningStreak1, SpellId.LightningArc1, SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1 };
        private static readonly SpellId[] CasterEffectBludgeonOffensiveSpells =
            { SpellId.ShockWave1, SpellId.ShockwaveStreak1, SpellId.ShockArc1, SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1 };
        private static readonly SpellId[] CasterEffectPierceOffensiveSpells =
            { SpellId.ForceBolt1, SpellId.ForceStreak1, SpellId.ForceArc1, SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1 };
        private static readonly SpellId[] CasterEffectSlashOffensiveSpells =
            { SpellId.WhirlingBlade1, SpellId.WhirlingBladeStreak1, SpellId.BladeArc1, SpellId.HarmOther1, SpellId.DrainHealth1, SpellId.HealthBolt1 };

        private static SpellId[] GetElementalOffensiveSpells(DamageType damageType)
        {
            switch (damageType)
            {
                case DamageType.Acid:
                    return CasterEffectAcidOffensiveSpells;
                case DamageType.Fire:
                    return CasterEffectFireOffensiveSpells;
                case DamageType.Cold:
                    return CasterEffectColdOffensiveSpells;
                case DamageType.Electric:
                    return CasterEffectElectricOffensiveSpells;
                case DamageType.Bludgeon:
                    return CasterEffectBludgeonOffensiveSpells;
                case DamageType.Pierce:
                    return CasterEffectPierceOffensiveSpells;
                case DamageType.Slash:
                    return CasterEffectSlashOffensiveSpells;
                default:
                    return CasterEffectAllWarOffensiveSpells;
            }
        }

        public static void ApplyCasterEffect(WorldObject wo, CasterEffect effect, SpellId? castSpellId = null)
        {
            var school = wo.W_DamageType != DamageType.Undef
                ? MagicSchool.WarMagic
                : (CasterSlotSpells.IsOrb(wo) ? MagicSchool.LifeMagic : MagicSchool.WarMagic);

            wo.CasterEffectSchool = (int)school;
            wo.CasterEffectId = (int)effect;
            wo.CasterEffectCastSpellId = null;
            wo.CasterEffectTriggerChance = null;
            wo.IconOverlayId = 0x06005EC2;

            switch (effect)
            {
                case CasterEffect.MirrorSpell:
                    wo.CasterEffectTriggerChance = WorldObject.CasterEffectMirrorChance;
                    break;

                case CasterEffect.CastExtraSpellOther:
                    wo.CasterEffectTriggerChance = WorldObject.CasterEffectExtraSpellChance;
                    if (castSpellId.HasValue)
                        wo.CasterEffectCastSpellId = (uint)castSpellId.Value;
                    else
                    {
                        var pool = school == MagicSchool.LifeMagic
                            ? CasterEffectLifeOtherSpells
                            : (wo.W_DamageType != DamageType.Undef ? GetElementalOffensiveSpells(wo.W_DamageType) : CasterEffectAllWarOffensiveSpells);
                        wo.CasterEffectCastSpellId = (uint)pool[ThreadSafeRandom.Next(0, pool.Length - 1)];
                    }
                    break;

                case CasterEffect.CastExtraSpellSelf:
                    wo.CasterEffectTriggerChance = WorldObject.CasterEffectExtraSpellChance;
                    wo.CasterEffectCastSpellId = (uint)(castSpellId ?? CasterEffectBeneficialSelfSpells[ThreadSafeRandom.Next(0, CasterEffectBeneficialSelfSpells.Length - 1)]);
                    break;
            }
        }

        private static bool RollCasterEffect(TreasureDeath treasureDeath, WorldObject wo)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM || !wo.IsCaster)
                return false;

            var chance = ExtraMutationEffects.GetCasterEffectChanceForTier(treasureDeath.Tier);
            chance = ApplyQualityModToExtraMutationChance(chance, treasureDeath.LootQualityMod);
            if (chance > ThreadSafeRandom.Next(0.0f, 1.0f))
            {
                var effect = (CasterEffect)ThreadSafeRandom.Next((int)CasterEffect.ExtraSpellIntensity, (int)CasterEffect.LowerResistChance);
                ApplyCasterEffect(wo, effect);
                return true;
            }
            return false;
        }
    }
}
