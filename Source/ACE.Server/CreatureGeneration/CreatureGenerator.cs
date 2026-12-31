using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Database;
using ACE.DatLoader;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Factories;
using ACE.Server.Physics.Animation;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// Makes a creature stand at a level of the curve (CustomDM). The same two steps run in the server and in the balance sim,
    /// which measured the curve with them.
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

        /// <summary>
        /// The seconds that the balance sim's hunts take to kill a plain creature, and to reach the next one
        /// </summary>
        private const double FightTime = 9, PauseTime = 17;

        /// <summary>
        /// The fights that a creature's mana lasts for
        /// </summary>
        private const double ManaReserve = 1.5;

        /// <summary>
        /// The properties that set what each damage type a player can choose does to a creature
        /// </summary>
        private static readonly (PropertyFloat Resist, PropertyFloat ArmorMod)[] DamageTypeProperties =
        {
            (PropertyFloat.ResistSlash, PropertyFloat.ArmorModVsSlash), (PropertyFloat.ResistPierce, PropertyFloat.ArmorModVsPierce),
            (PropertyFloat.ResistBludgeon, PropertyFloat.ArmorModVsBludgeon), (PropertyFloat.ResistFire, PropertyFloat.ArmorModVsFire),
            (PropertyFloat.ResistCold, PropertyFloat.ArmorModVsCold), (PropertyFloat.ResistAcid, PropertyFloat.ArmorModVsAcid),
            (PropertyFloat.ResistElectric, PropertyFloat.ArmorModVsElectric),
        };

        /// <summary>
        /// A copy of the weenie at a level, for the creature constructor: its level sets the loot tier of what it carries.
        /// A creature that is no caster casts a few of its attacks if it has spells.
        /// The copy is immutable once built (new creatures share its collections) so it can be cached. Null when the curve has no such level, and outside CustomDM.
        /// </summary>
        public static Weenie Build(Weenie template, CreatureCurve curve, int level, CasterKind caster = CasterKind.None)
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

            // The authored pause between casts would change how often it casts
            floats.Remove(PropertyFloat.AiUseMagicDelay);

            ScaleToBestDamageType(floats, row.Armor);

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
                PropertiesSpellBook = template.PropertiesSpellBook?.Count > 0 ? CreatureSpellBook.Build(template.PropertiesSpellBook, row, caster) : null,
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
        /// Keeps the weenie's strengths and weaknesses, scaled so that its best damage type does what it does to the curve's creature,
        /// which takes the same from every type: the curve's fights are fought with that one, and any other is the player's penalty.
        /// Immunities stay. The armor's differences between the types move into the resistances, as spells don't meet body armor:
        /// the creature keeps its armor, the same against every type.
        /// </summary>
        private static void ScaleToBestDamageType(Dictionary<PropertyFloat, double> floats, double armor)
        {
            var plain = SkillFormula.CalcArmorMod((float)armor);

            foreach (var (resist, armorMod) in DamageTypeProperties)
            {
                floats[resist] = floats.GetValueOrDefault(resist, 1.0) * SkillFormula.CalcArmorMod((float)(armor * floats.GetValueOrDefault(armorMod, 1.0))) / plain;
                floats[armorMod] = 1.0;
            }

            var best = DamageTypeProperties.Max(p => floats[p.Resist]);
            if (best > 0)
                foreach (var (resist, _) in DamageTypeProperties)
                    floats[resist] /= best;
        }

        /// <summary>
        /// Brings a creature made from <see cref="Build"/>'s weenie onto the curve. The skills, vitals and damage have to be set on the
        /// live creature: they count its attributes and what it wields, which the constructor rolled just now.
        /// <paramref name="traits"/> are its type's, null for a plain creature; <paramref name="healthFactor"/> is a group creature's health over a solo one's.
        /// </summary>
        public static void Finish(Creature monster, CreatureCurve curve, CreatureTraits traits = null, int healthFactor = 1, CasterKind caster = CasterKind.None)
        {
            var row = curve.At(monster.Level ?? 0);
            if (row == null || ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return;

            monster.IsProcedural = true;
            traits ??= new CreatureTraits();
            var fightLength = traits.Toughness * healthFactor;
            if (!monster.UseXpOverride)
            {
                monster.UseXpOverride = true;
                monster.XpOverride = KillXp(row.Level, fightLength);
            }
            row = traits.Apply(row);
            row.Health *= healthFactor;

            // The wind-up between attacks, which the damage of its strikes, shots and spells follows below
            var windUp = curve.PowerupTime * CreatureTraits.Tempos[traits.Tempo];
            monster.PowerupTime = windUp;

            SetMoveSkill(monster, Skill.Run, traits.Speed);
            SetMoveSkill(monster, Skill.Jump);
            monster.UpdateMovementSpeed();

            // What a creature wields from a create list set (Wield and Treasure) is what its corpse drops. The drop becomes a fresh copy in its
            // inventory, so that the item it fights with can be changed to the curve and the player still loots the original
            foreach (var item in monster.EquippedObjects.Values.Concat(monster.Inventory.Values.Where(i => IsWeapon(i) && (i.DestinationType & DestinationType.Wield) != 0))
                .Where(i => (i.DestinationType & DestinationType.Treasure) != 0).ToList())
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

            // It can switch to these in a fight
            var spares = monster.Inventory.Values.Where(i => IsWeapon(i) && (i.DestinationType & DestinationType.Treasure) == 0).ToList();

            // Armor is all in the body parts: worn armor only looks like it, and weapons and shields can't be appraised for their damage
            foreach (var item in monster.EquippedObjects.Values.Concat(spares))
            {
                if (item is Clothing && !item.IsShield)
                    item.SetProperty(PropertyInt.ArmorLevel, 0);

                item.SetProperty(PropertyInt.ResistItemAppraisal, UnappraisableResistance);
            }

            // A cast is worth what the curve's creature does in the same time. The rating that brings the spells there counts for swings and shots too,
            // which are lowered by as much
            var spells = (monster.Biota.PropertiesSpellBook?.Keys ?? Enumerable.Empty<int>()).Select(id => new Spell(id)).ToList();
            var warDamage = CreatureSpellBook.MeanWarDamage(spells);
            var castCycle = spells.Count > 0 ? monster.GetCastTime(spells[^1]) + windUp : 0;
            var attackCycle = castCycle;
            var shotRow = row.Clone();

            // Lowering and raising a launcher for a cast is lost time. A cast is worth what it is without it, so that it does not hit several times as hard,
            // and the time is made up for by the shots and the casts together
            if (spells.Count > 0 && monster.GetEquippedMissileWeapon() != null)
            {
                var support = CreatureSpellBook.SupportSpells(spells);
                if (caster != CasterKind.None)
                    monster.Biota.PropertiesSpellBook = CreatureSpellBook.LimitCastShare(monster.Biota.PropertiesSpellBook, support, CreatureSpellBook.LauncherCastShare);

                var castShare = CreatureSpellBook.CastShare(monster.Biota.PropertiesSpellBook, support);
                var bareCast = monster.GetCastTime(spells[^1], true);
                var worth = bareCast > 0 ? Math.Min(castCycle, bareCast + windUp) : castCycle;
                var shotCycle = ShotCycle(monster);
                attackCycle = castShare * castCycle + (1 - castShare) * shotCycle;
                var makeUp = attackCycle / (castShare * worth + (1 - castShare) * shotCycle);
                castCycle = worth * makeUp;
                shotRow.Damage *= makeUp;
            }

            // A support caster's other spells are worth the war spells they replace, so nothing makes up for them
            var damagingShare = caster == CasterKind.War && warDamage > 0 ? CreatureSpellBook.DamagingShare(spells) : 1;
            monster.DamageRating = warDamage > 0 ? Creature.ModToRating((float)(row.SpellDamage * castCycle / row.Cycle / damagingShare / warDamage)) : 0;
            row.Damage /= Creature.GetPositiveRatingMod(monster.DamageRating.Value);
            shotRow.Damage /= Creature.GetPositiveRatingMod(monster.DamageRating.Value);

            // A bleed repays the swing's damage over time, so the swings of a creature that bleeds are scaled down to keep its total on the
            // curve (the data has them low for this reason). A breath does not bleed: it is set to the curve's damage itself
            var weapon = monster.GetEquippedMeleeWeapon();
            var bleedChance = Creature.InnateBleedChance(monster, weapon);

            var swings = SwingsOf(monster, weapon);
            var strikeRow = StrikeRow(row, curve, windUp, swings);

            // The weenie's body parts are shared by every creature made from it. Its attacking parts keep their strength relative to each other,
            // the special attacks (breaths) included: one factor brings the damage of an average strike to the curve's, counted after what the damage types do to the reference players
            var parts = monster.Biota.PropertiesBodyPart ?? new Dictionary<CombatBodyPart, PropertiesBodyPart>();
            var meanDamage = MeanStrikeDamage(parts, StrikeShares(swings, parts, weapon), row, bleedChance > 0);
            var partMod = monster.GetAttributeMod((WorldObject)null);
            var damageScale = strikeRow.Damage / partMod / meanDamage;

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
                    var onCurve = p.Key == CombatBodyPart.Breath && bleedChance > 0 ? strikeRow.Damage / partMod / row.FactorOf(part.DType) : part.DVal * damageScale / (1 + bleedChance);
                    part.DVal = (int)Math.Max(1, Math.Round(onCurve));
                    part.DVar = (float)curve.Variance;
                }

                return part;
            });

            // Skills after the damage rating: they count the attributes. A creature without Deception gets it untrained, which the aim below sets.
            // What it wields comes last, as a spare that shares its skill can have another attack modifier
            if (monster.GetEquippedMissileWeapon() != null)
            {
                // what it fights with when it can no longer shoot
                var fallback = monster.GetCreatureSkill(monster.GetHighestMeleeSkill());
                Aim(monster, "melee attack", fallback, row.Attack, () => fallback.Current);
            }

            ArmSpares(monster, row, shotRow, curve, spares);
            Arm(monster, row, shotRow, curve);

            Aim(monster, "melee defense", monster.GetCreatureSkill(Skill.MeleeDefense), row.MeleeDefense, () => monster.GetEffectiveDefenseSkill(CombatType.Melee, false));
            Aim(monster, "missile defense", monster.GetCreatureSkill(Skill.MissileDefense), row.MissileDefense, () => monster.GetEffectiveDefenseSkill(CombatType.Missile, false));
            Aim(monster, "magic defense", monster.GetCreatureSkill(Skill.MagicDefense), row.MagicDefense, () => monster.GetEffectiveMagicDefense());
            foreach (var school in spells.Select(s => s.School).Distinct())
            {
                var skill = monster.GetCreatureSkill(school);
                var wand = monster.GetEquippedWand();
                if (skill != null)
                    Aim(monster, $"{school}", skill, row.CasterAttack, () => wand == null ? skill.Current : (uint)Math.Round(skill.Current * WorldObject.GetWeaponOffenseModifier(monster, wand)));
            }
            Aim(monster, "deception", monster.GetCreatureSkill(Skill.Deception), row.Deception, () => monster.GetCreatureSkill(Skill.Deception).Current);

            SetMaxValue(monster, "health", monster.Health, row.Health);
            SetMaxValue(monster, "stamina", monster.Stamina, row.Stamina);

            if (spells.Count > 0)
            {
                // Two casts at least, and the attributes alone may give more
                var attacks = FightTime * fightLength * ManaReserve / attackCycle;
                var mana = Math.Max(attacks * CreatureSpellBook.ManaPerAttack(monster.Biota.PropertiesSpellBook), 2 * spells.Max(s => s.BaseMana));
                SetMaxValue(monster, "mana", monster.Mana, Math.Max(mana, monster.Mana.MaxValue - monster.Mana.StartingValue));
            }
        }

        private static bool IsWeapon(WorldObject item) => item.WeenieType is WeenieType.MeleeWeapon or WeenieType.MissileLauncher or WeenieType.Missile or WeenieType.Ammunition;

        /// <summary>
        /// The curve's damage is for a strike every Cycle seconds: a creature that strikes more slowly hits harder by as much, one that strikes
        /// more often softer, so its damage per second is the curve's. Without a profile only its wind-up tells its pace
        /// </summary>
        internal static CurveLevel StrikeRow(CurveLevel row, CreatureCurve curve, double windUp, SwingProfile swings)
        {
            var strikeRow = row.Clone();
            strikeRow.Damage = row.Damage * (swings?.Cycle(windUp) ?? row.Cycle - curve.PowerupTime + windUp) / row.Cycle;

            return strikeRow;
        }

        /// <summary>
        /// Brings the weapon the creature wields, and its skill with it, onto the curve. What it wields decides, not its rung's archetype:
        /// a melee creature's weenie may roll a thrown weapon, an archer's a melee one. Its shots follow <paramref name="shotRow"/>
        /// </summary>
        private static void Arm(Creature monster, CurveLevel row, CurveLevel shotRow, CreatureCurve curve)
        {
            var launcher = monster.GetEquippedMissileWeapon();
            Aim(monster, "attack", monster.GetCreatureSkill(monster.GetCurrentAttackSkill()), launcher != null ? row.ArcherAttack : row.Attack, () => monster.GetEffectiveAttackSkill());

            // An armed creature hits with its weapon's damage, not its body part's (a bleed only follows these melee strikes)
            var weapon = monster.GetEquippedMeleeWeapon();
            if (weapon != null)
            {
                var strikeRow = StrikeRow(row, curve, monster.PowerupTime.Value, SwingsOf(monster, weapon));
                foreach (var hand in new[] { weapon, monster.GetDualWieldWeapon() }.Where(w => w != null))
                    SetDamage(monster, strikeRow, curve, hand, hand, 1 + Creature.InnateBleedChance(monster, hand));
            }

            if (launcher == null)
                return;

            var ammo = monster.GetMissileAmmo();
            if (ammo == null)
            {
                ReportOffCurve(monster, "ammo", 0, 1);
                return;
            }

            var pacedRow = shotRow.Clone();
            pacedRow.Damage = shotRow.Damage * ShotCycle(monster) / row.Cycle;
            SetDamage(monster, pacedRow, curve, ammo, launcher, 1);
        }

        /// <summary>
        /// Arms the creature with each weapon it can switch to, and with each ammunition for its launchers. The weapons only take the place of the
        /// wielded ones in the list while they are set: equipping them would cast their spells
        /// </summary>
        private static void ArmSpares(Creature monster, CurveLevel row, CurveLevel shotRow, CreatureCurve curve, List<WorldObject> spares)
        {
            var held = monster.EquippedObjects.Values.Where(i => i.CurrentWieldedLocation is EquipMask.MeleeWeapon or EquipMask.TwoHanded or EquipMask.MissileWeapon
                or EquipMask.MissileAmmo or EquipMask.Held or EquipMask.Shield).ToList();
            var ammunition = spares.Where(i => i.WeenieType == WeenieType.Ammunition).ToList();

            foreach (var weapon in spares.Where(i => i.WeenieType != WeenieType.Ammunition).Concat(held.Where(i => i.IsAmmoLauncher)))
            {
                foreach (var ammo in weapon.IsAmmoLauncher ? ammunition.Where(a => a.AmmoType == weapon.AmmoType).ToList() : new List<WorldObject> { null })
                {
                    var set = new[] { weapon, ammo }.Where(i => i != null).Select(i => (Item: i, i.CurrentWieldedLocation, i.ParentLocation)).ToList();

                    foreach (var item in held)
                        monster.EquippedObjects.Remove(item.Guid);

                    try
                    {
                        foreach (var (item, _, _) in set)
                        {
                            item.CurrentWieldedLocation = item.ValidLocations;
                            if (item.WeenieType == WeenieType.MeleeWeapon)
                                item.ParentLocation = ParentLocation.RightHand;
                            monster.EquippedObjects[item.Guid] = item;
                        }

                        Arm(monster, row, shotRow, curve);
                    }
                    finally
                    {
                        foreach (var (item, wielded, parent) in set)
                        {
                            monster.EquippedObjects.Remove(item.Guid);
                            (item.CurrentWieldedLocation, item.ParentLocation) = (wielded, parent);
                        }

                        foreach (var item in held)
                            monster.EquippedObjects[item.Guid] = item;
                    }
                }
            }
        }

        private static void SetDamage(Creature monster, CurveLevel row, CreatureCurve curve, WorldObject item, WorldObject attributeSource, double divisor)
        {
            var damage = item.GetDamageMod(monster);
            var maxDamage = row.Damage / divisor / row.FactorOf(item.W_DamageType) / monster.GetAttributeMod(attributeSource) / damage.DamageMod - damage.DamageBonus - damage.ElementalBonus;

            item.SetProperty(PropertyInt.Damage, (int)Math.Max(1, Math.Round(maxDamage)));
            item.SetProperty(PropertyFloat.DamageVariance, curve.Variance);
        }

        /// <summary>
        /// A standard kill of the level, paid for the fight's length over the plain creature's. The pause between fights stays the same, so a fight
        /// twice as long pays less than double. Casting and shooting earn no bonus here, unlike in <see cref="Creature.GetCreatureDeathXP"/>
        /// </summary>
        internal static int KillXp(int level, double fightLength) =>
            (int)Math.Round(ACE.Server.Entity.Proficiency.GetStandardKillXP(level) * (FightTime * fightLength + PauseTime) / (FightTime + PauseTime));

        /// <summary>
        /// Takes the Run or Jump skill that the curve's attributes give a creature to its weenie's own, brought to the level. The curve
        /// has neither: each kind keeps its way of moving
        /// </summary>
        private static void SetMoveSkill(Creature monster, Skill name, double speed = 1)
        {
            var authored = DatabaseManager.World.GetCachedWeenie(monster.WeenieClassId);
            if (authored?.GetProperty(PropertyInt.Level) is not { } authoredLevel || authored.PropertiesAttribute == null)
                return;

            uint Authored(uint attribute) => authored.PropertiesAttribute.TryGetValue((PropertyAttribute)attribute, out var value) ? value.InitLevel + value.LevelFromCP : 0;

            var skill = monster.GetCreatureSkill(name);
            var formula = DatManager.PortalDat.SkillTable.SkillBaseHash[(uint)name].Formula;
            var authoredSkill = (int)skill.Base;
            if (skill.IsUsable)
                authoredSkill += (int)AttributeFormula.GetFormula(formula, Authored(formula.Attr1), Authored(formula.Attr2)) - (int)AttributeFormula.GetFormula(monster, formula, false);

            skill.Offset = (int)Math.Round(RunSkillFor(MoveSkillAt(authoredSkill, authoredLevel, monster.Level ?? 0), speed)) - (int)skill.Base;
        }

        /// <summary>
        /// A weenie's Run or Jump skill at another level: across the authored creatures Run grows with the cube root of the level
        /// </summary>
        internal static double MoveSkillAt(int authoredSkill, int authoredLevel, int level) => authoredSkill * Math.Cbrt(level / CreatureCurve.FromAuthored(authoredLevel));

        /// <summary>
        /// The Run skill that runs a multiple as fast as another one, within what the skill can do: the run rate is (11 x skill / (skill + 200) + 4) / 4
        /// </summary>
        internal static double RunSkillFor(double skill, double speed)
        {
            if (speed == 1)
                return skill;

            var bonus = Math.Clamp((11 * skill / (skill + 200) + 4) * speed - 4, 0, 10);
            return 200 * bonus / (11 - bonus);
        }

        private static PropertiesAttribute Attribute(uint value) => new() { InitLevel = value };

        private const int StrikeSamples = 500;

        /// <summary>
        /// What a creature's melee swings are like: the share of its strikes that each body part makes (an unarmed creature's), the mean
        /// length of the swing animation, and the mean number of strikes in a swing
        /// </summary>
        internal record SwingProfile(Dictionary<CombatBodyPart, double> Shares, double Animation, double Strikes)
        {
            /// <summary>
            /// The seconds between two strikes: the swing's animation shared by its strikes, and the wind-up before it
            /// </summary>
            internal double Cycle(double powerup) => (Animation + powerup) / Strikes;
        }

        /// <summary>
        /// By weenie, wielded weapon and level: the animation speed follows the weapon and the attributes of the level
        /// </summary>
        private static readonly ConcurrentDictionary<(uint Weenie, uint Weapon, int Level), SwingProfile> Swings = new();

        /// <summary>
        /// The swings of a creature that fights in melee: null for one that shoots or casts, and for one whose combat table gives the server's
        /// own selection no swing (it reports that as an error). A failure to sample is not kept, so the next spawn tries again
        /// </summary>
        private static SwingProfile SwingsOf(Creature monster, WorldObject weapon)
        {
            var stance = monster.GetCombatStance();
            if (stance == MotionStance.Magic || monster.GetEquippedMissileWeapon() != null)
                return null;

            var key = (monster.WeenieClassId, weapon?.WeenieClassId ?? 0, monster.Level ?? 0);
            if (Swings.TryGetValue(key, out var profile))
                return profile;

            try
            {
                return Swings[key] = SampleSwings(monster, weapon);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Creature generation: could not sample the swings of {Name} ({Wcid}), its damage is not adjusted to their pace", monster.Name, monster.WeenieClassId);
                return null;
            }
        }

        /// <summary>
        /// How often each body part strikes. An unarmed creature's part follows its attack animations, whose hooks point at parts, so the
        /// server's own selection is sampled; a creature that strikes with a weapon or has no melee stance has its parts count the same
        /// </summary>
        private static Dictionary<CombatBodyPart, double> StrikeShares(SwingProfile swings, IDictionary<CombatBodyPart, PropertiesBodyPart> parts, WorldObject weapon)
        {
            if (weapon == null && swings != null && swings.Shares.Count > 0 && parts.Any(p => p.Key != CombatBodyPart.Breath && p.Value.DVal > 0))
                return swings.Shares;

            var attacking = parts.Where(p => p.Value.DVal > 0).ToList();
            var ordinary = attacking.Where(p => p.Key != CombatBodyPart.Breath).ToList();
            return (ordinary.Count > 0 ? ordinary : attacking).ToDictionary(p => p.Key, _ => 1.0);
        }

        /// <summary>
        /// Samples the attacks a fresh creature will make: it still rests in the non-combat stance and has not read its combat table, which
        /// the first attack does. Every strike of a swing takes its part from the swing's first hook, as the attack does
        /// </summary>
        private static SwingProfile SampleSwings(Creature monster, WorldObject weapon)
        {
            var counts = new Dictionary<CombatBodyPart, double>();
            var resting = monster.CurrentMotionState;
            var (height, type, alternate) = (monster.AttackHeight, monster.AttackType, monster.DualWieldAlternate);
            double animation = 0, strikes = 0;
            var swings = 0;

            try
            {
                if (monster.CombatTable == null)
                    monster.GetCombatTable();

                if (monster.CombatTable == null)
                    return null;

                monster.CurrentMotionState = new ACE.Server.Entity.Motion(monster.GetCombatStance());

                // a weapon's multi-strike swings are faster, as in DoSwingMotion
                var speed = monster.GetAnimSpeed();
                var multiStrikeSpeed = speed * (weapon != null && !monster.TwoHandedCombat ? 1.3f : 1.0f);

                // the roll of the attack height can pick one the table lacks: that one gives no swing, and the next roll may
                for (var rolls = 0; swings < StrikeSamples && rolls < 2 * StrikeSamples; rolls++)
                {
                    var maneuver = monster.GetCombatManeuver();
                    if (maneuver == null)
                        continue;

                    swings++;

                    var stance = monster.CurrentMotionState.Stance;
                    var frames = MotionTable.GetAttackFrames(monster.MotionTableId, stance, maneuver.Value);
                    animation += MotionTable.GetAnimationLength(monster.MotionTableId, stance, maneuver.Value, maneuver.Value.IsMultiStrike() ? multiStrikeSpeed : speed);
                    strikes += Math.Max(1, frames.Count);

                    if (weapon == null)
                    {
                        var part = monster.GetAttackPart(maneuver.Value, frames.Count > 0 ? frames[0].attackHook : null);
                        if (part.Value != null)
                            counts[part.Key] = counts.GetValueOrDefault(part.Key) + Math.Max(1, frames.Count);
                    }
                }
            }
            finally
            {
                monster.CurrentMotionState = resting;
                (monster.AttackHeight, monster.AttackType, monster.DualWieldAlternate) = (height, type, alternate);
            }

            if (swings == 0)
                return null;

            var total = counts.Values.Sum();
            return new SwingProfile(counts.ToDictionary(c => c.Key, c => c.Value / total), animation / swings, strikes / swings);
        }

        /// <summary>
        /// The seconds a shot takes, powerup time included: aiming, then reloading and returning to rest, as the missile attack does
        /// </summary>
        private static double ShotCycle(Creature monster)
        {
            var stance = monster.GetCombatStance();
            var aim = MotionTable.GetAnimationLength(monster.MotionTableId, stance, MotionCommand.AimLevel);
            var reload = MotionTable.GetAnimationLength(monster.MotionTableId, stance, MotionCommand.Reload, monster.GetAnimSpeed());
            var link = MotionTable.GetAnimationLength(monster.MotionTableId, stance, reload > 0 ? MotionCommand.Reload : MotionCommand.AimLevel, MotionCommand.Ready);

            return aim + reload + link + monster.PowerupTime.Value;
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
        /// Moves the skill's offset until the server's own calculation, which counts weapon and imbue modifiers, gives the target.
        /// A modifier above 1 scales the step, so it takes a few passes.
        /// </summary>
        private static void Aim(Creature monster, string name, CreatureSkill skill, double target, Func<uint> effective)
        {
            for (var pass = 0; pass < 4; pass++)
            {
                var difference = (long)Math.Round(target) - effective();
                if (difference == 0)
                    return;

                skill.Offset += (int)difference;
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
