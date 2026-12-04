using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

using Microsoft.Extensions.Logging;
using ACE.Common.Logging;

using ACE.Common;
using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.WorldObjects;

using Character = ACE.Database.Models.Shard.Character;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Test-only checkpoints of a character (its biota, everything it owns, its character record), and a backup of the server settings for a test series.
    /// A checkpoint is put back while the character is offline, so the next login loads the restored state.
    /// </summary>
    public static class TestCheckpointManager
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string DefaultName = "default";

        private const string AutoRestoreFileName = "autorestore.txt";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        // the possessions' references to each other and to the character, rewritten when the possessions get new guids
        private static readonly PropertyInstanceId[] PossessionReferences = { PropertyInstanceId.Owner, PropertyInstanceId.Container, PropertyInstanceId.Wielder, PropertyInstanceId.AllowedActivator, PropertyInstanceId.AllowedWielder };

        private static readonly ConcurrentDictionary<uint, string> pendingRestores = new ConcurrentDictionary<uint, string>();

        private class Checkpoint
        {
            public string CharacterName { get; set; }
            public DateTime SavedUtc { get; set; }
            public Biota Player { get; set; }
            public List<Biota> Possessions { get; set; }
            public Character Character { get; set; }
        }

        private class SettingsBackup
        {
            public DateTime StartedUtc { get; set; }
            public Dictionary<string, bool> Bools { get; set; }
            public Dictionary<string, long> Longs { get; set; }
            public Dictionary<string, double> Doubles { get; set; }
        }

        private static string SettingsBackupPath => Path.Combine(RootFolder, "settings-backup.json");

        public static bool Enabled => ConfigManager.Config.Server.EnableTestCommands;

        private static string RootFolder => Path.Combine(AppContext.BaseDirectory, ConfigManager.Config.Server.TestCheckpointFolder);

        private static string GetFolder(uint characterId) => Path.Combine(RootFolder, $"{characterId:X8}");

        private static string GetPath(uint characterId, string name) => Path.Combine(GetFolder(characterId), name + ".json");

        public static bool IsValidName(string name) => name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');

        public static bool Exists(uint characterId, string name) => File.Exists(GetPath(characterId, name));

        public static List<string> GetNames(uint characterId)
        {
            var folder = GetFolder(characterId);

            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList() : new List<string>();
        }

        public static void Delete(uint characterId, string name) => File.Delete(GetPath(characterId, name));

        public static string GetAutoRestore(uint characterId)
        {
            var path = Path.Combine(GetFolder(characterId), AutoRestoreFileName);

            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }

        public static void SetAutoRestore(uint characterId, string name)
        {
            var path = Path.Combine(GetFolder(characterId), AutoRestoreFileName);

            if (name == null)
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            else
            {
                Directory.CreateDirectory(GetFolder(characterId));
                File.WriteAllText(path, name);
            }
        }

        public static List<(uint characterId, string name)> GetAutoRestoreCharacters()
        {
            var results = new List<(uint, string)>();

            if (!Directory.Exists(RootFolder))
                return results;

            foreach (var folder in Directory.GetDirectories(RootFolder))
            {
                if (uint.TryParse(Path.GetFileName(folder), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var characterId) && GetAutoRestore(characterId) is string name)
                    results.Add((characterId, name));
            }

            return results;
        }

        /// <summary>
        /// Copies the state on the calling thread and writes the file on the shard queue, then calls back with the outcome.
        /// </summary>
        public static void Save(Player player, string name, Action<bool> callback)
        {
            // positions are cached on the objects and only written into the biotas by a save
            player.SavePlayerToDatabase();

            var checkpoint = new Checkpoint
            {
                CharacterName = player.Name,
                SavedUtc = DateTime.UtcNow,
                Player = Clone(player.Biota, player.BiotaDatabaseLock),
                Possessions = player.GetAllPossessions().Select(p => Clone(p.Biota, p.BiotaDatabaseLock)).ToList(),
                Character = Clone(player.Character, player.CharacterDatabaseLock)
            };

            var characterId = player.Guid.Full;
            var saved = false;

            QueueOnDatabase($"saving checkpoint {name} of 0x{characterId:X8}", () =>
            {
                try
                {
                    Directory.CreateDirectory(GetFolder(characterId));
                    File.WriteAllText(GetPath(characterId, name), JsonSerializer.Serialize(checkpoint, JsonOptions));
                    saved = true;
                }
                finally
                {
                    callback(saved);
                }
            });
        }

        private static T Clone<T>(T value, ReaderWriterLockSlim rwLock)
        {
            rwLock.EnterReadLock();
            try
            {
                return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions);
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public static void RequestRestore(Player player, string name)
        {
            pendingRestores[player.Guid.Full] = name;

            player.Session.LogOffPlayer(true);
        }

        /// <summary>
        /// Called once the player is offline, after its logout save was queued.
        /// </summary>
        public static void OnLogout(Player player)
        {
            if (!Enabled)
                return;

            var characterId = player.Guid.Full;
            pendingRestores.TryRemove(characterId, out var requestedName);

            QueueOnDatabase($"logout restore of 0x{characterId:X8}", () =>
            {
                var name = requestedName ?? GetAutoRestore(characterId);

                // a late character options message from the client changes the same record under this lock
                if (name != null)
                    Restore(characterId, name, player.CharacterDatabaseLock);
            });
        }

        /// <summary>
        /// Puts the autorestore characters back, in case the server stopped without their logout, and names an open test settings session.
        /// An open session is not ended here: test series often restart the server between runs.
        /// </summary>
        public static void OnServerStart()
        {
            if (!Enabled)
                return;

            QueueOnDatabase("test settings check", () =>
            {
                if (File.Exists(SettingsBackupPath))
                    log.LogWarning($"[CHECKPOINT] A test settings session is open since {ReadSettingsBackup().StartedUtc:u}: @testsettings end puts the settings back");
            });

            QueueOnDatabase("startup restore", () =>
            {
                foreach (var (characterId, name) in GetAutoRestoreCharacters())
                    QueueOnDatabase($"startup restore of 0x{characterId:X8}", () => Restore(characterId, name, new ReaderWriterLockSlim()));
            });
        }

        private static void QueueOnDatabase(string description, Action action)
        {
            // the shard queue runs its jobs in order: this one after the logout save, and before a new login reads the possessions
            DatabaseManager.Shard.GetCurrentQueueWaitTime(_ =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    log.LogError($"[CHECKPOINT] {description} failed: {ex}");
                }
            });
        }

        private static void Restore(uint characterId, string name, ReaderWriterLockSlim characterLock)
        {
            var offlinePlayer = PlayerManager.GetOfflinePlayer(characterId);

            if (offlinePlayer == null || !Exists(characterId, name))
            {
                log.LogWarning($"[CHECKPOINT] Checkpoint {name} of 0x{characterId:X8} not restored: {(offlinePlayer == null ? "the character is not offline" : "there is no such checkpoint")}");
                return;
            }

            var checkpoint = JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(GetPath(characterId, name)), JsonOptions);
            var database = DatabaseManager.Shard.BaseDatabase;
            var failures = new List<string>();

            // a destroyed item's guid is handed out again, so the checkpoint's possessions come back under new guids
            var newIds = checkpoint.Possessions.ToDictionary(p => p.Id, p => GuidManager.NewDynamicGuid().Full);

            uint NewId(uint id) => newIds.TryGetValue(id, out var newId) ? newId : id;

            void RemapCasters(Biota biota)
            {
                if (biota.PropertiesEnchantmentRegistry != null)
                {
                    foreach (var entry in biota.PropertiesEnchantmentRegistry)
                        entry.CasterObjectId = NewId(entry.CasterObjectId);
                }
            }

            foreach (var item in checkpoint.Possessions)
            {
                item.Id = NewId(item.Id);

                foreach (var reference in PossessionReferences)
                {
                    if (item.PropertiesIID != null && item.PropertiesIID.TryGetValue(reference, out var id))
                        item.PropertiesIID[reference] = NewId(id);
                }

                RemapCasters(item);
            }

            var restored = checkpoint.Player;
            RemapCasters(restored);

            var current = database.GetPossessedBiotasInParallel(characterId);

            // the checkpoint's possessions are written before the current ones are removed: a failure leaves extra items, not missing ones
            foreach (var item in checkpoint.Possessions)
            {
                if (!database.SaveBiota(item, new ReaderWriterLockSlim()))
                    failures.Add($"saving possession 0x{item.Id:X8}");
            }

            foreach (var biota in current.Inventory.Concat(current.WieldedItems))
            {
                if (database.RemoveBiota(biota.Id))
                    GuidManager.RecycleDynamicGuid(new ObjectGuid(biota.Id));
                else
                    failures.Add($"removing possession 0x{biota.Id:X8}");
            }

            var live = offlinePlayer.Biota;

            offlinePlayer.BiotaDatabaseLock.EnterWriteLock();
            try
            {
                // the allegiance and the house are also recorded elsewhere, so they stay as they are now
                restored.PropertiesIID = Keep(live.PropertiesIID, restored.PropertiesIID, PropertyInstanceId.Allegiance, PropertyInstanceId.Monarch, PropertyInstanceId.Patron, PropertyInstanceId.House);
                restored.PropertiesDID = Keep(live.PropertiesDID, restored.PropertiesDID, PropertyDataId.HouseId);
                restored.PropertiesInt = Keep(live.PropertiesInt, restored.PropertiesInt, PropertyInt.AllegianceOfficerRank, PropertyInt.HousePurchaseTimestamp, PropertyInt.HouseRentTimestamp);
                restored.PropertiesInt64 = Keep(live.PropertiesInt64, restored.PropertiesInt64, PropertyInt64.AllegianceXPCached, PropertyInt64.AllegianceXPGenerated, PropertyInt64.AllegianceXPReceived);
                restored.PropertiesAllegiance = live.PropertiesAllegiance;
                restored.HousePermissions = live.HousePermissions;

                // a login builds the player from the offline player's biota, not from the database, so that biota is changed in place
                foreach (var property in typeof(Biota).GetProperties().Where(p => p.CanWrite))
                    property.SetValue(live, property.GetValue(restored));
            }
            finally
            {
                offlinePlayer.BiotaDatabaseLock.ExitWriteLock();
            }

            if (!database.SaveBiota(live, offlinePlayer.BiotaDatabaseLock))
                failures.Add("saving the character's biota");

            if (!RestoreCharacter(database.GetCharacter(characterId), checkpoint.Character, characterLock, NewId))
                failures.Add("saving the character record");

            if (failures.Count > 0)
                log.LogError($"[CHECKPOINT] Checkpoint {name} of {checkpoint.CharacterName} (0x{characterId:X8}) only partly restored, failed: {string.Join(", ", failures)}");
            else
                log.LogInformation($"[CHECKPOINT] Restored checkpoint {name} of {checkpoint.CharacterName} (0x{characterId:X8}) from {checkpoint.SavedUtc:u}, {checkpoint.Possessions.Count} possessions");
        }

        private static IDictionary<TKey, TValue> Keep<TKey, TValue>(IDictionary<TKey, TValue> current, IDictionary<TKey, TValue> restored, params TKey[] keys)
        {
            restored ??= new Dictionary<TKey, TValue>();

            foreach (var key in keys)
            {
                restored.Remove(key);

                if (current != null && current.TryGetValue(key, out var value))
                    restored[key] = value;
            }

            return restored;
        }

        /// <summary>
        /// Changes the tracked character record in place: a session at character select logs in with that same object.
        /// </summary>
        private static bool RestoreCharacter(Character character, Character saved, ReaderWriterLockSlim characterLock, Func<uint, uint> newId)
        {
            var database = DatabaseManager.Shard.BaseDatabase;
            var rowSets = typeof(Character).GetProperties().Where(p => p.Name.StartsWith("CharacterProperties")).ToList();

            foreach (var shortcut in saved.CharacterPropertiesShortcutBar)
                shortcut.ShortcutObjectId = newId(shortcut.ShortcutObjectId);

            characterLock.EnterWriteLock();
            try
            {
                character.CharacterOptions1 = saved.CharacterOptions1;
                character.CharacterOptions2 = saved.CharacterOptions2;
                character.GameplayOptions = saved.GameplayOptions;
                character.SpellbookFilters = saved.SpellbookFilters;
                character.HairTexture = saved.HairTexture;
                character.DefaultHairTexture = saved.DefaultHairTexture;

                // the rows are keyed by their values: the old rows are deleted before rows with the same keys are added
                foreach (var rows in rowSets)
                    ((IList)rows.GetValue(character)).Clear();
            }
            finally
            {
                characterLock.ExitWriteLock();
            }

            if (!database.SaveCharacter(character, characterLock))
                return false;

            characterLock.EnterWriteLock();
            try
            {
                foreach (var rows in rowSets)
                {
                    var target = (IList)rows.GetValue(character);

                    foreach (var row in (IList)rows.GetValue(saved))
                        target.Add(row);
                }
            }
            finally
            {
                characterLock.ExitWriteLock();
            }

            return database.SaveCharacter(character, characterLock);
        }

        private static SettingsBackup ReadSettingsBackup() => JsonSerializer.Deserialize<SettingsBackup>(File.ReadAllText(SettingsBackupPath), JsonOptions);

        public static DateTime? GetTestSettingsStart() => File.Exists(SettingsBackupPath) ? ReadSettingsBackup().StartedUtc : null;

        /// <summary>
        /// Backs up the server settings for @testsettings end. Returns false when a session is already open.
        /// </summary>
        public static bool StartTestSettings()
        {
            if (File.Exists(SettingsBackupPath))
                return false;

            // string settings are left out: some of them are secrets (webhooks, api keys, tokens)
            var backup = new SettingsBackup
            {
                StartedUtc = DateTime.UtcNow,
                Bools = DefaultPropertyManager.DefaultBooleanProperties.Keys.ToDictionary(k => k, k => PropertyManager.GetBool(k).Item),
                Longs = DefaultPropertyManager.DefaultLongProperties.Keys.ToDictionary(k => k, k => PropertyManager.GetLong(k).Item),
                Doubles = DefaultPropertyManager.DefaultDoubleProperties.Keys.ToDictionary(k => k, k => PropertyManager.GetDouble(k).Item)
            };

            Directory.CreateDirectory(RootFolder);
            File.WriteAllText(SettingsBackupPath, JsonSerializer.Serialize(backup, JsonOptions));

            return true;
        }

        /// <summary>
        /// The settings that differ from the backup. With restore, puts them back and ends the session.
        /// </summary>
        public static List<string> CompareTestSettings(bool restore)
        {
            var backup = ReadSettingsBackup();
            var changed = new List<string>();

            Compare(backup.Bools, k => PropertyManager.GetBool(k).Item, (k, v) =>
            {
                // the same side effect as @modifybool
                if (PropertyManager.ModifyBool(k, v) && (k == "pk_server" || k == "pkl_server"))
                    PlayerManager.UpdatePKStatusForAllPlayers(k, v);
            }, restore, changed);
            Compare(backup.Longs, k => PropertyManager.GetLong(k).Item, (k, v) => PropertyManager.ModifyLong(k, v), restore, changed);
            Compare(backup.Doubles, k => PropertyManager.GetDouble(k).Item, (k, v) => PropertyManager.ModifyDouble(k, v), restore, changed);

            if (restore)
                File.Delete(SettingsBackupPath);

            return changed;
        }

        private static void Compare<T>(Dictionary<string, T> backup, Func<string, T> get, Action<string, T> set, bool restore, List<string> changed)
        {
            foreach (var (key, value) in backup)
            {
                var current = get(key);

                if (EqualityComparer<T>.Default.Equals(current, value))
                    continue;

                changed.Add($"{key} {current} (backup {value})");

                if (restore)
                    set(key, value);
            }
        }
    }
}
