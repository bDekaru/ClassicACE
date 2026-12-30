using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Factories;
using ACE.Server.WorldObjects;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// Procedural creatures (CustomDM): loads the creature families at start.
    /// </summary>
    public static class CreatureGenerationManager
    {
        private static readonly ILogger log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly string DataFolder = Path.Combine(AppContext.BaseDirectory, "CreatureGeneration", "Data");

        /// <summary>
        /// The families in use, replaced whole when loaded, so readers never see a half-loaded set.
        /// </summary>
        public static CreatureFamilySet Families { get; private set; } = new();

        /// <summary>
        /// The level curve, null when it failed to load: no creature is generated then.
        /// </summary>
        public static CreatureCurve Curve { get; private set; }

        /// <summary>
        /// The difficulty level of each landblock (the high 16 bits of a cell id) and the median authored level of its spawns;
        /// a landblock that is not in it keeps its creatures as authored.
        /// </summary>
        public static IReadOnlyDictionary<uint, LandblockLevel> LandblockLevels { get; private set; } = new Dictionary<uint, LandblockLevel>();

        public readonly record struct LandblockLevel(int Level, int AuthoredMedian);

        /// <summary>
        /// How far a creature's authored level over its landblock's median moves it from the landblock's level
        /// </summary>
        private const double MinRelativeLevel = 0.8, MaxRelativeLevel = 1.25;

        /// <summary>
        /// A spawn's level varies around its landblock's: this share of it, at least 1 and at most <see cref="MaxSpread"/> levels either way
        /// </summary>
        private const double SpreadShare = 0.1;

        private const int MaxSpread = 5;

        /// <summary>
        /// The weenies made at a level, by the rung's weenie and the level. They are immutable, so creatures share them.
        /// </summary>
        private static readonly ConcurrentDictionary<(uint, int), Weenie> Built = new();

        /// <summary>
        /// The landblocks and families already reported as outside the family's levels
        /// </summary>
        private static readonly ConcurrentDictionary<(uint, string), byte> ReportedOutOfRange = new();

        /// <summary>
        /// Never throws: a file or family that fails its checks is logged and left out, so its creatures keep today's data.
        /// </summary>
        public static void Load()
        {
            try
            {
                Curve = CreatureCurve.Load(Path.Combine(DataFolder, "curve.json"));
            }
            catch (Exception ex)
            {
                Curve = null;
                log.LogError(ex, "Creature generation: loading the level curve failed");
            }

            try
            {
                var map = JsonSerializer.Deserialize<LandblockLevelFile>(File.ReadAllText(Path.Combine(DataFolder, "landblock-levels.json")), ConfigManager.SerializerOptions);
                LandblockLevels = map.Levels.Where(l => uint.TryParse(l.Key, NumberStyles.HexNumber, null, out _) && l.Value is [> 0, > 0])
                    .ToDictionary(l => uint.Parse(l.Key, NumberStyles.HexNumber), l => new LandblockLevel(l.Value[0], l.Value[1]));
            }
            catch (Exception ex)
            {
                LandblockLevels = new Dictionary<uint, LandblockLevel>();
                log.LogError(ex, "Creature generation: loading the landblock levels failed");
            }

            Built.Clear();
            ReportedOutOfRange.Clear();

            try
            {
                Families = CreatureFamilySet.Load(Path.Combine(DataFolder, "families"), wcid => DatabaseManager.World.GetCachedWeenie(wcid)?.GetProperty(PropertyString.Name), out var problems);

                foreach (var problem in problems)
                    log.LogError("Creature generation: {Problem}", problem);

                log.LogInformation("Creature generation: {Count} creature families loaded, {Skipped} problems, {Landblocks} landblock levels", Families.Families.Count, problems.Count, LandblockLevels.Count);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Creature generation: loading the creature families failed");
            }
        }

        /// <summary>
        /// A creature of the weenie's family at the level of the landblock it spawns in, or null when the weenie keeps its authored stats
        /// (outside CustomDM, in no family, in a landblock without a level, or at a level the curve does not reach).
        /// </summary>
        public static WorldObject TryCreate(uint wcid, Position location)
        {
            var curve = Curve;
            if (curve == null || ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return null;

            if (!Families.TryGetRung(wcid, out var family, out var placed) || location == null || !LandblockLevels.TryGetValue(location.Landblock, out var map))
                return null;

            var (min, max) = (family.Levels[0], family.Levels[1]);
            if ((map.Level < min || map.Level > max) && ReportedOutOfRange.TryAdd((location.Landblock, family.Family), 0))
                log.LogWarning("Creature generation: landblock {Landblock:X4} is level {Level}, outside the {Min}-{Max} of family {Family}", location.Landblock, map.Level, min, max, family.Family);

            var own = RelativeLevel(map, DatabaseManager.World.GetCachedWeenie(wcid)?.GetProperty(PropertyInt.Level));
            var spread = Math.Clamp((int)Math.Round(own * SpreadShare), 1, MaxSpread);
            var level = Math.Clamp(own + ThreadSafeRandom.Next(-spread, spread), min, max);

            // A variant keeps its own weenie (emotes, loot, look) at the level; the main weenie of a rung can give way to another rung
            var rung = family.ChooseRung(placed, level);
            var template = wcid == placed.Wcid ? rung.Wcid : wcid;

            WorldObject creature = null;

            try
            {
                var caster = placed.Archetype is "caster" or "support_caster";
                var weenie = Built.GetOrAdd((template, level), key => DatabaseManager.World.GetCachedWeenie(key.Item1) is { } found ? CreatureGenerator.Build(found, curve, key.Item2, caster) : null);
                if (weenie == null)
                    return null;

                creature = WorldObjectFactory.CreateNewWorldObject(weenie);
                if (creature is Creature monster)
                    CreatureGenerator.Finish(monster, curve, family.Points, family.Stages[rung.Stage].HealthFactor(), caster);

                return creature;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Creature generation: making {Wcid} at level {Level} failed, the creature keeps its authored stats", template, level);
                creature?.Destroy();
                return null;
            }
        }

        /// <summary>
        /// The landblock's level for a creature of an authored level: officers stay above the rest, within limits
        /// </summary>
        internal static int RelativeLevel(LandblockLevel map, int? authored) => authored == null ? map.Level
            : (int)Math.Round(map.Level * Math.Clamp((double)authored.Value / map.AuthoredMedian, MinRelativeLevel, MaxRelativeLevel));

        private class LandblockLevelFile
        {
            [JsonPropertyName("levels")]
            public Dictionary<string, int[]> Levels { get; set; } = new();
        }
    }
}
