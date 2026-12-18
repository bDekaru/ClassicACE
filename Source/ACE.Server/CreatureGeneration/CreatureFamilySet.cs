using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

using ACE.Common;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// The creature families read from a folder of family files, with the weenie to family and rung lookup.
    /// A family that fails a check is left out and reported, the others still load.
    /// </summary>
    public class CreatureFamilySet
    {
        private static readonly JsonSerializerOptions Options = new(ConfigManager.SerializerOptions) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

        private readonly Dictionary<uint, (CreatureFamily family, LadderRung rung)> byWcid = new();

        public List<CreatureFamily> Families { get; } = new();

        /// <summary>
        /// The family and rung a weenie belongs to, as the main weenie or as a variant of it.
        /// </summary>
        public bool TryGetRung(uint wcid, out CreatureFamily family, out LadderRung rung)
        {
            var found = byWcid.TryGetValue(wcid, out var entry);

            (family, rung) = entry;

            return found;
        }

        /// <param name="getWeenieName">The weenie's name, null when it doesn't exist; null skips the check of the ladders against the weenies</param>
        /// <param name="problems">Why each skipped file or family was left out</param>
        public static CreatureFamilySet Load(string folder, Func<uint, string> getWeenieName, out List<string> problems)
        {
            var set = new CreatureFamilySet();
            problems = new List<string>();

            if (!Directory.Exists(folder))
            {
                problems.Add($"folder {folder} does not exist");
                return set;
            }

            foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var fileName = Path.GetFileName(file);

                CreatureFamily family;
                List<string> errors;

                try
                {
                    family = JsonSerializer.Deserialize<CreatureFamily>(File.ReadAllText(file), Options);

                    if (family == null)
                        throw new JsonException("empty file");

                    errors = family.Validate();

                    foreach (var rung in family.Ladder)
                    {
                        foreach (var wcid in rung.AllWcids)
                        {
                            var name = getWeenieName?.Invoke(wcid);

                            if (getWeenieName != null && name == null)
                                errors.Add($"weenie {wcid} does not exist");
                            else if (getWeenieName != null && name != rung.Name)
                                errors.Add($"weenie {wcid} is named {name}, not {rung.Name}");

                            if (set.byWcid.TryGetValue(wcid, out var taken))
                                errors.Add($"weenie {wcid} is already in family {taken.family.Family}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Malformed content (nulls, wrong types) must cost only this file
                    problems.Add($"{fileName}: {ex.Message}");
                    continue;
                }

                if (errors.Count > 0)
                {
                    problems.AddRange(errors.Select(e => $"{fileName}: {e}"));
                    continue;
                }

                set.Families.Add(family);

                foreach (var rung in family.Ladder)
                    foreach (var wcid in rung.AllWcids)
                        set.byWcid[wcid] = (family, rung);
            }

            return set;
        }
    }
}
