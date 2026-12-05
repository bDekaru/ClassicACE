using System;
using System.Collections.Generic;
using System.Numerics;
using ACE.DatLoader.Entity;
using DotRecast.Core.Numerics;
using DotRecast.Recast;

namespace ACE.Server.Pathfinding.Geometry
{
    public static class GeometryHelpers
    {
        /// <summary>
        /// The distance across between two points in Recast space (Y up).
        /// </summary>
        public static float HorizontalDistance(RcVec3f a, RcVec3f b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

        /// <summary>
        /// A point local to a dat frame (e.g. a cell's or a static's) in the frame's parent coordinates, as the physics
        /// engine places it (see Physics.Animation.AFrame.LocalToGlobal).
        /// </summary>
        public static Vector3 LocalToGlobal(this Frame frame, Vector3 local)
        {
            return Vector3.Transform(local, frame.Orientation) + frame.Origin;
        }

        /// <summary>
        /// The world position of a landblock's south west corner: its landblock-local origin in world coordinates,
        /// where landblock (x, y) spans [x * 192, (x + 1) * 192) and the same along y.
        /// </summary>
        /// <param name="cellId">Any cell id of the landblock, or the landblock id (0xAAAA0000)</param>
        public static Vector3 GetLandblockOrigin(uint cellId)
        {
            return new Vector3(((cellId >> 24) & 0xFF) * ACE.Entity.Position.BlockLength, ((cellId >> 16) & 0xFF) * ACE.Entity.Position.BlockLength, 0f);
        }

        /// <summary>
        /// Calls action for every span in the heightfield columns whose centre is in the bounds (Recast space: x and z),
        /// with the centre of the span's floor.
        /// </summary>
        public static void ForEachSpan(this RcHeightfield solid, float minX, float maxX, float minZ, float maxZ, Action<RcSpan, RcVec3f> action)
        {
            int First(float coordinate, float origin) => (int)Math.Max(0f, MathF.Ceiling((coordinate - origin) / solid.cs - 0.5f));
            int Last(float coordinate, float origin, int size) => (int)Math.Min(size - 1, MathF.Floor((coordinate - origin) / solid.cs - 0.5f));

            for (var z = First(minZ, solid.bmin.Z); z <= Last(maxZ, solid.bmin.Z, solid.height); z++)
            {
                for (var x = First(minX, solid.bmin.X); x <= Last(maxX, solid.bmin.X, solid.width); x++)
                {
                    for (var span = solid.spans[x + z * solid.width]; span != null; span = span.next)
                        action(span, new RcVec3f(solid.bmin.X + (x + 0.5f) * solid.cs, solid.bmin.Y + span.smax * solid.ch, solid.bmin.Z + (z + 0.5f) * solid.cs));
                }
            }
        }

        /// <summary>
        /// The axis-aligned bounds of a set of points.
        /// </summary>
        public static (Vector3 Min, Vector3 Max) GetBounds(IEnumerable<Vector3> points)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var p in points)
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
            return (min, max);
        }

        /// <summary>
        /// The middle of a cell (the average of its structure's vertices) in the coordinates the cell's frame places it
        /// in, e.g. to tell which side of a portal is outside the cell.
        /// </summary>
        public static Vector3 GetCellCenter(CellStruct cellStruct, Frame frame)
        {
            var sum = Vector3.Zero;
            foreach (var vertex in cellStruct.VertexArray.Vertices.Values)
                sum += vertex.Origin;

            return frame.LocalToGlobal(sum / System.Math.Max(1, cellStruct.VertexArray.Vertices.Count));
        }

        /// <summary>
        /// The unit normal of a planar polygon by Newell's method, robust for any vertex count and for concave polygons.
        /// Zero for a polygon without area.
        /// </summary>
        public static Vector3 GetPolygonNormal(IReadOnlyList<Vector3> points)
        {
            var normal = Vector3.Zero;
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            {
                var a = points[j];
                var b = points[i];
                normal.X += (a.Y - b.Y) * (a.Z + b.Z);
                normal.Y += (a.Z - b.Z) * (a.X + b.X);
                normal.Z += (a.X - b.X) * (a.Y + b.Y);
            }

            var length = normal.Length();
            return length > 1e-6f ? normal / length : Vector3.Zero;
        }
    }
}
