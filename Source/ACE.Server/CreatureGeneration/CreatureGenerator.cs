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
using ACE.Server.Physics.Animation;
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
        public static void Finish(Creature monster, CreatureCurve curve, FamilyPoints points = null, string archetype = "melee")
        {
            var row = curve.At(monster.Level ?? 0);
            if (row == null || ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return;

            points ??= new FamilyPoints();
            row = WithPoints(row, points);

            // An archer (one that wields a launcher: the weenie may roll a melee weapon instead) shoots at the same odds as a melee creature hits, against the reference players' missile defense
            var archer = archetype == "archer" && monster.GetEquippedMissileWeapon() != null;
            var attackTarget = archer ? row.Attack + row.RefDefenseMissile - row.RefDefenseMelee : row.Attack;

            // The wind-up between attacks; the swing's own animation stays, so a point shortens the whole cycle by a little under x1.1
            monster.PowerupTime = curve.PowerupTime / PointFactor(points.Speed);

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

            // A bleed repays the swing's damage over time, so the swings of a creature that bleeds are scaled down to keep its total on the
            // curve (the data has them low for this reason). A breath does not bleed: it is set to the curve's damage itself
            var weapon = monster.GetEquippedMeleeWeapon();
            var bleedChance = Creature.InnateBleedChance(monster, weapon);
            var bleedFactor = 1 + bleedChance;

            // The weenie's body parts are shared by every creature made from it. Its attacking parts keep their strength relative to each other,
            // the special attacks (breaths) included: one factor brings the damage of an average strike to the curve's, counted after what the damage types do to the reference players
            var parts = monster.Biota.PropertiesBodyPart ?? new Dictionary<CombatBodyPart, PropertiesBodyPart>();
            var meanDamage = MeanStrikeDamage(parts, StrikeShares(monster, weapon, parts), row, bleedChance > 0);
            var partMod = monster.GetAttributeMod((WorldObject)null);
            var damageScale = row.Damage / partMod / meanDamage;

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

            // An armed creature hits with its weapon's damage, not its body part's (a bleed only follows these melee strikes). An archer's
            // shots take their damage from its ammo, and its melee weapon is the one it falls back to
            if (weapon != null)
                SetDamage(monster, row, curve, weapon, weapon, bleedFactor);

            if (archer)
            {
                var ammo = monster.GetMissileAmmo();
                if (ammo != null)
                    SetDamage(monster, row, curve, ammo, monster.GetEquippedMissileWeapon(), 1);
                else
                    ReportOffCurve(monster, "ammo", 0, 1);
            }

            // Skills last: they count the attributes. A creature without Deception gets it untrained, which the aim below sets
            // An archer with a melee weapon keeps its melee skill on the melee target and aims the launcher's skill at the missile one
            Aim(monster, "attack", monster.GetCreatureSkill(monster.GetCurrentAttackSkill()), weapon != null ? row.Attack : attackTarget, () => monster.GetEffectiveAttackSkill());
            if (archer && weapon != null)
            {
                var shooting = monster.GetCreatureSkill(monster.GetEquippedMissileWeapon().WeaponSkill);
                Aim(monster, "missile attack", shooting, attackTarget, () => shooting.Current);
            }
            Aim(monster, "melee defense", monster.GetCreatureSkill(Skill.MeleeDefense), row.MeleeDefense, () => monster.GetEffectiveDefenseSkill(CombatType.Melee, false));
            Aim(monster, "missile defense", monster.GetCreatureSkill(Skill.MissileDefense), row.MissileDefense, () => monster.GetEffectiveDefenseSkill(CombatType.Missile, false));
            Aim(monster, "magic defense", monster.GetCreatureSkill(Skill.MagicDefense), row.MagicDefense, () => monster.GetEffectiveMagicDefense());
            Aim(monster, "deception", monster.GetCreatureSkill(Skill.Deception), row.Deception, () => monster.GetCreatureSkill(Skill.Deception).Current);

            SetMaxValue(monster, "health", monster.Health, row.Health);
            SetMaxValue(monster, "stamina", monster.Stamina, row.Stamina);
        }

        private static void SetDamage(Creature monster, CurveLevel row, CreatureCurve curve, WorldObject item, WorldObject attributeSource, double divisor)
        {
            var damage = item.GetDamageMod(monster);
            var maxDamage = row.Damage / divisor / row.FactorOf(item.W_DamageType) / monster.GetAttributeMod(attributeSource) / damage.DamageMod - damage.DamageBonus - damage.ElementalBonus;

            item.SetProperty(PropertyInt.Damage, (int)Math.Max(1, Math.Round(maxDamage)));
            item.SetProperty(PropertyFloat.DamageVariance, curve.Variance);
        }

        /// <summary>
        /// One point is x1.1 on a factor. Hit chances move on their odds, so a skill shifts by the log of the factor over the slope of the
        /// hit roll (0.015 for a creature hitting a player, 0.03 for a player hitting a creature, 0.07 for magic), the same slopes the roll uses (melee, so the
        /// attack shift is exact for melee only). A skill stays above 0 at low levels. Speed is applied to the wind-up time in <see cref="Finish"/>
        /// </summary>
        internal static CurveLevel WithPoints(CurveLevel row, FamilyPoints points)
        {
            var scaled = row.Clone();
            scaled.Health *= PointFactor(points.Health);
            scaled.Armor *= PointFactor(points.Armor);
            scaled.Damage *= PointFactor(points.Damage);
            scaled.Attack = Math.Max(1, scaled.Attack + OddsShift(points.Attack, 0.015));
            scaled.MeleeDefense = Math.Max(1, scaled.MeleeDefense + OddsShift(points.Defense, 0.03));
            scaled.MissileDefense = Math.Max(1, scaled.MissileDefense + OddsShift(points.Defense, 0.03));
            scaled.MagicDefense = Math.Max(1, scaled.MagicDefense + OddsShift(points.Defense, 0.07));

            return scaled;
        }

        private static double PointFactor(int points) => Math.Pow(FamilyPoints.Step, points);

        private static double OddsShift(int points, double slope) => points * Math.Log(FamilyPoints.Step) / slope;

        private static PropertiesAttribute Attribute(uint value) => new() { InitLevel = value };

        private const int StrikeSamples = 500;

        /// <summary>
        /// The share of a creature's strikes that each body part makes, by weenie
        /// </summary>
        private static readonly ConcurrentDictionary<uint, Dictionary<CombatBodyPart, double>> Strikes = new();

        /// <summary>
        /// How often each body part strikes. An unarmed creature's part follows its attack animations, whose hooks point at parts, so the
        /// server's own selection is sampled; a creature that strikes with a weapon or has no melee stance has its parts count the same
        /// </summary>
        private static Dictionary<CombatBodyPart, double> StrikeShares(Creature monster, WorldObject weapon, IDictionary<CombatBodyPart, PropertiesBodyPart> parts)
        {
            if (weapon == null && monster.GetCombatStance() == MotionStance.HandCombat && parts.Any(p => p.Key != CombatBodyPart.Breath && p.Value.DVal > 0))
            {
                var sampled = Strikes.GetOrAdd(monster.WeenieClassId, _ => SampleStrikes(monster));
                if (sampled.Count > 0)
                    return sampled;
            }

            var attacking = parts.Where(p => p.Value.DVal > 0).ToList();
            var ordinary = attacking.Where(p => p.Key != CombatBodyPart.Breath).ToList();
            return (ordinary.Count > 0 ? ordinary : attacking).ToDictionary(p => p.Key, _ => 1.0);
        }

        /// <summary>
        /// Samples the attacks a fresh creature will make: it still rests in the non-combat stance and has not read its combat table, which
        /// the first attack does. Every strike of a swing takes its part from the swing's first hook, as the attack does
        /// </summary>
        private static Dictionary<CombatBodyPart, double> SampleStrikes(Creature monster)
        {
            var counts = new Dictionary<CombatBodyPart, double>();
            var resting = monster.CurrentMotionState;

            try
            {
                if (monster.CombatTable == null)
                    monster.GetCombatTable();

                monster.CurrentMotionState = new ACE.Server.Entity.Motion(monster.GetCombatStance());

                for (var i = 0; i < StrikeSamples; i++)
                {
                    var maneuver = monster.GetCombatManeuver();
                    if (maneuver == null)
                        break;

                    var frames = MotionTable.GetAttackFrames(monster.MotionTableId, monster.CurrentMotionState.Stance, maneuver.Value);
                    var part = monster.GetAttackPart(maneuver.Value, frames.Count > 0 ? frames[0].attackHook : null);
                    if (part.Value != null)
                        counts[part.Key] = counts.GetValueOrDefault(part.Key) + Math.Max(1, frames.Count);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Creature generation: could not sample the strikes of {Name} ({Wcid}), its body parts count the same", monster.Name, monster.WeenieClassId);
                counts.Clear();
            }
            finally
            {
                monster.CurrentMotionState = resting;
            }

            var total = counts.Values.Sum();
            return counts.ToDictionary(c => c.Key, c => c.Value / total);
        }

        /// <summary>
        /// The mean damage of a strike, before the attribute modifier and after what the damage types do to the reference players. A breath
        /// that is set to the curve on its own (<paramref name="breathApart"/>) leaves the mean, and the other strikes stand for all of it.
        /// A part that strikes without damage counts as a strike
        /// </summary>
        internal static double MeanStrikeDamage(IDictionary<CombatBodyPart, PropertiesBodyPart> parts, Dictionary<CombatBodyPart, double> shares, CurveLevel row, bool breathApart)
        {
            var counted = shares.Where(s => !(breathApart && s.Key == CombatBodyPart.Breath) && parts.ContainsKey(s.Key)).ToList();
            var total = counted.Sum(s => s.Value);
            var mean = counted.Sum(s => s.Value * parts[s.Key].DVal * row.FactorOf(parts[s.Key].DType));

            return total > 0 && mean > 0 ? mean / total : 1;
        }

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
