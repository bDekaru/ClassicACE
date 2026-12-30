using System;
using System.Collections.Generic;
using System.Linq;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// One creature type or faction: its level range and the ladder of existing weenies that stand for it at each level.
    /// Loaded from a family JSON file (snake_case names).
    /// </summary>
    public class CreatureFamily
    {
        /// <summary>
        /// Creatures stay under this level until the curve above 100 has been measured.
        /// </summary>
        public const int MaxLevel = 130;

        public const int MaxPointsPerFactor = 3;

        public static readonly string[] Archetypes = { "melee", "archer", "caster", "support_caster" };

        public string Family { get; set; }
        public int[] Levels { get; set; }
        public FamilyPoints Points { get; set; } = new();
        public Dictionary<string, FamilyStage> Stages { get; set; } = new();
        public List<LadderRung> Ladder { get; set; } = new();

        /// <summary>
        /// The rung that stands for a placed rung at a level: the placed rung itself when the level fits its range,
        /// otherwise the nearest rung of the same stage and archetype (the end rung when the level is beyond the ladder).
        /// </summary>
        public LadderRung ChooseRung(LadderRung placed, int level) => Ladder
            .Where(r => r.Stage == placed.Stage && r.Archetype == placed.Archetype)
            .MinBy(r => r.DistanceTo(level));

        /// <summary>
        /// The reasons this family can't be used; empty when it is sound. Rungs of one stage and archetype must follow
        /// each other without gap or overlap, while different stages are alternatives and may overlap.
        /// </summary>
        public List<string> Validate()
        {
            var errors = new List<string>();

            if (string.IsNullOrEmpty(Family))
                errors.Add("no family name");

            if (Levels == null || Levels.Length != 2 || Levels[0] < 1 || Levels[0] > Levels[1] || Levels[1] > MaxLevel)
                errors.Add($"levels must be [min, max] within 1-{MaxLevel}");

            var factors = Points.All;
            if (factors.Sum() != 0 || factors.Any(p => Math.Abs(p) > MaxPointsPerFactor))
                errors.Add($"points must sum to 0 with each within +-{MaxPointsPerFactor}");

            foreach (var (name, stage) in Stages)
                if (stage.Group != null && !FamilyStage.GroupSizes.ContainsKey(stage.Group))
                    errors.Add($"stage {name}: group must be one of {string.Join(", ", FamilyStage.GroupSizes.Keys)}");

            foreach (var rung in Ladder)
            {
                var label = $"{rung.Name} ({rung.Wcid})";

                if (!Stages.ContainsKey(rung.Stage ?? ""))
                    errors.Add($"{label}: unknown stage {rung.Stage}");

                if (!Archetypes.Contains(rung.Archetype))
                    errors.Add($"{label}: unknown archetype {rung.Archetype}");

                if (rung.Levels == null || rung.Levels.Length != 2 || rung.Levels[0] > rung.Levels[1])
                    errors.Add($"{label}: levels must be [min, max]");
                else if (Levels != null && Levels.Length == 2 && (rung.Levels[0] < Levels[0] || rung.Levels[1] > Levels[1]))
                    errors.Add($"{label}: levels {rung.Levels[0]}-{rung.Levels[1]} outside the family's {Levels[0]}-{Levels[1]}");
            }

            foreach (var wcid in Ladder.SelectMany(r => r.AllWcids).GroupBy(w => w).Where(g => g.Count() > 1).Select(g => g.Key))
                errors.Add($"weenie {wcid} appears twice");

            if (errors.Count > 0)
                return errors;

            foreach (var ladder in Ladder.GroupBy(r => (r.Stage, r.Archetype)))
            {
                var rungs = ladder.OrderBy(r => r.Levels[0]).ToList();

                for (var i = 1; i < rungs.Count; i++)
                    if (rungs[i].Levels[0] != rungs[i - 1].Levels[1] + 1)
                        errors.Add($"{ladder.Key.Stage}/{ladder.Key.Archetype}: {rungs[i - 1].Name} {rungs[i - 1].Levels[0]}-{rungs[i - 1].Levels[1]} and {rungs[i].Name} {rungs[i].Levels[0]}-{rungs[i].Levels[1]} leave a gap or overlap");
            }

            return errors;
        }
    }

    /// <summary>
    /// Difficulty shifts between kill time (health, defense, armor) and danger (attack, damage, speed) in steps of x1.1.
    /// </summary>
    public class FamilyPoints
    {
        /// <summary>
        /// What one point multiplies a factor by
        /// </summary>
        public const double Step = 1.1;

        public int Health { get; set; }
        public int Defense { get; set; }
        public int Armor { get; set; }
        public int Attack { get; set; }
        public int Damage { get; set; }
        public int Speed { get; set; }

        public int[] All => new[] { Health, Defense, Armor, Attack, Damage, Speed };
    }

    /// <summary>
    /// A way the family shows up (free, captive, evolved...). Stages overlap in level and are chosen by location.
    /// A group stage is group content: its creatures have several times the health of a solo creature of their level.
    /// </summary>
    public class FamilyStage
    {
        /// <summary>
        /// What each group size multiplies the health by
        /// </summary>
        public static readonly IReadOnlyDictionary<string, int> GroupSizes = new Dictionary<string, int> { ["small"] = 3, ["standard"] = 6, ["large"] = 12 };

        public List<string> Allies { get; set; } = new();
        public List<string> Foes { get; set; } = new();

        /// <summary>
        /// A key of <see cref="GroupSizes"/>, null for a solo stage
        /// </summary>
        public string Group { get; set; }

        /// <summary>
        /// Only valid on a family that passed <see cref="CreatureFamily.Validate"/>
        /// </summary>
        public int HealthFactor() => Group == null ? 1 : GroupSizes[Group];
    }

    public class LadderRung
    {
        public uint Wcid { get; set; }
        public string Name { get; set; }
        public string Stage { get; set; }
        public string Archetype { get; set; }
        public int[] Levels { get; set; }
        public RangedFallback RangedFallback { get; set; }

        /// <summary>
        /// Same-name weenies with their own emotes and loot; they take this rung's level and stats.
        /// </summary>
        public List<uint> Variants { get; set; } = new();

        public IEnumerable<uint> AllWcids => Variants.Prepend(Wcid);

        /// <summary>
        /// How far a level lies outside the rung's range; 0 inside it.
        /// </summary>
        public int DistanceTo(int level) => Math.Max(Levels[0] - level, Math.Max(level - Levels[1], 0));
    }

    /// <summary>
    /// A melee rung's chance to carry a ranged weapon as well.
    /// </summary>
    public class RangedFallback
    {
        public string Type { get; set; }
        public double Chance { get; set; }
    }
}
