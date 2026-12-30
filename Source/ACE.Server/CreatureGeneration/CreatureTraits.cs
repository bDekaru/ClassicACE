using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.WorldObjects;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// How a creature type fights, at the same difficulty as the curve's plain creature: a kill costs the player as much health, and pays for the time it takes.
    /// Loaded from creature-types.json (camelCase), a row per creature type; a type without one is plain.
    /// </summary>
    public class CreatureTraits
    {
        public const double MinToughness = 0.7, MaxToughness = 1.5, MinSpeed = 0.7, MaxSpeed = 1.3;

        private static readonly JsonSerializerOptions Options = new(ConfigManager.SerializerOptions) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

        /// <summary>
        /// The defense styles: how often a player's swings, shots and spells hit (the plain creature is hit 80% of the time), and what the armor and
        /// the health are multiplied by. An armored creature's fight against weapons is as long as a plain one's; spells don't meet the armor.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, DefenseStyle> DefenseStyles = new Dictionary<string, DefenseStyle>
        {
            ["plain"] = new(PlainHit, PlainHit, PlainHit, 1, 1),
            ["evasive"] = new(0.65, 0.65, 0.65, 1, 0.81),
            ["armored"] = new(PlainHit, PlainHit, PlainHit, 2.2, 0.8),
            ["warded"] = new(PlainHit, PlainHit, 0.6, 1, 1),
            ["elusive"] = new(0.65, PlainHit, 0.65, 1, 0.9),
        };

        /// <summary>
        /// The wind-up between attacks, over the curve's
        /// </summary>
        public static readonly IReadOnlyDictionary<string, double> Tempos = new Dictionary<string, double> { ["fast"] = 0.5, ["normal"] = 1, ["slow"] = 1.75 };

        private const double PlainHit = 0.8;

        internal static string Limits => $"needs a toughness of {MinToughness}-{MaxToughness}, a defense of {string.Join("/", DefenseStyles.Keys)}, a tempo of {string.Join("/", Tempos.Keys)} and a speed of {MinSpeed}-{MaxSpeed}";

        /// <summary>
        /// The length of the fight over the plain creature's
        /// </summary>
        public double Toughness { get; set; } = 1;

        /// <summary>
        /// A key of <see cref="DefenseStyles"/>
        /// </summary>
        public string Defense { get; set; } = "plain";

        /// <summary>
        /// A key of <see cref="Tempos"/>
        /// </summary>
        public string Tempo { get; set; } = "normal";

        /// <summary>
        /// The run speed over the weenie's own at its level
        /// </summary>
        public double Speed { get; set; } = 1;

        /// <summary>
        /// Why the type has these traits, for whoever edits the file
        /// </summary>
        public string Note { get; set; }

        /// <summary>
        /// Throws a <see cref="JsonException"/> when the file is not valid JSON or names an unknown creature type, an <see cref="InvalidDataException"/> when a row has a bad value.
        /// </summary>
        public static Dictionary<CreatureType, CreatureTraits> Load(string path)
        {
            var types = JsonSerializer.Deserialize<Dictionary<CreatureType, CreatureTraits>>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("empty file");

            var errors = types.Where(t => t.Value?.IsSound != true).Select(t => $"{t.Key} {Limits}").ToList();
            if (errors.Count > 0)
                throw new InvalidDataException(string.Join("; ", errors));

            return types;
        }

        public bool IsSound => Toughness is >= MinToughness and <= MaxToughness && DefenseStyles.ContainsKey(Defense ?? "") && Tempos.ContainsKey(Tempo ?? "") && Speed is >= MinSpeed and <= MaxSpeed;

        /// <summary>
        /// The curve's creature with these traits. A longer fight is a softer one by as much. The tempo changes the wind-up only: the damage of a strike follows it.
        /// </summary>
        public CurveLevel Apply(CurveLevel row)
        {
            var style = DefenseStyles[Defense];
            var scaled = row.Clone();
            scaled.Health *= Toughness * style.Health;
            scaled.Armor *= style.Armor;
            scaled.Damage /= Toughness;
            scaled.SpellDamage /= Toughness;
            scaled.MeleeDefense += DefenseShift(style.MeleeHit);
            scaled.MissileDefense += DefenseShift(style.MissileHit);
            scaled.MagicDefense += DefenseShift(style.MagicHit);

            return scaled;
        }

        /// <summary>
        /// The skill points that take the player's hit chance from the plain creature's to another: the odds of the roll are exp(factor x skill gap)
        /// </summary>
        private static double DefenseShift(double hit) => Math.Log(PlainHit / (1 - PlainHit) * (1 - hit) / hit) / SkillCheck.CustomDMPlayerAttackFactor;
    }

    public record DefenseStyle(double MeleeHit, double MissileHit, double MagicHit, double Armor, double Health);
}
