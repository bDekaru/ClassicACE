using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Recast;
using DotRecast.Recast.Geom;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using System;
using System.Collections.Generic;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// Finds the ledge drops of a mesh: the ledges an agent can drop down from, as one-way off-mesh connections from
    /// the edge of the upper floor to the floor below. Recast splits floors at any step taller than the agent's max
    /// climb, so without these a creature on a balcony walks around to the stairs, or can't reach the floor below at
    /// all.
    ///
    /// A ledge drop runs from a point just inside a boundary edge of the mesh, straight out over the edge, to the floor
    /// where the agent comes down. Creatures walk off a ledge drop with EdgeSlide cleared (see Creature.ContinueRoute),
    /// so every one leaves it at walking speed. The mesh reaches the edge of a deep drop to within about a cell and
    /// keeps the agent radius from a shallow one (see ObstacleErosion), so the real edge is found in the geometry. Past
    /// it, a creature that steps the drop down (its StepDownHeight) comes straight down once clear of the ledge's face,
    /// a radius out; one that can't leaves the ground between the edge and a radius past it, as its foot sphere rolls
    /// off, and falls with no control in the air (see FallDistance). The lower floor's mesh keeps the radius from the
    /// ledge's face, so for a sheer ledge it starts about a radius out. A ledge drop is only kept if the geometry agrees
    /// for every one of them: nothing in the way of the agent's body along its walk to the edge and its fall (walls,
    /// railings, ceilings; see IsBodyInWay), and the first surface below every touchdown is the landing's floor (not a
    /// slope, crate or ledge in between). Each drop a flyer can also take backwards gets a second connection
    /// for that (FlightUp): a straight diagonal from the landing to a corner out from the ledge at its height, then level onto
    /// it (see GetFlightCorner).
    /// </summary>
    public static class LedgeDropFinder
    {
        /// <summary>
        /// Bump when the ledge drops or drop edges found from the same mesh change, so cached meshes are rebuilt.
        /// </summary>
        public const int Version = 18; // 2: clearance tested up the whole body and along the path, 3: clearance from the agent's climb up, 4: landing tested from there down, 5: tested along a walking agent's fall, 6: the mesh reaches the ledge, 7: the real edge found, step-downs and the whole touchdown range tested, 8: drop edges flagged, 9: more landing candidates, 10: none from opening aprons, 11: ledge widths, 12: flights up, 13: fence rails seen, 14: clearance tested in the voxels, across the body's width, 15: the head rounded, 16: flights go diagonally, 17: the head may graze during a fall, 18: and during a flight up

        /// <summary>
        /// The highest ledge drop a creature takes, from floor to floor. Higher indoors, where shafts and chasms are
        /// meant to be jumped down.
        /// </summary>
        public const float MaxIndoorLedgeDropHeight = 55.0f;
        public const float MaxOutdoorLedgeDropHeight = 6.0f;

        /// <summary>
        /// The spacing of the points tested along each boundary edge.
        /// </summary>
        private const float SampleSpacing = 0.75f;

        /// <summary>
        /// Ledge drops whose starts are closer together than this (and at about the same height) count as one.
        /// </summary>
        private const float LinkSpacing = 2.0f;

        /// <summary>
        /// How far past the lower floor's eroded edge the landing is looked for.
        /// </summary>
        private const float LandingOvershoot = 0.3f;

        /// <summary>
        /// How far (horizontally) the landing may be from where the agent is expected to come down.
        /// </summary>
        private const float LandingSearchRadius = 0.75f;

        /// <summary>
        /// How far the first surface hit below the landing may be from the landing's mesh height (the detail mesh only
        /// approximates the floor).
        /// </summary>
        private const float SurfaceTolerance = 0.5f;

        /// <summary>
        /// How far inside the boundary edge a ledge drop starts, so the start is on its poly.
        /// </summary>
        private const float StartInset = 0.05f;

        /// <summary>
        /// The spacing of the floor tests that find the real edge past a ledge drop's start (see TryFindEdge), and how
        /// much further than the agent radius they look.
        /// </summary>
        private const float EdgeProbeStep = 0.05f;
        private const float EdgeSearchMargin = 0.5f;

        /// <summary>
        /// The spacing of the touchdowns tested between the nearest and farthest one.
        /// </summary>
        private const float TouchdownSpacing = 0.5f;

        /// <summary>
        /// The furthest a flight up's corner may be out from the ledge, in body widths (see TryFindFlightUp).
        /// </summary>
        private const int MaxFlightCornerWidths = 2;

        /// <summary>
        /// How far below the agent's height the highest clearance test is, so a surface the agent just fits under
        /// doesn't count as in the way.
        /// </summary>
        private const float ClearanceTopMargin = 0.2f;

        /// <summary>
        /// How much more of the head may touch something while falling or flying up: it slides past.
        /// </summary>
        private const float HeadGraze = 0.2f;

        /// <summary>
        /// How much of the agent's radius to either side of its path must be clear: not all of it, as a voxel is solid
        /// wherever a surface only touches it.
        /// </summary>
        internal const float ClearanceWidthRadii = 0.8f;

        /// <summary>
        /// The spacing, in voxels, of the columns tested across and along a path: under one, so a diagonal path can't
        /// slip between two.
        /// </summary>
        internal const float SweepSpacingCells = 0.5f;

        /// <summary>
        /// How far inside the tile's max x and z edges a landing must be.
        /// </summary>
        private const float TileEdgeMargin = 0.05f;

        private const int MaxLandingCandidates = 128;

        /// <summary>
        /// A drop's ledge (see GetLedge) is tested this far apart, up to this far each way (drops next to each other overlap anyway; at most 25.5, as packed),
        /// at points no further than this from the mesh.
        /// </summary>
        private const float LedgeShiftStep = 0.5f;
        private const float MaxLedgeShift = 3f;
        private const float LedgeSnapDistance = 0.2f;

        /// <summary>
        /// Finds the ledge drops of a single tile mesh, built from geom and its voxels, solid (in the same coordinates).
        /// </summary>
        /// <returns>Each drop's connection, with its ledge as userId (see GetLedge), and its flight up, with the corner's
        /// distance (see GetFlightCorner)</returns>
        /// <param name="agentMaxStepDown">The deepest drop the agent steps down instead of falling</param>
        public static List<(RcOffMeshConnection connection, int ledge)> Find(DtMeshData data, IRcInputGeomProvider geom, RcHeightfield solid, float agentRadius, float agentHeight, float agentMaxClimb, float agentMaxStepDown, float maxDropHeight)
        {
            var ledgeDrops = new List<(RcOffMeshConnection connection, int ledge)>();

            if (!TryCreateQuery(data, out var query, out var baseRef))
                return ledgeDrops;

            var filter = new DtQueryDefaultFilter();

            var minLedgeDrop = agentMaxClimb;
            // a lip lower than the agent's climb is stepped over on the way off the ledge; a higher one stops it
            var clearanceBottom = agentMaxClimb;
            var clearanceTop = Math.Max(clearanceBottom, agentHeight - ClearanceTopMargin);
            var halfWidth = agentRadius * ClearanceWidthRadii;
            var landingCandidates = new long[MaxLandingCandidates];
            var starts = new List<RcVec3f>();

            foreach (var (polyIndex, _, start, normal) in GetEdgeSamples(data, query, baseRef))
            {
                // an apron is floor added in front of an opening: where it ends is not a ledge (a surface doorway over a
                // dungeon would drop into it)
                if (data.polys[polyIndex].GetArea() == NavArea.Opening || IsNearAccepted(starts, start, LinkSpacing))
                    continue;

                if (!TryFindDrop(baseRef | (long)polyIndex, start, normal, out var landing))
                    continue;

                var tangent = new RcVec3f(-normal.Z, 0f, normal.X);

                starts.Add(start);
                var ledge = PackLedge(tangent, GetLedgeReach(start, normal, new RcVec3f(-tangent.X, 0f, -tangent.Z), landing), GetLedgeReach(start, normal, tangent, landing));
                ledgeDrops.Add((new RcOffMeshConnection(start, landing, agentRadius * 0.5f, false, NavArea.LedgeDrop, NavPolyFlags.LedgeDrop), ledge));

                if (TryFindFlightUp(start, normal, landing, out var corner))
                    ledgeDrops.Add((new RcOffMeshConnection(landing, start, agentRadius * 0.5f, false, NavArea.FlightUp, NavPolyFlags.FlightUp), corner));
            }

            return ledgeDrops;

            // the fall doesn't cover this way: something may hang over the landing. The corner is one body width out from
            // the ledge, or two, so the diagonal doesn't clip its lip
            bool TryFindFlightUp(RcVec3f start, RcVec3f normal, RcVec3f landing, out int corner)
            {
                corner = 0;

                var x = landing.X - start.X;
                var z = landing.Z - start.Z;
                var distance = GeometryHelpers.HorizontalDistance(start, landing);
                if (distance < StartInset || !TryFindEdge(geom, start, normal, agentMaxClimb, agentRadius + EdgeSearchMargin, out var ledgeEdge))
                    return false;

                var direction = new RcVec3f(x / distance, 0f, z / distance);

                for (var widths = 1; widths <= MaxFlightCornerWidths; widths++)
                {
                    corner = (int)MathF.Round((ledgeEdge + widths * 2f * agentRadius) * 10f);
                    var cornerPoint = GetFlightCorner(landing, start, corner);

                    // the body's center, front and back
                    if (IsSlopeClear(landing, cornerPoint, direction, 0f) && IsSlopeClear(landing, cornerPoint, direction, halfWidth) &&
                        IsSlopeClear(landing, cornerPoint, direction, -halfWidth) &&
                        IsLevelWayClear(solid, start, cornerPoint, halfWidth, clearanceBottom, clearanceTop - HeadGraze))
                        return true;
                }

                return false;
            }

            // the body, shifted along direction, all the way up a straight line
            bool IsSlopeClear(RcVec3f from, RcVec3f to, RcVec3f direction, float shift)
            {
                var samples = Math.Max(1, (int)MathF.Ceiling(RcVec3f.Distance(from, to) / (solid.cs * SweepSpacingCells)));

                for (var i = 0; i <= samples; i++)
                {
                    var at = Along(RcVec3f.Lerp(from, to, (float)i / samples), direction, shift);
                    if (IsBodyInWay(solid, at, direction, halfWidth, at.Y + clearanceBottom, at.Y + clearanceTop - HeadGraze))
                        return false;
                }

                return true;
            }

            // how far the drop can be shifted along its ledge in one direction, with a drop to the same floor all the way
            float GetLedgeReach(RcVec3f start, RcVec3f normal, RcVec3f direction, RcVec3f landing)
            {
                var reach = 0f;
                for (var shift = LedgeShiftStep; shift <= MaxLedgeShift; shift += LedgeShiftStep)
                {
                    var at = Along(start, direction, shift);
                    if (query.FindNearestPoly(at, new RcVec3f(LedgeSnapDistance, agentMaxClimb, LedgeSnapDistance), filter, out var polyRef, out var onMesh, out _).Failed() ||
                        polyRef == 0 || IsApartOnPlane(at, onMesh, LedgeSnapDistance) || data.polys[(int)(polyRef - baseRef)].GetArea() == NavArea.Opening)
                        break;

                    if (!TryFindDrop(polyRef, onMesh, normal, out var other) || Math.Abs(other.Y - landing.Y) > SurfaceTolerance ||
                        IsApartOnPlane(Along(landing, direction, shift), other, LandingOvershoot))
                        break;

                    reach = shift;
                }

                return reach;
            }

            // the drop from a point at a boundary edge, out along its normal, if an agent can take it
            bool TryFindDrop(long polyRef, RcVec3f start, RcVec3f normal, out RcVec3f landing)
            {
                landing = default;

                if (!TryFindEdge(geom, start, normal, agentMaxClimb, agentRadius + EdgeSearchMargin, out var ledgeEdge))
                    return false;

                // the floor below, just past the lower floor's eroded edge
                var landingDistance = ledgeEdge + agentRadius + LandingOvershoot;
                if (!TryFindLanding(query, filter, landingCandidates, polyRef, start, Along(start, normal, landingDistance), minLedgeDrop, maxDropHeight, data.header.bmax, out landing))
                    return false;

                // Where the agent comes down, from the start: a radius past the edge if it steps the drop down,
                // else FallDistance past where it leaves the ground, between the edge and a radius past it
                var dropHeight = start.Y - landing.Y;
                var stepsDown = dropHeight <= agentMaxStepDown;
                var fallDistance = FallDistance(dropHeight);
                var nearest = ledgeEdge + (stepsDown ? agentRadius : Math.Max(agentRadius, fallDistance));
                var farthest = ledgeEdge + agentRadius + fallDistance;

                // Further out than the floor found above: the landing is there, and must be the same floor.
                if (farthest > landingDistance)
                {
                    if (!TryFindLanding(query, filter, landingCandidates, polyRef, start, Along(start, normal, farthest), minLedgeDrop, maxDropHeight, data.header.bmax, out var farLanding) ||
                        Math.Abs(farLanding.Y - landing.Y) > SurfaceTolerance)
                        return false;

                    landing = farLanding;
                }

                // falling from the edge and from a radius past it, and coming straight down by the face
                var stepDownAt = Along(start, normal, nearest);
                if (!HasFallClearance(solid, start, normal, ledgeEdge, farthest, landing.Y, halfWidth, clearanceBottom, clearanceTop) ||
                    !HasFallClearance(solid, start, normal, ledgeEdge + agentRadius, farthest, landing.Y, halfWidth, clearanceBottom, clearanceTop) ||
                    stepsDown && IsBodyInWay(solid, stepDownAt, normal, halfWidth, landing.Y + clearanceBottom, start.Y + clearanceTop))
                    return false;

                return LandsBetween(geom, start, normal, nearest, farthest, landing.Y, landing.Y + clearanceBottom, agentRadius);
            }
        }

        /// <summary>
        /// The ledge of a drop, from its connection's userId: the horizontal direction along it, and how far back and
        /// forth along that (min is 0 or below) the drop's start and landing may be shifted together.
        /// </summary>
        public static (RcVec3f tangent, float min, float max) GetLedge(int userId)
        {
            var angle = (userId >>> 16) * MathF.Tau / 65536f;
            return (new RcVec3f(MathF.Cos(angle), 0f, MathF.Sin(angle)), -((userId >> 8) & 0xFF) * 0.1f, (userId & 0xFF) * 0.1f);
        }

        /// <summary>
        /// The userId GetLedge reads: the direction as 16 bits of a turn, then the reach back and forth in decimeters.
        /// </summary>
        private static int PackLedge(RcVec3f tangent, float back, float forth)
        {
            var angle = (int)MathF.Round(MathF.Atan2(tangent.Z, tangent.X) / MathF.Tau * 65536f) & 0xFFFF;
            return angle << 16 | (int)MathF.Round(back * 10f) << 8 | (int)MathF.Round(forth * 10f);
        }

        /// <summary>
        /// Where a flight up (from the lower floor, to the upper) turns level: at the upper end's height, out from it
        /// towards the lower end by the distance in the connection's userId, in decimeters.
        /// </summary>
        public static RcVec3f GetFlightCorner(RcVec3f from, RcVec3f to, int userId)
        {
            var x = from.X - to.X;
            var z = from.Z - to.Z;
            var distance = GeometryHelpers.HorizontalDistance(from, to);
            return Along(to, new RcVec3f(x / distance, 0f, z / distance), userId * 0.1f);
        }

        private static bool IsApartOnPlane(RcVec3f a, RcVec3f b, float distance) =>
            (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z) > distance * distance;

        /// <summary>
        /// Flags the boundary edges of a single tile mesh that are drops (see NavPolyFlags.DropEdge): somewhere along
        /// them the floor ends within the erosion's reach, with nothing in the way of the agent's body before that. The
        /// others have a wall, or anything else, past them.
        /// </summary>
        public static void MarkDropEdges(DtMeshData data, IRcInputGeomProvider geom, RcHeightfield solid, float agentRadius, float agentHeight, float agentMaxClimb)
        {
            if (!TryCreateQuery(data, out var query, out var baseRef))
                return;

            var reach = agentRadius + EdgeSearchMargin;
            var top = Math.Max(agentMaxClimb, agentHeight - ClearanceTopMargin);

            foreach (var (polyIndex, edge, start, normal) in GetEdgeSamples(data, query, baseRef))
            {
                var poly = data.polys[polyIndex];
                var flag = NavPolyFlags.DropEdge << edge;
                if ((poly.flags & flag) == 0 && IsDropAt(geom, solid, start, normal, agentMaxClimb, top, agentRadius * ClearanceWidthRadii, reach))
                    poly.flags |= flag;
            }
        }

        /// <summary>
        /// True if a voxel is solid between minY and maxY anywhere across the agent's body: along the line through at, at
        /// right angles to direction, halfWidth (ClearanceWidthRadii of the radius) to either side. The top comes down
        /// towards the sides as the head sphere does (an arch is passed under). Anything is seen, however thin (a fence
        /// rail).
        /// </summary>
        internal static bool IsBodyInWay(RcHeightfield solid, RcVec3f at, RcVec3f direction, float halfWidth, float minY, float maxY)
        {
            // voxels are rounded outwards: one of leeway at each end, or the floor under minY would be in the way
            var bottom = (int)MathF.Round((minY - solid.bmin.Y) / solid.ch) + 1;
            var radius = halfWidth / ClearanceWidthRadii;
            var steps = Math.Max(1, (int)MathF.Ceiling(2f * halfWidth / (solid.cs * SweepSpacingCells)));

            for (var i = 0; i <= steps; i++)
            {
                var sideways = halfWidth * (2f * i / steps - 1f);
                var x = (int)MathF.Floor((at.X - direction.Z * sideways - solid.bmin.X) / solid.cs);
                var z = (int)MathF.Floor((at.Z + direction.X * sideways - solid.bmin.Z) / solid.cs);
                if (x < 0 || z < 0 || x >= solid.width || z >= solid.height)
                    continue;

                var headDrop = radius - MathF.Sqrt(radius * radius - sideways * sideways);
                var top = (int)MathF.Round((maxY - headDrop - solid.bmin.Y) / solid.ch) - 1;
                for (var span = solid.spans[x + z * solid.width]; span != null; span = span.next)
                {
                    if (span.smin < top && span.smax > bottom)
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True if the agent's body, from bottom to top above its feet, is clear all along the level way between two
        /// points, at the height of the first.
        /// </summary>
        internal static bool IsLevelWayClear(RcHeightfield solid, RcVec3f from, RcVec3f to, float halfWidth, float bottom, float top)
        {
            var x = to.X - from.X;
            var z = to.Z - from.Z;
            var distance = GeometryHelpers.HorizontalDistance(from, to);
            var direction = new RcVec3f(x / distance, 0f, z / distance);

            return HasFallClearance(solid, from, direction, distance, distance, from.Y, halfWidth, bottom, top);
        }

        internal static bool TryCreateQuery(DtMeshData data, out DtNavMeshQuery query, out long baseRef)
        {
            query = null;
            baseRef = 0;

            if (data?.header == null || data.header.polyCount == 0)
                return false;

            var mesh = Pathfinder.CreateTileMesh(data);
            var tile = mesh?.GetTile(0);
            if (tile?.data == null)
                return false;

            query = new DtNavMeshQuery(mesh);
            baseRef = mesh.GetPolyRefBase(tile);
            return true;
        }

        /// <summary>
        /// Points to probe along the boundary edges of the ground polys, SampleSpacing apart, each with its edge's
        /// normal out of the poly.
        /// </summary>
        internal static IEnumerable<(int polyIndex, int edge, RcVec3f start, RcVec3f normal)> GetEdgeSamples(DtMeshData data, DtNavMeshQuery query, long baseRef)
        {
            var verts = data.verts;

            for (var i = 0; i < data.header.polyCount; i++)
            {
                var poly = data.polys[i];
                if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_GROUND)
                    continue;

                var centroid = GetCentroid(verts, poly);

                for (var j = 0; j < poly.vertCount; j++)
                {
                    if (!TryGetBoundaryEdge(verts, poly, j, centroid, out var a, out var b, out var edgeLength, out var normal))
                        continue;

                    var samples = Math.Max(1, (int)MathF.Ceiling(edgeLength / SampleSpacing));
                    for (var k = 0; k < samples; k++)
                    {
                        if (TryGetStart(query, baseRef | (long)i, a, b, (k + 0.5f) / samples, normal, out var start))
                            yield return (i, j, start, normal);
                    }
                }
            }
        }

        private static bool IsDropAt(IRcInputGeomProvider geom, RcHeightfield solid, RcVec3f start, RcVec3f normal, float climb, float top, float halfWidth, float reach)
        {
            // the floor must end short of whatever is in the way of the body, from a lip too high to step over up
            var floorReach = reach;
            for (var distance = 0f; distance <= reach; distance += solid.cs * SweepSpacingCells)
            {
                if (IsBodyInWay(solid, Along(start, normal, distance), normal, halfWidth, start.Y + climb, start.Y + top))
                {
                    floorReach = distance - EdgeProbeStep;
                    break;
                }
            }

            return TryFindEdge(geom, start, normal, climb, floorReach, out _);
        }

        /// <summary>
        /// A poly's edge, if it is on the mesh boundary (no neighbor in the tile, and no portal to another tile), with
        /// its horizontal normal pointing out of the poly.
        /// </summary>
        private static bool TryGetBoundaryEdge(float[] verts, DtPoly poly, int index, RcVec3f centroid, out RcVec3f a, out RcVec3f b, out float length, out RcVec3f normal)
        {
            a = GetVertex(verts, poly.verts[index]);
            b = GetVertex(verts, poly.verts[(index + 1) % poly.vertCount]);
            normal = default;

            var x = b.X - a.X;
            var z = b.Z - a.Z;
            length = GeometryHelpers.HorizontalDistance(a, b);
            if (poly.neis[index] != 0 || length < 0.01f)
                return false;

            normal = new RcVec3f(z / length, 0f, -x / length);
            if (normal.X * ((a.X + b.X) * 0.5f - centroid.X) + normal.Z * ((a.Z + b.Z) * 0.5f - centroid.Z) < 0f)
                normal = new RcVec3f(-normal.X, 0f, -normal.Z);

            return true;
        }

        /// <summary>
        /// The point StartInset inside a boundary edge, fraction f along it, on the poly's surface.
        /// </summary>
        private static bool TryGetStart(DtNavMeshQuery query, long polyRef, RcVec3f a, RcVec3f b, float f, RcVec3f normal, out RcVec3f start)
        {
            var onEdge = new RcVec3f(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f, a.Z + (b.Z - a.Z) * f);
            start = new RcVec3f(onEdge.X - normal.X * StartInset, onEdge.Y, onEdge.Z - normal.Z * StartInset);

            if (query.GetPolyHeight(polyRef, start, out var height).Succeeded())
                start.Y = height;
            else if (query.ClosestPointOnPoly(polyRef, start, out var closest, out _).Succeeded())
                start = closest;
            else
                return false;

            return true;
        }

        /// <summary>
        /// Finds the floor the agent lands on below the probe point: the highest poly under it (within
        /// LandingSearchRadius) that is between minLedgeDrop and maxDropHeight below the start.
        /// </summary>
        private static bool TryFindLanding(DtNavMeshQuery query, IDtQueryFilter filter, long[] candidates, long startRef, RcVec3f start, RcVec3f probe, float minLedgeDrop, float maxDropHeight, RcVec3f tileMax, out RcVec3f landing)
        {
            landing = default;

            var halfHeight = (maxDropHeight - minLedgeDrop) * 0.5f;
            var center = new RcVec3f(probe.X, start.Y - minLedgeDrop - halfHeight, probe.Z);
            var halfExtents = new RcVec3f(LandingSearchRadius, halfHeight, LandingSearchRadius);

            if (query.QueryPolygons(center, halfExtents, filter, candidates, out var count, candidates.Length).Failed())
                return false;

            var found = false;
            for (var i = 0; i < count; i++)
            {
                if (candidates[i] == startRef)
                    continue;

                if (query.ClosestPointOnPoly(candidates[i], probe, out var point, out _).Failed())
                    continue;

                var dx = point.X - probe.X;
                var dz = point.Z - probe.Z;
                if (dx * dx + dz * dz > LandingSearchRadius * LandingSearchRadius)
                    continue;

                var dropHeight = start.Y - point.Y;
                if (dropHeight < minLedgeDrop || dropHeight > maxDropHeight)
                    continue;

                // Detour puts a point on the tile's max x or z edge in the next tile, so its end would not link here
                if (point.X > tileMax.X - TileEdgeMargin || point.Z > tileMax.Z - TileEdgeMargin)
                    continue;

                // the first floor below is the one landed on
                if (!found || point.Y > landing.Y)
                {
                    landing = point;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// How far out (horizontally) an agent that walks off a ledge comes down, from where it leaves the ground: it
        /// keeps the walking speed it had (MotionInterp.LeaveGround), with no control in the air and no drag, so it
        /// falls a plain arc under gravity.
        /// </summary>
        private static float FallDistance(float dropHeight)
        {
            return MotionInterp.WalkAnimSpeed * MathF.Sqrt(2f * dropHeight / -PhysicsGlobals.Gravity);
        }

        /// <summary>
        /// The height of a walking agent's feet when it is horizontally this far out from the ledge drop's start: at the
        /// start's height until it leaves the ground, leave out, then falling (see FallDistance), down to the landing's.
        /// </summary>
        private static float FallHeight(float startY, float landingY, float leave, float distance)
        {
            var time = Math.Max(0f, distance - leave) / MotionInterp.WalkAnimSpeed;
            return Math.Max(landingY, startY + 0.5f * PhysicsGlobals.Gravity * time * time);
        }

        /// <summary>
        /// Finds how far out from the ledge drop's start the floor under it ends, following it in EdgeProbeStep steps,
        /// each within the agent's climb of the last: 0 if there is no floor under the start itself (the mesh can run
        /// past the edge by about a cell). False if the floor goes on past maxDistance.
        /// </summary>
        internal static bool TryFindEdge(IRcInputGeomProvider geom, RcVec3f start, RcVec3f normal, float climb, float maxDistance, out float edge)
        {
            edge = 0f;

            // the detail mesh only approximates the floor under the start
            var floorY = start.Y;
            var below = climb + SurfaceTolerance;

            for (var distance = 0f; distance <= maxDistance; distance += EdgeProbeStep)
            {
                var at = Along(start, normal, distance);
                var from = new RcVec3f(at.X, floorY + climb, at.Z);
                var to = new RcVec3f(at.X, floorY - below, at.Z);
                if (!RaycastGeometry(geom, from, to, out var t))
                    return true;

                edge = distance;
                floorY = from.Y + (to.Y - from.Y) * t;
                below = climb;
            }

            return false;
        }

        /// <summary>
        /// True if the agent comes down on the landing floor wherever it touches down from nearest to farthest out from
        /// the ledge drop's start: at its center and at either side of its body (see FallsOnto).
        /// </summary>
        private static bool LandsBetween(IRcInputGeomProvider geom, RcVec3f start, RcVec3f normal, float nearest, float farthest, float landingY, float fallFrom, float agentRadius)
        {
            var side = new RcVec3f(-normal.Z * agentRadius * 0.6f, 0f, normal.X * agentRadius * 0.6f);
            var samples = Math.Max(1, (int)MathF.Ceiling((farthest - nearest) / TouchdownSpacing));

            for (var i = 0; i <= samples; i++)
            {
                var touchdown = Along(start, normal, nearest + (farthest - nearest) * i / samples);
                if (!FallsOnto(geom, touchdown, fallFrom, landingY) ||
                    !FallsOnto(geom, new RcVec3f(touchdown.X + side.X, touchdown.Y, touchdown.Z + side.Z), fallFrom, landingY) ||
                    !FallsOnto(geom, new RcVec3f(touchdown.X - side.X, touchdown.Y, touchdown.Z - side.Z), fallFrom, landingY))
                    return false;
            }

            return true;
        }

        internal static RcVec3f Along(RcVec3f start, RcVec3f normal, float distance) =>
            new RcVec3f(start.X + normal.X * distance, start.Y, start.Z + normal.Z * distance);

        /// <summary>
        /// True if something falling straight down from fromY at this point first hits a surface at the landing height.
        /// fromY is where the fall clearance test (see HasFallClearance) ends at the touchdown, the agent's climb above
        /// the landing: anything higher is in the agent's way, and anything lower is what it comes down on.
        /// </summary>
        private static bool FallsOnto(IRcInputGeomProvider geom, RcVec3f at, float fromY, float landingY)
        {
            var from = new RcVec3f(at.X, fromY, at.Z);
            var to = new RcVec3f(at.X, landingY - SurfaceTolerance * 2f, at.Z);

            if (!RaycastGeometry(geom, from, to, out var t))
                return false; // nothing to land on

            var hitY = from.Y + (to.Y - from.Y) * t;
            return Math.Abs(hitY - landingY) <= SurfaceTolerance;
        }

        /// <summary>
        /// True if nothing is in the way of the agent's body as it walks from the ledge drop's start, leaves the ground
        /// leave out and falls to the touchdown (touchdownDistance out), from bottom (its climb: a lower lip is
        /// stepped over) up to top above its feet (see FallHeight, IsBodyInWay).
        /// </summary>
        private static bool HasFallClearance(RcHeightfield solid, RcVec3f start, RcVec3f normal, float leave, float touchdownDistance, float landingY, float halfWidth, float bottom, float top)
        {
            var samples = Math.Max(1, (int)MathF.Ceiling(touchdownDistance / (solid.cs * SweepSpacingCells)));

            for (var i = 0; i <= samples; i++)
            {
                var distance = touchdownDistance * i / samples;
                var feet = FallHeight(start.Y, landingY, leave, distance);

                var head = feet < start.Y ? top - HeadGraze : top;

                if (IsBodyInWay(solid, Along(start, normal, distance), normal, halfWidth, feet + bottom, feet + head))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// The nearest hit of a segment with the geometry's triangles, from either side, as a fraction of the segment.
        /// </summary>
        internal static bool RaycastGeometry(IRcInputGeomProvider geom, RcVec3f from, RcVec3f to, out float nearest)
        {
            nearest = float.MaxValue;

            var rectMin = new RcVec2f(Math.Min(from.X, to.X), Math.Min(from.Z, to.Z));
            var rectMax = new RcVec2f(Math.Max(from.X, to.X), Math.Max(from.Z, to.Z));

            foreach (var triMesh in geom.Meshes())
            {
                var meshVerts = triMesh.GetVerts();
                var chunks = triMesh.GetChunksOverlappingRect(rectMin, rectMax);

                foreach (var chunk in chunks)
                {
                    var tris = chunk.tris;
                    for (var j = 0; j + 2 < tris.Length; j += 3)
                    {
                        var v0 = GetVertex(meshVerts, tris[j]);
                        var v1 = GetVertex(meshVerts, tris[j + 1]);
                        var v2 = GetVertex(meshVerts, tris[j + 2]);

                        // most of a chunk is nowhere near the segment, and this is much cheaper than the test
                        if (IsApart(v0.X, v1.X, v2.X, from.X, to.X) || IsApart(v0.Y, v1.Y, v2.Y, from.Y, to.Y) || IsApart(v0.Z, v1.Z, v2.Z, from.Z, to.Z))
                            continue;

                        // the test is one-sided, and the geometry's winding is not consistent
                        if ((RcIntersections.IntersectSegmentTriangle(from, to, v0, v1, v2, out var t) ||
                             RcIntersections.IntersectSegmentTriangle(from, to, v0, v2, v1, out t)) && t < nearest)
                            nearest = t;
                    }
                }
            }

            return nearest <= 1f;
        }

        /// <summary>
        /// True if a triangle's and a segment's coordinates on one axis don't overlap.
        /// </summary>
        private static bool IsApart(float a, float b, float c, float from, float to) =>
            a < from && a < to && b < from && b < to && c < from && c < to ||
            a > from && a > to && b > from && b > to && c > from && c > to;

        internal static bool IsNearAccepted(List<RcVec3f> starts, RcVec3f start, float spacing)
        {
            foreach (var other in starts)
            {
                var dx = other.X - start.X;
                var dz = other.Z - start.Z;
                if (dx * dx + dz * dz < spacing * spacing && Math.Abs(other.Y - start.Y) < 1f)
                    return true;
            }
            return false;
        }

        internal static RcVec3f Offset(RcVec3f point, float height) => new RcVec3f(point.X, point.Y + height, point.Z);

        internal static RcVec3f GetVertex(float[] verts, int index) => new RcVec3f(verts[index * 3], verts[index * 3 + 1], verts[index * 3 + 2]);

        private static RcVec3f GetCentroid(float[] verts, DtPoly poly)
        {
            var x = 0f;
            var z = 0f;
            for (var v = 0; v < poly.vertCount; v++)
            {
                x += verts[poly.verts[v] * 3];
                z += verts[poly.verts[v] * 3 + 2];
            }
            return new RcVec3f(x / poly.vertCount, 0f, z / poly.vertCount);
        }
    }
}
