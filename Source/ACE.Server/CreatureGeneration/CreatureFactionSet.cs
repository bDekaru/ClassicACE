using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

using ACE.Common;
using ACE.Entity.Enum;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// The creature factions of creature-factions.json, looked up by a creature's type, weenie, name and home.
    /// </summary>
    public class CreatureFactionSet
    {
        private static readonly JsonSerializerOptions Options = new(ConfigManager.SerializerOptions) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

        private readonly Dictionary<(CreatureType, string), CreatureFaction> byName = new();
        private readonly Dictionary<(CreatureType, uint), CreatureFaction> byLandblock = new();
        private readonly Dictionary<uint, CreatureFaction> byWcid = new();
        private readonly Dictionary<CreatureType, CreatureFaction> wholeTypes = new();

        /// <summary>
        /// The faction of a creature: its home's first, then its own. Null when it is in none.
        /// </summary>
        public CreatureFaction Find(CreatureType type, uint wcid, string name, uint? landblock)
        {
            if (landblock != null && byLandblock.TryGetValue((type, landblock.Value), out var faction) || byWcid.TryGetValue(wcid, out faction) || byName.TryGetValue((type, name ?? ""), out faction))
                return faction;

            return wholeTypes.GetValueOrDefault(type);
        }

        /// <summary>
        /// Throws a <see cref="JsonException"/> when the file is not valid JSON or names an unknown creature type, an <see cref="InvalidDataException"/> when an entry is wrong.
        /// </summary>
        /// <param name="getLandblocks">The landblocks of a region; null leaves the regions out</param>
        public static CreatureFactionSet Load(string path, Func<string, IEnumerable<uint>> getLandblocks)
        {
            var file = JsonSerializer.Deserialize<FactionFile>(File.ReadAllText(path), Options);
            if (file?.Types == null || file.Allegiances == null || file.Types.Values.Any(t => t == null || t.Contains(null)))
                throw new InvalidDataException("empty file or entry");

            var set = new CreatureFactionSet();
            var errors = new List<string>();

            foreach (var (type, entries) in file.Types)
                foreach (var faction in entries)
                    faction.Type = type;

            var all = file.Types.Values.SelectMany(t => t).ToList();
            var known = all.Select(f => f.ToString()).Concat(file.Types.Keys.Select(t => t.ToString())).ToHashSet();

            foreach (var faction in all)
            {
                if (faction.Allegiance != null && !file.Allegiances.ContainsKey(faction.Allegiance))
                    errors.Add($"{faction}: unknown allegiance {faction.Allegiance}");

                errors.AddRange(faction.Allies.Concat(faction.Foes).Where(n => !known.Contains(n)).Select(n => $"{faction}: unknown {n}"));

                if (!faction.Over(new CreatureTraits(), true).IsSound)
                    errors.Add($"{faction} {CreatureTraits.Limits}");

                if (faction.Family == null ? file.Types[faction.Type].Count > 1 || !set.wholeTypes.TryAdd(faction.Type, faction) : faction.Names.Count + faction.Wcids.Count == 0)
                    errors.Add($"{faction}: a type is either one entry without a family, or families with names or wcids");

                errors.AddRange(faction.Names.Where(n => !set.byName.TryAdd((faction.Type, n), faction)).Select(n => $"{faction}: {n} is listed twice"));
                errors.AddRange(faction.Wcids.Where(w => !set.byWcid.TryAdd(w, faction)).Select(w => $"{faction}: {w} is listed twice"));

                foreach (var landblock in faction.Landblocks)
                    if (!uint.TryParse(landblock, NumberStyles.HexNumber, null, out var id) || !set.byLandblock.TryAdd((faction.Type, id), faction))
                        errors.Add($"{faction}: landblock {landblock} is no number or listed twice");
            }

            foreach (var faction in all.Where(f => f.Region != null && getLandblocks != null))
            {
                var landblocks = getLandblocks(faction.Region).ToList();
                if (landblocks.Count == 0)
                    errors.Add($"{faction}: unknown region {faction.Region}");

                foreach (var landblock in landblocks)
                    set.byLandblock.TryAdd((faction.Type, landblock), faction);
            }

            if (errors.Count > 0)
                throw new InvalidDataException(string.Join("; ", errors));

            foreach (var faction in all)
            {
                faction.Helps.UnionWith(all.Where(faction.IsAllyOf));
                faction.Opposes.UnionWith(all.Where(faction.IsFoeOf));
            }

            return set;
        }

        private class FactionFile
        {
            /// <summary>
            /// The powers, with who they are
            /// </summary>
            public Dictionary<string, string> Allegiances { get; set; }

            public Dictionary<CreatureType, List<CreatureFaction>> Types { get; set; }
        }
    }
}
