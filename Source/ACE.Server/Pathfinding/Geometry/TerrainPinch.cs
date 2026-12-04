using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Server.Physics;
using DotRecast.Recast;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LandDefs = ACE.Server.Physics.Common.LandDefs;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// A way out of a terrain pinch: a vertex where walkable terrain triangles meet only at the point, between triangles
    /// too steep to walk on. Physics slides a walker along the steep faces' lower edges to the vertex and across, but the
    /// mesh, which keeps a radius from the steep faces, ends short of it on every side. Each side gets one arm from the
    /// vertex down its middle, and the floor along the arms is made walkable again (see Open).
    /// </summary>
    public struct TerrainPinch
    {
        /// <summary>
        /// Bump when Open changes what it makes walkable, so the cached meshes of tiles with pinches are rebuilt.
        /// </summary>
        public const int Version = 4;

        /// <summary>
        /// How far an arm reaches, in agent radii: past where the erosion starts again in a 45 degree corner.
        /// </summary>
        private const float ArmRadii = 3f;

        /// <summary>
        /// Half the width of the floor opened along an arm, in cells.
        /// </summary>
        private const int HalfWidthCells = 2;

        /// <summary>
        /// How far the floor may be from the arm's height: beside it the steep faces leave the walkable triangle's plane.
        /// </summary>
        private const float HeightTolerance = 1.5f;

        /// <summary>
        /// The pinch vertex.
        /// </summary>
        public Vector3 Vertex;

        /// <summary>
        /// The unit direction of the arm, along the middle of its side's walkable triangles.
        /// </summary>
        public Vector3 Direction;

        /// <summary>
        /// A unit direction into a single triangle of the side. Unlike the arm, which can run along a landblock's edge,
        /// it points into one landblock.
        /// </summary>
        public Vector3 TriangleDirection;

        /// <summary>
        /// The arms of the pinches among terrain triangles, for the vertices inside the given rectangle (edges included).
        /// Every triangle around those vertices must be among the triangles. Z is up, in and out.
        /// </summary>
        public static List<TerrainPinch> Find(IEnumerable<(Vector3 a, Vector3 b, Vector3 c)> triangles, Vector2 min, Vector2 max)
        {
            var fans = new Dictionary<Vector3, List<(Vector3 a, Vector3 b)>>();
            void Add(Vector3 vertex, Vector3 a, Vector3 b)
            {
                if (vertex.X < min.X || vertex.X > max.X || vertex.Y < min.Y || vertex.Y > max.Y)
                    return;

                if (!fans.TryGetValue(vertex, out var fan))
                    fans[vertex] = fan = new List<(Vector3, Vector3)>();
                fan.Add((a, b));
            }

            foreach (var (a, b, c) in triangles)
            {
                if (Math.Abs(Vector3.Normalize(Vector3.Cross(b - a, c - a)).Z) < PhysicsGlobals.FloorZ)
                    continue;

                Add(a, b, c);
                Add(b, c, a);
                Add(c, a, b);
            }

            var pinches = new List<TerrainPinch>();
            foreach (var (vertex, fan) in fans)
            {
                // the sides: triangles joined through the edges they share at the vertex
                var side = Enumerable.Range(0, fan.Count).ToArray();
                int GetSide(int i) => side[i] == i ? i : side[i] = GetSide(side[i]);
                for (var i = 0; i < fan.Count; i++)
                    for (var j = i + 1; j < fan.Count; j++)
                        if (fan[i].a == fan[j].a || fan[i].a == fan[j].b || fan[i].b == fan[j].a || fan[i].b == fan[j].b)
                            side[GetSide(i)] = GetSide(j);

                var sides = Enumerable.Range(0, fan.Count).GroupBy(GetSide).ToList();
                if (sides.Count < 2)
                    continue;

                foreach (var members in sides)
                {
                    Vector3 GetBisector(int i) => Vector3.Normalize(fan[i].a - vertex) + Vector3.Normalize(fan[i].b - vertex);

                    // down the middle of all the side's triangles, at the height of the one it runs over
                    var direction = members.Aggregate(Vector3.Zero, (sum, i) => sum + GetBisector(i));
                    foreach (var i in members)
                    {
                        Vector3 a = fan[i].a - vertex, b = fan[i].b - vertex;
                        var area = a.X * b.Y - a.Y * b.X;
                        var alongA = (direction.X * b.Y - direction.Y * b.X) / area;
                        var alongB = (a.X * direction.Y - a.Y * direction.X) / area;
                        if (alongA < -0.001f || alongB < -0.001f)
                            continue;

                        direction.Z = alongA * a.Z + alongB * b.Z;
                        break;
                    }

                    pinches.Add(new TerrainPinch { Vertex = vertex, Direction = Vector3.Normalize(direction), TriangleDirection = Vector3.Normalize(GetBisector(members.First())) });
                }
            }
            return pinches;
        }

        /// <summary>
        /// The terrain grid vertex nearest a point in world coordinates, with its height. Z is up.
        /// </summary>
        public static Vector3 GetNearestVertex(float x, float y)
        {
            var gridX = (int)MathF.Round(x / LandDefs.CellLength);
            var gridY = (int)MathF.Round(y / LandDefs.CellLength);

            // the world's far edge belongs to the last landblock
            var blockX = Math.Min(gridX / LandDefs.BlockSide, LandDefs.LandLength / LandDefs.BlockSide - 1);
            var blockY = Math.Min(gridY / LandDefs.BlockSide, LandDefs.LandLength / LandDefs.BlockSide - 1);

            var landblockId = (uint)blockX << 24 | (uint)blockY << 16 | 0xFFFF;
            var heights = DatManager.CellDat.ReadFromDat<CellLandblock>(landblockId).Height;
            var height = heights[(gridX - blockX * LandDefs.BlockSide) * (LandDefs.BlockSide + 1) + gridY - blockY * LandDefs.BlockSide];

            return new Vector3(gridX * LandDefs.CellLength, gridY * LandDefs.CellLength, DatManager.PortalDat.RegionDesc.LandDefs.LandHeightTable[height]);
        }

        /// <summary>
        /// Marks the floor along each arm Narrow, and Pinch next to the vertex, whatever the filters and the erosion made
        /// of it. For pinches in Recast space (y up).
        /// </summary>
        public static void Open(RcHeightfield solid, RcConfig config, MeshBuildSettings settings, IEnumerable<TerrainPinch> pinches)
        {
            var length = settings.AgentRadius * ArmRadii;
            var halfWidth = HalfWidthCells * solid.cs;

            // the arms only meet this close to the vertex, also two at a right angle
            var neck = halfWidth * 1.5f;

            foreach (var pinch in pinches)
            {
                var from = pinch.Vertex;
                var arm = pinch.Direction * length;
                var to = from + arm;

                var minX = Math.Max(0, (int)((Math.Min(from.X, to.X) - halfWidth - solid.bmin.X) / solid.cs));
                var maxX = Math.Min(solid.width - 1, (int)((Math.Max(from.X, to.X) + halfWidth - solid.bmin.X) / solid.cs));
                var minZ = Math.Max(0, (int)((Math.Min(from.Z, to.Z) - halfWidth - solid.bmin.Z) / solid.cs));
                var maxZ = Math.Min(solid.height - 1, (int)((Math.Max(from.Z, to.Z) + halfWidth - solid.bmin.Z) / solid.cs));

                for (var z = minZ; z <= maxZ; z++)
                {
                    for (var x = minX; x <= maxX; x++)
                    {
                        var offset = new Vector2(solid.bmin.X + (x + 0.5f) * solid.cs - from.X, solid.bmin.Z + (z + 0.5f) * solid.cs - from.Z);
                        var along = new Vector2(arm.X, arm.Z);
                        var t = Math.Clamp(Vector2.Dot(offset, along) / along.LengthSquared(), 0f, 1f);
                        if ((offset - along * t).LengthSquared() > halfWidth * halfWidth)
                            continue;

                        // the terrain: the floor in the column nearest the arm's height
                        var height = from.Y + arm.Y * t;
                        RcSpan floor = null;
                        var nearest = HeightTolerance;
                        for (var span = solid.spans[x + z * solid.width]; span != null; span = span.next)
                        {
                            var distance = Math.Abs(solid.bmin.Y + span.smax * solid.ch - height);
                            if (distance <= nearest)
                            {
                                floor = span;
                                nearest = distance;
                            }
                        }

                        if (floor != null && (floor.next == null || floor.next.smin - floor.smax >= config.WalkableHeight))
                            floor.area = offset.LengthSquared() <= neck * neck ? NavArea.Pinch : NavArea.Narrow;
                    }
                }
            }
        }
    }
}
