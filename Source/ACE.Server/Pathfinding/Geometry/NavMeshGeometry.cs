using DotRecast.Core.Numerics;
using DotRecast.Recast;
using DotRecast.Recast.Geom;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using EnvCell = ACE.DatLoader.FileTypes.EnvCell;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// The geometry a navmesh is built from (see NavMeshBuilder), as Recast takes it: one triangle mesh in Recast space
    /// (Y up), and the convex volumes that mark the opening aprons.
    /// </summary>
    public class NavMeshGeometry : IRcInputGeomProvider
    {
        /// <summary>
        /// The vertices, x, y, z in turn, in Recast space.
        /// </summary>
        public float[] Vertices { get; }

        /// <summary>
        /// The triangles, three vertex indices each.
        /// </summary>
        public int[] Faces { get; }

        /// <summary>
        /// For an outdoor tile: a neighbor's building or static object reaches into the landblock (see
        /// MeshGeometryCollector.NeighborObjectsInside).
        /// </summary>
        public bool NeighborObjectsInside { get; private set; }

        /// <summary>
        /// For an outdoor tile: the terrain's pinches (see TerrainPinch), in Recast space.
        /// </summary>
        public IReadOnlyList<TerrainPinch> Pinches { get; private set; } = new List<TerrainPinch>();

        /// <summary>
        /// For an outdoor tile: the fordable water (see WaterArea).
        /// </summary>
        public IReadOnlyList<WaterArea> WaterAreas { get; private set; } = new List<WaterArea>();

        /// <summary>
        /// For interior cells: the cells, outside which nothing is walkable, and the opening aprons, which are (see
        /// CellFloor).
        /// </summary>
        public IReadOnlyList<EnvCell> InteriorCells { get; private set; }
        public IReadOnlyList<RcConvexVolume> ApronVolumes { get; private set; }

        /// <summary>
        /// For an outdoor tile: the landblock is entirely water, so it may well have nothing to walk on.
        /// </summary>
        public bool IsSea { get; private set; }

        private readonly RcVec3f bmin;
        private readonly RcVec3f bmax;
        private readonly List<RcConvexVolume> volumes = new List<RcConvexVolume>();
        private readonly RcTriMesh mesh;
        private readonly RcTriMesh[] meshes;

        /// <summary>
        /// Geometry for a set of interior (dungeon) cells, per agent size: with an opening apron (see OpeningApron)
        /// sized for that agent outside each of the given openings big enough for it, marked as an opening area, and the
        /// floor under the landblock's doors marked as door areas (see DoorArea). The cells and their static objects are
        /// loaded once, and only the opening aprons differ per size. Null if the cells have no geometry.
        /// </summary>
        public static Dictionary<AgentSize, NavMeshGeometry> LoadGeometry(List<EnvCell> cells, IEnumerable<CellGroupOpening> openings, IEnumerable<DoorPlacement> doors, IEnumerable<AgentSize> agentSizes)
        {
            var collector = new MeshGeometryCollector(cells);
            collector.LoadCells();

            // only cells with geometry of their own get a mesh; the aprons alone are not walkable space
            if (collector.Vertices.Count == 0)
                return null;

            var openingList = openings?.ToList() ?? new List<CellGroupOpening>();
            var cellsEnd = collector.GetMark();
            var geometries = new Dictionary<AgentSize, NavMeshGeometry>();

            foreach (var agentSize in agentSizes)
            {
                var apronOpenings = openingList.Where(o => Pathfinder.IsOpeningBigEnough(o, agentSize)).ToList();
                collector.AddOpeningAprons(apronOpenings, agentSize);

                var geometry = FromCollector(collector);

                // before the aprons, which stay opening areas outside a doorway whose door reaches into them
                geometry.AddDoorVolumes(doors);
                var apronVolumes = apronOpenings.Select(o => OpeningApron.GetOpeningVolume(o, agentSize)).ToList();
                foreach (var volume in apronVolumes)
                    geometry.AddConvexVolume(volume);
                geometry.InteriorCells = cells;
                geometry.ApronVolumes = apronOpenings.Select(o => OpeningApron.GetFloorVolume(o, agentSize)).ToList();
                geometries[agentSize] = geometry;

                collector.Truncate(cellsEnd);
            }

            return geometries;
        }

        /// <summary>
        /// Geometry for a landblock's outdoor tile, in world coordinates: terrain, building shells, static objects and
        /// scenery of the landblock and of the border strip of its neighbors (see MeshGeometryCollector.LoadSurface).
        /// Interior cells are only used to cut the terrain out of building interiors; their geometry goes into their own
        /// group meshes.
        /// </summary>
        public static NavMeshGeometry LoadSurfaceGeometry(uint landblockId, IEnumerable<SurfaceSource> sources)
        {
            var collector = new MeshGeometryCollector(new List<EnvCell>());
            collector.LoadSurface(landblockId, sources);

            var geometry = FromCollector(collector);
            if (geometry == null)
                return null;

            // a volume's area replaces the one TerrainPinch.Open marks, and routes need the pinch's: no road over a pinch
            foreach (var volume in collector.RoadVolumes.Where(v => !collector.Pinches.Any(p => IsNear(v, p.Vertex))))
                geometry.AddConvexVolume(volume);
            foreach (var source in sources)
                geometry.AddDoorVolumes(DoorArea.GetDoors(source.LandblockId, GeometryHelpers.GetLandblockOrigin(source.LandblockId)));
            geometry.NeighborObjectsInside = collector.NeighborObjectsInside;
            geometry.Pinches = collector.Pinches;
            geometry.WaterAreas = collector.WaterAreas;
            geometry.IsSea = collector.IsSea;

            return geometry;
        }

        private static NavMeshGeometry FromCollector(MeshGeometryCollector collector)
        {
            if (collector.Vertices.Count == 0)
                return null;

            collector.GetMeshArrays(out var vertices, out var faces);
            return new NavMeshGeometry(vertices, faces);
        }

        public NavMeshGeometry(float[] vertices, int[] faces)
        {
            Vertices = vertices;
            Faces = faces;

            bmin = vertices.ToVec3();
            bmax = vertices.ToVec3();
            for (int i = 1; i < vertices.Length / 3; i++)
            {
                bmin = RcVec3f.Min(bmin, vertices.ToVec3(i * 3));
                bmax = RcVec3f.Max(bmax, vertices.ToVec3(i * 3));
            }

            mesh = new RcTriMesh(vertices, faces);
            meshes = new[] { mesh };
        }

        public RcTriMesh GetMesh()
        {
            return mesh;
        }

        public IEnumerable<RcTriMesh> Meshes()
        {
            return meshes;
        }

        public RcVec3f GetMeshBoundsMin()
        {
            return bmin;
        }

        public RcVec3f GetMeshBoundsMax()
        {
            return bmax;
        }

        /// <summary>
        /// The volumes that mark areas of the mesh: the opening aprons (see OpeningApron) and the roads (see RoadArea).
        /// </summary>
        public IList<RcConvexVolume> ConvexVolumes()
        {
            return volumes;
        }

        public void AddConvexVolume(RcConvexVolume convexVolume)
        {
            volumes.Add(convexVolume);
        }

        /// <summary>
        /// True if the point is within a pinch's neck of the volume's bounds, horizontally (Recast space).
        /// </summary>
        private static bool IsNear(RcConvexVolume volume, Vector3 point)
        {
            const float margin = 1.5f;
            var xs = volume.verts.Where((_, i) => i % 3 == 0);
            var zs = volume.verts.Where((_, i) => i % 3 == 2);
            return point.X >= xs.Min() - margin && point.X <= xs.Max() + margin && point.Z >= zs.Min() - margin && point.Z <= zs.Max() + margin;
        }

        /// <summary>
        /// Adds the volumes of the doors that reach into the geometry's bounds. One elsewhere would mark nothing, but
        /// would change the fingerprint.
        /// </summary>
        private void AddDoorVolumes(IEnumerable<DoorPlacement> doors)
        {
            foreach (var door in doors)
            {
                var volume = DoorArea.GetVolume(door);

                var (min, max) = GeometryHelpers.GetBounds(door.Footprint);
                if (max.X < bmin.X || min.X > bmax.X || max.Y < bmin.Z || min.Y > bmax.Z || volume.hmax < bmin.Y || volume.hmin > bmax.Y)
                    continue;

                AddConvexVolume(volume);
            }
        }

        /// <summary>
        /// A hash of the triangles, volumes, pinches and water, all a mesh is built from besides the build settings. It changes
        /// with any dat edit that reaches the geometry, and with changes to how the geometry is collected.
        /// </summary>
        public ulong GetFingerprint()
        {
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                hash.AppendData(MemoryMarshal.AsBytes(Vertices.AsSpan()));
                hash.AppendData(MemoryMarshal.AsBytes(Faces.AsSpan()));

                Span<float> heights = stackalloc float[2];
                Span<int> area = stackalloc int[2];
                foreach (var volume in volumes)
                {
                    heights[0] = volume.hmin;
                    heights[1] = volume.hmax;
                    area[0] = volume.areaMod.Value;
                    area[1] = volume.areaMod.Mask;
                    hash.AppendData(MemoryMarshal.AsBytes(volume.verts.AsSpan()));
                    hash.AppendData(MemoryMarshal.AsBytes(heights));
                    hash.AppendData(MemoryMarshal.AsBytes(area));
                }

                // only where there are pinches, so other tiles keep their fingerprints
                if (Pinches.Count > 0)
                {
                    hash.AppendData(BitConverter.GetBytes(TerrainPinch.Version));
                    hash.AppendData(MemoryMarshal.AsBytes(Pinches.ToArray().AsSpan()));
                }

                if (WaterAreas.Count > 0)
                {
                    hash.AppendData(BitConverter.GetBytes(WaterArea.Version));
                    hash.AppendData(MemoryMarshal.AsBytes(WaterAreas.ToArray().AsSpan()));
                }

                return BitConverter.ToUInt64(hash.GetHashAndReset(), 0);
            }
        }

        // Off-mesh connections are part of IRcInputGeomProvider, but none come from the geometry: the ledge drops are found
        // on the built mesh and handed to Detour directly (see NavMeshBuilder).

        public List<RcOffMeshConnection> GetOffMeshConnections()
        {
            return new List<RcOffMeshConnection>();
        }

        public void AddOffMeshConnection(RcVec3f start, RcVec3f end, float radius, bool bidir, int area, int flags)
        {
            throw new NotSupportedException("off-mesh connections are added when the mesh is built, see NavMeshBuilder");
        }

        public void RemoveOffMeshConnections(Predicate<RcOffMeshConnection> filter)
        {
        }
    }
}
