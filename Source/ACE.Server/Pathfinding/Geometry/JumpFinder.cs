using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Recast;
using DotRecast.Recast.Geom;
using ACE.Server.Physics;
using System;
using System.Collections.Generic;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// Finds the jumps of a mesh, as one-way off-mesh connections: up a ledge too high to walk up, and (indoors) across
    /// a pit to floor at about the same height. Each is only kept with an arc the agent's body clears in the geometry;
    /// its userId holds the apex heights a creature needs and can use (see JumpAbility).
    /// </summary>
    public static class JumpFinder
    {
        /// <summary>
        /// Bump when the jumps found from the same mesh change, so cached meshes are rebuilt.
        /// </summary>
        public const int Version = 7; // 2: clearance tested in the voxels, 3: the head rounded, 4: up jumps clear the face, 5: farther takeoffs, 6: with room behind, 7: following the floor

        /// <summary>
        /// The highest ledge jumped up onto: a one story roof or dungeon level.
        /// </summary>
        public const float MaxJumpHeight = 3.6f;

        /// <summary>
        /// The longest and highest jumps worth a link: past what any creature's run speed and jump skill give.
        /// </summary>
        private const float MaxAcrossDistance = 16f;
        private const float MaxAcrossApex = 6.5f;
        private const float MaxRunSpeed = 9f;

        /// <summary>
        /// How far below the takeoff the floor across a pit may be; a pit is at least this deep.
        /// </summary>
        private const float PitDepth = 1.5f;

        // an up jump that needs more height than this over the highest ledge is in no creature's reach
        private const float MaxExtraUpApex = 1f;

        private const float MinApex = 0.35f;
        private const float ApexStep = 0.3f;

        // a blocked arc is rarely cleared by a slightly higher one, and every try is many raycasts
        private static readonly float[] ExtraUpApexes = { 0.2f, 0.4f, MaxExtraUpApex };

        /// <summary>
        /// Jumps whose starts are closer together than this (and at about the same height) count as one.
        /// </summary>
        private const float LinkSpacing = 2f;

        /// <summary>
        /// How far a takeoff may stand back from the ledge it jumps up to, and how far from a pit's edge it is.
        /// </summary>
        private const float MaxTakeoffBack = 2.5f;
        private const float TakeoffStep = 0.5f;
        private const float PitTakeoffBack = 0.5f;
        private const float TakeoffRoomBehind = 0.3f;
        private const float TakeoffObstacleHeight = 0.2f;

        /// <summary>
        /// Floor needed past a landing, and the smallest piece of floor jumped onto: no crates, tables or wall tops.
        /// </summary>
        private const float LandingDepth = 1f;
        private const float MinLandingArea = 4f;

        private const float EdgeProbeStep = 0.05f;
        private const float GapProbeStep = 0.25f;
        private const float FeetMargin = 0.1f;
        private const float HeadMargin = 0.2f;
        private const float TileEdgeMargin = 0.05f;
        private const float FaceMargin = 0.3f;
        // a landing creature steps over a lip this high at the ledge's edge
        private const float LipMargin = 0.2f;
        // how far below the ledge the feet may be where the body's front reaches the face, and where that front is
        private const float FaceClearance = 0.05f;
        private const float BodyFront = 0.7f;
        private const float MaxApexStep = 0.6f;

        /// <summary>
        /// Finds the jumps of a single tile mesh with its drop edges flagged, built from geom and its voxels, solid (in the same coordinates).
        /// </summary>
        /// <param name="across">Also find jumps across pits</param>
        public static List<(RcOffMeshConnection connection, int userId)> Find(DtMeshData data, IRcInputGeomProvider geom, RcHeightfield solid, float agentRadius, float agentHeight, float agentMaxClimb, bool across)
        {
            var jumps = new List<(RcOffMeshConnection connection, int userId)>();

            if (!LedgeDropFinder.TryCreateQuery(data, out var query, out var baseRef))
                return jumps;

            var mesh = query.GetAttachedNavMesh();
            var (component, componentArea, _) = Pathfinder.FindComponents(mesh, mesh.GetTile(0));
            var filter = new DtQueryDefaultFilter(NavPolyFlags.Walk, 0, Array.Empty<float>());
            var candidates = new long[64];
            var halfWidth = agentRadius * LedgeDropFinder.ClearanceWidthRadii;
            var upStarts = new List<RcVec3f>();
            var acrossStarts = new List<RcVec3f>();

            foreach (var (polyIndex, edge, start, normal) in LedgeDropFinder.GetEdgeSamples(data, query, baseRef))
            {
                var poly = data.polys[polyIndex];
                if ((poly.flags & NavPolyFlags.Walk) == 0 || poly.GetArea() == NavArea.Narrow || poly.GetArea() == NavArea.Pinch)
                    continue;

                var isDrop = (poly.flags & NavPolyFlags.DropEdge << edge) != 0;
                if (isDrop && !across)
                    continue;

                var starts = isDrop ? acrossStarts : upStarts;
                if (LedgeDropFinder.IsNearAccepted(starts, start, LinkSpacing))
                    continue;

                if (isDrop ? !TryFindAcross(start, normal, out var jump) : !TryFindUp(start, normal, out jump))
                    continue;

                starts.Add(start);
                jumps.Add((new RcOffMeshConnection(jump.takeoff, jump.landing, agentRadius * 0.5f, false, NavArea.Jump, NavPolyFlags.Jump),
                    JumpAbility.Pack(jump.minApex, jump.maxApex)));
            }

            return jumps;

            // from a wall facing edge: a face too high to walk up, with floor on top no more than MaxJumpHeight up
            bool TryFindUp(RcVec3f start, RcVec3f normal, out (RcVec3f takeoff, RcVec3f landing, float minApex, float maxApex) jump)
            {
                jump = default;

                var reach = agentRadius + 0.5f;
                var low = agentMaxClimb + 0.05f;
                if (!LedgeDropFinder.RaycastGeometry(geom, LedgeDropFinder.Offset(start, low), LedgeDropFinder.Offset(LedgeDropFinder.Along(start, normal, reach), low), out var t))
                    return false;
                var face = t * reach;

                // the upper mesh keeps up to the radius from a shallow drop
                foreach (var beyond in new[] { 0.3f, agentRadius + 0.3f, agentRadius + 0.8f })
                {
                    if (!TryFindFloor(LedgeDropFinder.Along(start, normal, face + beyond), start.Y + agentMaxClimb, start.Y + MaxJumpHeight + FeetMargin, out var landing, out var landingRef))
                        continue;

                    if (!IsStandable(landingRef))
                        return false;

                    if (!HasFloor(LedgeDropFinder.Along(landing, normal, LandingDepth), landing.Y))
                        continue;

                    // nothing to jump to without room to stand there
                    if (LedgeDropFinder.IsBodyInWay(solid, landing, normal, halfWidth, landing.Y + agentMaxClimb, landing.Y + agentHeight - HeadMargin))
                        return false;

                    landing.Y = GetFloorHeight(landing);

                    // no jumping over a fence at the ledge's edge
                    var beforeFace = LedgeDropFinder.Along(start, normal, face - FaceMargin);
                    beforeFace.Y = landing.Y;
                    if (!LedgeDropFinder.IsLevelWayClear(solid, beforeFace, landing, halfWidth, agentMaxClimb, agentHeight - HeadMargin))
                        return false;

                    // stand back from the face as far as needs no higher jump
                    var previous = start;
                    for (var back = 0f; back <= MaxTakeoffBack; back += TakeoffStep)
                    {
                        var takeoff = LedgeDropFinder.Along(start, normal, -back);
                        if (back > 0f && !TryFindFloor(takeoff, start.Y - 0.3f, start.Y + 0.3f, out takeoff, out _))
                            break;

                        takeoff.Y = GetFloorHeight(takeoff);

                        // nothing to catch on up to and right behind a takeoff farther back, along the floor's slope
                        if (back > 0f)
                        {
                            var behind = LedgeDropFinder.Along(takeoff, normal, -(agentRadius + TakeoffRoomBehind));
                            behind.Y += (takeoff.Y - previous.Y) / TakeoffStep * (agentRadius + TakeoffRoomBehind);
                            if (IsObstructed(previous, takeoff) || IsObstructed(takeoff, behind))
                                break;
                        }

                        previous = takeoff;
                        var rise = landing.Y - takeoff.Y;
                        if (rise <= agentMaxClimb || rise > MaxJumpHeight)
                            break;

                        // a creature that just reaches the ledge lands on it, so the apex needed is the rise
                        var best = jump.minApex > 0f ? jump.minApex : MaxJumpHeight + MaxExtraUpApex;
                        foreach (var extra in ExtraUpApexes)
                        {
                            var apex = RoundUpApex(MathF.Max(MinApex, rise) + extra);
                            if (apex > best)
                                break;

                            if (!ClearsFace(face + back - agentRadius * BodyFront, GeometryHelpers.HorizontalDistance(takeoff, landing), apex, rise) ||
                                !IsArcClear(takeoff, landing, apex, rise, face + back))
                                continue;

                            jump = (takeoff, landing, apex, apex);
                            break;
                        }
                    }

                    return jump.minApex > 0f;
                }

                return false;
            }

            // from a drop edge: floor at about the same height across a real gap
            bool TryFindAcross(RcVec3f start, RcVec3f normal, out (RcVec3f takeoff, RcVec3f landing, float minApex, float maxApex) jump)
            {
                jump = default;

                if (!LedgeDropFinder.TryFindEdge(geom, start, normal, agentMaxClimb, agentRadius + 0.5f, out var edgeAt))
                    return false;

                var checkedTo = start;
                for (var distance = edgeAt + 0.5f; distance <= MaxAcrossDistance; distance += GapProbeStep)
                {
                    var probe = LedgeDropFinder.Along(start, normal, distance);

                    // a wall or rail across the way ends the search
                    if (LedgeDropFinder.RaycastGeometry(geom, LedgeDropFinder.Offset(checkedTo, 1f), LedgeDropFinder.Offset(probe, 1f), out _))
                        return false;
                    checkedTo = probe;

                    if (!TryFindFloor(probe, start.Y - PitDepth, start.Y + agentMaxClimb, out var far, out var farRef))
                        continue;

                    var middle = LedgeDropFinder.Along(start, normal, (edgeAt + distance) * 0.5f);
                    if (LedgeDropFinder.RaycastGeometry(geom, LedgeDropFinder.Offset(middle, FeetMargin), LedgeDropFinder.Offset(middle, -PitDepth - FeetMargin), out _))
                        return false;

                    if (!IsStandable(farRef) || !HasFloor(LedgeDropFinder.Along(far, normal, LandingDepth), far.Y))
                        return false;

                    if (!TryFindFloor(LedgeDropFinder.Along(far, normal, 0.5f), far.Y - 0.3f, far.Y + 0.3f, out var landing, out var landingRef) || !IsStandable(landingRef))
                        landing = far;

                    if (!TryFindFloor(LedgeDropFinder.Along(start, normal, -PitTakeoffBack), start.Y - 0.3f, start.Y + 0.3f, out var takeoff, out _))
                        takeoff = start;

                    takeoff.Y = GetFloorHeight(takeoff);
                    landing.Y = GetFloorHeight(landing);

                    // nor over a fence on either side of the pit
                    var beforeFar = LedgeDropFinder.Along(start, normal, distance - agentRadius);
                    beforeFar.Y = landing.Y;
                    if (!LedgeDropFinder.IsLevelWayClear(solid, takeoff, LedgeDropFinder.Along(start, normal, edgeAt + agentRadius), halfWidth, agentMaxClimb, agentHeight - HeadMargin) ||
                        !LedgeDropFinder.IsLevelWayClear(solid, beforeFar, landing, halfWidth, agentMaxClimb, agentHeight - HeadMargin))
                        return false;

                    var rise = landing.Y - takeoff.Y;
                    var from = RoundUpApex(MathF.Max(MinApex, rise));

                    var minApex = 0f;
                    for (var apex = from; apex <= MaxAcrossApex && minApex == 0f; apex += ApexStep)
                    {
                        if (IsArcClear(takeoff, landing, apex, rise))
                            minApex = apex;
                    }

                    if (minApex == 0f)
                        return false;

                    // a creature may use any apex up to the highest: tried upwards, closer together than the body is tall, up to the first blocked
                    var maxApex = minApex;
                    while (maxApex + MaxApexStep <= MaxAcrossApex && IsArcClear(takeoff, landing, maxApex + MaxApexStep, rise))
                        maxApex += MaxApexStep;

                    if (JumpAbility.GetSpeed(GeometryHelpers.HorizontalDistance(takeoff, landing), rise, maxApex) > MaxRunSpeed)
                        return false;

                    jump = (takeoff, landing, minApex, maxApex);
                    return true;
                }

                return false;
            }

            // a body that meets the face on the way up loses its speed there and drops back, so the feet must be over the ledge by then
            bool ClearsFace(float toFace, float distance, float apex, float rise)
            {
                var time = JumpAbility.GetDuration(rise, apex) * toFace / distance;
                var feet = MathF.Sqrt(-2f * PhysicsGlobals.Gravity * apex) * time + 0.5f * PhysicsGlobals.Gravity * time * time;

                return time > 0f && feet >= rise - FaceClearance;
            }

            // the agent's body along the arc: across its width at its center and front, from the feet to the head
            bool IsArcClear(RcVec3f takeoff, RcVec3f landing, float apex, float rise, float face = float.MaxValue)
            {
                var distance = GeometryHelpers.HorizontalDistance(takeoff, landing);
                var direction = new RcVec3f((landing.X - takeoff.X) / distance, 0f, (landing.Z - takeoff.Z) / distance);
                var speedUp = MathF.Sqrt(-2f * PhysicsGlobals.Gravity * apex);
                var time = JumpAbility.GetDuration(rise, apex);
                var samples = Math.Max(2, (int)MathF.Ceiling(distance / (solid.cs * LedgeDropFinder.SweepSpacingCells)));
                Span<float> offsets = stackalloc[] { 0f, agentRadius * BodyFront };
                var top = agentHeight - HeadMargin;

                for (var i = 0; i <= samples; i++)
                {
                    var t = time * i / samples;
                    var feet = i == samples ? takeoff.Y + rise : takeoff.Y + speedUp * t + 0.5f * PhysicsGlobals.Gravity * t * t;
                    foreach (var forward in offsets)
                    {
                        var along = distance * i / samples + forward;
                        // the body may touch the face of the ledge it jumps up to
                        var bottom = along < face - FaceMargin ? FeetMargin : MathF.Max(FeetMargin, takeoff.Y + rise + LipMargin - feet);

                        if (bottom < top && LedgeDropFinder.IsBodyInWay(solid, LedgeDropFinder.Along(takeoff, direction, along), direction, halfWidth, feet + bottom, feet + top))
                            return false;
                    }
                }

                return true;
            }

            // the highest floor under a spot with its height in the range
            bool TryFindFloor(RcVec3f probe, float minY, float maxY, out RcVec3f point, out long polyRef)
            {
                point = default;
                polyRef = 0;

                var center = new RcVec3f(probe.X, (minY + maxY) * 0.5f, probe.Z);
                if (query.QueryPolygons(center, new RcVec3f(0.2f, (maxY - minY) * 0.5f, 0.2f), filter, candidates, out var count, candidates.Length).Failed())
                    return false;

                for (var i = 0; i < count; i++)
                {
                    if (data.polys[(int)(candidates[i] - baseRef)].GetPolyType() != DtPolyTypes.DT_POLYTYPE_GROUND ||
                        query.ClosestPointOnPoly(candidates[i], probe, out var closest, out _).Failed() ||
                        GeometryHelpers.HorizontalDistance(closest, probe) > 0.2f || closest.Y <= minY || closest.Y > maxY)
                        continue;

                    if (polyRef == 0 || closest.Y > point.Y)
                    {
                        point = closest;
                        polyRef = candidates[i];
                    }
                }

                // Detour puts a point on the tile's max x or z edge in the next tile, so its end would not link here
                return polyRef != 0 && point.X < data.header.bmax.X - TileEdgeMargin && point.Z < data.header.bmax.Z - TileEdgeMargin;
            }

            bool HasFloor(RcVec3f at, float y) => TryFindFloor(at, y - 0.5f, y + 0.5f, out _, out _);

            bool IsStandable(long polyRef)
            {
                var index = (int)(polyRef - baseRef);
                var area = data.polys[index].GetArea();
                return area != NavArea.Narrow && area != NavArea.Pinch && area != NavArea.Opening && componentArea[component[index]] >= MinLandingArea;
            }

            bool IsObstructed(RcVec3f from, RcVec3f to) =>
                LedgeDropFinder.RaycastGeometry(geom, LedgeDropFinder.Offset(from, TakeoffObstacleHeight), LedgeDropFinder.Offset(to, TakeoffObstacleHeight), out _);

            // the mesh only approximates the floor, and a jump's height must not be off by that
            float GetFloorHeight(RcVec3f point)
            {
                var from = LedgeDropFinder.Offset(point, 0.3f);
                var to = LedgeDropFinder.Offset(point, -0.5f);
                return LedgeDropFinder.RaycastGeometry(geom, from, to, out var t) ? from.Y + (to.Y - from.Y) * t : point.Y;
            }
        }

        // apexes are tested as stored: whole decimeters (see JumpAbility.Pack)
        private static float RoundUpApex(float apex) => MathF.Ceiling(apex * 10f - 0.001f) * 0.1f;
    }
}
