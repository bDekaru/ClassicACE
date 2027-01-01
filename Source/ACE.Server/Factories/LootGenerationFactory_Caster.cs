using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Database.Models.World;
using ACE.Entity.Enum;
using ACE.Server.Entity.Mutations;
using ACE.Server.Factories.Entity;
using ACE.Server.Factories.Enum;
using ACE.Server.Factories.Tables;
using ACE.Server.Factories.Tables.Wcids;
using ACE.Server.WorldObjects;

namespace ACE.Server.Factories
{
    public static partial class LootGenerationFactory
    {
        public static WorldObject CreateCaster(TreasureDeath profile, bool isMagical)
        {
            // this function is only used by test methods, and is not part of regular lootgen
            var treasureRoll = new TreasureRoll(TreasureItemType.Caster);
            treasureRoll.WeaponType = TreasureWeaponType.Caster;
            treasureRoll.Wcid = CasterWcids.Roll(profile.Tier);

            var wo = WorldObjectFactory.CreateNewWorldObject((uint)treasureRoll.Wcid);
            MutateCaster(wo, profile, isMagical, treasureRoll);

            return wo;
        }

        private static void MutateCaster(WorldObject wo, TreasureDeath profile, bool isMagical, TreasureRoll roll)
        {
            // mutate ManaConversionMod
            var mutationFilter = MutationCache.GetMutation(GetRulesetScript("Casters", "caster"));
            mutationFilter.TryMutate(wo, profile.Tier, profile.LootQualityMod);

            // mutate ElementalDamageMod / WieldRequirements
            var isElemental = wo.W_DamageType != DamageType.Undef;
            var scriptName = GetCasterScript(isElemental);

            mutationFilter = MutationCache.GetMutation(scriptName);
            mutationFilter.TryMutate(wo, profile.Tier, profile.LootQualityMod);

            // this part was not handled by mutation filter
            if (wo.WieldRequirements == WieldRequirement.RawSkill || wo.WieldRequirements == WieldRequirement.Skill)
            {
                if (wo.W_DamageType == DamageType.Nether)
                    wo.WieldSkillType = (int)Skill.VoidMagic;
                else
                    wo.WieldSkillType = (int)Skill.WarMagic;
            }

            // mutate WeaponDefense
            mutationFilter = MutationCache.GetMutation(GetRulesetScript("Casters", "weapon_defense"));
            mutationFilter.TryMutate(wo, profile.Tier, profile.LootQualityMod);

            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
            {
                // vary the spell damage within the wield step that the caster script rolled
                mutationFilter = MutationCache.GetMutation(GetRulesetScript("Casters", "spell_damage"));
                mutationFilter.TryMutate(wo, profile.Tier, profile.LootQualityMod);
            }

            var allowSpecialProperties = true;
            if (profile is TreasureDeathExtended extendedProfile)
                allowSpecialProperties = extendedProfile.AllowSpecialProperties;

            if (profile.LootQualityMod >= 0 && allowSpecialProperties)
            {
                var counter = 0;
                if (counter < 2 && RollCasterEffect(profile, wo))
                    counter++;
                if (counter < 2 && RollShieldCleaving(profile, wo))
                    counter++;
                if (counter < 2 && RollResistanceCleaving(profile, wo))
                    counter++;
                if (counter < 2 && RollBitingStrike(profile, wo))
                    counter++;
                if (counter < 2 && RollCrushingBlow(profile, wo))
                    counter++;
                RollSlayer(profile, wo);
            }

            // material type
            var materialType = GetMaterialType(wo, profile.Tier);
            if (materialType > 0)
                wo.MaterialType = materialType;

            // item color
            MutateColor(wo);

            // gem count / gem material
            if (wo.GemCode != null)
                wo.GemCount = GemCountChance.Roll(wo.GemCode.Value, profile.Tier);
            else
                wo.GemCount = ThreadSafeRandom.Next(1, 5);

            wo.GemType = RollGemType(profile.Tier);

            // workmanship
            wo.ItemWorkmanship = WorkmanshipChance.Roll(profile.Tier, profile.LootQualityMod);

            // burden?

            if (Common.ConfigManager.Config.Server.WorldRuleset == Ruleset.EoR) // Infiltration data has these in the weapon_defense.txt files
            {
                // missile defense / magic defense
                wo.WeaponMissileDefense = MissileMagicDefense.Roll(profile.Tier);
                wo.WeaponMagicDefense = MissileMagicDefense.Roll(profile.Tier);
            }

            // spells
            if (!isMagical)
            {
                wo.ItemManaCost = null;
                wo.ItemMaxMana = null;
                wo.ItemCurMana = null;
                wo.ItemSpellcraft = null;
                wo.ItemDifficulty = null;
            }
            else
            {
                // if a caster was from a MagicItem profile, it always had a SpellDID
                MutateCaster_SpellDID(wo, profile);

                AssignMagic(wo, profile, roll);
            }

            // item value
            //if (wo.HasMutateFilter(MutateFilter.Value))   // fixme: data
                MutateValue(wo, profile.Tier, roll);

            // long description
            wo.LongDesc = GetLongDesc(wo);
        }

