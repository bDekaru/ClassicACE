using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Factories;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// Makes a creature stand at a level of the curve (CustomDM). The same two steps run in the server and in the balance sim,
    /// which measured the curve with them. Melee creatures only so far.
    /// </summary>
    public static class CreatureGenerator
    {
        private static readonly ILogger log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// What was already reported as off the curve, so that a weenie with many spawns is reported once per level
        /// </summary>
        private static readonly ConcurrentDictionary<(uint, string, int), byte> Reported = new();

        /// <summary>
        /// Appraisal of an item fails from this resistance up
        /// </summary>
        private const int UnappraisableResistance = 9999;

        private static readonly PropertyFloat[] PlainShape =
        {
            PropertyFloat.ResistSlash, PropertyFloat.ResistPierce, PropertyFloat.ResistBludgeon,
            PropertyFloat.ResistFire, PropertyFloat.ResistCold, PropertyFloat.ResistAcid, PropertyFloat.ResistElectric,
            PropertyFloat.ArmorModVsSlash, PropertyFloat.ArmorModVsPierce, PropertyFloat.ArmorModVsBludgeon,
            PropertyFloat.ArmorModVsFire, PropertyFloat.ArmorModVsCold, PropertyFloat.ArmorModVsAcid, PropertyFloat.ArmorModVsElectric,
        };

        /// <summary>
        /// A copy of the weenie at a level, for the creature constructor: its level sets the loot tier of what it carries.
        /// The copy is immutable once built (new creatures share its collections) so it can be cached. Null when the curve has no such level, and outside CustomDM.
        /// </summary>
        public static Weenie Build(Weenie template, CreatureCurve curve, int level)
        {
            var row = curve.At(level);
            if (row == null || ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return null;

            var attributes = new Dictionary<PropertyAttribute, PropertiesAttribute>(template.PropertiesAttribute ?? new Dictionary<PropertyAttribute, PropertiesAttribute>())
            {
                [PropertyAttribute.Strength] = Attribute(row.Attributes.Strength),
                [PropertyAttribute.Endurance] = Attribute(row.Attributes.Endurance),
                [PropertyAttribute.Coordination] = Attribute(row.Attributes.Coordination),
                [PropertyAttribute.Quickness] = Attribute(row.Attributes.Quickness),
                [PropertyAttribute.Focus] = Attribute(row.Attributes.Focus),
                [PropertyAttribute.Self] = Attribute(row.Attributes.Self),
            };

            var ints = new Dictionary<PropertyInt, int>(template.PropertiesInt ?? new Dictionary<PropertyInt, int>()) { [PropertyInt.Level] = level };
            var floats = new Dictionary<PropertyFloat, double>(template.PropertiesFloat ?? new Dictionary<PropertyFloat, double>()) { [PropertyFloat.PowerupTime] = curve.PowerupTime };

            // The curve is measured on a creature that takes the same damage from every type
            foreach (var property in PlainShape)
                floats[property] = 1.0;

            return new Weenie
            {
                WeenieClassId = template.WeenieClassId,
                ClassName = template.ClassName,
                WeenieType = template.WeenieType,
                PropertiesBool = template.PropertiesBool,
                PropertiesDID = template.PropertiesDID,
                PropertiesFloat = floats,
                PropertiesIID = template.PropertiesIID,
                PropertiesInt = ints,
                PropertiesInt64 = template.PropertiesInt64,
                PropertiesString = template.PropertiesString,
                PropertiesPosition = template.PropertiesPosition,
                PropertiesSpellBook = template.PropertiesSpellBook,
                PropertiesAnimPart = template.PropertiesAnimPart,
                PropertiesPalette = template.PropertiesPalette,
                PropertiesTextureMap = template.PropertiesTextureMap,
                PropertiesCreateList = template.PropertiesCreateList,
                PropertiesEmote = template.PropertiesEmote,
                PropertiesEventFilter = template.PropertiesEventFilter,
                PropertiesGenerator = template.PropertiesGenerator,
                PropertiesAttribute = attributes,
                PropertiesAttribute2nd = template.PropertiesAttribute2nd,
                PropertiesBodyPart = template.PropertiesBodyPart,
                PropertiesSkill = template.PropertiesSkill,
                PropertiesBook = template.PropertiesBook,
                PropertiesBookPageData = template.PropertiesBookPageData,
            };
        }

        /// <summary>
        /// Brings a creature made from <see cref="Build"/>'s weenie onto the curve. The skills, vitals and damage have to be set on the
        /// live creature: they count its attributes and what it wields, which the constructor rolled just now. Melee creatures only: a
        /// creature that shoots or casts keeps its missile and spell damage.
        /// </summary>
        public static void Finish(Creature monster, CreatureCurve curve)
        {
            var row = curve.At(monster.Level ?? 0);
            if (row == null || ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return;

            // What a creature wields from a create list set (Wield and Treasure) is what its corpse drops. The drop becomes a fresh copy in its
            // inventory, so that the wielded item can be changed to the curve and the player still loots the original
            foreach (var item in monster.EquippedObjects.Values.Where(i => (i.DestinationType & DestinationType.Treasure) != 0).ToList())
            {
                var loot = WorldObjectFactory.CreateNewWorldObject(item.WeenieClassId);
                if (loot != null)
                {
                    loot.DestinationType = DestinationType.Treasure;
                    if (!monster.TryAddToInventory(loot))
                        loot.Destroy();
                }

                item.DestinationType = DestinationType.Wield;
            }

            // Armor is all in the body parts: worn armor only looks like it, and weapons and shields can't be appraised for their damage
            foreach (var item in monster.EquippedObjects.Values)
            {
                if (item is Clothing && !item.IsShield)
                    item.SetProperty(PropertyInt.ArmorLevel, 0);

                item.SetProperty(PropertyInt.ResistItemAppraisal, UnappraisableResistance);
            }

            // The weenie's body parts are shared by every creature made from it. Its attacking parts keep their strength relative to each other,
            // the special attacks (breaths) included: one factor brings the mean of the parts that ordinary swings use to the curve's damage, counted after what their damage types do to the reference players
            var parts = monster.Biota.PropertiesBodyPart ?? new Dictionary<CombatBodyPart, PropertiesBodyPart>();
            var swingParts = parts.Where(p => p.Key != CombatBodyPart.Breath && p.Value.DVal > 0).ToList();
            var meanDamage = (swingParts.Count > 0 ? swingParts : parts.Where(p => p.Value.DVal > 0)).Select(p => p.Value.DVal * row.FactorOf(p.Value.DType)).DefaultIfEmpty(1).Average();
            var partMod = monster.GetAttributeMod((WorldObject)null);
            var damageScale = row.Damage / partMod / meanDamage;

            // A bleed repays the swing's damage over time, so the swings of a creature that bleeds are scaled down to keep its total on the
            // curve (the data has them low for this reason). A breath does not bleed: it is set to the curve's damage itself
            var weapon = monster.GetEquippedMeleeWeapon();
            var bleedChance = Creature.InnateBleedChance(monster, weapon);
            var bleedFactor = 1 + bleedChance;

            if (parts.Count == 0)
                ReportOffCurve(monster, "body parts", 0, 1);

            // The armor of the parts keeps its proportions too (a head is not armored like a belly); a creature with none gets the curve's on every part
            var meanArmor = parts.Values.Select(p => (double)p.BaseArmor).DefaultIfEmpty(0).Average();
            monster.Biota.PropertiesBodyPart = parts.ToDictionary(p => p.Key, p =>
            {
                var part = p.Value.Clone();
                part.BaseArmor = (int)Math.Round(meanArmor > 0 ? part.BaseArmor * row.Armor / meanArmor : row.Armor);
                part.ArmorVsSlash = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsSlash ?? 0.0));
                part.ArmorVsPierce = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsPierce ?? 0.0));
                part.ArmorVsBludgeon = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsBludgeon ?? 0.0));
                part.ArmorVsCold = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsCold ?? 0.0));
                part.ArmorVsFire = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsFire ?? 0.0));
                part.ArmorVsElectric = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsElectric ?? 0.0));
                part.ArmorVsAcid = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsAcid ?? 0.0));
                part.ArmorVsNether = (int)Math.Round(part.BaseArmor * (monster.ArmorModVsNether ?? 0.0));

                if (part.DVal > 0)
                {
                    var onCurve = p.Key == CombatBodyPart.Breath && bleedChance > 0 ? row.Damage / partMod / row.FactorOf(part.DType) : part.DVal * damageScale / bleedFactor;
                    part.DVal = (int)Math.Max(1, Math.Round(onCurve));
                    part.DVar = (float)curve.Variance;
                }

                return part;
            });

            // An armed creature hits with its weapon's damage, not its body part's
            if (weapon != null)
            {
                var damage = weapon.GetDamageMod(monster);
                var maxDamage = row.Damage / bleedFactor / row.FactorOf(weapon.W_DamageType) / monster.GetAttributeMod(weapon) / damage.DamageMod - damage.DamageBonus - damage.ElementalBonus;

                weapon.SetProperty(PropertyInt.Damage, (int)Math.Max(1, Math.Round(maxDamage)));
                weapon.SetProperty(PropertyFloat.DamageVariance, curve.Variance);
            }

            // Skills last: they count the attributes. A creature without Deception gets it untrained, which the aim below sets
            Aim(monster, "attack", monster.GetCreatureSkill(monster.GetCurrentAttackSkill()), row.Attack, () => monster.GetEffectiveAttackSkill());
            Aim(monster, "melee defense", monster.GetCreatureSkill(Skill.MeleeDefense), row.MeleeDefense, () => monster.GetEffectiveDefenseSkill(CombatType.Melee, false));
            Aim(monster, "missile defense", monster.GetCreatureSkill(Skill.MissileDefense), row.MissileDefense, () => monster.GetEffectiveDefenseSkill(CombatType.Missile, false));
            Aim(monster, "magic defense", monster.GetCreatureSkill(Skill.MagicDefense), row.MagicDefense, () => monster.GetEffectiveMagicDefense());
            Aim(monster, "deception", monster.GetCreatureSkill(Skill.Deception), row.Deception, () => monster.GetCreatureSkill(Skill.Deception).Current);

            SetMaxValue(monster, "health", monster.Health, row.Health);
            SetMaxValue(monster, "stamina", monster.Stamina, row.Stamina);
        }

        private static PropertiesAttribute Attribute(uint value) => new() { InitLevel = value };

        /// <summary>
        /// Moves the skill's initial level until the server's own calculation, which counts weapon and imbue modifiers, gives the target.
        /// A modifier above 1 scales the step, so it takes a few passes. A skill that the attributes alone lift above the target stays there.
        /// </summary>
        private static void Aim(Creature monster, string name, CreatureSkill skill, double target, Func<uint> effective)
        {
            for (var pass = 0; pass < 4; pass++)
            {
                var difference = (long)Math.Round(target) - effective();
                if (difference == 0)
                    return;

                skill.InitLevel = (uint)Math.Max(0, skill.InitLevel + difference);
            }

            if (effective() != (long)Math.Round(target))
                ReportOffCurve(monster, name, effective(), target);
        }

        private static void SetMaxValue(Creature monster, string name, CreatureVital vital, double target)
        {
            vital.StartingValue = (uint)Math.Max(0, vital.StartingValue + (long)Math.Round(target) - vital.MaxValue);
            vital.Current = vital.MaxValue;

            if (vital.MaxValue != (uint)Math.Round(target))
                ReportOffCurve(monster, name, vital.MaxValue, target);
        }

        private static void ReportOffCurve(Creature monster, string name, double actual, double target)
        {
            if (Reported.TryAdd((monster.WeenieClassId, name, monster.Level ?? 0), 0))
                log.LogWarning("Creature generation: {Name} ({Wcid}) at level {Level} has {Stat} {Actual}, the curve wants {Target:0}", monster.Name, monster.WeenieClassId, monster.Level, name, actual, target);
        }
    }
}
