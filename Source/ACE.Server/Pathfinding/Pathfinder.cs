//
// This code is based on Trevis' pathfinding proof of concept at https://gitlab.com/trevis/ace.mods.pathfinding/-/tree/master
//

using ACE.Entity;
using ACE.Server.Entity;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Pathfinding.Geometry;
using ACE.Server.WorldObjects;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Microsoft.Extensions.Logging;
using ACE.Common.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// The navmeshes built per walkable area, one per agent size. A creature routes on the smallest one it fits (see
    /// Creature.GetPathfindingAgentSize). The sizes come from the collision spheres of the world's monsters, split so
    /// the clearance wasted on creatures smaller than their mesh's agent is lowest (weighted by spawn count), plus
    /// Human, which players' routes and the reachability bake use.
    /// </summary>
    public enum AgentSize
    {
        Small,  // Fits most doorways
        Medium, // Fits regular corridors
        Large,  // Fits large rooms and outdoors only
        Human   // The player's size; smallest, but numbered last as mesh ids hold the number
    }

    /// <summary>
    /// Where the mesh a position is on stands in loading (see Pathfinder.GetMeshLoadStatus): its interior group mesh,
    /// or the outdoor tile of its landblock, for one agent size.
    /// </summary>
    public enum MeshLoadStatus
    {
        /// <summary>
        /// A cell in no mesh group: there is no mesh for it.
        /// </summary>
        NotCovered,

        /// <summary>
        /// Not loaded: never requested (see Pathfinder.TryLoadMesh), or unloaded with its landblock or for a rebuild.
        /// </summary>
        NotLoaded,

        /// <summary>
        /// Loading or being built in the background. Queries on it return nothing yet.
        /// </summary>
        Loading,

        /// <summary>
        /// Loaded, and ready to query.
        /// </summary>
        Loaded,

        /// <summary>
        /// The load ended without a mesh: nothing walkable for the agent size, or no geometry. It stays so until the
        /// landblock unloads or the mesh is rebuilt.
        /// </summary>
        Empty,

        /// <summary>
        /// The load failed with an error. An interior mesh stays failed until the landblock unloads or the mesh is
        /// rebuilt; an outdoor tile is loaded again when it is requested after a delay.
        /// </summary>
        Failed,
    }

    /// <summary>
    /// The outdoors of the world is one tiled mesh (see OutdoorNavMesh) with a tile per landblock, so routes cross
    /// landblock edges. Each group of interior cells connected through cell portals (buildings, caves, dungeons) has
    /// its own mesh. Interior groups never share a mesh, so spaces that overlap without being connected (e.g. the
    /// basements of two neighboring houses) cannot interfere with each other.
    ///
    /// Interior meshes are in landblock-local coordinates, the outdoor mesh in world coordinates (a landblock's local
    /// origin is at GeometryHelpers.GetLandblockOrigin). Recast space is Y up: (x, z, y) of a game position.
    /// </summary>
    public static partial class Pathfinder
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private const int MaxVertsPerPoly = 6;

        /// <summary>
        /// The most polys GetNearestEdgePosition looks through.
        /// </summary>
        private const int MaxEdgeSearchPolys = 256;

        /// <summary>
        /// The longest poly corridor and straight path a route can have. Outdoor routes can cross several landblocks.
        /// </summary>
        private const int MaxPolys = 1024;

        /// <summary>
        /// What each mesh is built for, per agent size.
        ///
        /// Radius: how far the walkable area keeps from walls, and from drops no deeper than MaxStepDown (see
        /// ObstacleErosion). Human is the player model's (setup 0x02000001), as are its climb of a stair riser and
        /// its step down. A creature's radius is that of its collision spheres (Setup.Sphere x scale), which is what
        /// collides with walls. Human covers
        /// ~13% of monster spawns (those no bigger than a player that step down no deeper), Small ~55-70% (drudges,
        /// olthoi), Medium ~10-20% (tuskers, burun, mattekars) and Large ~2-7% (guruks and other big creatures); the
        /// few wider than Large (under 1%) route on it anyway.
        ///
        /// Height: the clearance needed overhead, which closes every opening lower than it on that mesh. Chosen from
        /// the world's openings: building doorways are nearly all 2.5m tall and dungeon corridors mostly 3.0m, and
        /// Recast loses about a cell (0.1m) voxelizing a floor and a lintel, so an opening stays open for an
        /// agentHeight a cell under it. Small at 2.4 keeps 86% of the building doorways open for its creatures (2.6
        /// kept 41%); Medium at 2.9 keeps 99% of the dungeon openings (3.2 kept 62%). Large at 3.4 costs nothing in
        /// dungeons, as every opening wide enough for it is also tall enough. A creature taller than its radius' mesh
        /// routes on the next one up (see GetAgentSize): ~2% of spawns.
        ///
        /// MaxClimb: the ledge height stepped up (and down). A creature steps up a ledge when its foot sphere hits it
        /// and the top is within 1.5 x StepUpHeight (see Polygon.adjust_sphere_to_plane), but the top must also
        /// overlap the foot sphere: up to the sphere's radius always, up to its diameter only when moving fast enough
        /// to push into the ledge. The foot sphere is the tighter limit for nearly every creature, so these are the
        /// heights about 96% (Small) and 99-100% (Medium, Large) of each mesh's spawns climb every time.
        ///
        /// MaxStepDown: the deepest drop a creature walks down (Setup.StepDownHeight x scale). EdgeSlide stops a
        /// creature at the edge of a deeper drop, but not of this one, so a creature that strays past its edge ends up
        /// on the floor below: the walkable area keeps the radius from it. These are the step-down heights of 99% of
        /// each mesh's spawns (the median is 1.7-2.0m).
        ///
        /// Cell sizes: the voxel cell size and the agent radius in whole cells, interior and outdoor. The walkable area
        /// is eroded by ceil(radius / cellSize) cells, so a radius that isn't a whole number of cells is rounded
        /// up (0.65m on 0.2m cells erodes 0.8m). Each mesh gets a cell size its agent radius divides into:
        ///
        ///   Interior: Human 0.48/7 x 7 = 0.48m, Small 0.65/7 (~0.093m) x 7 = 0.65m, Medium 0.1 x 10 = 1.0m, Large 0.12 x 15 = 1.8m.
        ///   Outdoor:  Human 0.16 x 3 = 0.48m, Small 0.16 x 4 = 0.64m, Medium 0.2 x 5 = 1.0m, Large 0.3 x 6 = 1.8m.
        ///
        /// Outdoor cell sizes must divide the landblock (192m) into a whole number of cells, as a tile must be; the
        /// only one that fits 0.65m exactly is 0.05m (16x the voxels), so Small erodes 1cm less there. Interiors keep
        /// finer grids for narrow doorways and stairs. Large needs no fine detail (Recast's guideline is a cell size of a
        /// half to a third of the agent radius), so its coarser grid also makes its meshes cheaper to build.
        /// </summary>
        private readonly record struct AgentProfile(float Radius, float Height, float MaxClimb, float MaxStepDown, float InteriorCellSize, int InteriorRadiusCells, float OutdoorCellSize, int OutdoorRadiusCells);

        private static readonly AgentProfile HumanProfile = new AgentProfile(0.48f, 2.0f, 0.5f, 1.5f, 0.48f / 7f, 7, 0.16f, 3);

        private static readonly AgentProfile SmallProfile = new AgentProfile(0.65f, 2.4f, 0.4f, 2.4f, 0.65f / 7f, 7, 0.16f, 4);

        private static readonly AgentProfile MediumProfile = new AgentProfile(1.0f, 2.9f, 0.6f, 2.8f, 0.1f, 10, 0.2f, 5);

        private static readonly AgentProfile LargeProfile = new AgentProfile(1.8f, 3.4f, 0.8f, 4.0f, 0.12f, 15, 0.3f, 6);

        /// <summary>
        /// Every agent size, each with its own meshes, smallest first.
        /// </summary>
        private static readonly AgentSize[] AgentSizes = { AgentSize.Human, AgentSize.Small, AgentSize.Medium, AgentSize.Large };

        /// <summary>
        /// The mesh of routes walked or measured for a player, and of the reachability bake.
        /// </summary>
        public const AgentSize PlayerAgentSize = AgentSize.Human;

        private static AgentProfile GetProfile(AgentSize agentSize) => agentSize switch
        {
            AgentSize.Human => HumanProfile,
            AgentSize.Small => SmallProfile,
            AgentSize.Medium => MediumProfile,
            _ => LargeProfile
        };

        /// <summary>
        /// How far a creature may exceed a mesh's agent radius or height and still route on it: under the error of
        /// Recast's voxels, and keeps creatures measured right at a limit (the Olthoi at 0.650m radius, the Burun
        /// Ruuk at 1.0002m) on the mesh the sizes were chosen for.
        /// </summary>
        private const float AgentSizeTolerance = 0.01f;

        /// <summary>
        /// AgentSizeTolerance for Human's climb: the player's 0.48m foot sphere takes Human's 0.5m, which only
        /// covers the voxel rounding of a 0.4m riser.
        /// </summary>
        private const float HumanClimbTolerance = 0.02f;

        public static float GetAgentRadius(AgentSize agentSize) => GetProfile(agentSize).Radius;

        public static float GetAgentHeight(AgentSize agentSize) => GetProfile(agentSize).Height;

        /// <summary>
        /// The smallest mesh a creature of this collision radius and height fits, that also climbs no higher than it
        /// does and has no drop it walks down meant to be fallen. With no such mesh, the one its radius and height fit
        /// that climbs the least, and for a creature too wide or too tall for every mesh Large, the closest fit.
        /// </summary>
        public static AgentSize GetAgentSize(float radius, float height, float climb, float stepDown)
        {
            foreach (var agentSize in AgentSizes)
            {
                var profile = GetProfile(agentSize);
                var climbTolerance = agentSize == AgentSize.Human ? HumanClimbTolerance : AgentSizeTolerance;
                if (FitsAgentSize(radius, height, agentSize) && climb >= profile.MaxClimb - climbTolerance && stepDown <= profile.MaxStepDown + AgentSizeTolerance)
                    return agentSize;
            }

            // a stable sort: of equal climbs, the smaller mesh
            foreach (var agentSize in AgentSizes.OrderBy(size => GetProfile(size).MaxClimb))
            {
                if (FitsAgentSize(radius, height, agentSize))
                    return agentSize;
            }

            return AgentSize.Large;
        }

        /// <summary>
        /// True if a creature of this collision radius and height fits the mesh of an agent size (within
        /// AgentSizeTolerance).
        /// </summary>
        private static bool FitsAgentSize(float radius, float height, AgentSize agentSize)
        {
            return radius <= GetAgentRadius(agentSize) + AgentSizeTolerance && height <= GetAgentHeight(agentSize) + AgentSizeTolerance;
        }

        /// <summary>
        /// The group index of the outdoors. Interior groups start at 1.
        /// </summary>
        public const int OutdoorGroup = 0;

        /// <summary>
        /// Group index for positions that are in no known group (no mesh).
        /// </summary>
        private const int NoGroup = -1;

        /// <summary>
        /// Group indices are packed above the agent size in the low 16 bits of a mesh id.
        /// </summary>
        private const int MaxGroup = 0xFFF;

        /// <summary>
        /// Waypoints sit on the floor; the cell lookup probes slightly above it so the point is inside the cell volume.
        /// </summary>
        private const float CellProbeHeight = 0.25f;

        /// <summary>
        /// How far around a position to look for the mesh. Positions further off the mesh than this are not on it.
        /// </summary>
        private static readonly RcVec3f QueryHalfExtents = new RcVec3f(1.25f, 1.25f, 1.25f);

        /// <summary>
        /// Every poly, islands included.
        /// </summary>
        private static readonly DtQueryDefaultFilter AllPolysFilter = new DtQueryDefaultFilter();
        private static readonly DtQueryDefaultFilter NoJumpsFilter = new DtQueryDefaultFilter(0xFFFF, NavPolyFlags.Jump | NavPolyFlags.FlightUp, Array.Empty<float>());

        /// <summary>
        /// Every poly except islands.
        /// </summary>
        private static readonly DtQueryDefaultFilter ReachableFilter = new DtQueryDefaultFilter(0xFFFF, NavPolyFlags.Island, Array.Empty<float>());

        /// <summary>
        /// Random points don't spread over ledge drops: what is placed there could be down a shaft nobody gets out of.
        /// Wandering also keeps off islands and narrow floor, its fallback off islands, and on an island neither.
        /// </summary>
        private static readonly DtQueryDefaultFilter WanderFilter = new DtQueryDefaultFilter(0xFFFF, NavPolyFlags.Island | NavPolyFlags.Narrow | NavPolyFlags.LedgeDrop | NavPolyFlags.Jump | NavPolyFlags.FlightUp, Array.Empty<float>());
        private static readonly DtQueryDefaultFilter WanderFallbackFilter = new DtQueryDefaultFilter(0xFFFF, NavPolyFlags.Island | NavPolyFlags.LedgeDrop | NavPolyFlags.Jump | NavPolyFlags.FlightUp, Array.Empty<float>());
        private static readonly DtQueryDefaultFilter IslandWanderFilter = new DtQueryDefaultFilter(0xFFFF, NavPolyFlags.LedgeDrop | NavPolyFlags.Jump | NavPolyFlags.FlightUp, Array.Empty<float>());

        /// <summary>
        /// Per landblock (0xAAAA0000), its interior cell groups.
        /// </summary>
        private static readonly ConcurrentDictionary<uint, LandblockGroups> Groups = new ConcurrentDictionary<uint, LandblockGroups>();

        private class LandblockGroups
        {
            public readonly Dictionary<int, CellGroup> ByIndex = new Dictionary<int, CellGroup>();
            public readonly Dictionary<uint, int> CellToGroup = new Dictionary<uint, int>();
            public readonly Dictionary<uint, ACE.DatLoader.FileTypes.EnvCell> CellsById = new Dictionary<uint, ACE.DatLoader.FileTypes.EnvCell>();
            private readonly ConcurrentDictionary<uint, ACE.Server.Physics.Common.EnvCell> physicsCells = new ConcurrentDictionary<uint, ACE.Server.Physics.Common.EnvCell>();

            /// <summary>
            /// By group index, the openings that lead straight into another group's (see FindTouchingOpenings).
            /// </summary>
            public Dictionary<int, List<(CellGroupOpening opening, MeshGroupKey other, CellGroupOpening otherOpening)>> TouchingOpenings => touchingOpenings.Value;
            private readonly Lazy<Dictionary<int, List<(CellGroupOpening opening, MeshGroupKey other, CellGroupOpening otherOpening)>>> touchingOpenings;

            /// <summary>
            /// The cells FindCell has queued and its queue, per thread.
            /// </summary>
            [ThreadStatic]
            private static HashSet<uint> searchSeen;

            [ThreadStatic]
            private static Queue<uint> searchQueue;

            /// <summary>
            /// A landblock without interior cell groups.
            /// </summary>
            public LandblockGroups()
            {
                touchingOpenings = new Lazy<Dictionary<int, List<(CellGroupOpening, MeshGroupKey, CellGroupOpening)>>>(new Dictionary<int, List<(CellGroupOpening, MeshGroupKey, CellGroupOpening)>>());
            }

            public LandblockGroups(uint landblockId)
            {
                touchingOpenings = new Lazy<Dictionary<int, List<(CellGroupOpening, MeshGroupKey, CellGroupOpening)>>>(() => FindTouchingOpenings(landblockId, ByIndex.Values));

                foreach (var group in CellGroupLoader.LoadCellGroups(landblockId))
                {
                    if (group.Index > MaxGroup)
                    {
                        log.LogWarning($"Pathfinder: landblock 0x{landblockId:X8} has more than {MaxGroup} cell groups, the rest get no mesh");
                        break;
                    }

                    ByIndex.Add(group.Index, group);
                    foreach (var cellId in group.CellIds)
                        CellToGroup[cellId] = group.Index;
                    foreach (var cell in group.Cells)
                        CellsById[cell.Id] = cell;
                }
            }

            private ACE.Server.Physics.Common.EnvCell GetPhysicsCell(uint cellId)
            {
                return physicsCells.GetOrAdd(cellId, id => ACE.Server.Physics.Common.DBObj.GetEnvCell(id));
            }

            /// <summary>
            /// Finds the cell of a group that contains a point, searching outward from the reference cell through the
            /// group's portals, nearest first. A point next to the reference (e.g. the next waypoint of a route) is
            /// found in a few cells instead of sorting them all. Without a reference cell in the group, the cells
            /// nearest to the point are tried first. Only this group's cells are considered, so an overlapping cell of
            /// an unconnected group is never returned. Returns 0 if no cell contains the point.
            /// </summary>
            public uint FindCell(int groupIndex, uint referenceCell, Vector3 point)
            {
                if (!ByIndex.TryGetValue(groupIndex, out var group))
                    return 0;

                if (!group.CellIds.Contains(referenceCell))
                {
                    foreach (var cell in group.Cells.OrderBy(c => Vector3.DistanceSquared(c.Position.Origin, point)))
                    {
                        if (GetPhysicsCell(cell.Id)?.point_in_cell(point) == true)
                            return cell.Id;
                    }
                    return 0;
                }

                var landblockId = referenceCell & 0xFFFF0000;

                // reused per thread: a route looks up every one of its waypoints
                var seen = searchSeen ??= new HashSet<uint>();
                var queue = searchQueue ??= new Queue<uint>();
                seen.Clear();
                queue.Clear();

                seen.Add(referenceCell);
                queue.Enqueue(referenceCell);

                while (queue.Count > 0)
                {
                    var cellId = queue.Dequeue();
                    if (GetPhysicsCell(cellId)?.point_in_cell(point) == true)
                        return cellId;

                    foreach (var portal in CellsById[cellId].CellPortals)
                    {
                        var otherCellId = landblockId | portal.OtherCellId;
                        if (group.CellIds.Contains(otherCellId) && seen.Add(otherCellId))
                            queue.Enqueue(otherCellId);
                    }
                }

                // cells the portals didn't lead to, should a group ever hold any
                foreach (var cell in group.Cells)
                {
                    if (!seen.Contains(cell.Id) && GetPhysicsCell(cell.Id)?.point_in_cell(point) == true)
                        return cell.Id;
                }
                return 0;
            }
        }

        /// <summary>
        /// A mesh group: the outdoors (one for the whole world), or a connected group of interior cells. Interior group
        /// indices are only unique within their landblock, so a group is identified by both.
        /// </summary>
        private readonly struct MeshGroupKey : IEquatable<MeshGroupKey>
        {
            /// <summary>
            /// The landblock of an interior group, in the format 0xAAAA0000. 0 for the outdoors.
            /// </summary>
            public readonly uint LandblockId;
            public readonly int Index;

            public static readonly MeshGroupKey None = new MeshGroupKey(0, NoGroup);
            public static readonly MeshGroupKey Outdoors = new MeshGroupKey(0, OutdoorGroup);

            public MeshGroupKey(uint landblockId, int index)
            {
                LandblockId = index == OutdoorGroup ? 0 : landblockId & 0xFFFF0000;
                Index = index;
            }

            public bool IsOutdoor => Index == OutdoorGroup;
            public bool IsNone => Index == NoGroup;

            public bool Equals(MeshGroupKey other) => Index == other.Index && LandblockId == other.LandblockId;
            public override bool Equals(object obj) => obj is MeshGroupKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(LandblockId, Index);
            public static bool operator ==(MeshGroupKey a, MeshGroupKey b) => a.Equals(b);
            public static bool operator !=(MeshGroupKey a, MeshGroupKey b) => !a.Equals(b);
        }

        public static bool PathfindingEnabled { get => PropertyManager.GetBool("pathfinding").Item; }

        public static WorldObject CreateMarker(Position position)
        {
            var marker = WorldObjectFactory.CreateNewWorldObject((uint)Factories.Enum.WeenieClassName.pathfinderHelper);

            if (marker == null)
                return null;

            marker.Location = new Position(position);
            if (!marker.Location.Indoors)
                marker.Location.LandblockId = new LandblockId(marker.Location.GetCell());

            if (marker.EnterWorld())
                return marker;

            marker.Destroy();
            return null;
        }

        public static void DrawRoute(List<Position> route)
        {
            if (route == null || route.Count == 0)
                return;

            foreach (var entry in route)
                CreateMarker(entry);
        }

        /// <summary>
        /// The interior cell groups of a landblock. Cached only while the landblock is loaded, as its unload is what
        /// frees them (see TryUnloadMesh).
        /// </summary>
        private static LandblockGroups GetGroups(uint cell)
        {
            var landblockId = cell & 0xFFFF0000;
            if (Groups.TryGetValue(landblockId, out var groups))
                return groups;

            try
            {
                groups = new LandblockGroups(landblockId);
            }
            catch (Exception e)
            {
                // a landblock whose cells can't be read has no interior meshes, rather than an exception for every creature asking about it
                log.LogError($"Pathfinder: failed to load the cell groups of landblock 0x{landblockId:X8}, it gets no interior meshes: {e}");
                groups = new LandblockGroups();
            }

            return LandblockManager.IsLoaded(new LandblockId(landblockId | 0xFFFF)) ? Groups.GetOrAdd(landblockId, groups) : groups;
        }

        /// <summary>
        /// Returns the mesh group a position belongs to: OutdoorGroup for the landscape, the index of its connected cell
        /// group (within its landblock) for interior cells, or -1 for an unknown cell.
        /// </summary>
        public static int GetMeshGroup(Position pos)
        {
            return GetGroupKey(pos).Index;
        }

        private static MeshGroupKey GetGroupKey(Position pos)
        {
            if (!pos.Indoors)
                return MeshGroupKey.Outdoors;

            return GetGroups(pos.Cell).CellToGroup.TryGetValue(pos.Cell, out var group)
                ? new MeshGroupKey(pos.Cell, group)
                : MeshGroupKey.None;
        }

        private static bool TryGetCellGroup(MeshGroupKey key, out CellGroup cellGroup)
        {
            cellGroup = null;
            return !key.IsOutdoor && !key.IsNone && GetGroups(key.LandblockId).ByIndex.TryGetValue(key.Index, out cellGroup);
        }

        private static uint GetMeshId(uint cell, int group, AgentSize agentSize)
        {
            return (cell & 0xFFFF0000) + ((uint)group << 4) + (uint)agentSize;
        }

        #region Coordinates

        /// <summary>
        /// A landblock-local point in world coordinates.
        /// </summary>
        private static Vector3 ToGlobal(uint cell, Vector3 local)
        {
            return local + GeometryHelpers.GetLandblockOrigin(cell);
        }

        private static Vector3 ToGlobal(Position pos)
        {
            return ToGlobal(pos.Cell, pos.Pos);
        }

        /// <summary>
        /// A landblock-local point as a point in Recast space on a mesh: in world coordinates on the outdoor mesh,
        /// unchanged on an interior mesh.
        /// </summary>
        private static RcVec3f ToMeshPoint(uint cell, Vector3 local, bool outdoor)
        {
            var p = outdoor ? ToGlobal(cell, local) : local;
            return new RcVec3f(p.X, p.Z, p.Y);
        }

        private static Vector3 FromMeshPoint(RcVec3f p)
        {
            return new Vector3(p.X, p.Z, p.Y);
        }

        private static (int x, int y) GetLandblockCoords(uint cell)
        {
            return ((int)((cell >> 24) & 0xFF), (int)((cell >> 16) & 0xFF));
        }

        private static uint GetLandblockId(int x, int y)
        {
            return ((uint)x << 24) | ((uint)y << 16);
        }

        /// <summary>
        /// Creates a position for a point on a mesh, resolving the landblock (outdoors) and the cell the point is in.
        /// </summary>
        /// <param name="reference">A position on the same mesh, used for the landblock and as the fallback cell of
        /// an interior mesh</param>
        private static Position CreatePosition(Position reference, MeshGroupKey group, RcVec3f meshPoint)
        {
            var point = FromMeshPoint(meshPoint);

            if (group.IsOutdoor)
                return CreateOutdoorPosition(point);

            var cell = ResolveInteriorCell(reference, group.Index, point);
            return new Position(cell, point, Quaternion.Identity);
        }

        /// <summary>
        /// Creates a position on the landscape for a point in world coordinates: always a landcell (0xAAAA0001 - 0xAAAA0040),
        /// the outdoor mesh's group, with the landblock and cell clamped to the world's edges.
        /// We must use this function instead of PositionExtensions.FromGlobal as that would load the landblock
        /// (objects and all) if it isn't loaded, and returns building and cave cells for points inside them, which belong to
        /// other meshes.
        /// </summary>
        private static Position CreateOutdoorPosition(Vector3 global)
        {
            var x = Math.Clamp((int)MathF.Floor(global.X / Position.BlockLength), 0, 0xFF);
            var y = Math.Clamp((int)MathF.Floor(global.Y / Position.BlockLength), 0, 0xFF);
            var landblockId = GetLandblockId(x, y);

            var local = new Vector3(global.X - x * Position.BlockLength, global.Y - y * Position.BlockLength, global.Z);
            return new Position(GetLandCellId(landblockId, local), local, Quaternion.Identity);
        }

        private static uint ResolveInteriorCell(Position reference, int group, Vector3 point)
        {
            try
            {
                var probe = new Vector3(point.X, point.Y, point.Z + CellProbeHeight);

                // only the cells of this mesh's group: an overlapping cell of another group is not where we are
                var cell = GetGroups(reference.Cell).FindCell(group, reference.Cell, probe);
                return cell != 0 ? cell : reference.Cell;
            }
            catch (Exception e)
            {
                log.LogWarning($"Pathfinder: failed to resolve cell for {point} near {reference.ToLOCString()}: {e.Message}");
                return reference.Cell;
            }
        }

        /// <summary>
        /// The outdoor landcell (0xAAAA0001 - 0xAAAA0040) a landblock-local point is over.
        /// </summary>
        private static uint GetLandCellId(uint landblockId, Vector3 point)
        {
            var x = Math.Clamp((int)(point.X / Position.CellLength), 0, Position.CellSide - 1);
            var y = Math.Clamp((int)(point.Y / Position.CellLength), 0, Position.CellSide - 1);
            return (landblockId & 0xFFFF0000) | (uint)(x * Position.CellSide + y + 1);
        }

        #endregion

        private static Vector3 ToVector3(RcVec3f v) => new Vector3(v.X, v.Y, v.Z);

        private static RcVec3f ToRcVec3f(Vector3 v) => new RcVec3f(v.X, v.Y, v.Z);

        private static Vector3 Flatten(Vector3 v) => new Vector3(v.X, 0f, v.Z);

        /// <summary>
        /// Finds the mesh poly nearest to a point (within QueryHalfExtents). Returns false if the point is not on the
        /// mesh. Note FindNearestPoly succeeds with a 0 ref (and the input point) when it finds nothing.
        /// </summary>
        private static bool TryFindNearestPoly(DtNavMeshQuery query, IDtQueryFilter filter, RcVec3f center, out long polyRef, out RcVec3f point, float verticalReach = 0f)
        {
            var halfExtents = verticalReach > QueryHalfExtents.Y ? new RcVec3f(QueryHalfExtents.X, verticalReach, QueryHalfExtents.Z) : QueryHalfExtents;
            var status = query.FindNearestPoly(center, halfExtents, filter, out polyRef, out point, out _);
            return status.Succeeded() && polyRef != 0;
        }

        /// <summary>
        /// Like TryFindNearestPoly, but prefers a poly that is not on an island. Falls back to an island poly when
        /// there is no other within reach (onIsland is then true), e.g. for a creature that stands on one.
        /// </summary>
        private static bool TryFindNearestReachablePoly(DtNavMeshQuery query, RcVec3f center, out long polyRef, out RcVec3f point, out bool onIsland, float verticalReach = 0f)
        {
            onIsland = false;
            if (TryFindNearestPoly(query, ReachableFilter, center, out polyRef, out point, verticalReach))
                return true;

            onIsland = TryFindNearestPoly(query, AllPolysFilter, center, out polyRef, out point, verticalReach);
            return onIsland;
        }

        /// <summary>
        /// Detour's random numbers, from ThreadSafeRandom like the rest of the server.
        /// </summary>
        private sealed class ThreadSafeRcRand : IRcRand
        {
            public static readonly ThreadSafeRcRand Instance = new ThreadSafeRcRand();

            public float Next() => (float)ACE.Common.ThreadSafeRandom.Next(0f, 1f);
            public double NextDouble() => ACE.Common.ThreadSafeRandom.Next(0f, 1f);

            // ThreadSafeRandom's maximum is inclusive, and one past it must still fit an int
            public int NextInt32() => ACE.Common.ThreadSafeRandom.Next(0, int.MaxValue - 1);
        }

        private const int MaxWalkableLinePolys = 256;
        private const float WalkableLineSlack = 0.5f;
        private const float MaxWalkableLineHeightDifference = 1.5f;
        private const float WalkableLineFloorSearchHeight = 50f;

        public static Position GetRandomPointWithinCircle(Position location, float radius, AgentSize agentSize)
        {
            try
            {
                var group = GetGroupKey(location);
                using var lease = AcquireMesh(location, group, agentSize);
                if (lease == null)
                    return null;

                var query = lease.Query;

                if (!TryFindNearestReachablePoly(query, lease.ToMesh(location), out var startRef, out var startPt, out var startOnIsland))
                    return null;

                // the search spreads out from the start poly, so on an island it has to be allowed to stay on it
                var filter = startOnIsland ? IslandWanderFilter : WanderFilter;
                var status = query.FindRandomPointWithinCircle(startRef, startPt, radius, filter, ThreadSafeRcRand.Instance, out long randomRef, out var randomPt);

                // and from narrow floor it fails with a filter that keeps off it
                if (status.Failed() && !startOnIsland)
                    status = query.FindRandomPointWithinCircle(startRef, startPt, radius, WanderFallbackFilter, ThreadSafeRcRand.Instance, out randomRef, out randomPt);

                if (status.Failed() || randomRef == 0)
                    return null;

                return CreatePosition(location, group, randomPt);
            }
            catch (Exception e)
            {
                log.LogError($"Pathfinder: failed to find a random point near {location.ToLOCString()}: {e}");
                return null;
            }
        }

        /// <param name="verticalReach">How far above or below the location the mesh is looked for, when more than the usual</param>
        public static Position GetClosestPointOnMesh(Position location, AgentSize agentSize, float verticalReach = 0f)
        {
            try
            {
                var group = GetGroupKey(location);
                using var lease = AcquireMesh(location, group, agentSize);
                if (lease == null)
                    return null;

                // prefers the main area over an island, e.g. the floor beside a table rather than its top
                if (!TryFindNearestReachablePoly(lease.Query, lease.ToMesh(location), out _, out var startPt, out _, verticalReach))
                    return null;

                return CreatePosition(location, group, startPt);
            }
            catch (Exception e)
            {
                log.LogError($"Pathfinder: failed to find the closest point on the mesh to {location.ToLOCString()}: {e}");
                return null;
            }
        }

        /// <summary>
        /// False if a straight run from one position at another would stop well short of it, at a wall, a ledge or a gap,
        /// or pass over or under it (unless anyHeight, for a target in the air). True when that can't be told: no mesh, the two on different meshes, or no floor at,
        /// under or over the target (off the mesh, or in a tile not loaded yet).
        /// </summary>
        public static bool HasWalkableLine(Position from, Position to, AgentSize agentSize, bool anyHeight = false)
        {
            try
            {
                var group = GetGroupKey(from);
                if (!GetGroupKey(to).Equals(group))
                    return true;

                using var lease = AcquireMesh(from, group, agentSize);
                if (lease == null)
                    return true;

                var query = lease.Query;

                if (!TryFindNearestReachablePoly(query, lease.ToMesh(from), out var startRef, out var startPt, out _))
                    return true;

                var target = lease.ToMesh(to);

                // the mesh stops an agent's radius short of walls, where a target can still stand
                var reach = GetAgentRadius(agentSize) + WalkableLineSlack;
                // searched far up and down: a target on an object has its floor well below it, which the height check at the end rejects
                if (!anyHeight && (query.FindNearestPoly(target, new RcVec3f(reach, WalkableLineFloorSearchHeight, reach), AllPolysFilter, out var targetRef, out _, out _).Failed() || targetRef == 0))
                    return true;

                Span<long> polys = stackalloc long[MaxWalkableLinePolys];
                var status = query.Raycast(startRef, startPt, target, AllPolysFilter, out var t, out _, polys, out var count, polys.Length);
                if (status.Failed() || count == 0)
                    return true;

                // t is float.MaxValue when the ray reaches the end
                var end = t < 1.0f ? RcVec3f.Lerp(startPt, target, t) : target;

                if (Vector2.DistanceSquared(new Vector2(end.X, end.Z), new Vector2(target.X, target.Z)) > reach * reach)
                    return false;

                // the ray is flat, so it can end on another floor than the target's. With too many polys the last one isn't known.
                return anyHeight || count == polys.Length || query.ClosestPointOnPoly(polys[count - 1], end, out var floor, out _).Failed() ||
                    Math.Abs(floor.Y - target.Y) <= MaxWalkableLineHeightDifference;
            }
            catch (Exception e)
            {
                log.LogError($"Pathfinder: failed to check the line from {from.ToLOCString()} to {to.ToLOCString()}: {e}");
                return true;
            }
        }

        /// <summary>
        /// The nearest point on a boundary edge within radius of a position, on the mesh of the given agent size, facing
        /// away from the edge (or towards it with faceEdge). Edges the floor drops away from count only with
        /// includeDrops; the others are walls, or anything else. Null if there is none in range or the mesh isn't loaded.
        /// </summary>
        public static Position GetNearestEdgePosition(Position location, float radius, AgentSize agentSize, bool includeDrops, bool faceEdge = false)
        {
            try
            {
                var group = GetGroupKey(location);
                using var lease = AcquireMesh(location, group, agentSize);
                if (lease == null)
                    return null;

                var query = lease.Query;

                if (!TryFindNearestReachablePoly(query, lease.ToMesh(location), out var startRef, out var startPt, out _))
                    return null;

                if (!TryFindNearestEdge(query, startRef, startPt, radius, includeDrops, out var edgePt))
                    return null;

                var position = CreatePosition(location, group, edgePt);

                // the normal points away from the edge
                var delta = RcVec3f.Subtract(startPt, edgePt);
                if (delta.LengthSquared() > 1e-6f)
                {
                    var normal = FromMeshPoint(RcVec3f.Normalize(delta));
                    position.Rotate(faceEdge ? -normal : normal);
                }

                return position;
            }
            catch (Exception e)
            {
                log.LogError($"Pathfinder: failed to find the nearest edge to {location.ToLOCString()}: {e}");
                return null;
            }
        }

        /// <summary>
        /// Like Detour's FindDistanceToWall, which can't tell the boundary edges apart: the nearest point on a boundary
        /// edge, within radius, of the polys connected to the start.
        /// </summary>
        private static bool TryFindNearestEdge(DtNavMeshQuery query, long startRef, RcVec3f center, float radius, bool includeDrops, out RcVec3f nearest)
        {
            nearest = default;

            Span<long> polys = stackalloc long[MaxEdgeSearchPolys];
            Span<long> parents = stackalloc long[MaxEdgeSearchPolys];
            Span<float> costs = stackalloc float[MaxEdgeSearchPolys];

            if (query.FindPolysAroundCircle(startRef, center, radius, NoJumpsFilter, polys, parents, costs, out var count, MaxEdgeSearchPolys).Failed())
                return false;

            var nearestSquared = radius * radius;
            var found = false;

            for (var i = 0; i < count; i++)
            {
                if (query.GetAttachedNavMesh().GetTileAndPolyByRef(polys[i], out var tile, out var poly).Failed() ||
                    poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_GROUND)
                    continue;

                for (var j = 0; j < poly.vertCount; j++)
                {
                    if (poly.neis[j] != 0 || !includeDrops && (poly.flags & (NavPolyFlags.DropEdge << j)) != 0)
                        continue;

                    var a = LedgeDropFinder.GetVertex(tile.data.verts, poly.verts[j]);
                    var b = LedgeDropFinder.GetVertex(tile.data.verts, poly.verts[(j + 1) % poly.vertCount]);

                    // the distance is measured on the horizontal plane, as Detour's is
                    var squared = DtUtils.DistancePtSegSqr2D(center, a, b, out var t);
                    if (squared >= nearestSquared)
                        continue;

                    nearestSquared = squared;
                    nearest = RcVec3f.Lerp(a, b, t);
                    found = true;
                }
            }

            return found;
        }
    }
}
