using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Pathfinding.Geometry;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;

using LandCell = ACE.Server.Physics.Common.LandCell;
using LandDefs = ACE.Server.Physics.Common.LandDefs;
using LScape = ACE.Server.Physics.Common.LScape;
using Position = ACE.Entity.Position;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// Writes the navmesh around a position as DirectX .x meshes, one per colour, for the test plugin to draw over the
    /// game (Decal loads them with D3DXLoadMeshFromX).
    /// </summary>
    public static partial class Pathfinder
    {
        private const float ExportFloorRaise = 0.05f;
        private const float ExportEdgeRaise = 0.08f;

        /// <summary>
        /// The furthest below the terrain a vertex can be for it to be the water's floor (see WaterDepthField).
        /// </summary>
        private const float ExportWaterReach = WaterDepthField.Deepest + 0.3f;

        private sealed class ExportMesh
        {
            public readonly uint Color;
            public readonly List<Vector3> Vertices = new List<Vector3>();
            public readonly List<(int a, int b, int c)> Triangles = new List<(int, int, int)>();

            public ExportMesh(uint color)
            {
                Color = color;
            }

            public void AddTriangle(Vector3 a, Vector3 b, Vector3 c)
            {
                var first = Vertices.Count;
                Vertices.Add(a);
                Vertices.Add(b);
                Vertices.Add(c);
                Triangles.Add((first, first + 1, first + 2));
            }

            /// <summary>
            /// A flat strip along a line, in Recast space (y up).
            /// </summary>
            public void AddStrip(Vector3 a, Vector3 b, float width)
            {
                var side = new Vector3(a.Z - b.Z, 0, b.X - a.X);
                if (side.LengthSquared() < 1e-6f)
                    side = Vector3.UnitX;
                side = Vector3.Normalize(side) * (width / 2);

                AddTriangle(a - side, a + side, b + side);
                AddTriangle(a - side, b + side, b - side);
            }

            /// <summary>
            /// A flat convex polygon (x east, z north) at a height, as a fan round the average of its points.
            /// </summary>
            public void AddFan(Vector2[] outline, float height)
            {
                var middle = Vector2.Zero;
                foreach (var point in outline)
                    middle += point / outline.Length;

                for (var i = 0; i < outline.Length; i++)
                {
                    var next = outline[(i + 1) % outline.Length];
                    AddTriangle(new Vector3(middle.X, height, middle.Y), new Vector3(outline[i].X, height, outline[i].Y), new Vector3(next.X, height, next.Y));
                }
            }
        }

        /// <summary>
        /// Cell groups with a cell origin this far beyond the radius are still looked at: a cell reaches out from its origin.
        /// </summary>
        private const float ExportCellReach = 15f;

        /// <summary>
        /// Exports the polys that reach within radius (horizontally) of the position: of the mesh it is on and, unless that is a
        /// dungeon, of the outdoor mesh and the interiors that connect to the outdoors. Returns the path of the manifest
        /// file: its first line is the origin of the meshes (map north, map east, altitude), then a mesh file and its
        /// colour per line. Null if the position's own mesh isn't loaded (it is then requested). loading counts the other
        /// meshes within the radius left out while they are built, unloadedTiles the landblocks that aren't loaded.
        /// </summary>
        public static string ExportMeshAround(Position location, AgentSize agentSize, float radius, out int polyCount, out int loading, out int unloadedTiles, out int steeredObjects, out int ignoredObjects)
        {
            polyCount = 0;
            loading = 0;
            unloadedTiles = 0;
            steeredObjects = 0;
            ignoredObjects = 0;

            // .x axes are Recast's: x east, y up, z north
            var meshes = new Dictionary<string, ExportMesh>
            {
                { "ground", new ExportMesh(0x5000C000) }, // green
                { "road", new ExportMesh(0x60C08040) }, // brown
                { "water", new ExportMesh(0x802060FF) }, // medium blue
                { "opening", new ExportMesh(0x6000C0FF) }, // light blue
                { "door", new ExportMesh(0x70FF8000) }, // orange
                { "narrow", new ExportMesh(0x70FFE000) }, // yellow
                { "pinch", new ExportMesh(0x90FF00FF) }, // magenta
                { "island", new ExportMesh(0x50808080) }, // gray
                { "edges", new ExportMesh(0xA0FFFFFF) }, // white
                { "walls", new ExportMesh(0xE00040FF) }, // blue
                { "dropedges", new ExportMesh(0xE0FF0000) }, // red
                { "drops", new ExportMesh(0xE0FF40A0) }, // pink
                { "jumps", new ExportMesh(0xE000FFFF) }, // cyan
                { "flights", new ExportMesh(0xE000FF80) }, // spring green
                { "obstacles", new ExportMesh(0x50FF3030) }, // light red
                { "obstaclebodies", new ExportMesh(0x70C01010) }, // dark red
                { "obstaclesignored", new ExportMesh(0x50B0B0FF) } // lavender
            };

            // the exported vertices are relative to the position, in world coordinates
            var center = ToMeshPoint(location.Cell, location.Pos, true);
            var origin = new Vector3(center.X, center.Y, center.Z);

            // an interior mesh is in the coordinates of its landblock
            Vector3 Offset(MeshGroupKey key)
            {
                var landblock = GeometryHelpers.GetLandblockOrigin(key.LandblockId);
                return new Vector3(landblock.X, 0, landblock.Y) - origin;
            }

            var group = GetGroupKey(location);
            using (var lease = AcquireMesh(location, group, agentSize))
            {
                if (lease == null)
                    return null;

                AddExportObstacles(origin, group, agentSize, radius, meshes, out steeredObjects, out ignoredObjects);
                polyCount += AddExportPolys(lease.Query.GetAttachedNavMesh(), Offset(group), radius, meshes, group.IsOutdoor);
            }

            if (TryGetCellGroup(group, out var cellGroup) && !cellGroup.ConnectsToOutside)
                return WriteExport(location, meshes);

            RequestMissingTiles(center, radius, agentSize, out loading, out unloadedTiles);

            if (!group.IsOutdoor)
            {
                using var outdoors = AcquireMesh(location, MeshGroupKey.Outdoors, agentSize);
                if (outdoors != null)
                    polyCount += AddExportPolys(outdoors.Query.GetAttachedNavMesh(), Offset(MeshGroupKey.Outdoors), radius, meshes, true);
            }

            foreach (var key in GetExportInteriors(center, radius))
            {
                if (key == group)
                    continue;

                using var lease = AcquireMesh(location, key, agentSize);
                if (lease != null)
                    polyCount += AddExportPolys(lease.Query.GetAttachedNavMesh(), Offset(key), radius, meshes, false);
                else if (Meshes.TryGetValue(GetMeshId(key.LandblockId, key.Index, agentSize), out var interiorMesh) && interiorMesh.Status == MeshLoadStatus.Loading)
                    loading++;
            }

            return WriteExport(location, meshes);
        }

        /// <summary>
        /// The raise of an object's marks over its base: the footprint over the space round it.
        /// </summary>
        private const float ExportObstacleRaise = 0.2f;

        /// <summary>
        /// Draws the registered objects (see RegisterObstacle) that reach within the radius: the space round each one that
        /// a walker of the agent size can't stand in, which routes are bent round (light red), and the object's own
        /// footprint (dark red). An object steering leaves alone gets its space in lavender. All of them are listed in
        /// obstacles.txt, with why. Whether an object is low or high enough to be left alone is judged from the floor at
        /// its base, as the steering judges it from the floor at the leg.
        /// </summary>
        private static void AddExportObstacles(Vector3 origin, MeshGroupKey group, AgentSize agentSize, float radius, Dictionary<string, ExportMesh> meshes, out int steered, out int ignored)
        {
            steered = 0;
            ignored = 0;

            bool ConnectsOutside(MeshGroupKey key) => key.IsOutdoor || TryGetCellGroup(key, out var cellGroup) && cellGroup.ConnectsToOutside;

            var (agentRadius, climb, height) = (GetAgentRadius(agentSize), GetProfile(agentSize).MaxClimb, GetAgentHeight(agentSize));
            var culture = CultureInfo.InvariantCulture;
            var listed = new List<(float distance, string line)>();
            var seen = new HashSet<uint>();

            try
            {
                foreach (var obstacles in PlacedObstacles.Values)
                {
                    foreach (var (guid, obstacle) in obstacles)
                    {
                        // an object that moved landblocks is also in its old one
                        if (!seen.Add(guid) || !obstacle.Object.TryGetTarget(out var worldObject) || worldObject.CurrentLandblock == null || worldObject.Location == null)
                            continue;

                        // the objects of the meshes that are drawn: interior and outdoor coordinates overlap, so a dungeon's would land on the terrain
                        var location = worldObject.Location;
                        var objectGroup = GetGroupKey(location);
                        if (objectGroup != group && !(ConnectsOutside(group) && ConnectsOutside(objectGroup)))
                            continue;

                        var global = ToGlobal(location);
                        var center = new Vector2(global.X - origin.X, global.Y - origin.Z);
                        if (center.Length() > radius + obstacle.Reach + agentRadius)
                            continue;

                        var why = worldObject.PhysicsObj == null ? "no physics object"
                            : worldObject.PhysicsObj.State.HasFlag(PhysicsState.Ethereal) ? "ethereal"
                            : obstacle.Top < climb ? "low enough to step onto"
                            : obstacle.Bottom > height ? "high enough to walk under"
                            : null;

                        // heights are relative to the exported position, like the polys'
                        var spot = new ObstacleSpot(obstacle, center, location.Rotation);
                        meshes[why == null ? "obstacles" : "obstaclesignored"].AddFan(GetObstacleOutline(spot, agentRadius), global.Z - origin.Y + ExportObstacleRaise);
                        meshes["obstaclebodies"].AddFan(GetObstacleOutline(spot, 0f), global.Z - origin.Y + ExportObstacleRaise * 1.5f);

                        if (why == null)
                            steered++;
                        else
                            ignored++;

                        var size = obstacle.Max - obstacle.Min;
                        listed.Add((center.Length(), string.Format(culture, "0x{0:X8}\t{1}\t{2}\t{3}\t0x{4:X8} [{5:0.0} {6:0.0} {7:0.0}]\t{8} {9:0.0} x {10:0.0}, {11:0.0} to {12:0.0} high",
                            guid, worldObject.Name, worldObject.WeenieType, why == null ? "steered round" : "ignored: " + why, location.Cell, location.Pos.X, location.Pos.Y, location.Pos.Z,
                            obstacle.Round ? "circle" : "box", size.X, size.Y, obstacle.Bottom, obstacle.Top)));
                    }
                }
            }
            catch (Exception e)
            {
                // objects change on the world thread: the overlay shows what it got, the rest of the export stands
                log.LogError($"Pathfinder: failed to export the objects: {e}");
            }

            var text = new StringBuilder();
            text.AppendLine(string.Format(culture, "guid\tname\ttype\tsteering ({0} agent, radius {1:0.00}, climbs {2:0.00}, height {3:0.00})\tposition\tfootprint", agentSize, agentRadius, climb, height));
            foreach (var (_, line) in listed.OrderBy(entry => entry.distance))
                text.AppendLine(line);

            File.WriteAllText(Path.Combine(GetExportDirectory(), "obstacles.txt"), text.ToString());
        }

        private static string GetExportDirectory()
        {
            var directory = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "Pathfinding", "Export");
            Directory.CreateDirectory(directory);
            return directory;
        }

        private static IEnumerable<int> GetExportBlocks(float center, float radius)
        {
            int Block(float coordinate) => Math.Clamp((int)MathF.Floor(coordinate / Position.BlockLength), 0, 254);

            for (var block = Block(center - radius); block <= Block(center + radius); block++)
                yield return block;
        }

        /// <summary>
        /// The interior groups of loaded landblocks that connect to the outdoors and reach within the radius.
        /// </summary>
        private static IEnumerable<MeshGroupKey> GetExportInteriors(RcVec3f center, float radius)
        {
            var reach = radius + ExportCellReach;

            foreach (var x in GetExportBlocks(center.X, reach))
            {
                foreach (var y in GetExportBlocks(center.Z, reach))
                {
                    var landblockId = GetLandblockId(x, y);
                    if (!LandblockManager.IsLoaded(new LandblockId(landblockId | 0xFFFF)))
                        continue;

                    var landblock = GeometryHelpers.GetLandblockOrigin(landblockId);
                    var local = new Vector2(center.X - landblock.X, center.Z - landblock.Y);

                    foreach (var cellGroup in GetGroups(landblockId).ByIndex.Values)
                    {
                        if (cellGroup.ConnectsToOutside && cellGroup.Cells.Any(c => Vector2.DistanceSquared(new Vector2(c.Position.Origin.X, c.Position.Origin.Y), local) <= reach * reach))
                            yield return new MeshGroupKey(landblockId, cellGroup.Index);
                    }
                }
            }
        }

        /// <summary>
        /// Adds a mesh's polys within the radius, moved by the offset (to be relative to the exported position), and
        /// returns how many. Outdoors, water floor is drawn up at the terrain, where it can be seen.
        /// </summary>
        private static int AddExportPolys(DtNavMesh mesh, Vector3 offset, float radius, Dictionary<string, ExportMesh> meshes, bool outdoors)
        {
            var polyCount = 0;
            var radiusSquared = radius * radius;

            // reused for every poly and triangle
            var outline = new float[DtDetour.DT_VERTS_PER_POLYGON * 3];
            var edgeDistances = new float[DtDetour.DT_VERTS_PER_POLYGON];
            var edgeFractions = new float[DtDetour.DT_VERTS_PER_POLYGON];
            var corners = new Vector3[3];

            for (var t = 0; t < mesh.GetMaxTiles(); t++)
            {
                var data = mesh.GetTile(t)?.data;
                if (data?.header == null)
                    continue;

                // the outdoor mesh holds every loaded tile: skip those entirely outside the radius
                var nearestX = Math.Clamp(0, data.header.bmin.X + offset.X, data.header.bmax.X + offset.X);
                var nearestZ = Math.Clamp(0, data.header.bmin.Z + offset.Z, data.header.bmax.Z + offset.Z);
                if (nearestX * nearestX + nearestZ * nearestZ > radiusSquared)
                    continue;

                for (var p = 0; p < data.header.polyCount; p++)
                {
                    var poly = data.polys[p];

                    Vector3 Vertex(float[] vertices, int index)
                    {
                        var point = new RcVec3f(vertices[index * 3], vertices[index * 3 + 1], vertices[index * 3 + 2]);
                        if (outdoors)
                            point.Y = GetWaterSurfaceHeight(point);
                        return new Vector3(point.X, point.Y, point.Z) + offset;
                    }

                    // any part of the poly within the radius: a large one can reach far from its middle
                    for (var v = 0; v < poly.vertCount; v++)
                    {
                        var vertex = Vertex(data.verts, poly.verts[v]);
                        (outline[v * 3], outline[v * 3 + 1], outline[v * 3 + 2]) = (vertex.X, vertex.Y, vertex.Z);
                    }

                    var withinRadius = DtUtils.DistancePtPolyEdgesSqr(RcVec3f.Zero, outline, poly.vertCount, edgeDistances, edgeFractions);
                    for (var e = 0; e < poly.vertCount && !withinRadius; e++)
                        withinRadius = edgeDistances[e] <= radiusSquared;

                    if (!withinRadius)
                        continue;

                    polyCount++;

                    if (poly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION)
                    {
                        var area = poly.GetArea();
                        var links = meshes[area == NavArea.Jump ? "jumps" : area == NavArea.FlightUp ? "flights" : "drops"];
                        var userId = data.offMeshCons[p - data.header.offMeshBase].userId;
                        if (area == NavArea.FlightUp)
                        {
                            // its two legs
                            var corner = LedgeDropFinder.GetFlightCorner(LedgeDropFinder.GetVertex(data.verts, poly.verts[0]), LedgeDropFinder.GetVertex(data.verts, poly.verts[1]), userId);
                            var turn = new Vector3(corner.X, corner.Y, corner.Z) + offset;
                            links.AddStrip(Vertex(data.verts, poly.verts[0]), turn, 0.15f);
                            links.AddStrip(turn, Vertex(data.verts, poly.verts[1]), 0.15f);
                            continue;
                        }

                        links.AddStrip(Vertex(data.verts, poly.verts[0]), Vertex(data.verts, poly.verts[1]), 0.15f);
                        if (area != NavArea.LedgeDrop)
                            continue;

                        // and the width of its ledge, across the takeoff
                        var (tangent, min, max) = LedgeDropFinder.GetLedge(userId);
                        var takeoff = Vertex(data.verts, poly.verts[0]);
                        var along = new Vector3(tangent.X, tangent.Y, tangent.Z);
                        if (max > min)
                            meshes["drops"].AddStrip(takeoff + along * min, takeoff + along * max, 0.15f);
                        continue;
                    }

                    var surface = meshes[GetExportSurface(poly)];
                    var raise = new Vector3(0, ExportFloorRaise, 0);

                    // the detail triangles follow the height of the floor within the poly
                    var detail = data.detailMeshes[p];
                    for (var d = 0; d < detail.triCount; d++)
                    {
                        for (var c = 0; c < 3; c++)
                        {
                            int index = data.detailTris[(detail.triBase + d) * 4 + c];
                            corners[c] = raise + (index < poly.vertCount
                                ? Vertex(data.verts, poly.verts[index])
                                : Vertex(data.detailVerts, detail.vertBase + index - poly.vertCount));
                        }

                        surface.AddTriangle(corners[0], corners[1], corners[2]);
                    }

                    raise.Y = ExportEdgeRaise;
                    for (var e = 0; e < poly.vertCount; e++)
                    {
                        var a = raise + Vertex(data.verts, poly.verts[e]);
                        var b = raise + Vertex(data.verts, poly.verts[(e + 1) % poly.vertCount]);

                        if ((poly.flags & (NavPolyFlags.DropEdge << e)) != 0)
                            meshes["dropedges"].AddStrip(a, b, 0.1f);
                        else if (poly.neis[e] == 0)
                            meshes["walls"].AddStrip(a, b, 0.08f);
                        else
                            meshes["edges"].AddStrip(a, b, 0.025f);
                    }
                }
            }

            return polyCount;
        }

        /// <summary>
        /// The terrain's height at an outdoor mesh point on a water floor, otherwise the point's own height.
        /// </summary>
        private static float GetWaterSurfaceHeight(RcVec3f point)
        {
            var position = CreateOutdoorPosition(FromMeshPoint(point));
            if (!LandblockManager.IsLoaded(position.LandblockId) || LScape.get_landcell(position.Cell) is not LandCell cell || cell.WaterType == LandDefs.WaterType.NotWater)
                return point.Y;

            var below = position.GetTerrainZ() - position.PositionZ;
            return below > 0f && below <= ExportWaterReach ? point.Y + below : point.Y;
        }

        private static void RequestMissingTiles(RcVec3f center, float radius, AgentSize agentSize, out int loading, out int unloaded)
        {
            loading = 0;
            unloaded = 0;

            foreach (var x in GetExportBlocks(center.X, radius))
            {
                foreach (var y in GetExportBlocks(center.Z, radius))
                {
                    var landblockId = GetLandblockId(x, y);
                    if (GetOutdoorTileStatus(landblockId, agentSize) == MeshLoadStatus.Loaded)
                        continue;

                    TryLoadOutdoorTile(landblockId);

                    var status = GetOutdoorTileStatus(landblockId, agentSize);
                    if (status == MeshLoadStatus.Loading)
                        loading++;
                    else if (status == MeshLoadStatus.NotLoaded)
                        unloaded++;
                }
            }
        }

        private static string GetExportSurface(DtPoly poly)
        {
            if ((poly.flags & NavPolyFlags.Island) != 0)
                return "island";

            switch (poly.GetArea())
            {
                case NavArea.Road:
                    return "road";
                case NavArea.Opening:
                    return "opening";
                case NavArea.Door:
                    return "door";
                case NavArea.Narrow:
                    return "narrow";
                case NavArea.Pinch:
                    return "pinch";
                case NavArea.Water:
                    return "water";
                default:
                    return "ground";
            }
        }

        private static string WriteExport(Position location, Dictionary<string, ExportMesh> meshes)
        {
            var culture = CultureInfo.InvariantCulture;
            var directory = GetExportDirectory();

            // map coordinates, as the client shows them
            var global = ToGlobal(location);
            var manifest = new StringBuilder();
            manifest.AppendLine(string.Format(culture, "{0:0.000000} {1:0.000000} {2:0.000}", (global.Y / 24 - 1019.5) / 10, (global.X / 24 - 1019.5) / 10, global.Z));

            foreach (var (name, mesh) in meshes)
            {
                if (mesh.Triangles.Count == 0)
                    continue;

                var text = new StringBuilder();
                text.Append("xof 0303txt 0032\nMesh {\n").Append(mesh.Vertices.Count).Append(";\n");
                for (var i = 0; i < mesh.Vertices.Count; i++)
                {
                    var v = mesh.Vertices[i];
                    text.AppendFormat(culture, "{0:0.000};{1:0.000};{2:0.000};{3}\n", v.X, v.Y, v.Z, i + 1 < mesh.Vertices.Count ? "," : ";");
                }

                text.Append(mesh.Triangles.Count).Append(";\n");
                for (var i = 0; i < mesh.Triangles.Count; i++)
                {
                    var (a, b, c) = mesh.Triangles[i];
                    text.Append("3;").Append(a).Append(',').Append(b).Append(',').Append(c).Append(';').Append(i + 1 < mesh.Triangles.Count ? ",\n" : ";\n");
                }

                text.Append("}\n");

                File.WriteAllText(Path.Combine(directory, name + ".x"), text.ToString());
                manifest.AppendLine($"{name}.x {mesh.Color:X8}");
            }

            var manifestPath = Path.Combine(directory, "navmesh.txt");
            File.WriteAllText(manifestPath, manifest.ToString());
            return manifestPath;
        }
    }
}