        private static void MutateCaster_SpellDID(WorldObject wo, TreasureDeath profile)
        {
            var firstSpell = CasterSlotSpells.Roll(wo);

            var spellLevels = SpellLevelProgression.GetSpellLevels(firstSpell);

            if (spellLevels == null)
            {
                log.LogError("MutateCaster_SpellDID: couldn't find {FirstSpell}", firstSpell);
                return;
            }

            if (spellLevels.Count != 8)
            {
                log.LogError("MutateCaster_SpellDID: found {Count} spell levels for {FirstSpell}, expected 8", spellLevels.Count, firstSpell);
                return;
            }

            var spellLevel = SpellLevelChance.Roll(profile.Tier);

            wo.SpellDID = (uint)spellLevels[spellLevel - 1];

            var spell = new Server.Entity.Spell(wo.SpellDID.Value);

            var castableMod = CasterSlotSpells.IsOrb(wo) ? 5.0f : 2.5f;

            wo.ItemManaCost = (int)(spell.BaseMana * castableMod);

            wo.ItemUseable = Usable.SourceWieldedTargetRemoteNeverWalk;

            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
            {
                wo.CooldownId = 1001;
                wo.CooldownDuration = 10;
            }
        }

        private static string GetCasterScript(bool isElemental = false)
        {
            var elementalStr = isElemental ? "elemental" : "non_elemental";

            return GetRulesetScript("Casters", $"caster_{elementalStr}");
        }

        /// <summary>
        /// Rolls for the ManaConversionMod for casters
        /// </summary>
        private static double RollManaConversionMod(int tier)
        {
            int magicMod = 0;

            int chance = 0;
            switch (tier)
            {
                case 1:
                case 2:
                    magicMod = 0;
                    break;
                case 3:
                    chance = ThreadSafeRandom.Next(1, 1000);
                    if (chance > 900)
                        magicMod = 5;
                    else if (chance > 800)
                        magicMod = 4;
                    else if (chance > 700)
                        magicMod = 3;
                    else if (chance > 600)
                        magicMod = 2;
                    else if (chance > 500)
                        magicMod = 1;
                    break;
                case 4:
                    chance = ThreadSafeRandom.Next(1, 1000);
                    if (chance > 900)
                        magicMod = 10;
                    else if (chance > 800)
                        magicMod = 9;
                    else if (chance > 700)
                        magicMod = 8;
                    else if (chance > 600)
                        magicMod = 7;
                    else if (chance > 500)
                        magicMod = 6;
                    else
                        magicMod = 5;
                    break;
                case 5:
                    chance = ThreadSafeRandom.Next(1, 1000);
                    if (chance > 900)
                        magicMod = 10;
                    else if (chance > 800)
                        magicMod = 9;
                    else if (chance > 700)
                        magicMod = 8;
                    else if (chance > 600)
                        magicMod = 7;
                    else if (chance > 500)
                        magicMod = 6;
                    else
                        magicMod = 5;
                    break;
                case 6:
                    chance = ThreadSafeRandom.Next(1, 1000);
                    if (chance > 900)
                        magicMod = 10;
                    else if (chance > 800)
                        magicMod = 9;
                    else if (chance > 700)
                        magicMod = 8;
                    else if (chance > 600)
                        magicMod = 7;
                    else if (chance > 500)
                        magicMod = 6;
                    else
                        magicMod = 5;
                    break;
                case 7:
                    chance = ThreadSafeRandom.Next(1, 1000);
                    if (chance > 900)
                        magicMod = 10;
                    else if (chance > 800)
                        magicMod = 9;
                    else if (chance > 700)
                        magicMod = 8;
                    else if (chance > 600)
                        magicMod = 7;
                    else if (chance > 500)
                        magicMod = 6;
                    else
                        magicMod = 5;
                    break;
                default:
                    chance = ThreadSafeRandom.Next(1, 1000);
                    if (chance > 900)
                        magicMod = 10;
                    else if (chance > 800)
                        magicMod = 9;
                    else if (chance > 700)
                        magicMod = 8;
                    else if (chance > 600)
                        magicMod = 7;
                    else if (chance > 500)
                        magicMod = 6;
                    else
                        magicMod = 5;
                    break;
            }

            double manaDMod = magicMod / 100.0;

            return manaDMod;
        }

        /// <summary>
        /// Rolls for ElementalDamageMod for caster weapons
        /// </summary>
        private static double RollElementalDamageMod(int wield)
        {
            double elementBonus = 0;

            int chance = ThreadSafeRandom.Next(1, 100);
            switch (wield)
            {
                case 290:
                    if (chance > 95)
                        elementBonus = 0.03;
                    else if (chance > 65)
                        elementBonus = 0.02;
                    else
                        elementBonus = 0.01;
                    break;
                case 310:
                    if (chance > 95)
                        elementBonus = 0.06;
                    else if (chance > 65)
                        elementBonus = 0.05;
                    else
                        elementBonus = 0.04;
                    break;

                case 330:
                    if (chance > 95)
                        elementBonus = 0.09;
                    else if (chance > 65)
                        elementBonus = 0.08;
                    else
                        elementBonus = 0.07;
                    break;

                case 355:
                    if (chance > 95)
                        elementBonus = 0.13;
                    else if (chance > 80)
                        elementBonus = 0.12;
                    else if (chance > 55)
                        elementBonus = 0.11;
                    else if (chance > 20)
                        elementBonus = 0.10;
                    else
                        elementBonus = 0.09;
                    break;

                case 375:
                    if (chance > 95)
                        elementBonus = 0.16;
                    else if (chance > 85)
                        elementBonus = 0.15;
                    else if (chance > 60)
                        elementBonus = 0.14;
                    else if (chance > 30)
                        elementBonus = 0.13;
                    else if (chance > 10)
                        elementBonus = 0.12;
                    else
                        elementBonus = 0.11;
                    break;

                default:
                    // 385
                    if (chance > 95)
                        elementBonus = 0.18;
                    else if (chance > 65)
                        elementBonus = 0.17;
                    else
                        elementBonus = 0.16;
                    break;
            }

            elementBonus += 1;

            return elementBonus;
        }
    }
}
