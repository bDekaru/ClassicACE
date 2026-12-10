using System.IO;
using System.Linq;

using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;

namespace ACE.DatBuilder
{
    /// <summary>
    /// The two-handed and dual wield combat stances, which the 2005 records predate: their motions and combat maneuvers are added from EoR to the motion and combat tables that EoR gives them to,
    /// and the places an off-hand weapon is held to the models. The rest of each record stays as it is.
    /// </summary>
    public static class CombatStanceRecords
    {
        private static readonly uint[] Stances = { (uint)MotionStance.TwoHandedSwordCombat, (uint)MotionStance.DualWieldCombat };

        private static readonly ParentLocation[] OffhandLocations = { ParentLocation.LeftWeapon, ParentLocation.LeftUnarmed };

        public static DatRecordStep Step(string date)
        {
            return new DatRecordStep("Two-handed and dual wield stances", date, c =>
            {
                var eor = new DatDatabase(Path.Combine(c.SourceDats, DatBuildRecipes.PortalBaseDat), true);

                // The records of one type that the dat being built shares with EoR.
                IOrderedEnumerable<uint> Shared(uint type) => eor.AllFiles.Keys.Where(id => id >> 24 == type && c.Writer.Contains(id)).OrderBy(id => id);

                foreach (var id in Shared(0x09))
                {
                    var source = c.ReadSource<MotionTable>(DatBuildRecipes.PortalBaseDat, id);
                    var target = c.ReadTarget<MotionTable>(id);

                    var stances = Stances.Where(s => source.StyleDefaults.ContainsKey(s) && !target.StyleDefaults.ContainsKey(s)).ToList();

                    if (stances.Count == 0)
                        continue;

                    // Cycle, modifier and link group keys hold the stance's number in their high half.
                    bool OfStance(uint key) => stances.Any(s => key >> 16 == (s & 0xFFFF));

                    foreach (var stance in stances)
                        target.StyleDefaults.Add(stance, source.StyleDefaults[stance]);

                    var cycles = source.Cycles.Where(e => OfStance(e.Key)).ToList();
                    var modifiers = source.Modifiers.Where(e => OfStance(e.Key)).ToList();

                    foreach (var cycle in cycles)
                        target.Cycles.Add(cycle.Key, cycle.Value);

                    foreach (var modifier in modifiers)
                        target.Modifiers.Add(modifier.Key, modifier.Value);

                    var added = cycles.Concat(modifiers).Select(e => e.Value).ToList();

                    // The links within a new stance, and the ones from other stances into it.
                    foreach (var group in source.Links)
                    {
                        foreach (var link in group.Value.Where(l => OfStance(group.Key) || stances.Contains(l.Key)))
                        {
                            if (!target.Links.TryGetValue(group.Key, out var links))
                                target.Links.Add(group.Key, links = new());

                            links.Add(link.Key, link.Value);
                            added.Add(link.Value);
                        }
                    }

                    foreach (var animation in added.SelectMany(m => m.Anims).Select(a => a.AnimId).Distinct().OrderBy(a => a))
                    {
                        if (!c.Writer.Contains(animation))
                            c.Write(animation, c.ReadSource(DatBuildRecipes.PortalBaseDat, animation), "EoR combat stance animation", true);
                    }

                    c.Write(id, target.Pack(), "motion table with the new combat stances", true);
                }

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
