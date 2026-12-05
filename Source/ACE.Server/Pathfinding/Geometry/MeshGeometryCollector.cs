using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using DotRecast.Recast;
using System;
using System.Collections.Generic;
using System.Linq;
using Environment = ACE.DatLoader.FileTypes.Environment;
using Frame = ACE.DatLoader.Entity.Frame;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// One landblock's contribution to an outdoor tile: the tile's own landblock, or a neighbor whose edge strip
    /// forms the tile's border.
    /// </summary>
    public class SurfaceSource
    {
        /// <summary>
        /// The landblock, in the format 0xAAAA0000
        /// </summary>
        public uint LandblockId { get; }

        /// <summary>
        /// The terrain, buildings, static objects and scenery. A detached landblock (see
        /// Physics.Common.Landblock.CreateDetached) that nothing else uses.
        /// </summary>
        public ACE.Server.Physics.Common.Landblock Landblock { get; }

        /// <summary>
        /// The interior cells of its buildings and caves, used to cut the terrain out of their interiors.
        /// </summary>
        public List<EnvCell> InteriorCells { get; }

        public SurfaceSource(uint landblockId, ACE.Server.Physics.Common.Landblock landblock, List<EnvCell> interiorCells)
        {
            LandblockId = landblockId & 0xFFFF0000;
            Landblock = landblock;
            InteriorCells = interiorCells ?? new List<EnvCell>();
        }
    }

    /// <summary>
    /// Collects the polygons a navmesh is built from, as indexed vertices in Recast space (y up): the cells and static
    /// objects of an interior cell group (see LoadCells), or the outdoors around a landblock (see LoadSurface), plus
    /// opening aprons.
    /// </summary>
    internal sealed class MeshGeometryCollector
    {
        public List<Vector3> Vertices { get; } = new List<Vector3>();
        public List<List<int>> Polygons { get; } = new List<List<int>>();

        /// <summary>
        /// The volumes that mark the road of the terrain cells loaded by LoadSurface (see RoadArea).
        /// </summary>
        public List<RcConvexVolume> RoadVolumes { get; } = new List<RcConvexVolume>();

        public List<WaterArea> WaterAreas { get; } = new List<WaterArea>();

        /// <summary>
        /// True if the tile's own landblock is entirely water, which physics blocks.
        /// </summary>
        public bool IsSea { get; private set; }

        /// <summary>
        /// The pinches of the terrain loaded by LoadSurface, on the tile's own landblock and its edges, in Recast space.
        /// </summary>
        public List<TerrainPinch> Pinches { get; } = new List<TerrainPinch>();

        private readonly List<(Vector3 a, Vector3 b, Vector3 c)> terrainTriangles = new List<(Vector3, Vector3, Vector3)>();

        /// <summary>
        /// Set by LoadSurface when a neighbor's building or static object reaches into the tile's own landblock (a bridge
        /// end, a wall on the border). Scenery doesn't count. Tested on polygon bounds, so it can only err towards true.
        /// </summary>
        public bool NeighborObjectsInside { get; private set; }

        public List<EnvCell> Cells { get; }

        public MeshGeometryCollector(List<EnvCell> cells)
        {
            Cells = cells;
        }

        public void LoadCells()
        {
            var cellsById = new Dictionary<uint, EnvCell>();
            foreach (var cell in Cells)
                cellsById[cell.Id] = cell;

            foreach (var cell in Cells)
            {
                LoadEnvironment(cell.EnvironmentId, cell.Position, cell.CellStructure);

                if (cell.StaticObjects == null)
                    continue;

                foreach (var staticObject in cell.StaticObjects)
                {
                    // the physics object the server creates for the static (EnvCell.init_static_objects), so its shape
                    // is posed, scaled and chosen exactly as the server's
                    var obj = ACE.Server.Physics.PhysicsObj.makeObject(staticObject.Id, 0, false);
                    obj.set_initial_frame(new ACE.Server.Physics.Animation.AFrame(staticObject.Frame));

                    // collect the static's polygons, then keep only what the server can collide with
                    var polygons = GetCollisionPolygons(obj, Vector3.Zero, false).Select(p => ToMeshPolygon(p)).ToList();
                    AddCellStatic(polygons, cell, cellsById);
                }
            }
        }

        #region Cell statics

        /// <summary>
        /// Clip boxes are grown by this much, so geometry on a cell's boundary (a shelf against a wall) stays whole.
        /// </summary>
        private const float CellClipMargin = 0.05f;

        private readonly Dictionary<uint, CellClipBox> cellClipBoxes = new Dictionary<uint, CellClipBox>();

        /// <summary>
        /// A cell's volume, approximated by the bounding box of its structure in the cell's own frame: an oriented box
        /// in landblock coordinates.
        /// </summary>
        private sealed class CellClipBox
        {
            public Vector3 Origin;
            public Vector3[] Axes;
            public Vector3 Min;
            public Vector3 Max;

            /// <summary>
            /// The box's bounds in landblock coordinates, for quick overlap tests.
            /// </summary>
            public Vector3 WorldMin;
            public Vector3 WorldMax;

            public bool Overlaps(Vector3 min, Vector3 max)
            {
                return min.X <= WorldMax.X && max.X >= WorldMin.X && min.Y <= WorldMax.Y && max.Y >= WorldMin.Y && min.Z <= WorldMax.Z && max.Z >= WorldMin.Z;
            }

            /// <summary>
            /// The part of a convex polygon inside the box (Sutherland-Hodgman against its six faces). Keeps the
            /// winding. Returns fewer than 3 points if nothing is inside.
            /// </summary>
            public List<Vector3> Clip(List<Vector3> polygon)
            {
                var result = polygon;
                for (var axis = 0; axis < 3 && result.Count >= 3; axis++)
                {
                    var a = Axes[axis];
                    var lo = GetComponent(Min, axis);
                    var hi = GetComponent(Max, axis);
                    result = ClipToPlane(result, p => Vector3.Dot(p - Origin, a) - lo);
                    if (result.Count >= 3)
                        result = ClipToPlane(result, p => hi - Vector3.Dot(p - Origin, a));
                }
                return result;
            }

            private static float GetComponent(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

            /// <summary>
            /// Keeps the part of a polygon where inside(p) >= 0.
            /// </summary>
            private static List<Vector3> ClipToPlane(List<Vector3> polygon, Func<Vector3, float> inside)
            {
                var output = new List<Vector3>(polygon.Count + 2);
                for (var i = 0; i < polygon.Count; i++)
                {
                    var current = polygon[i];
                    var previous = polygon[(i + polygon.Count - 1) % polygon.Count];
                    var dc = inside(current);
                    var dp = inside(previous);

                    if (dc >= 0f)
                    {
                        if (dp < 0f)
                            output.Add(Vector3.Lerp(previous, current, dp / (dp - dc)));
                        output.Add(current);
                    }
                    else if (dp >= 0f)
                        output.Add(Vector3.Lerp(previous, current, dp / (dp - dc)));
                }
                return output;
            }
        }

        private CellClipBox GetCellClipBox(EnvCell cell)
        {
            if (cellClipBoxes.TryGetValue(cell.Id, out var box))
                return box;

            box = null;
            var environment = DatManager.PortalDat.ReadFromDat<Environment>(cell.EnvironmentId);
            if (environment?.Cells != null && environment.Cells.TryGetValue(cell.CellStructure, out var cellStruct) && cellStruct.VertexArray.Vertices.Count > 0)
            {
                var (min, max) = GeometryHelpers.GetBounds(cellStruct.VertexArray.Vertices.Values.Select(v => v.Origin));
                min -= new Vector3(CellClipMargin);
                max += new Vector3(CellClipMargin);

                var frame = cell.Position;
                box = new CellClipBox
                {
                    Origin = frame.Origin,
                    Axes = new[] { Vector3.Transform(Vector3.UnitX, frame.Orientation), Vector3.Transform(Vector3.UnitY, frame.Orientation), Vector3.Transform(Vector3.UnitZ, frame.Orientation) },
                    Min = min,
                    Max = max,
                    WorldMin = new Vector3(float.MaxValue),
                    WorldMax = new Vector3(float.MinValue)
                };

                for (var corner = 0; corner < 8; corner++)
                {
                    var local = new Vector3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
                    var world = frame.LocalToGlobal(local);
                    box.WorldMin = Vector3.Min(box.WorldMin, world);
                    box.WorldMax = Vector3.Max(box.WorldMax, world);
                }
            }

            cellClipBoxes[cell.Id] = box;
            return box;
        }

        /// <summary>
        /// Adds a static object of an interior cell, clipped to the cells the server registers it in for collision.
        /// The server only tests a static against objects in those cells (EnvCell.find_transit_cells: its own cell,
        /// the connected cells its bounds reach into, and the outdoor cells when it reaches through a portal to the
        /// outside). Geometry outside them can't block anything, like the lower half of a collision box that hangs
        /// through a floor. A static that reaches outside is kept whole.
        /// </summary>
        private void AddCellStatic(List<List<Vector3>> polygons, EnvCell cell, Dictionary<uint, EnvCell> cellsById)
        {
            if (polygons.Count == 0)
                return;

            var (min, max) = GeometryHelpers.GetBounds(polygons.SelectMany(p => p));

            var boxes = new List<CellClipBox>();
            var visited = new HashSet<uint>();
            var queue = new Queue<EnvCell>();
            queue.Enqueue(cell);
            visited.Add(cell.Id);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                var box = GetCellClipBox(current);
                if (box == null || ReachesOutside(current, min, max))
                {
                    AddAll(polygons);
                    return;
                }
                boxes.Add(box);

                if (current.CellPortals == null)
                    continue;

                foreach (var portal in current.CellPortals)
                {
                    if (portal.OtherCellId == 0xFFFF)
                        continue;

                    var otherId = (current.Id & 0xFFFF0000) | portal.OtherCellId;
                    if (!visited.Add(otherId) || !cellsById.TryGetValue(otherId, out var other))
                        continue;

                    var otherBox = GetCellClipBox(other);
                    if (otherBox == null || otherBox.Overlaps(min, max))
                        queue.Enqueue(other);
                }
            }

            foreach (var polygon in polygons)
            {
                foreach (var box in boxes)
                {
                    var clipped = box.Clip(polygon);
                    if (clipped.Count >= 3)
                        AddTransformedPolygon(clipped);
                }
            }
        }

        private void AddAll(List<List<Vector3>> polygons)
        {
            foreach (var polygon in polygons)
                AddTransformedPolygon(polygon);
        }

        /// <summary>
        /// True if bounds (in landblock coordinates) reach past one of a cell's portals to the outside, where the
        /// server would register a static in the outdoor cells too.
        /// </summary>
        private bool ReachesOutside(EnvCell cell, Vector3 min, Vector3 max)
        {
            if (cell.CellPortals == null || !cell.CellPortals.Any(p => p.OtherCellId == 0xFFFF))
                return false;

            var environment = DatManager.PortalDat.ReadFromDat<Environment>(cell.EnvironmentId);
            if (environment?.Cells == null || !environment.Cells.TryGetValue(cell.CellStructure, out var cellStruct))
                return true;

            var frame = cell.Position;
            var cellCenter = GeometryHelpers.GetCellCenter(cellStruct, frame);

            foreach (var portal in cell.CellPortals.Where(p => p.OtherCellId == 0xFFFF))
            {
                if (!cellStruct.Polygons.TryGetValue(portal.PolygonId, out var polygon) || polygon.VertexIds.Count < 3)
                    return true;

                var points = polygon.VertexIds.Select(v => frame.LocalToGlobal(cellStruct.VertexArray.Vertices[(ushort)v].Origin)).ToList();
                var center = points.Aggregate(Vector3.Zero, (a, b) => a + b) / points.Count;

                var normal = GeometryHelpers.GetPolygonNormal(points);
                if (normal == Vector3.Zero)
                    continue; // no area
                if (Vector3.Dot(normal, cellCenter - center) > 0f)
                    normal = -normal; // point out of the cell

                // any corner of the bounds past the portal's plane, on the outside
                for (var corner = 0; corner < 8; corner++)
                {
                    var c = new Vector3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
                    if (Vector3.Dot(c - center, normal) > 0f)
                        return true;
                }
            }

            return false;
        }

        #endregion

        /// <summary>
        /// Adds the physics polygons of one cell structure of an environment, posed by the frame.
        /// </summary>
        private void LoadEnvironment(uint cellFileIndex, Frame frame, int cellStructure)
        {
            var environment = DatManager.PortalDat.ReadFromDat<Environment>(cellFileIndex);

            var cellStruct = environment.Cells[(uint)cellStructure];
            foreach (var poly in cellStruct.PhysicsPolygons.Values)
                AddPolygon(poly.VertexIds.Select(v => cellStruct.VertexArray.Vertices[(ushort)v].Origin).ToList(), frame);
        }

        /// <summary>
        /// Adds the floor of an opening apron (see OpeningApron) for each opening in a wall.
        /// </summary>
        public void AddOpeningAprons(IEnumerable<CellGroupOpening> openings, AgentSize agentSize)
        {
            foreach (var opening in openings)
                AddPolygon(OpeningApron.GetFloor(opening, agentSize));
        }

        /// <summary>
        /// How much geometry has been added so far, to go back to with Truncate.
        /// </summary>
        public (int vertices, int polygons) GetMark()
        {
            return (Vertices.Count, Polygons.Count);
        }

        /// <summary>
        /// Removes the geometry added since a mark (see GetMark), e.g. one agent size's opening aprons, so the same
        /// loaded cells can get another size's.
        /// </summary>
        public void Truncate((int vertices, int polygons) mark)
        {
            for (var i = mark.vertices; i < Vertices.Count; i++)
                vertexLookup.Remove(Vertices[i]);

            Vertices.RemoveRange(mark.vertices, Vertices.Count - mark.vertices);
            Polygons.RemoveRange(mark.polygons, Polygons.Count - mark.polygons);
        }

        /// <summary>
        /// A polygon as the mesh has it: posed by the frame if there is one, with its winding reversed.
        /// </summary>
        private static List<Vector3> ToMeshPolygon(List<Vector3> vertices, Frame frame = null)
        {
            var points = new List<Vector3>(vertices.Count);
            for (var i = 0; i < vertices.Count; i++)
            {
                var vertex = vertices[vertices.Count - 1 - i];
                if (frame != null)
                    vertex = frame.LocalToGlobal(vertex);
                points.Add(vertex);
            }
            return points;
        }

        /// <summary>
        /// Adds a polygon, posed by the frame if there is one, with its winding reversed (see ToMeshPolygon).
        /// </summary>
        private void AddPolygon(List<Vector3> vertices, Frame frame = null)
        {
            AddTransformedPolygon(ToMeshPolygon(vertices, frame));
        }

        /// <summary>
        /// Adds a polygon already in landblock coordinates (in the winding ToMeshPolygon produces) to the mesh arrays.
        /// </summary>
        private void AddTransformedPolygon(List<Vector3> points)
        {
            var poly = new List<int>(points.Count);
            foreach (var point in points)
            {
                // Recast space: y up
                var vertex = new Vector3(point.X, point.Z, point.Y);

                if (!vertexLookup.TryGetValue(vertex, out var index))
                {
                    index = Vertices.Count;
                    Vertices.Add(vertex);
                    vertexLookup.Add(vertex, index);
                }
                poly.Add(index);
            }
            Polygons.Add(poly);
        }

        private readonly Dictionary<Vector3, int> vertexLookup = new Dictionary<Vector3, int>();

        /// <summary>
        /// Returns the geometry as recast-ready arrays (Y up), with polygons fan-triangulated.
        /// </summary>
        public void GetMeshArrays(out float[] vertices, out int[] faces)
        {
            vertices = new float[Vertices.Count * 3];
            for (var i = 0; i < Vertices.Count; i++)
            {
                vertices[i * 3] = Vertices[i].X;
                vertices[i * 3 + 1] = Vertices[i].Y;
                vertices[i * 3 + 2] = Vertices[i].Z;
            }

            var tris = new List<int>(Polygons.Count * 3);
            foreach (var poly in Polygons)
            {
                for (var i = 2; i < poly.Count; i++)
                {
                    tris.Add(poly[0]);
                    tris.Add(poly[i - 1]);
                    tris.Add(poly[i]);
                }
            }
            faces = tris.ToArray();
        }

        #region Surface

        /// <summary>
        /// Size of the terrain sub-quads used around buildings, so terrain can be cut out of building interiors.
        /// </summary>
        private const float TerrainSubdivisionSize = 0.5f;

        /// <summary>
        /// A water patch covers floor this far above and below its terrain, so a pier or bridge higher up stays ground.
        /// </summary>
        private const float WaterMarkHeight = 0.5f;

        /// <summary>
        /// Terrain this far below an interior floor (or anywhere above it, up to the cell's ceiling) is removed.
        /// The smallest agent height (Human): terrain closer under a floor than this leaves too little headroom to walk
        /// on anyway. Terrain above the ceiling stays, however close: it is the ground over a
        /// cellar (B2A1's yard lies 0.2 m over one).
        /// </summary>
        private const float TerrainCutBelowFloor = 2.0f;

        /// <summary>
        /// How far past its own landblock the geometry of an outdoor tile reaches into its neighbors. Must cover the
        /// Recast border (the agent radius plus 3 cells, 2.5m for the Large agent): the walkable area at the
        /// landblock edge is then eroded against the neighbor's obstacles, and the tile's edge polys line up with the
        /// neighbor tile's, so Detour links them.
        /// </summary>
        public const float SurfaceMargin = 4.0f;

        /// <summary>
        /// Objects of a neighbor whose origin is further than this outside the margin are skipped without looking at
        /// their polygons. Generous, as building shells can be large.
        /// </summary>
        private const float MaxObjectReach = 64.0f;

        /// <summary>
        /// The 2D bounds of a cell footprint's floors, in world coordinates.
        /// </summary>
        private class FootprintBounds
        {
            private bool hasData = false;

            public float MinX { get; set; }
            public float MaxX { get; set; }
            public float MinY { get; set; }
            public float MaxY { get; set; }

            public bool ContainsPoint2D(Vector3 loc)
            {
                return loc.X >= MinX && loc.X <= MaxX && loc.Y >= MinY && loc.Y <= MaxY;
            }

            public bool IntersectsRect(float minX, float minY, float maxX, float maxY)
            {
                return hasData && maxX >= MinX && minX <= MaxX && maxY >= MinY && minY <= MaxY;
            }

            public void Add(Vector3 pv)
            {
                if (!hasData || pv.X < MinX)
                    MinX = pv.X;
                if (!hasData || pv.Y < MinY)
                    MinY = pv.Y;

                if (!hasData || pv.X > MaxX)
                    MaxX = pv.X;
                if (!hasData || pv.Y > MaxY)
                    MaxY = pv.Y;

                hasData = true;
            }
        }

        private class CellFootprint
        {
            public FootprintBounds Bounds = new FootprintBounds();
            public List<Vector3[]> Floors = new List<Vector3[]>();
            public List<Vector3> FloorNormals = new List<Vector3>();
            public List<Vector3[]> Ceilings = new List<Vector3[]>();
            public List<Vector3> CeilingNormals = new List<Vector3>();
            public float MaxZ = float.MinValue;
        }

        /// <summary>
        /// The world rect (x, y) the surface geometry is clipped to: the tile's landblock plus SurfaceMargin.
        /// </summary>
        private float clipMinX, clipMinY, clipMaxX, clipMaxY;

        /// <summary>
        /// The world (x, y) of the tile's own landblock's corner.
        /// </summary>
        private Vector2 ownMin;

        private readonly WaterDepthField waterDepths = new WaterDepthField();

        /// <summary>
        /// Exports the outdoors around one landblock, for its outdoor tile: terrain, building exterior shells, static
        /// objects and scenery of the landblock itself and of the strip of each neighbor within SurfaceMargin of it.
        /// Interior cells are not part of it; each connected group of interior cells gets its own mesh, so spaces that
        /// overlap without being connected never end up in the same heightfield. They are only used to cut the terrain
        /// out of building interiors. Everything is in world coordinates (see GeometryHelpers.GetLandblockOrigin).
        /// </summary>
        public void LoadSurface(uint landblockId, IEnumerable<SurfaceSource> sources)
        {
            var origin = GeometryHelpers.GetLandblockOrigin(landblockId);

            clipMinX = origin.X - SurfaceMargin;
            clipMinY = origin.Y - SurfaceMargin;
            clipMaxX = origin.X + ACE.Entity.Position.BlockLength + SurfaceMargin;
            clipMaxY = origin.Y + ACE.Entity.Position.BlockLength + SurfaceMargin;
            ownMin = new Vector2(origin.X, origin.Y);

            // a cell's depth ramps depend on its neighbors', also across landblocks
            foreach (var source in sources)
            {
                var corner = GeometryHelpers.GetLandblockOrigin(source.LandblockId);
                waterDepths.Add(source.Landblock, new Vector2(corner.X, corner.Y));
            }

            foreach (var source in sources)
            {
                var isOwn = source.LandblockId == (landblockId & 0xFFFF0000);

                var landblock = source.Landblock;

                foreach (var building in landblock.Buildings ?? Enumerable.Empty<ACE.Server.Physics.PhysicsObj>())
                    NeighborObjectsInside |= AddPhysicsObj(building, source.LandblockId, true, isOwn) && !isOwn;

                foreach (var obj in landblock.StaticObjects ?? Enumerable.Empty<ACE.Server.Physics.PhysicsObj>())
                    NeighborObjectsInside |= AddPhysicsObj(obj, source.LandblockId, false, isOwn) && !isOwn;

                foreach (var obj in landblock.Scenery ?? Enumerable.Empty<ACE.Server.Physics.PhysicsObj>())
                    AddPhysicsObj(obj, source.LandblockId, false, isOwn);

                LoadTerrain(source.LandblockId, landblock, BuildFootprints(source.LandblockId, source.InteriorCells));
            }

            // Recast space: y up
            foreach (var pinch in TerrainPinch.Find(terrainTriangles, ownMin, ownMin + new Vector2(ACE.Entity.Position.BlockLength)))
                Pinches.Add(new TerrainPinch { Vertex = new Vector3(pinch.Vertex.X, pinch.Vertex.Z - waterDepths.GetDepth(pinch.Vertex.X, pinch.Vertex.Y), pinch.Vertex.Y), Direction = new Vector3(pinch.Direction.X, pinch.Direction.Z, pinch.Direction.Y) });
        }

        private bool IntersectsClip(float minX, float minY, float maxX, float maxY)
        {
            return maxX >= clipMinX && minX <= clipMaxX && maxY >= clipMinY && minY <= clipMaxY;
        }

        /// <summary>
        /// Adds a polygon given in world coordinates, unless it lies entirely outside the clip rect. True if it reaches
        /// into the tile's own landblock (touching its edge doesn't count).
        /// </summary>
        private bool AddSurfacePolygon(List<Vector3> points)
        {
            var (min, max) = GeometryHelpers.GetBounds(points);
            if (!IntersectsClip(min.X, min.Y, max.X, max.Y))
                return false;

            AddPolygon(points);
            return max.X > ownMin.X && min.X < ownMin.X + ACE.Entity.Position.BlockLength && max.Y > ownMin.Y && min.Y < ownMin.Y + ACE.Entity.Position.BlockLength;
        }

        /// <summary>
        /// Adds the collision shape of a physics object (see GetCollisionPolygons), in world coordinates.
        /// </summary>
        /// <param name="sourceLandblockId">The landblock whose object list holds the object</param>
        /// <param name="isOwn">True for the tile's own landblock, whose objects are never skipped by distance</param>
        /// <returns>True if the shape reaches into the tile's own landblock</returns>
        private bool AddPhysicsObj(ACE.Server.Physics.PhysicsObj obj, uint sourceLandblockId, bool isBuilding, bool isOwn)
        {
            if (obj?.Position?.Frame == null)
                return false;

            // Objects are occasionally re-parented to a neighboring landblock (AdjustToOutside), which puts their
            // frame in that landblock's coordinates: the frame is relative to the landblock of their own cell.
            var offset = GeometryHelpers.GetLandblockOrigin(obj.Position.ObjCellID != 0 ? obj.Position.ObjCellID : sourceLandblockId);

            if (!isOwn)
            {
                var at = obj.Position.Frame.Origin + offset;
                if (!IntersectsClip(at.X - MaxObjectReach, at.Y - MaxObjectReach, at.X + MaxObjectReach, at.Y + MaxObjectReach))
                    return false;
            }

            var inside = false;
            foreach (var polygon in GetCollisionPolygons(obj, offset, isBuilding))
                inside |= AddSurfacePolygon(polygon);
            return inside;
        }

        /// <summary>
        /// An object whose collision is only spheres, none larger than this radius, is left out of the navmesh
        /// geometry: clutter such as bottles and books. One that small can't block a passage in the physics: on the
        /// floor a creature steps over it, and anywhere else its spheres slide past. But the mesh keeps a whole agent
        /// radius from it across the agent's height, which can cut a narrow way like a stair (e.g. landblock 0xCE95).
        /// All such objects in the dat are a single sphere.
        /// </summary>
        private const float SmallObstacleSphereRadius = 0.2f;

        /// <summary>
        /// The collision shape of a physics object as polygons, following the same rules the physics engine uses
        /// (PhysicsObj.FindObjCollisions): part BSP polygons when the object has a physics BSP, otherwise cylinder
        /// spheres, otherwise spheres. Posed and scaled as the object is, in the coordinates of its frame plus offset.
        /// Nothing for an ethereal object, nor for one of only small spheres (see SmallObstacleSphereRadius).
        /// </summary>
        /// <param name="usePolygons">Use the part BSP polygons whatever the object's state, as for buildings</param>
        public static IEnumerable<List<Vector3>> GetCollisionPolygons(ACE.Server.Physics.PhysicsObj obj, Vector3 offset, bool usePolygons)
        {
            if (obj?.PartArray == null || obj.Position?.Frame == null)
                yield break;

            if (obj.State.HasFlag(ACE.Entity.Enum.PhysicsState.Ethereal))
                yield break;

            if (usePolygons || obj.State.HasFlag(ACE.Entity.Enum.PhysicsState.HasPhysicsBSP))
            {
                foreach (var part in obj.PartArray.Parts)
                {
                    if (part?.GfxObj?.PhysicsBSP == null || part.Pos?.Frame == null)
                        continue;

                    var gfxObj = DatManager.PortalDat.ReadFromDat<GfxObj>(part.GfxObj.ID);
                    if (gfxObj?.PhysicsPolygons == null)
                        continue;

                    var frame = part.Pos.Frame;
                    var scale = part.GfxObjScale;

                    foreach (var poly in gfxObj.PhysicsPolygons.Values)
                        yield return poly.VertexIds.Select(v => frame.LocalToGlobal(gfxObj.VertexArray.Vertices[(ushort)v].Origin * scale) + offset).ToList();
                }
                yield break;
            }

            var objFrame = obj.Position.Frame;
            var objScale = obj.Scale;

            var cylSpheres = obj.PartArray.GetCylSphere();
            if (cylSpheres != null && cylSpheres.Count > 0)
            {
                foreach (var cylSphere in cylSpheres)
                {
                    foreach (var poly in ShapeTriangles.CylSphere(cylSphere.LowPoint * objScale, cylSphere.Height * objScale, cylSphere.Radius * objScale))
                        yield return poly.Select(p => objFrame.LocalToGlobal(p) + offset).ToList();
                }
                yield break;
            }

            var spheres = obj.PartArray.GetSphere();
            if (spheres != null && spheres.Count > 0)
            {
                if (spheres.All(s => s.Radius * objScale <= SmallObstacleSphereRadius))
                    yield break;

                foreach (var sphere in spheres)
                {
                    foreach (var poly in ShapeTriangles.Sphere(sphere.Center * objScale, sphere.Radius * objScale))
                        yield return poly.Select(p => objFrame.LocalToGlobal(p) + offset).ToList();
                }
            }
        }

        /// <summary>
        /// Collects the floor polygons and height range of a landblock's interior cells near the clip rect, in world
        /// coordinates. Used to cut the terrain out of building interiors.
        /// </summary>
        private List<CellFootprint> BuildFootprints(uint landblockId, List<EnvCell> cells)
        {
            var footprints = new List<CellFootprint>();
            var floorZ = ACE.Server.Physics.PhysicsGlobals.FloorZ;
            var origin = GeometryHelpers.GetLandblockOrigin(landblockId);

            foreach (var cell in cells)
            {
                // physics only checks the terrain from a cell next to its outside portal, and the outdoors never enters
                // a cell but through a building portal: ground over a cellar or cave that can't see outside stays ground
                if (cell == null || !cell.SeenOutside)
                    continue;

                var environment = DatManager.PortalDat.ReadFromDat<Environment>(cell.EnvironmentId);
                if (environment == null || !environment.Cells.TryGetValue(cell.CellStructure, out var cellStruct))
                    continue;

                var footprint = new CellFootprint();

                // a stairwell is a portal in the floor, not a physics polygon: without it the terrain stays in the hole
                var portalIds = cell.CellPortals.Where(p => p.OtherCellId != 0xFFFF).Select(p => p.PolygonId).ToHashSet();
                var polygons = cellStruct.PhysicsPolygons.Values.Select(p => (poly: p, portal: false))
                    .Concat(cellStruct.Polygons.Where(kv => portalIds.Contains(kv.Key)).Select(kv => (poly: kv.Value, portal: true)));

                foreach (var (poly, portal) in polygons)
                {
                    if (poly.VertexIds.Count < 3)
                        continue;

                    var points = poly.VertexIds.Select(v => cell.Position.LocalToGlobal(cellStruct.VertexArray.Vertices[(ushort)v].Origin) + origin).ToArray();

                    foreach (var p in points)
                        footprint.MaxZ = Math.Max(footprint.MaxZ, p.Z);

                    // portal polygons face either way
                    var normal = GeometryHelpers.GetPolygonNormal(points);
                    if (portal && normal.Z < 0)
                        normal = -normal;

                    if (!portal && normal.Z < -0.01f)
                    {
                        footprint.Ceilings.Add(points);
                        footprint.CeilingNormals.Add(normal);
                    }

                    // walls have no usable 2D outline
                    if (normal.Z < floorZ)
                        continue;

                    footprint.Floors.Add(points);
                    footprint.FloorNormals.Add(normal);
                    foreach (var p in points)
                        footprint.Bounds.Add(p);
                }

                if (footprint.Floors.Count > 0 && footprint.Bounds.IntersectsRect(clipMinX, clipMinY, clipMaxX, clipMaxY))
                    footprints.Add(footprint);
            }

            return footprints;
        }

        private static bool PointInPolygon2D(Vector3[] poly, float x, float y)
        {
            var inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].Y > y) != (poly[j].Y > y)) &&
                    (x < (poly[j].X - poly[i].X) * (y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X))
                    inside = !inside;
            }
            return inside;
        }

        private static float PlaneZ(Vector3[] poly, Vector3 normal, float x, float y)
        {
            return poly[0].Z - (normal.X * (x - poly[0].X) + normal.Y * (y - poly[0].Y)) / normal.Z;
        }

        /// <summary>
        /// True if a terrain point at (x, y, terrainZ) lies inside an interior cell: within a floor's 2D outline,
        /// no more than TerrainCutBelowFloor below that floor and not above the cell's ceiling at (x, y), which is the
        /// lowest ceiling polygon over the floor there, or the cell's top where none covers it (a cave's ceiling
        /// slopes, so its top can be well above the ground over a low part).
        /// </summary>
        private static bool IsInsideInterior(List<CellFootprint> footprints, float x, float y, float terrainZ)
        {
            foreach (var footprint in footprints)
            {
                if (!footprint.Bounds.ContainsPoint2D(new Vector3(x, y, 0)))
                    continue;
                if (terrainZ > footprint.MaxZ)
                    continue;

                for (var i = 0; i < footprint.Floors.Count; i++)
                {
                    var floor = footprint.Floors[i];
                    if (!PointInPolygon2D(floor, x, y))
                        continue;

                    var floorHeight = PlaneZ(floor, footprint.FloorNormals[i], x, y);
                    if (terrainZ < floorHeight - TerrainCutBelowFloor)
                        continue;

                    var ceilingHeight = footprint.MaxZ;
                    for (var c = 0; c < footprint.Ceilings.Count; c++)
                    {
                        var ceiling = footprint.Ceilings[c];
                        if (!PointInPolygon2D(ceiling, x, y))
                            continue;

                        var z = PlaneZ(ceiling, footprint.CeilingNormals[c], x, y);
                        if (z > floorHeight && z < ceilingHeight)
                            ceilingHeight = z;
                    }

                    if (terrainZ <= ceilingHeight)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Adds the terrain cells of a landblock that overlap the clip rect, in world coordinates, triangulated exactly
        /// like the physics landblock. Cells overlapping an interior are subdivided and any sub-quad entirely inside an
        /// interior is dropped, so terrain doesn't poke through floors.
        /// </summary>
        private void LoadTerrain(uint landblockId, ACE.Server.Physics.Common.LandblockStruct landblock, List<CellFootprint> footprints)
        {
            var vertices = landblock.VertexArray.Vertices;
            var sideCells = landblock.SideCellCount;
            var sideVerts = landblock.SideVertexCount;
            var cellLength = (float)ACE.Entity.Position.BlockLength / sideCells;
            var origin = GeometryHelpers.GetLandblockOrigin(landblockId);

            // physics blocks entirely water landblocks (see LandCell), so their terrain gets no mesh
            var isSea = landblock.WaterType == ACE.Server.Physics.Common.LandDefs.WaterType.EntirelyWater;
            IsSea |= isSea && origin.X == ownMin.X && origin.Y == ownMin.Y;

            bool IsRoad(int vx, int vy) => (landblock.Terrain[vx * sideVerts + vy] & 3) != 0;

            bool IsWater(int vx, int vy) => ACE.Server.Physics.Common.LandblockStruct.SurfChar[landblock.Terrain[vx * sideVerts + vy] >> 2 & 0x1F] == 1;

            for (var x = 0; x < sideCells; x++)
            {
                for (var y = 0; y < sideCells; y++)
                {
                    var x0 = origin.X + x * cellLength;
                    var y0 = origin.Y + y * cellLength;

                    if (!IntersectsClip(x0, y0, x0 + cellLength, y0 + cellLength))
                        continue;

                    var z00 = vertices[x * sideVerts + y].Origin.Z;
                    var z10 = vertices[(x + 1) * sideVerts + y].Origin.Z;
                    var z01 = vertices[x * sideVerts + y + 1].Origin.Z;
                    var z11 = vertices[(x + 1) * sideVerts + y + 1].Origin.Z;
                    var swToNeCut = landblock.SWtoNEcut[x * sideCells + y];

                    RoadVolumes.AddRange(RoadArea.GetVolumes(IsRoad(x, y), IsRoad(x, y + 1), IsRoad(x + 1, y), IsRoad(x + 1, y + 1), new Vector2(x0, y0), Math.Min(Math.Min(z00, z10), Math.Min(z01, z11)), Math.Max(Math.Max(z00, z10), Math.Max(z01, z11))));

                    // terrain height at local offset (u, v) within this cell, using the same split as the physics polygons
                    float TerrainZ(float u, float v)
                    {
                        u /= cellLength;
                        v /= cellLength;
                        if (swToNeCut)
                        {
                            if (u >= v)
                                return z00 + (z10 - z00) * u + (z11 - z10) * v;
                            return z00 + (z01 - z00) * v + (z11 - z01) * u;
                        }
                        if (u + v <= 1f)
                            return z00 + (z10 - z00) * u + (z01 - z00) * v;
                        return z11 + (z01 - z11) * (1f - u) + (z10 - z11) * (1f - v);
                    }

                    var relevant = footprints.Where(f => f.Bounds.IntersectsRect(x0 - 1f, y0 - 1f, x0 + cellLength + 1f, y0 + cellLength + 1f)).ToList();

                    var p00 = new Vector3(x0, y0, z00);
                    var p10 = new Vector3(x0 + cellLength, y0, z10);
                    var p01 = new Vector3(x0, y0 + cellLength, z01);
                    var p11 = new Vector3(x0 + cellLength, y0 + cellLength, z11);
                    terrainTriangles.Add(swToNeCut ? (p00, p10, p11) : (p00, p10, p01));
                    terrainTriangles.Add(swToNeCut ? (p00, p11, p01) : (p11, p01, p10));

                    // only after terrainTriangles: pinches are found over every landblock's terrain
                    if (isSea)
                        continue;

                    // as LandblockStruct.calc_water_depth: the quarter of a cell nearest a water vertex is water
                    var half = cellLength / 2;
                    for (var corner = 0; corner < 4; corner++)
                    {
                        var (cx, cy) = (corner >> 1, corner & 1);
                        if (!IsWater(x + cx, y + cy))
                            continue;

                        // the cell's diagonal runs through its center, so a quarter's heights are within its corners'
                        var (u, v) = (cx * half, cy * half);
                        float a = TerrainZ(u, v), b = TerrainZ(u + half, v), c = TerrainZ(u, v + half), d = TerrainZ(u + half, v + half);
                        WaterAreas.Add(new WaterArea(
                            new Vector3(x0 + u, MathF.Min(MathF.Min(a, b), MathF.Min(c, d)) - WaterDepthField.Deepest - WaterMarkHeight, y0 + v),
                            new Vector3(x0 + u + half, MathF.Max(MathF.Max(a, b), MathF.Max(c, d)) + WaterMarkHeight, y0 + v + half)));
                    }

                    // water terrain is lowered to where physics holds a walker
                    var isLevel = waterDepths.IsLevel(new Vector2(x0, y0), out var levelDepth);

                    Vector3 Sunk(Vector3 p) => new Vector3(p.X, p.Y, p.Z - waterDepths.GetDepth(p.X, p.Y));

                    if (relevant.Count == 0 && !isLevel)
                    {
                        // grid lines at the ramps' ends. Symmetric, so the cell's diagonal runs through squares' corners
                        const float reach = WaterDepthField.RampReach;
                        var lines = new[] { 0f, reach, cellLength / 2 - reach, cellLength / 2 + reach, cellLength - reach, cellLength };
                        var squares = lines.Length - 1;

                        Vector3 At(int i, int j) => Sunk(new Vector3(x0 + lines[i], y0 + lines[j], TerrainZ(lines[i], lines[j])));

                        for (var i = 0; i < squares; i++)
                        {
                            for (var j = 0; j < squares; j++)
                            {
                                var a = At(i, j);
                                var b = At(i + 1, j);
                                var c = At(i + 1, j + 1);
                                var d = At(i, j + 1);

                                // each square is split along the terrain's diagonal
                                if (swToNeCut)
                                {
                                    AddPolygon(new List<Vector3>() { a, b, c });
                                    AddPolygon(new List<Vector3>() { a, c, d });
                                }
                                else
                                {
                                    AddPolygon(new List<Vector3>() { a, b, d });
                                    AddPolygon(new List<Vector3>() { d, b, c });
                                }
                            }
                        }
                        continue;
                    }

                    if (relevant.Count == 0)
                    {
                        var sink = new Vector3(0f, 0f, levelDepth);
                        (p00, p10, p01, p11) = (p00 - sink, p10 - sink, p01 - sink, p11 - sink);

                        // counter-clockwise from above (upward facing), matching dat floor polygons
                        if (swToNeCut)
                        {
                            AddPolygon(new List<Vector3>() { p00, p10, p11 });
                            AddPolygon(new List<Vector3>() { p00, p11, p01 });
                        }
                        else
                        {
                            AddPolygon(new List<Vector3>() { p00, p10, p01 });
                            AddPolygon(new List<Vector3>() { p11, p01, p10 });
                        }
                        continue;
                    }

                    var steps = (int)Math.Ceiling(cellLength / TerrainSubdivisionSize);
                    var step = cellLength / steps;

                    var points = new Vector3[steps + 1, steps + 1];
                    var covered = new bool[steps + 1, steps + 1];
                    for (var i = 0; i <= steps; i++)
                    {
                        for (var j = 0; j <= steps; j++)
                        {
                            var u = i * step;
                            var v = j * step;
                            var p = new Vector3(x0 + u, y0 + v, TerrainZ(u, v));
                            points[i, j] = p;
                            covered[i, j] = IsInsideInterior(relevant, p.X, p.Y, p.Z);
                        }
                    }

                    for (var i = 0; i < steps; i++)
                    {
                        for (var j = 0; j < steps; j++)
                        {
                            // only drop a sub-quad when it is entirely inside, so terrain still meets opening thresholds
                            if (covered[i, j] && covered[i + 1, j] && covered[i, j + 1] && covered[i + 1, j + 1])
                                continue;

                            var a = Sunk(points[i, j]);
                            var b = Sunk(points[i + 1, j]);
                            var c = Sunk(points[i + 1, j + 1]);
                            var d = Sunk(points[i, j + 1]);
                            AddPolygon(new List<Vector3>() { a, b, c });
                            AddPolygon(new List<Vector3>() { a, c, d });
                        }
                    }
                }
            }
        }

        #endregion
    }
}
