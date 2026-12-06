using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// Bends a straight leg of a route around the footprint of a solid object, on the ground plane. An outline is a
    /// convex polygon, counter-clockwise.
    /// </summary>
    public static class ObstacleDetour
    {
        /// <summary>
        /// A leg this far inside an outline, or less, only touches it.
        /// </summary>
        private const float Tolerance = 0.01f;

        private const int CircleSides = 12;

        /// <summary>
        /// The outline of a box, or of the circle round it, grown by a margin: the places a walker with a radius of that
        /// margin can't stand at. Its sides stay at least the margin from the footprint (the corners are cut in three
        /// steps).
        /// </summary>
        /// <param name="min">The box's corners in its own frame</param>
        /// <param name="rotation">How the box is turned at center</param>
        public static Vector2[] GetOutline(Vector2 center, Quaternion rotation, Vector2 min, Vector2 max, bool round, float margin)
        {
            var points = new List<Vector2>();

            if (round)
            {
                var middle = (min + max) / 2f;
                var reach = (MathF.Max(max.X - min.X, max.Y - min.Y) / 2f + margin) / MathF.Cos(MathF.PI / CircleSides);
                for (var i = 0; i < CircleSides; i++)
                    points.Add(middle + reach * GetDirection(2f * MathF.PI * i / CircleSides));
            }
            else
            {
                var reach = margin / MathF.Cos(MathF.PI / 8f);
                var corners = new[] { max, new Vector2(min.X, max.Y), min, new Vector2(max.X, min.Y) };
                for (var corner = 0; corner < corners.Length; corner++)
                {
                    for (var step = 0; step < 3; step++)
                        points.Add(corners[corner] + reach * GetDirection(MathF.PI / 2f * corner + MathF.PI / 4f * step));
                }
            }

            var outline = points.Select(point =>
            {
                var turned = Vector3.Transform(new Vector3(point, 0f), rotation);
                return center + new Vector2(turned.X, turned.Y);
            }).ToArray();

            // a turned-over object would flip the direction
            return GetArea(outline) < 0f ? outline.Reverse().ToArray() : outline;
        }

        /// <summary>
        /// True if the leg from a to b goes through the outline, with neither end inside it. enter is where it goes in,
        /// as a fraction of the leg.
        /// </summary>
        public static bool Crosses(Vector2 a, Vector2 b, Vector2[] outline, out float enter) => Clip(a, b, outline, out enter, out _, out _, out _);

        /// <summary>
        /// True if any part of the leg from a to b is inside the outline, ends included.
        /// </summary>
        public static bool Overlaps(Vector2 a, Vector2 b, Vector2[] outline) => TryClip(a, b, outline, out var enter, out var exit, out _, out _) && exit > enter;

        /// <summary>
        /// Where to step out of an outline a point is inside: the nearest point on its edge, a little outside.
        /// </summary>
        public static Vector2 GetExitPoint(Vector2 point, Vector2[] outline)
        {
            var (nearest, distance) = (0, float.MinValue);
            for (var i = 0; i < outline.Length; i++)
            {
                var side = GetOutside(outline, i, point) - Tolerance;
                if (side > distance)
                    (nearest, distance) = (i, side);
            }

            var edge = outline[(nearest + 1) % outline.Length] - outline[nearest];
            return point + Vector2.Normalize(new Vector2(edge.Y, -edge.X)) * (-distance + 2f * Tolerance);
        }

        public static bool Contains(Vector2 point, Vector2[] outline)
        {
            for (var i = 0; i < outline.Length; i++)
            {
                if (GetOutside(outline, i, point) >= 0f)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// The ways round the outline from a to b for a leg that crosses it (none for one that doesn't), the shorter one
        /// first: the points to pass through in order, on the outline and pruned to those the way bends at.
        /// </summary>
        public static List<List<Vector2>> GetBypasses(Vector2 a, Vector2 b, Vector2[] outline)
        {
            var bypasses = new List<List<Vector2>>();
            if (!Clip(a, b, outline, out _, out _, out var enterEdge, out var exitEdge))
                return bypasses;

            var count = outline.Length;

            // the leg enters through the edge from vertex enterEdge to the next, and leaves through exitEdge's
            var forward = new List<Vector2>();
            for (var i = (enterEdge + 1) % count; ; i = (i + 1) % count)
            {
                forward.Add(outline[i]);
                if (i == exitEdge)
                    break;
            }

            var backward = new List<Vector2>();
            for (var i = enterEdge; ; i = (i + count - 1) % count)
            {
                backward.Add(outline[i]);
                if (i == (exitEdge + 1) % count)
                    break;
            }

            foreach (var way in new[] { forward, backward }.OrderBy(way => GetLength(a, way, b)))
            {
                // a vertex goes if the way can skip it without cutting through the outline
                way.Insert(0, a);
                way.Add(b);
                for (var i = 1; i < way.Count - 1;)
                {
                    if (Crosses(way[i - 1], way[i + 1], outline, out _))
                        i++;
                    else
                        way.RemoveAt(i);
                }

                way.RemoveAt(0);
                way.RemoveAt(way.Count - 1);
                bypasses.Add(way);
            }

            return bypasses;
        }

        private static Vector2 GetDirection(float angle) => new Vector2(MathF.Cos(angle), MathF.Sin(angle));

        private static float GetLength(Vector2 start, List<Vector2> way, Vector2 end)
        {
            var length = 0f;
            var previous = start;
            foreach (var point in way)
            {
                length += Vector2.Distance(previous, point);
                previous = point;
            }

            return length + Vector2.Distance(previous, end);
        }

        private static float GetArea(Vector2[] outline)
        {
            var area = 0f;
            for (var i = 0; i < outline.Length; i++)
            {
                var next = outline[(i + 1) % outline.Length];
                area += outline[i].X * next.Y - next.X * outline[i].Y;
            }

            return area / 2f;
        }

        /// <summary>
        /// How far a point is outside an edge's line, less Tolerance: negative inside the outline shrunk by Tolerance.
        /// </summary>
        private static float GetOutside(Vector2[] outline, int edge, Vector2 point)
        {
            var side = outline[(edge + 1) % outline.Length] - outline[edge];
            return Vector2.Dot(Vector2.Normalize(new Vector2(side.Y, -side.X)), point - outline[edge]) + Tolerance;
        }

        /// <summary>
        /// The part of the leg inside the outline (shrunk by Tolerance): where it goes in and out, as fractions of the
        /// leg, and through which edges (-1 where an end is inside). True if the leg goes in and out.
        /// </summary>
        private static bool Clip(Vector2 a, Vector2 b, Vector2[] outline, out float enter, out float exit, out int enterEdge, out int exitEdge) =>
            TryClip(a, b, outline, out enter, out exit, out enterEdge, out exitEdge) && enterEdge >= 0 && exitEdge >= 0 && exit > enter;

        /// <summary>
        /// The clipping behind Clip, for a leg that may start or end inside. False if the leg runs outside and parallel to
        /// an edge, so it can't be inside; otherwise enter and exit are the part of the leg that is inside, if
        /// exit > enter.
        /// </summary>
        private static bool TryClip(Vector2 a, Vector2 b, Vector2[] outline, out float enter, out float exit, out int enterEdge, out int exitEdge)
        {
            (enter, exit, enterEdge, exitEdge) = (0f, 1f, -1, -1);

            var leg = b - a;
            for (var i = 0; i < outline.Length; i++)
            {
                var side = outline[(i + 1) % outline.Length] - outline[i];
                if (side.LengthSquared() < 0.000001f)
                    continue;

                var outside = GetOutside(outline, i, a);
                var speed = Vector2.Dot(Vector2.Normalize(new Vector2(side.Y, -side.X)), leg);
                if (MathF.Abs(speed) < 0.000001f)
                {
                    if (outside >= 0f)
                        return false;
                    continue;
                }

                var at = -outside / speed;
                if (speed < 0f && at > enter)
                    (enter, enterEdge) = (at, i);
                else if (speed > 0f && at < exit)
                    (exit, exitEdge) = (at, i);
            }

            return true;
        }
    }
}
