using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using Microsoft.Extensions.Logging;

using ACE.Common.Extensions;
using ACE.Common.Logging;
using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;

using Biota = ACE.Database.Models.Shard.Biota;
using LandblockInstance = ACE.Database.Models.World.LandblockInstance;

namespace ACE.Server.Factories
{
    public static class WorldObjectFactory
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public static WorldObject CreateWorldObject(Weenie weenie, ObjectGuid guid)
        {
            if (weenie == null)
                return null;

            var objWeenieType = weenie.WeenieType;

            switch (objWeenieType)
            {
                case WeenieType.Undef:
                    log.LogWarning("CreateWorldObject: {Name} (0x{Guid}:{WeenieClassId}) - WeenieType is Undef, Object cannot be created.", weenie.GetName(), guid, weenie.WeenieClassId);
                    return null;
                case WeenieType.LifeStone:
                    return new Lifestone(weenie, guid);
                case WeenieType.Door:
                    return new Door(weenie, guid);
                case WeenieType.Portal:
                    return new Portal(weenie, guid);
                case WeenieType.Book:
                    return new Book(weenie, guid);
                case WeenieType.PKModifier:
                    return new PKModifier(weenie, guid);
                case WeenieType.Cow:
                    return new Cow(weenie, guid);
                case WeenieType.Creature:
                    return new Creature(weenie, guid);
                case WeenieType.Container:
                    return new Container(weenie, guid);
                case WeenieType.Scroll:
                    return new Scroll(weenie, guid);
                case WeenieType.Vendor:
                    return new Vendor(weenie, guid);
                case WeenieType.Coin:
                    return new Coin(weenie, guid);
                case WeenieType.Key:
                    return new Key(weenie, guid);
                case WeenieType.Food:
                    return new Food(weenie, guid);
                case WeenieType.Gem:
                    return new Gem(weenie, guid);
                case WeenieType.Game:
                    return new Game(weenie, guid);
                case WeenieType.GamePiece:
                    return new GamePiece(weenie, guid);
                case WeenieType.AllegianceBindstone:
                    return new Bindstone(weenie, guid);
                case WeenieType.Clothing:
                    return new Clothing(weenie, guid);
                case WeenieType.MeleeWeapon:
                    return new MeleeWeapon(weenie, guid);
                case WeenieType.MissileLauncher:
                    return new MissileLauncher(weenie, guid);
                case WeenieType.Ammunition:
                    return new Ammunition(weenie, guid);
                case WeenieType.Missile:
                    return new Missile(weenie, guid);
                case WeenieType.Corpse:
                    return new Corpse(weenie, guid);
                case WeenieType.Chest:
                    return new Chest(weenie, guid);
                case WeenieType.Stackable:
                    return new Stackable(weenie, guid);
                case WeenieType.SpellComponent:
                    return new SpellComponent(weenie, guid);
                case WeenieType.Switch:
                    return new Switch(weenie, guid);
                case WeenieType.AdvocateFane:
                    return new AdvocateFane(weenie, guid);
                case WeenieType.AdvocateItem:
                    return new AdvocateItem(weenie, guid);
                case WeenieType.Healer:
                    return new Healer(weenie, guid);
                case WeenieType.Lockpick:
                    return new Lockpick(weenie, guid);
                case WeenieType.Caster:
                    return new Caster(weenie, guid);
                case WeenieType.ProjectileSpell:
                    return new SpellProjectile(weenie, guid);
                case WeenieType.HotSpot:
                    return new Hotspot(weenie, guid);
                case WeenieType.ManaStone:
                    return new ManaStone(weenie, guid);
                case WeenieType.House:
                    return new House(weenie, guid);
                case WeenieType.SlumLord:
                    return new SlumLord(weenie, guid);
                case WeenieType.Storage:
                    return new Storage(weenie, guid);
                case WeenieType.Hook:
                    return new Hook(weenie, guid);
                case WeenieType.Hooker:
                    return new Hooker(weenie, guid);
                case WeenieType.HousePortal:
                    return new HousePortal(weenie, guid);
                case WeenieType.SkillAlterationDevice:
                    return new SkillAlterationDevice(weenie, guid);
                case WeenieType.PressurePlate:
                    return new PressurePlate(weenie, guid);
                case WeenieType.PetDevice:
                    return new PetDevice(weenie, guid);
                case WeenieType.Pet:
                    return new Pet(weenie, guid);
                case WeenieType.CombatPet:
                    return new CombatPet(weenie, guid);
                case WeenieType.Allegiance:
                    return new Allegiance(weenie, guid);
                case WeenieType.AugmentationDevice:
                    return new AugmentationDevice(weenie, guid);
                case WeenieType.AttributeTransferDevice:
                    return new AttributeTransferDevice(weenie, guid);
                case WeenieType.CraftTool:
                    return new CraftTool(weenie, guid);
                case WeenieType.LightSource:
                    return new LightSource(weenie, guid);
                case WeenieType.SpellConduit:
                    return new SpellConduit(weenie, guid);
                case WeenieType.SpellTransferScroll:
                    return new SpellTransferScroll(weenie, guid);
                case WeenieType.TreasureMap:
                    return new TreasureMap(weenie, guid);
                default:
                    return new GenericObject(weenie, guid);
            }
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// Any properties tagged as Ephemeral will be removed from the biota.
        /// </summary>
        public static WorldObject CreateWorldObject(ACE.Entity.Models.Biota biota)
        {
            switch (biota.WeenieType)
            {
                case WeenieType.Undef:
                    return null;
                case WeenieType.LifeStone:
                    return new Lifestone(biota);
                case WeenieType.Door:
                    return new Door(biota);
                case WeenieType.Portal:
                    return new Portal(biota);
                case WeenieType.Book:
                    return new Book(biota);
                case WeenieType.PKModifier:
                    return new PKModifier(biota);
                case WeenieType.Cow:
                    return new Cow(biota);
                case WeenieType.Creature:
                    return new Creature(biota);
                case WeenieType.Container:
                    return new Container(biota);
                case WeenieType.Scroll:
                    return new Scroll(biota);
                case WeenieType.Vendor:
                    return new Vendor(biota);
                case WeenieType.Coin:
                    return new Coin(biota);
                case WeenieType.Key:
                    return new Key(biota);
                case WeenieType.Food:
                    return new Food(biota);
                case WeenieType.Gem:
                    return new Gem(biota);
                case WeenieType.Game:
                    return new Game(biota);
                case WeenieType.GamePiece:
                    return new GamePiece(biota);
                case WeenieType.AllegianceBindstone:
                    return new Bindstone(biota);
                case WeenieType.Clothing:
                    return new Clothing(biota);
                case WeenieType.MeleeWeapon:
                    return new MeleeWeapon(biota);
                case WeenieType.MissileLauncher:
                    return new MissileLauncher(biota);
                case WeenieType.Ammunition:
                    return new Ammunition(biota);
                case WeenieType.Missile:
                    return new Missile(biota);
                case WeenieType.Corpse:
                    return new Corpse(biota);
                case WeenieType.Chest:
                    return new Chest(biota);
                case WeenieType.Stackable:
                    return new Stackable(biota);
                case WeenieType.SpellComponent:
                    return new SpellComponent(biota);
                case WeenieType.Switch:
                    return new Switch(biota);
                case WeenieType.AdvocateFane:
                    return new AdvocateFane(biota);
                case WeenieType.AdvocateItem:
                    return new AdvocateItem(biota);
                case WeenieType.Healer:
                    return new Healer(biota);
                case WeenieType.Lockpick:
                    return new Lockpick(biota);
                case WeenieType.Caster:
                    return new Caster(biota);
                case WeenieType.HotSpot:
                    return new Hotspot(biota);
                case WeenieType.ManaStone:
                    return new ManaStone(biota);
                case WeenieType.House:
                    return new House(biota);
                case WeenieType.SlumLord:
                    return new SlumLord(biota);
                case WeenieType.Storage:
                    return new Storage(biota);
                case WeenieType.Hook:
                    return new Hook(biota);
                case WeenieType.Hooker:
                    return new Hooker(biota);
                case WeenieType.HousePortal:
                    return new HousePortal(biota);
                case WeenieType.SkillAlterationDevice:
                    return new SkillAlterationDevice(biota);
                case WeenieType.PressurePlate:
                    return new PressurePlate(biota);
                case WeenieType.PetDevice:
                    return new PetDevice(biota);
                case WeenieType.Pet:
                    return new Pet(biota);
                case WeenieType.CombatPet:
                    return new CombatPet(biota);
                case WeenieType.Allegiance:
                    return new Allegiance(biota);
                case WeenieType.AugmentationDevice:
                    return new AugmentationDevice(biota);
                case WeenieType.AttributeTransferDevice:
                    return new AttributeTransferDevice(biota);
                case WeenieType.CraftTool:
                    return new CraftTool(biota);
                case WeenieType.LightSource:
                    return new LightSource(biota);
                case WeenieType.SpellConduit:
                    return new SpellConduit(biota);
                case WeenieType.SpellTransferScroll:
                    return new SpellTransferScroll(biota);
                case WeenieType.TreasureMap:
                    return new TreasureMap(biota);
                default:
                    return new GenericObject(biota);
            }
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// Any properties tagged as Ephemeral will be removed from the biota.
        /// </summary>
        public static WorldObject CreateWorldObject(Biota databaseBiota)
        {
            var biota = ACE.Database.Adapter.BiotaConverter.ConvertToEntityBiota(databaseBiota);

            return CreateWorldObject(biota);
        }

        /// <summary>
        /// Identifies orphaned partial biotas in a landblock and pairs any unambiguous 1-to-1 WCID matches with unmatched instances.
        /// </summary>
        internal static (Dictionary<uint, Biota> RematchedByGuid, List<Biota> OrphanedPartialBiotas) ResolvePartialBiotas(List<LandblockInstance> sourceObjects, List<Biota> biotas)
        {
            var rematchedByGuid = new Dictionary<uint, Biota>();
            var orphanedPartialBiotas = new List<Biota>();

            var partialBiotas = biotas.Where(b => b.IsPartialCollection).ToList();
            if (partialBiotas.Count == 0)
                return (rematchedByGuid, orphanedPartialBiotas);

            var instancesByGuid = new Dictionary<uint, LandblockInstance>(sourceObjects.Count);
            foreach (var instance in sourceObjects)
                instancesByGuid[instance.Guid] = instance;

            var exactMatchedGuids = new HashSet<uint>();

            foreach (var biota in partialBiotas)
            {
                if (instancesByGuid.TryGetValue(biota.Id, out var instance))
                {
                    // Link children are not spawned by CreateNewWorldObjects; leave their biotas alone.
                    if (instance.IsLinkChild)
                        continue;

                    if (instance.WeenieClassId == biota.WeenieClassId)
                    {
                        exactMatchedGuids.Add(biota.Id);
                        continue;
                    }
                }

                orphanedPartialBiotas.Add(biota);
            }

            if (orphanedPartialBiotas.Count == 0)
                return (rematchedByGuid, orphanedPartialBiotas);

            var fullBiotaGuids = new HashSet<uint>(biotas.Where(b => !b.IsPartialCollection).Select(b => b.Id));
            var unmatchedInstancesByWcid = new Dictionary<uint, List<LandblockInstance>>();
            foreach (var instance in sourceObjects)
            {
                if (instance.IsLinkChild || fullBiotaGuids.Contains(instance.Guid) || exactMatchedGuids.Contains(instance.Guid))
                    continue;

                if (!unmatchedInstancesByWcid.TryGetValue(instance.WeenieClassId, out var list))
                {
                    list = new List<LandblockInstance>();
                    unmatchedInstancesByWcid[instance.WeenieClassId] = list;
                }
                list.Add(instance);
            }

            foreach (var group in orphanedPartialBiotas.GroupBy(b => b.WeenieClassId))
            {
                // biotas kept from earlier loads don't make a newly orphaned one ambiguous
                var matches = group.Where(b => b.GetProperty(PropertyFloat.OrphanedSinceTimestamp) == null).ToList();
                if (matches.Count == 0)
                    matches = group.ToList();

                if (matches.Count != 1)
                    continue;

                if (unmatchedInstancesByWcid.TryGetValue(group.Key, out var candidates) && candidates.Count == 1)
                    rematchedByGuid[candidates[0].Guid] = matches[0];
            }

            return (rematchedByGuid, orphanedPartialBiotas);
        }

        // orphaned partial biotas are kept this long, in case the world database was wrong or only temporarily changed
        private const double OrphanedBiotaRetentionSeconds = 30 * 24 * 60 * 60;

        /// <summary>
        /// Copies a partial biota, stamped with the time it was found orphaned, for saving.
        /// </summary>
        internal static ACE.Entity.Models.Biota StampOrphanedPartialBiota(Biota databaseBiota, double orphanedSince)
        {
            var biota = ACE.Database.Adapter.BiotaConverter.ConvertToEntityBiota(databaseBiota);

            biota.PropertiesFloat ??= new Dictionary<PropertyFloat, double>();
            biota.PropertiesFloat[PropertyFloat.OrphanedSinceTimestamp] = orphanedSince;

            // a partial save only keeps the listed properties, so every one the biota has is listed
            biota.PartialPersitanceFilter =
            [
                .. biota.PropertiesBool?.Keys.Select(k => new PartialPersistanceEntry(k)) ?? [],
                .. biota.PropertiesDID?.Keys.Select(k => new PartialPersistanceEntry(k)) ?? [],
                .. biota.PropertiesFloat.Keys.Select(k => new PartialPersistanceEntry(k)),
                .. biota.PropertiesIID?.Keys.Select(k => new PartialPersistanceEntry(k)) ?? [],
                .. biota.PropertiesInt?.Keys.Select(k => new PartialPersistanceEntry(k)) ?? [],
                .. biota.PropertiesInt64?.Keys.Select(k => new PartialPersistanceEntry(k)) ?? [],
                .. biota.PropertiesString?.Keys.Select(k => new PartialPersistanceEntry(k)) ?? [],
            ];

            return biota;
        }

        private static void QuarantinePartialBiota(Biota biota)
        {
            var now = Common.Time.GetUnixTime();
            var orphanedSince = biota.GetProperty(PropertyFloat.OrphanedSinceTimestamp);

            if (orphanedSince == null)
            {
                log.LogWarning("CreateNewWorldObjects: Keeping orphaned partial biota 0x{Guid:X8} (WCID {WeenieClassId}) - no unambiguous matching instance in landblock.", biota.Id, biota.WeenieClassId);
                DatabaseManager.Shard?.SaveBiota(StampOrphanedPartialBiota(biota, now), new ReaderWriterLockSlim(), null);
            }
            else if (now - orphanedSince >= OrphanedBiotaRetentionSeconds)
            {
                log.LogWarning("CreateNewWorldObjects: Discarding partial biota 0x{Guid:X8} (WCID {WeenieClassId}), orphaned since {Since}.", biota.Id, biota.WeenieClassId, Common.Time.GetDateTimeFromTimestamp(orphanedSince.Value));
                DatabaseManager.Shard?.RemoveBiota(biota.Id, null);
            }
        }

        /// <summary>
        /// This will create a list of WorldObjects, all with new GUIDs and for every position provided.
        /// </summary>
        public static List<WorldObject> CreateNewWorldObjects(List<LandblockInstance> sourceObjects, List<Biota> biotas, uint? restrict_wcid = null, uint? restrict_guid = null)
        {
            var results = new List<WorldObject>();

            Dictionary<uint, Biota> rematchedPartialBiotas = null;
            if (restrict_wcid == null && restrict_guid == null)
            {
                List<Biota> orphanedPartialBiotas;
                (rematchedPartialBiotas, orphanedPartialBiotas) = ResolvePartialBiotas(sourceObjects, biotas);

                // a biota is only moved to an instance that can still take it, otherwise it is kept
                foreach (var (guid, biota) in rematchedPartialBiotas)
                {
                    if (DatabaseManager.World.GetCachedWeenie(biota.WeenieClassId)?.WeenieType != (WeenieType)biota.WeenieType)
                        rematchedPartialBiotas.Remove(guid);
                }

                // Enqueue all removals of rematched biotas before any rematched saves so FIFO execution handles GUID swaps and shifts cleanly.
                var rematchedOldIds = new HashSet<uint>(rematchedPartialBiotas.Values.Select(b => b.Id));
                foreach (var orphan in orphanedPartialBiotas)
                {
                    if (rematchedOldIds.Contains(orphan.Id))
                        DatabaseManager.Shard?.RemoveBiota(orphan.Id, null);
                    else
                        QuarantinePartialBiota(orphan);
                }
            }

            // spawn direct landblock objects
            foreach (var instance in sourceObjects.Where(x => x.IsLinkChild == false))
            {
                var weenie = DatabaseManager.World.GetCachedWeenie(instance.WeenieClassId);

                if (weenie == null)
                {
                    log.LogWarning("CreateNewWorldObjects: Database does not contain weenie {WeenieClassId} for instance 0x{Guid:X8} at {ToLOCString}", instance.WeenieClassId, instance.Guid, new Position(instance.ObjCellId, instance.OriginX, instance.OriginY, instance.OriginZ, instance.AnglesX, instance.AnglesY, instance.AnglesZ, instance.AnglesW).ToLOCString());
                    continue;
                }

                if (restrict_wcid != null && restrict_wcid.Value != instance.WeenieClassId)
                    continue;

                if (restrict_guid != null && restrict_guid.Value != instance.Guid)
                    continue;

                var guid = new ObjectGuid(instance.Guid);

                WorldObject worldObject;

                var biota = biotas.FirstOrDefault(b => b.Id == instance.Guid);
                var isRematchedPartial = false;

                if (biota != null && biota.IsPartialCollection && biota.WeenieClassId != instance.WeenieClassId)
                {
                    if (rematchedPartialBiotas == null)
                        log.LogWarning("CreateNewWorldObjects: Partial biota 0x{Guid:X8} has WCID {BiotaWcid}, expected {InstanceWcid}; ignoring partial properties.", biota.Id, biota.WeenieClassId, instance.WeenieClassId);

                    biota = null;
                }

                if (biota == null && rematchedPartialBiotas != null && rematchedPartialBiotas.TryGetValue(instance.Guid, out biota))
                    isRematchedPartial = true;

                if (biota == null)
                {
                    var location = new Position(instance.ObjCellId, instance.OriginX, instance.OriginY, instance.OriginZ, instance.AnglesX, instance.AnglesY, instance.AnglesZ, instance.AnglesW);
                    worldObject = CreatureGeneration.CreatureGenerationManager.TryCreate(weenie.WeenieClassId, location, null, guid) ?? CreateWorldObject(weenie, guid);

                    worldObject.Location = location;
                }
                else
                {
                    if (biota.IsPartialCollection)
                    {
                        worldObject = CreateWorldObject(weenie, guid);
                        worldObject.Location = new Position(instance.ObjCellId, instance.OriginX, instance.OriginY, instance.OriginZ, instance.AnglesX, instance.AnglesY, instance.AnglesZ, instance.AnglesW);

                        if (worldObject.Biota.IsPartiallyPersistant)
                        {
                            if (biota.BiotaPropertiesBool != null)
                            {
                                foreach (var value in biota.BiotaPropertiesBool)
                                    worldObject.SetProperty((ACE.Entity.Enum.Properties.PropertyBool)value.Type, value.Value);
                            }
                            if (biota.BiotaPropertiesDID != null)
                            {
                                foreach (var value in biota.BiotaPropertiesDID)
                                    worldObject.SetProperty((ACE.Entity.Enum.Properties.PropertyDataId)value.Type, value.Value);
                            }
                            if (biota.BiotaPropertiesFloat != null)
                            {
                                foreach (var value in biota.BiotaPropertiesFloat)
                                    worldObject.SetProperty((ACE.Entity.Enum.Properties.PropertyFloat)value.Type, value.Value);
                            }
                            if (biota.BiotaPropertiesIID != null)
                            {
                                foreach (var value in biota.BiotaPropertiesIID)
                                    worldObject.SetProperty((ACE.Entity.Enum.Properties.PropertyInstanceId)value.Type, value.Value);
                            }
                            if (biota.BiotaPropertiesInt != null)
                            {
                                foreach (var value in biota.BiotaPropertiesInt)
                                    worldObject.SetProperty((ACE.Entity.Enum.Properties.PropertyInt)value.Type, value.Value);
                            }
                            if (biota.BiotaPropertiesInt64 != null)
                            {
                                foreach (var value in biota.BiotaPropertiesInt64)
                                    worldObject.SetProperty((ACE.Entity.Enum.Properties.PropertyInt64)value.Type, value.Value);
                            }
                            if (biota.BiotaPropertiesString != null)
                            {
                                foreach (var value in biota.BiotaPropertiesString)
                                    worldObject.SetProperty((ACE.Entity.Enum.Properties.PropertyString)value.Type, value.Value);
                            }
                            // Todo: Add partial collection support for the following properties if we ever need them:
                            // PropertiesPosition
                            // PropertiesSpellBook
                            // PropertiesAnimPart
                            // PropertiesPalette
                            // PropertiesTextureMap
                            // PropertiesCreateList
                            // PropertiesEmote
                            // PropertiesEventFilter
                            // PropertiesGenerator
                            // PropertiesAttribute
                            // PropertiesAttribute2nd
                            // PropertiesBodyPart
                            // PropertiesSkill
                            // PropertiesBook
                            // PropertiesBookPageData
                            // PropertiesAllegiance
                            // PropertiesEnchantmentRegistry
                            // HousePermissions

                            if (isRematchedPartial)
                                log.LogInformation("CreateNewWorldObjects: Rematched partial biota 0x{OldGuid:X8} -> 0x{NewGuid:X8} for {Name} (WCID {WeenieClassId}).", biota.Id, instance.Guid, worldObject.Name, instance.WeenieClassId);

                            // the save also drops the orphaned stamp of a biota that matches again
                            if (isRematchedPartial || biota.GetProperty(PropertyFloat.OrphanedSinceTimestamp) != null)
                                worldObject.SaveBiotaToDatabase();
                        }
                        else
                        {
                            log.LogWarning("CreateNewWorldObjects: Ignoring partial biota 0x{Guid:X8} (WCID {WeenieClassId}) because {Name} is no longer partially persisted.", biota.Id, biota.WeenieClassId, worldObject.Name);
                            if (rematchedPartialBiotas != null)
                                QuarantinePartialBiota(biota);
                        }
                    }
                    else
                    {
                        worldObject = CreateWorldObject(biota);
                    }

                    if (worldObject.Location == null)
                    {
                        log.LogWarning("CreateNewWorldObjects: {Name} (0x{Guid}) Location was null. CreationTimestamp = {CreationTimestamp} ({DateTimeFromTimestamp}) | Location restored from world db instance.", worldObject.Name, worldObject.Guid, worldObject.CreationTimestamp, Common.Time.GetDateTimeFromTimestamp(worldObject.CreationTimestamp ?? 0).ToLocalTime().ToCommonString());
                        worldObject.Location = new Position(instance.ObjCellId, instance.OriginX, instance.OriginY, instance.OriginZ, instance.AnglesX, instance.AnglesY, instance.AnglesZ, instance.AnglesW);
                    }
                }

                if (worldObject != null)
                {
                    // queue linked child objects
                    foreach (var link in instance.LandblockInstanceLink)
                    {
                        var linkInstance = sourceObjects.FirstOrDefault(x => x.Guid == link.ChildGuid);

                        if (linkInstance != null)
                            worldObject.LinkedInstances.Add(linkInstance);
                    }

                    results.Add(worldObject);
                }
            }
            return results;
        }

        /// <summary>
        /// Creates a list of WorldObjects from a list of Biotas
        /// </summary>
        public static List<WorldObject> CreateWorldObjects(List<ACE.Database.Models.Shard.Biota> biotas)
        {
            var results = new List<WorldObject>();

            foreach (var biota in biotas)
            {
                var worldObject = CreateWorldObject(biota);
                //worldObject.CalculateObjDesc();

                if (worldObject != null)
                    results.Add(worldObject);
            }
            return results;
        }

        /// <summary>
        /// This will create a new WorldObject with a new GUID.
        /// </summary>
        public static WorldObject CreateNewWorldObject(Weenie weenie)
        {
            var guid = GuidManager.NewDynamicGuid();

            var worldObject = CreateWorldObject(weenie, guid);

            if (worldObject == null)
                GuidManager.RecycleDynamicGuid(guid);

            return worldObject;
        }

        /// <summary>
        /// This will create a new WorldObject with a new GUID.
        /// It will return null if weenieClassId was not found.
        /// </summary>
        public static WorldObject CreateNewWorldObject(uint weenieClassId)
        {
            var weenie = DatabaseManager.World.GetCachedWeenie(weenieClassId);

            if (weenie == null)
                return null;

            return CreateNewWorldObject(weenie);
        }

        /// <summary>
        /// This will create a new WorldObject with a new GUID.
        /// It will return null if weenieClassName was not found.
        /// </summary>
        public static WorldObject CreateNewWorldObject(string weenieClassName)
        {
            var weenie = DatabaseManager.World.GetCachedWeenie(weenieClassName);

            if (weenie == null)
                return null;

            return CreateNewWorldObject(weenie.WeenieClassId);
        }

        /// <summary>
        /// Creates a new WorldObject from a CreateList item
        /// </summary>
        public static WorldObject CreateNewWorldObject(PropertiesCreateList item)
        {
            var isTreasure = (item.DestinationType & DestinationType.Treasure) != 0;

            var wo = CreateNewWorldObject(item.WeenieClassId);

            if (wo == null) return null;

            wo.DestinationType = (DestinationType)item.DestinationType;

            if (item.StackSize > 1)
                wo.SetStackSize(item.StackSize);

            if (item.Palette > 0)
                wo.PaletteTemplate = item.Palette;

            // if treasure, this is probability instead of shade
            if (!isTreasure)
                wo.Shade = item.Shade;

            return wo;
        }
    }
}
