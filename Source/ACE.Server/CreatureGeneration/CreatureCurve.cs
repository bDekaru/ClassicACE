using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using ACE.Common;
using ACE.Entity.Enum;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// What a plain creature of each level is: the stats at which it is a standard fight for the reference player of that level.
    /// Written by the balance sim (curve.json, camelCase), one row per level 1-130 (above 100, the level cap, the growth of the levels below it goes on at a slower pace).
    /// </summary>
    public class CreatureCurve
    {
        public const int MaxLevel = 130;

        private static readonly JsonSerializerOptions Options = new(ConfigManager.SerializerOptions) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public double Variance { get; set; }
        public double PowerupTime { get; set; }
        public List<CurveLevel> Levels { get; set; } = new();

        /// <summary>
        /// The row of a level, null outside the curve.
        /// </summary>
        public CurveLevel At(int level) => level >= 1 && level <= Levels.Count ? Levels[level - 1] : null;

        /// <summary>
        /// Where an authored level lies on the curve's scale: authored levels go to 240, so up to 50 they stay, 126 becomes 90 and 240 becomes 120
        /// </summary>
        public static double FromAuthored(int level) => level <= 50 ? Math.Max(1, level) : level <= 126 ? 50 + (level - 50) * 40 / 76.0 : 90 + (level - 126) * 30 / 114.0;

        /// <summary>
        /// Throws a <see cref="JsonException"/> when the file is not valid JSON, an <see cref="InvalidDataException"/> when it fails <see cref="Validate"/>.
        /// </summary>
        public static CreatureCurve Load(string path)
        {
            var curve = JsonSerializer.Deserialize<CreatureCurve>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("empty file");

            var errors = curve.Validate();
            if (errors.Count > 0)
                throw new InvalidDataException(string.Join("; ", errors));

            return curve;
        }

        /// <summary>
        /// The reasons this curve can't be used; empty when it is sound.
        /// </summary>
        public List<string> Validate()
        {
            var errors = new List<string>();

            if (Variance <= 0 || Variance > 1)
                errors.Add("variance must be within (0, 1]");

            if (PowerupTime <= 0)
                errors.Add("powerupTime must be positive");

            if (Levels == null || Levels.Count != MaxLevel || Levels.Select((l, i) => l?.Level == i + 1).Contains(false))
                errors.Add($"levels must be the rows 1-{MaxLevel} in order");
            else
                errors.AddRange(Levels.Where(l => !l.IsSound).Select(l => $"level {l.Level} has a missing or non-positive value"));

            return errors;
        }
    }

    public class CurveLevel
    {
        public int Level { get; set; }
        public double Health { get; set; }
        public double Attack { get; set; }
        public double MeleeDefense { get; set; }
        public double MissileDefense { get; set; }
        public double MagicDefense { get; set; }
        public double Armor { get; set; }

        /// <summary>
        /// In place of <see cref="Attack"/> for a creature that shoots: players evade a missile with another skill than a swing
        /// </summary>
        public double ArcherAttack { get; set; }

        /// <summary>
        /// The missile defense of the reference players that <see cref="ArcherAttack"/> was measured against
        /// </summary>
        public double RefDefenseMissile { get; set; }

        /// <summary>
        /// The magic skill whose spells get past the reference players' magic defense about 25% of the time, or what the attributes give when that is more
        /// </summary>
        public double CasterAttack { get; set; }

        /// <summary>
        /// Damage per hit after the attribute modifier
        /// </summary>
        public double Damage { get; set; }

        /// <summary>
        /// The seconds per strike of the yardstick that <see cref="Damage"/> was measured with (its swing animation plus the powerup time, over
        /// the strikes of a swing): a creature whose strikes take longer hits harder, so that its damage per second is the curve's
        /// </summary>
        public double Cycle { get; set; }

        /// <summary>
        /// What <see cref="Damage"/> is for a war spell: the mean damage that lands, before the player's resistance, for a cast every <see cref="Cycle"/> seconds
        /// </summary>
        public double SpellDamage { get; set; }
        public double Stamina { get; set; }

        /// <summary>
        /// What stops a player's Assess Creature from finding a vulnerability
        /// </summary>
        public double Deception { get; set; }
        public CurveAttributes Attributes { get; set; }

        /// <summary>
        /// How much a hit of each damage type (by name) does to the reference players, as a share of a Bludgeon hit's: their armor protects
        /// differently against each. A type that is not listed counts as 1.
        /// </summary>
        public Dictionary<string, double> TypeFactors { get; set; } = new();

        /// <summary>
        /// The factor of a part's or weapon's damage type; a type with several flags (one is rolled for each hit) has the mean of theirs
        /// </summary>
        public double FactorOf(DamageType type)
        {
            var flags = PhysicalAndElemental.Where(flag => (type & flag) != 0).ToList();
            return flags.Count == 0 ? 1 : flags.Average(flag => TypeFactors.TryGetValue(flag.ToString(), out var factor) ? factor : 1);
        }

        private static readonly DamageType[] PhysicalAndElemental =
        {
            DamageType.Slash, DamageType.Pierce, DamageType.Bludgeon, DamageType.Fire, DamageType.Cold, DamageType.Acid, DamageType.Electric,
        };

        /// <summary>
        /// A shallow copy: the attributes and type factors are shared with the original, so a copy must not change them
        /// </summary>
        public CurveLevel Clone() => (CurveLevel)MemberwiseClone();

        public bool IsSound => Health > 0 && Attack > 0 && MeleeDefense > 0 && MissileDefense > 0 && MagicDefense > 0 && Armor > 0 && ArcherAttack > 0 && RefDefenseMissile > 0 && CasterAttack > 0 && SpellDamage > 0 && Damage > 0 && Cycle > 0 && Stamina > 0 && Deception > 0
            && Attributes != null && Attributes.Strength > 0 && Attributes.Endurance > 0 && Attributes.Coordination > 0 && Attributes.Focus > 0 && Attributes.Self > 0 && Attributes.Quickness > 0
            && TypeFactors != null && TypeFactors.Values.All(f => f > 0 && double.IsFinite(f));
    }

    /// <summary>
    /// The attributes of the plain creature: its skills count them, so they stay below what the skills are aimed at.
    /// </summary>
    public class CurveAttributes
    {
        public uint Strength { get; set; }
        public uint Endurance { get; set; }
        public uint Coordination { get; set; }
        public uint Focus { get; set; }
        public uint Self { get; set; }
        public uint Quickness { get; set; }
    }
}
