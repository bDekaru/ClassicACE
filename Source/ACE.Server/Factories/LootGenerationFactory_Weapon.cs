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
                wo.IgnoreArmor = WorldObject.CustomDMArmorCleavingMod;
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
                wo.ResistanceModifierType = DamageType.All;
                wo.ResistanceModifier = WorldObject.CustomDMResistanceCleaving;
                wo.IconOverlayId = 0x06005EC1;
                return true;
            }
            return false;
        }

        private static readonly SpellId[] CasterEffectBeneficialSelfSpells =
        {
            SpellId.HealSelf1, SpellId.RevitalizeSelf1, SpellId.ManaBoostSelf1, SpellId.AblativeArmorSelf1,
        };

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
