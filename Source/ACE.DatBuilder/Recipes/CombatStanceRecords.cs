using System.Collections.Generic;
using System.IO;
using System.Linq;

using ACE.DatLoader;
using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;

namespace ACE.DatBuilder
{
    /// <summary>
    /// What the 2005 records predate for combat: the two-handed and dual wield combat maneuvers and the places an off-hand weapon is held, and the motions EoR has that the 2005 motion tables lack,
    /// those two stances among them. All are added from EoR, and the rest of each record stays as it is.
    /// </summary>
    public static class CombatStanceRecords
    {
        private static readonly uint[] Stances = { (uint)MotionStance.TwoHandedSwordCombat, (uint)MotionStance.DualWieldCombat };

        private static readonly ParentLocation[] OffhandLocations = { ParentLocation.LeftWeapon, ParentLocation.LeftUnarmed };

        // Second codes of the woah and mime drink emotes, which only EoR has.
        private static readonly uint[] DuplicateEmotes = { 0x10000110, 0x10000111, 0x1000019B };

        /// <summary>
        /// The other motions EoR has for the same tables, such as healing in combat stances, the arena recall and the golems' stance changes. The duplicate emote codes are left out.
        /// </summary>
        public static DatRecordStep MissingMotionStep(string date)
        {
            return new DatRecordStep("Motions missing from the 2005 tables", date, c =>
            {
                var eor = new DatDatabase(Path.Combine(c.SourceDats, DatBuildRecipes.PortalBaseDat), true);

                foreach (var id in eor.AllFiles.Keys.Where(id => id >> 24 == 0x09 && c.Writer.Contains(id)).OrderBy(id => id))
                {
                    var source = c.ReadSource<MotionTable>(DatBuildRecipes.PortalBaseDat, id);
                    var target = c.ReadTarget<MotionTable>(id);

                    var added = new List<MotionData>();

                    void Add(Dictionary<uint, MotionData> to, uint stanceKey, uint key, MotionData motion)
                    {
                        if (!to.TryAdd(key, motion))
                            return;

                        added.Add(motion);

                        // A key holds its stance's number in the high half. The stance itself can be new to the table.
                        foreach (var stance in source.StyleDefaults.Where(s => stanceKey >> 16 == (s.Key & 0xFFFF)))
                            target.StyleDefaults.TryAdd(stance.Key, stance.Value);
                    }

                    foreach (var cycle in source.Cycles)
                        Add(target.Cycles, cycle.Key, cycle.Key, cycle.Value);

                    foreach (var modifier in source.Modifiers)
                        Add(target.Modifiers, modifier.Key, modifier.Key, modifier.Value);

                    foreach (var group in source.Links)
                    {
                        foreach (var link in group.Value.Where(l => !DuplicateEmotes.Contains(l.Key)))
                        {
                            if (!target.Links.TryGetValue(group.Key, out var links))
                                target.Links.Add(group.Key, links = new());

                            Add(links, group.Key, link.Key, link.Value);
                        }
                    }

                    if (added.Count == 0)
                        continue;

                    foreach (var animation in added.SelectMany(m => m.Anims).Select(a => a.AnimId).Distinct().OrderBy(a => a))
                    {
                        if (!c.Writer.Contains(animation))
                            c.Write(animation, c.ReadSource(DatBuildRecipes.PortalBaseDat, animation), "EoR animation", true);
                    }

                    c.Write(id, target.Pack(), "motion table with the motions it was missing", true);
                }
            });
        }

        public static DatRecordStep Step(string date)
        {
            return new DatRecordStep("Two-handed and dual wield stances", date, c =>
            {
                var eor = new DatDatabase(Path.Combine(c.SourceDats, DatBuildRecipes.PortalBaseDat), true);

                // The records of one type that the dat being built shares with EoR.
                IOrderedEnumerable<uint> Shared(uint type) => eor.AllFiles.Keys.Where(id => id >> 24 == type && c.Writer.Contains(id)).OrderBy(id => id);

                foreach (var id in Shared(0x30))
                {
                    var target = c.ReadTarget<CombatManeuverTable>(id);
                    var held = target.CMT.Select(m => (uint)m.Style).ToHashSet();
                    var maneuvers = c.ReadSource<CombatManeuverTable>(DatBuildRecipes.PortalBaseDat, id).CMT
                        .Where(m => Stances.Contains((uint)m.Style) && !held.Contains((uint)m.Style))
                        .ToList();

                    if (maneuvers.Count == 0)
                        continue;

                    target.CMT.AddRange(maneuvers);
                    c.Write(id, target.Pack(), "combat table with the new combat stances", true);
                }

                foreach (var id in Shared(0x02))
                {
                    var source = c.ReadSource<SetupModel>(DatBuildRecipes.PortalBaseDat, id);

                    if (!OffhandLocations.Any(l => source.HoldingLocations.ContainsKey((int)l)))
                        continue;

                    var target = c.ReadTarget<SetupModel>(id);
                    var missing = OffhandLocations
                        .Where(l => !target.HoldingLocations.ContainsKey((int)l) && source.HoldingLocations.TryGetValue((int)l, out var location) && location.PartId < target.Parts.Count)
                        .ToList();

                    if (missing.Count == 0)
                        continue;

                    foreach (var location in missing)
                        target.HoldingLocations.Add((int)location, source.HoldingLocations[(int)location]);

                    c.Write(id, target.Pack(), "model with the off-hand holding locations", true);
                }
            });
        }
    }
}
