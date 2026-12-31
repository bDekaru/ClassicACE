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
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// Procedural creatures (CustomDM): loads the creature families, types and factions at start.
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
        /// How each creature type fights, empty when the file failed to load: every type is plain then
        /// </summary>
        public static IReadOnlyDictionary<CreatureType, CreatureTraits> Traits { get; private set; } = new Dictionary<CreatureType, CreatureTraits>();

        /// <summary>
        /// Who helps whom, and the traits of the sub-families; empty when the file failed to load: a creature then helps its own type and its FriendType
        /// </summary>
        public static CreatureFactionSet Factions { get; private set; } = new();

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
        /// The weenies made at a level, by the weenie, the level and how much it casts. They are immutable, so creatures share them.
        /// </summary>
        private static readonly ConcurrentDictionary<(uint, int, CasterKind), Weenie> Built = new();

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
                Traits = CreatureTraits.Load(Path.Combine(DataFolder, "creature-types.json"));
            }
            catch (Exception ex)
            {
                Traits = new Dictionary<CreatureType, CreatureTraits>();
                log.LogError(ex, "Creature generation: loading the creature types failed");
            }

            try
            {
                var regions = DatabaseManager.World.GetAllLandblockDescriptions().ToLookup(l => l.MacroRegion, l => (uint)l.Landblock);
                Factions = CreatureFactionSet.Load(Path.Combine(DataFolder, "creature-factions.json"), region => regions[region]);
            }
            catch (Exception ex)
            {
                Factions = new CreatureFactionSet();
                log.LogError(ex, "Creature generation: loading the creature factions failed");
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
        /// A creature at the level of where it spawns, or null when the weenie keeps its authored stats (see <see cref="GetLevel"/>)
        /// </summary>
        /// <param name="generator">What spawns it, null for one placed directly in the landblock, which has its own guid</param>
        public static WorldObject TryCreate(uint wcid, Position location, WorldObject generator, ObjectGuid? guid = null)
        {
            var authored = DatabaseManager.World.GetCachedWeenie(wcid);
            var placement = Placement(generator == null ? null : DatabaseManager.World.GetCachedWeenie(generator.WeenieClassId));
            if (GetLevel(authored, location, placement, generator as Creature) is not { } own)
                return null;

            Families.TryGetRung(wcid, out var family, out var placed);

            var level = own;
            if (placement?.GetProperty(PropertyInt.SpawnLevelFixed) == null && authored.GetProperty(PropertyInt.SpawnLevelFixed) == null)
            {
                var spread = Math.Clamp((int)Math.Round(own * SpreadShare), 1, MaxSpread);
                level = Math.Clamp(own + ThreadSafeRandom.Next(-spread, spread), family?.Levels[0] ?? 1, family?.Levels[1] ?? CreatureFamily.MaxLevel);
            }

            // A variant keeps its own weenie (emotes, loot, look) at the level; the main weenie of a rung can give way to another rung
            var rung = family?.ChooseRung(placed, level);
            var template = wcid == placed?.Wcid ? rung.Wcid : wcid;

            var caster = CasterKindOf(authored, placement);
            var healthFactor = (placement?.GetProperty(PropertyString.SpawnGroup) ?? authored.GetProperty(PropertyString.SpawnGroup)) is { } group
                ? FamilyStage.GroupSizes.GetValueOrDefault(group, 1) : family?.Stages[rung.Stage].HealthFactor() ?? 1;

            return Create(template, level, caster, healthFactor, location, guid);
        }

        /// <summary>
        /// A creature made from a weenie at a level, with the traits it has at a location. Null without a curve or the weenie, or when making it fails, which is logged
        /// </summary>
        public static WorldObject Create(uint wcid, int level, CasterKind caster, int healthFactor, Position location, ObjectGuid? guid = null)
        {
            var curve = Curve;
            WorldObject creature = null;

            try
            {
                var weenie = curve == null ? null : Built.GetOrAdd((wcid, level, caster), key => DatabaseManager.World.GetCachedWeenie(key.Item1) is { } found ? CreatureGenerator.Build(found, curve, key.Item2, key.Item3) : null);
                if (weenie == null)
                    return null;

                creature = guid == null ? WorldObjectFactory.CreateNewWorldObject(weenie) : WorldObjectFactory.CreateWorldObject(weenie, guid.Value);
                if (creature is Creature monster)
                    CreatureGenerator.Finish(monster, curve, GetTraits(monster, location, healthFactor), healthFactor, caster);

                return creature;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Creature generation: making {Wcid} at level {Level} failed", wcid, level);
                creature?.Destroy();
                return null;
            }
        }

        /// <summary>
        /// The traits of a creature's type, with those its faction has differently
        /// </summary>
        public static CreatureTraits GetTraits(Creature creature, Position location, int healthFactor)
        {
            var type = Traits.GetValueOrDefault(creature.CreatureType ?? CreatureType.Invalid) ?? new CreatureTraits();

            return FindFaction(creature, location)?.Over(type, healthFactor == 1) ?? type;
        }

        /// <summary>
        /// The faction of a creature whose home is at a location, null when it is in none
        /// </summary>
        public static CreatureFaction FindFaction(Creature creature, Position location) => ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM || creature.CreatureType is not { } type
            ? null : Factions.Find(type, creature.WeenieClassId, creature.Name, location?.Landblock);

        /// <summary>
        /// The level that a weenie's creature gets at a location, before the random spread. Null when it keeps its authored stats: outside CustomDM,
        /// excluded, in no family while the default for those is off, or in a landblock without a level.
        /// </summary>
        /// <param name="generator">The weenie of what spawns it: one placement can have its own level properties</param>
        /// <param name="summoner">The creature that spawns it: what a generated one summons takes its level</param>
        public static int? GetLevel(Weenie weenie, Position location, Weenie generator = null, Creature summoner = null)
        {
            if (Curve == null || weenie == null || ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return null;

            if (!Families.TryGetRung(weenie.WeenieClassId, out var family, out _) && !(PropertyManager.GetBool("creature_generation_default").Item && IsHostile(weenie)))
                return null;

            var placement = Placement(generator);
            if ((placement?.GetProperty(PropertyBool.LevelGenerationExcluded) ?? weenie.GetProperty(PropertyBool.LevelGenerationExcluded)) == true)
                return null;

            if ((placement?.GetProperty(PropertyInt.SpawnLevelFixed) ?? weenie.GetProperty(PropertyInt.SpawnLevelFixed)) is { } fixedLevel)
                return Math.Clamp(fixedLevel, 1, CreatureFamily.MaxLevel);

            var (min, max) = family == null ? (1, CreatureFamily.MaxLevel) : (family.Levels[0], family.Levels[1]);

            if (summoner?.IsProcedural == true)
                return Math.Clamp(summoner.Level ?? 1, min, max);

            if (location == null || !LandblockLevels.TryGetValue(location.Landblock, out var map))
                return null;

            if ((map.Level < min || map.Level > max) && ReportedOutOfRange.TryAdd((location.Landblock, family.Family), 0))
                log.LogWarning("Creature generation: landblock {Landblock:X4} is level {Level}, outside the {Min}-{Max} of family {Family}", location.Landblock, map.Level, min, max, family.Family);

            var offset = placement?.GetProperty(PropertyInt.SpawnLevelOffsetPercent) ?? weenie.GetProperty(PropertyInt.SpawnLevelOffsetPercent) ?? 0;
            return Math.Clamp((int)Math.Round(RelativeLevel(map, weenie.GetProperty(PropertyInt.Level)) * (1 + offset / 100.0)), min, max);
        }

        /// <summary>
        /// The generator when its properties are about what it spawns: a creature's are about itself
        /// </summary>
        private static Weenie Placement(Weenie generator) => generator?.WeenieType is WeenieType.Creature or WeenieType.Cow ? null : generator;

        /// <summary>
        /// How much a weenie's creature casts: what its placement says, then the weenie, then its rung
        /// </summary>
        internal static CasterKind CasterKindOf(Weenie weenie, Weenie placement = null) => CasterKindOf(placement?.GetProperty(PropertyString.SpawnArchetype) ?? weenie.GetProperty(PropertyString.SpawnArchetype)
            ?? (Families.TryGetRung(weenie.WeenieClassId, out _, out var rung) ? rung.Archetype : null));

        /// <summary>
        /// The kind that an archetype of <see cref="CreatureFamily.Archetypes"/> stands for
        /// </summary>
        internal static CasterKind CasterKindOf(string archetype) => archetype switch { "caster" => CasterKind.War, "support_caster" => CasterKind.Support, _ => CasterKind.None };

        internal static bool IsHostile(Weenie weenie) => weenie.WeenieType is WeenieType.Creature or WeenieType.Cow
            && (PlayerKillerStatus?)weenie.GetProperty(PropertyInt.PlayerKillerStatus) is not (PlayerKillerStatus.RubberGlue or PlayerKillerStatus.Protected)
            && weenie.GetProperty(PropertyBool.NpcLooksLikeObject) != true;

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
