//
// This code is based on Trevis' pathfinding proof of concept at https://gitlab.com/trevis/ace.mods.pathfinding/-/tree/master
//

using Microsoft.Extensions.Logging;

using ACE.Entity;
using ACE.Server.Pathfinding.Geometry;
using ACE.Server.Pathfinding.Reachability;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LandDefs = ACE.Server.Physics.Common.LandDefs;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// Routes: paths on one mesh, and the legs of a route that crosses between meshes through openings.
    /// </summary>
    public static partial class Pathfinder
    {
        /// <summary>
        /// Extra distance turn waypoints are pushed away from the corner they bend around, on top of the agent radius
        /// the mesh keeps from walls and shallow drops. It runs to the edge of a deep drop (see ObstacleErosion).
        /// </summary>
        private const float CornerClearance = 0.3f;

        private const int MaxSurfaceMovePolys = 64;

        /// <summary>
        /// An outdoor route searches at most this many landblocks away from its start, in each direction, and only
        /// requests the tiles in that range. Bounds the search on a server with many landblocks loaded.
        /// </summary>
        private const int MaxRouteLandblockSpan = 2;

        /// <summary>
        /// The span of a RouteProfile.Road search: it is a rare, explicit request (a player following a road), and a
        /// river crossing can be three landblocks long. The search and the tile loads grow with the square of the span
        /// (25 tiles at 2, 81 at 4, each tile a few seconds to build the first time), and monsters search every tick, so
        /// they stay at MaxRouteLandblockSpan.
        /// </summary>
        private const int RoadRouteLandblockSpan = 4;

        private static int GetRouteLandblockSpan(RouteProfile profile) => profile == RouteProfile.Road ? RoadRouteLandblockSpan : MaxRouteLandblockSpan;

        /// <summary>
        /// A ledge drop (see LedgeDropFinder) costs this many times its length, so a creature only takes one
        /// when walking around is clearly longer: it can't come back up the same way.
        /// </summary>
        private const float LedgeDropCostFactor = 5.0f;

        /// <summary>
        /// A jump costs this much plus this many times its length: taken only when walking around is much longer.
        /// </summary>
        private const float JumpCost = 30.0f;
        private const float JumpCostFactor = 3.0f;
        // a takeoff another creature has claimed: another jump close by is better than waiting for it
        private const float ClaimedJumpCost = 20.0f;

        /// <summary>
        /// Narrow floor costs this many times its length: physics lets a creature walk along a wall or fence top, but
        /// it should not choose to over the floor beside it.
        /// </summary>
        private const float NarrowCostFactor = 5.0f;

        /// <summary>
        /// How much more a metre of fordable water (NavArea.Water) costs than one of ground.
        /// </summary>
        private const float WaterCostFactor = 2.0f;

        /// <summary>
        /// How far before and after a terrain pinch's vertex a route lines up with the passage.
        /// </summary>
        private const float PinchApproachDistance = 1.5f;

        /// <summary>
        /// A bend closer than this (horizontally) to a terrain pinch's vertex is dropped.
        /// </summary>
        private const float PinchBendDistance = PinchApproachDistance + 0.5f;

        /// <summary>
        /// A mesh point farther than this above or below a pinch's arm is on another floor.
        /// </summary>
        private const float PinchHeightTolerance = 1.0f;

        /// <summary>
        /// The arm directions of each pinch vertex a route has passed, in world coordinates (Z up).
        /// </summary>
        private static readonly ConcurrentDictionary<Vector3, Vector3[]> PinchArms = new ConcurrentDictionary<Vector3, Vector3[]>();

        /// <summary>
        /// How far the floor may be from a ledge drop's shifted start or landing, across and up or down.
        /// </summary>
        private const float LedgeShiftTolerance = 0.3f;
        private const float LedgeShiftHeightTolerance = 0.6f;

        /// <summary>
        /// Every poly but narrow floor and water, for smoothing a route: its raycasts ignore costs, and would pull a
        /// straight leg across a wall top or a ford.
        /// </summary>
        private static readonly DtQueryDefaultFilter SmoothingFilter = new DtQueryDefaultFilter(0xFFFF, NavPolyFlags.Narrow | NavPolyFlags.Water, Array.Empty<float>());

        /// <summary>
        /// Every poly, for route searches: like AllPolysFilter, with ledge drops, narrow floor and water at their cost factors.
        /// </summary>
        private static readonly DtQueryDefaultFilter RouteFilter = CreateRouteFilter(1.0f, LedgeDropCostFactor);

        /// <param name="offRoadCost">The cost factor of every area but the road (1), ledge drops, jumps and narrow floor.
        /// Water is this times WaterCostFactor</param>
        private static DtQueryDefaultFilter CreateRouteFilter(float offRoadCost, float ledgeDropCost, int excludeFlags = 0, bool flies = false)
        {
            var areaCosts = new float[DtDetour.DT_MAX_AREAS];
            Array.Fill(areaCosts, offRoadCost);
            areaCosts[NavArea.Road] = 1.0f;
            areaCosts[NavArea.Water] = offRoadCost * WaterCostFactor;
            areaCosts[NavArea.LedgeDrop] = ledgeDropCost;
            areaCosts[NavArea.Jump] = flies ? offRoadCost : JumpCostFactor;
            areaCosts[NavArea.Narrow] = NarrowCostFactor;
            areaCosts[NavArea.Pinch] = NarrowCostFactor;
            return new DtQueryDefaultFilter(0xFFFF, excludeFlags | (flies ? 0 : NavPolyFlags.FlightUp), areaCosts);
        }

        /// <summary>
        /// Like RouteFilter for a flyer: flights up too, and drops and jumps at no extra cost, as it can come back (see
        /// JumpFilter for the drops it can't).
        /// </summary>
        private static readonly DtQueryDefaultFilter FlyingRouteFilter = CreateRouteFilter(1.0f, 1.0f, flies: true);

        /// <summary>
        /// Off road costs this many times its length for RouteProfile.Road. Costs must stay at 1 or more (Recast's A* needs
        /// an admissible heuristic); the road is 1. Beyond 2 the routes stay as long and as far off road (measured on a
        /// Holtburg tile: 12.0% off road at 2, 11.9% at 4, against 59.7% without the preference).
        /// </summary>
        internal const float OffRoadCostFactor = 2.0f;

        /// <summary>
        /// Like RouteFilter, but the road is preferred over the ground, and no ledge drops or jumps: RoadFollower walks
        /// every waypoint with a wide arrival radius, which would cut a drop short.
        /// </summary>
        private static readonly DtQueryDefaultFilter RoadRouteFilter = CreateRouteFilter(OffRoadCostFactor, LedgeDropCostFactor, NavPolyFlags.LedgeDrop | NavPolyFlags.Jump);

        /// <summary>
        /// Passes only the jumps within the ability (none without one), and adds their fixed cost, and a further one at a
        /// takeoff in claimed (takeoffs in mesh space, with the radii that have to fit side by side there).
        /// </summary>
        private sealed class JumpFilter : IDtQueryFilter
        {
            private readonly IDtQueryFilter inner;
            private readonly JumpAbility? ability;
            private readonly List<(RcVec3f takeoff, float radii)> claimed;

            public JumpFilter(IDtQueryFilter inner, JumpAbility? ability, List<(RcVec3f takeoff, float radii)> claimed)
            {
                this.inner = inner;
                this.ability = ability;
                this.claimed = claimed;
            }

            public bool PassFilter(long refs, DtMeshTile tile, DtPoly poly)
            {
                return inner.PassFilter(refs, tile, poly) && (poly.GetArea() != NavArea.Jump || ability is { } jumps && jumps.CanTake(tile, poly));
            }

            public float GetCost(RcVec3f pa, RcVec3f pb, long prevRef, DtMeshTile prevTile, DtPoly prevPoly, long curRef, DtMeshTile curTile, DtPoly curPoly, long nextRef, DtMeshTile nextTile, DtPoly nextPoly)
            {
                var cost = inner.GetCost(pa, pb, prevRef, prevTile, prevPoly, curRef, curTile, curPoly, nextRef, nextTile, nextPoly);
                if (ability is { Flies: true })
                {
                    // a drop with no flight up beside it is one way for a flyer too
                    return curPoly.GetArea() == NavArea.LedgeDrop && GetRouteLink(curTile, curPoly, true).link == RouteLink.LedgeDrop ? cost * LedgeDropCostFactor : cost;
                }

                if (curPoly.GetArea() != NavArea.Jump)
                    return cost;

                cost += JumpCost;

                if (claimed != null)
                {
                    var start = curTile.data.offMeshCons[curPoly.index - curTile.data.header.offMeshBase].pos[0];
                    foreach (var (takeoff, radii) in claimed)
                    {
                        var (x, z) = (takeoff.X - start.X, takeoff.Z - start.Z);
                        if (JumpClaims.Overlaps(MathF.Sqrt(x * x + z * z), takeoff.Y - start.Y, radii))
                            return cost + ClaimedJumpCost;
                    }
                }

                return cost;
            }
        }

        /// <summary>
        /// Limits a search to the outdoor tiles in a rect of landblocks, so a route towards an unreachable target
        /// doesn't search every loaded tile of the world.
        /// </summary>
        private sealed class TileRectFilter : IDtQueryFilter
        {
            private readonly IDtQueryFilter inner;
            private readonly int minX, minY, maxX, maxY;

            public TileRectFilter(IDtQueryFilter inner, int minX, int minY, int maxX, int maxY)
            {
                this.inner = inner;
                this.minX = minX;
                this.minY = minY;
                this.maxX = maxX;
                this.maxY = maxY;
            }

            public bool PassFilter(long refs, DtMeshTile tile, DtPoly poly)
            {
                var header = tile?.data?.header;
                if (header == null)
                    return false;

                return header.x >= minX && header.x <= maxX && header.y >= minY && header.y <= maxY && inner.PassFilter(refs, tile, poly);
            }

            public float GetCost(RcVec3f pa, RcVec3f pb, long prevRef, DtMeshTile prevTile, DtPoly prevPoly, long curRef, DtMeshTile curTile, DtPoly curPoly, long nextRef, DtMeshTile nextTile, DtPoly nextPoly)
            {
                return inner.GetCost(pa, pb, prevRef, prevTile, prevPoly, curRef, curTile, curPoly, nextRef, nextTile, nextPoly);
            }
        }

        /// <summary>
        /// Find a route on the start's mesh group to one of the targets: the end position when it is in that group, or
        /// the openings towards it (see GetCrossingCandidates). Each target comes with an estimate of the distance left
        /// after it, and the shortest complete route counting it wins. Outdoor routes cross landblock edges, searching
        /// up to the profile's span (GetRouteLandblockSpan) of landblocks away from the start. Outdoor tiles load in the
        /// background, so a route through landblocks whose tiles are not loaded yet ends at the edge of the loaded ones.
        /// </summary>
        /// <param name="reached">The index of the target the route leads all the way to, or -1 for a partial route,
        /// which leads as close to the most promising target as the mesh allows.</param>
        /// <returns>A list of positions</returns>
        private static List<Position> FindRoute(Position start, MeshGroupKey group, List<(Position target, float remaining)> targets, AgentSize agentSize, RouteProfile profile, DoorRules? doors, JumpAbility? jumps, out int reached)
        {
            reached = -1;

            if (targets.Count == 0)
                return null; // e.g. two dungeon sections only connected by portals

            if (group.IsOutdoor)
            {
                foreach (var (target, _) in targets)
                    RequestOutdoorTilesBetween(start, target, GetRouteLandblockSpan(profile));
            }

            using var lease = AcquireMesh(start, group, agentSize);
            if (lease == null)
                return null;

            var query = lease.Query;

            if (!TryFindNearestReachablePoly(query, lease.ToMesh(start), out var startRef, out var startPt, out var startOnIsland))
                return null; // the start is not on the mesh

            var pathFilter = GetPathFilter(lease, start, profile, doors, jumps);

            // smoothing must not pull a leg through a closed door the search went around
            var smoothingFilter = doors != null ? new DoorFilter(SmoothingFilter, new DoorRules(false, true)) : (IDtQueryFilter)SmoothingFilter;

            // Path to each target and keep the shortest complete route, counting the estimated distance left after
            // an opening. If no target can be reached, use the partial route towards the most promising one.
            List<Waypoint> best = null;
            List<Waypoint> partial = null;
            var bestScore = float.MaxValue;

            for (var i = 0; i < targets.Count; i++)
            {
                var (target, remaining) = targets[i];
                var targetWaypoints = FindWaypoints(query, pathFilter, startRef, startPt, startOnIsland, lease.ToMesh(target), doors != null, jumps is { Flies: true }, out var reachesTarget);
                if (targetWaypoints == null)
                    continue;

                if (!reachesTarget)
                {
                    partial ??= targetWaypoints;
                    continue;
                }

                var score = GetPathLength(startPt, targetWaypoints) + remaining;
                if (score < bestScore)
                {
                    best = targetWaypoints;
                    bestScore = score;
                    reached = i;
                }
            }

            var waypoints = best ?? partial;
            if (waypoints == null)
                return null;

            if (best == null && TrimAtDeepDrop(waypoints) && waypoints.Count == 0)
                return null;

            // clusters of corner waypoints become one with room around it; the corners left are pushed off their walls
            MergeCornerClusters(query, smoothingFilter, waypoints);
            OffsetCorners(query, smoothingFilter, waypoints);
            SlideLedgeDrops(query, smoothingFilter, new Waypoint(ToVector3(startPt), startRef), waypoints);
            SteerAroundObstacles(query, smoothingFilter, group, agentSize, waypoints);

            for (int i = 0; i < waypoints.Count; i++)
                waypoints[i] = SnapToFloor(query, waypoints[i]);

            // each waypoint's cell is looked up from the previous one's, which is usually a few cells away
            var positionList = new List<Position>(waypoints.Count);
            var previous = start;
            foreach (var waypoint in waypoints)
            {
                previous = new RoutePosition(CreatePosition(previous, group, ToRcVec3f(waypoint.Pos)), waypoint.Link, waypoint.Doors, waypoint.LinkData);
                positionList.Add(previous);
            }

            return positionList;
        }

        /// <summary>
        /// Ends a partial route before its first drop too deep to jump back up: getting closer to a target that can't be
        /// reached is no reason to go down there. The drop's start goes too, as a runner would carry on over the edge.
        /// </summary>
        private static bool TrimAtDeepDrop(List<Waypoint> waypoints)
        {
            for (var i = 0; i + 1 < waypoints.Count; i++)
            {
                if (waypoints[i].Link == RouteLink.LedgeDrop && waypoints[i].Pos.Y - waypoints[i + 1].Pos.Y > JumpFinder.MaxJumpHeight)
                {
                    waypoints.RemoveRange(i, waypoints.Count - i);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The filter a route search runs with: every poly, but outdoors only within the profile's span
        /// landblocks of the start. With door rules, doors are judged by them (see DoorFilter).
        /// </summary>
        private static IDtQueryFilter GetPathFilter(MeshLease lease, Position start, RouteProfile profile, DoorRules? doors, JumpAbility? jumps)
        {
            List<(RcVec3f takeoff, float radii)> claimed = null;
            if (jumps is { Flies: false } walker)
            {
                // an indoor mesh's coordinates are local to its landblock
                claimed = JumpClaims.GetOthers(walker.Walker)
                    .Where(c => lease.IsOutdoor || c.takeoff.Landblock == start.Landblock)
                    .Select(c => (lease.ToMesh(c.takeoff), c.radius + walker.Radius))
                    .ToList();
            }

            var polyFilter = profile == RouteProfile.Road ? RoadRouteFilter : jumps is { Flies: true } ? FlyingRouteFilter : RouteFilter;
            IDtQueryFilter filter = new JumpFilter(polyFilter, jumps, claimed);
            if (doors is { } rules)
                filter = new DoorFilter(filter, rules);

            if (!lease.IsOutdoor)
                return filter;

            var (x, y) = GetLandblockCoords(start.Cell);
            var span = GetRouteLandblockSpan(profile);
            return new TileRectFilter(filter, x - span, y - span, x + span, y + span);
        }

        /// <summary>
        /// The string-pulled path from a start poly to a target, as waypoints. reachesTarget is false for a partial
        /// path, which leads as close to the target as the mesh allows. Returns null if there is no path at all.
        /// </summary>
        private static List<Waypoint> FindWaypoints(DtNavMeshQuery query, IDtQueryFilter pathFilter, long startRef, RcVec3f startPt, bool startOnIsland, RcVec3f target, bool markDoors, bool flies, out bool reachesTarget)
        {
            reachesTarget = false;

            // From the main area, a target next to an island (e.g. beside a table) is snapped to the floor rather
            // than onto the island; from an island, the target is looked up anywhere.
            var endFound = startOnIsland
                ? TryFindNearestPoly(query, AllPolysFilter, target, out var endRef, out var endPt)
                : TryFindNearestReachablePoly(query, target, out endRef, out endPt, out _);
            if (!endFound)
                return null; // the target is not on the mesh (outdoors: possibly its tile is not loaded yet)

            // the buffers only live for this call (the waypoints are copied out), so they are rented
            var polys = ArrayPool<long>.Shared.Rent(MaxPolys);
            var path = ArrayPool<DtStraightPath>.Shared.Rent(MaxPolys);
            try
            {
                var pathStatus = query.FindPath(startRef, endRef, startPt, endPt, pathFilter, polys, out int polyCount, MaxPolys);
                if (pathStatus.Failed() || polyCount == 0)
                    return null;

                // When the target is unreachable (or the corridor did not fit in the buffer, or the search ran out of
                // nodes) the corridor ends on another poly: a partial route, as close to the target as the mesh allows.
                var lastPolyRef = polys[polyCount - 1];
                var reachesEnd = lastPolyRef == endRef;

                var pathEnd = endPt;
                if (!reachesEnd && query.ClosestPointOnPoly(lastPolyRef, endPt, out var clampedEnd, out _).Succeeded())
                    pathEnd = clampedEnd;

                var straightStatus = query.FindStraightPath(startPt, pathEnd, polys, polyCount, path, out int straightPathCount, MaxPolys, 0);
                if (straightStatus.Failed() || straightPathCount == 0)
                    return null;

                var points = GetStraightPoints(query, startPt, pathEnd, polys, polyCount, path, straightPathCount, markDoors);

                var waypoints = new List<Waypoint>(points.Count + 1);
                for (int i = 0; i < points.Count; i++)
                {
                    var (entry, entered) = points[i];
                    var link = RouteLink.None;
                    var linkData = 0;
                    if ((entry.flags & DtStraightPathFlags.DT_STRAIGHTPATH_OFFMESH_CONNECTION) != 0)
                    {
                        link = RouteLink.LedgeDrop;
                        if (query.GetAttachedNavMesh().GetTileAndPolyByRef(entry.refs, out var tile, out var poly).Succeeded())
                            (link, linkData) = GetRouteLink(tile, poly, flies);
                    }

                    // the end vertex of a straight path carries no poly ref, fall back to the last poly of the corridor
                    waypoints.Add(new Waypoint(ToVector3(entry.pos), entry.refs != 0 ? entry.refs : lastPolyRef, link, entered, linkData: linkData));

                    // The landing of a ledge drop or jump must be a waypoint of its own, so it is followed as found. String
                    // pulling can leave it out when the path goes on straight from it.
                    if (link != RouteLink.None && TryGetLinkLanding(query, polys, polyCount, entry.refs, out var landing) &&
                        (i + 1 >= points.Count || Vector3.DistanceSquared(ToVector3(points[i + 1].point.pos), landing.Pos) > 0.01f))
                        waypoints.Add(landing);
                }

                AddPinchWaypoints(query, pathFilter, polys, polyCount, waypoints);

                reachesTarget = reachesEnd;
                return waypoints;
            }
            finally
            {
                ArrayPool<long>.Shared.Return(polys);
                ArrayPool<DtStraightPath>.Shared.Return(path);
            }
        }

        /// <summary>
        /// How a route takes an off-mesh connection, and what it needs of it to (see RoutePosition.LinkData). A flyer
        /// flies a drop that has a flight up beside it, back down the same way.
        /// </summary>
        private static (RouteLink link, int linkData) GetRouteLink(DtMeshTile tile, DtPoly poly, bool flies)
        {
            var connections = tile.data.offMeshCons;
            var connection = connections[poly.index - tile.data.header.offMeshBase];

            if (poly.GetArea() == NavArea.Jump)
                return (RouteLink.Jump, connection.userId);

            if (poly.GetArea() == NavArea.FlightUp)
                return (RouteLink.Flight, connection.userId);

            if (flies)
            {
                // both were made from the same two points (see LedgeDropFinder.Find)
                for (var i = 0; i < tile.data.header.offMeshConCount; i++)
                {
                    var other = connections[i];
                    if (other.pos[0] == connection.pos[1] && other.pos[1] == connection.pos[0] &&
                        tile.data.polys[other.poly].GetArea() == NavArea.FlightUp)
                        return (RouteLink.Flight, other.userId);
                }
            }

            return (RouteLink.LedgeDrop, 0);
        }

        /// <summary>
        /// Gives each terrain pinch on a corridor a waypoint on its vertex and one on the arm on each side, in place of
        /// the bends next to it. Physics only gets a walker through at the vertex itself and heading along the passage,
        /// and string pulling cuts past it, over ground too steep to stand on. A bend is only dropped if the straight
        /// leg replacing it stays on the mesh.
        /// </summary>
        private static void AddPinchWaypoints(DtNavMeshQuery query, IDtQueryFilter filter, long[] polys, int polyCount, List<Waypoint> waypoints)
        {
            var mesh = query.GetAttachedNavMesh();
            var added = new HashSet<Vector3>();
            for (var i = 0; i < polyCount; i++)
            {
                if (mesh.GetTileAndPolyByRef(polys[i], out var tile, out var poly).Failed() || poly.GetArea() != NavArea.Pinch)
                    continue;

                // every point of a pinch poly is next to its vertex; mesh points are y up
                var corner = poly.verts[0] * 3;
                var terrain = TerrainPinch.GetNearestVertex(tile.data.verts[corner], tile.data.verts[corner + 2]);
                if (!added.Add(terrain))
                    continue;

                // the mesh's height, below the terrain's in water
                var vertexPos = new Vector3(terrain.X, terrain.Z, terrain.Y);
                if (query.ClosestPointOnPoly(polys[i], ToRcVec3f(vertexPos), out var onMesh, out _).Succeeded())
                    vertexPos.Y = onMesh.Y;

                var vertex = new Waypoint(vertexPos, polys[i], isPinch: true);

                // the leg of the path that passes nearest the vertex
                var leg = -1;
                var along = 0f;
                var nearest = float.MaxValue;
                for (var j = 0; j + 1 < waypoints.Count; j++)
                {
                    if (waypoints[j].IsLinkStart)
                        continue;

                    // with height: a path can pass over or under the vertex on another floor
                    var from = waypoints[j].Pos;
                    var step = waypoints[j + 1].Pos - from;
                    var t = step.LengthSquared() > 0f ? Math.Clamp(Vector3.Dot(vertex.Pos - from, step) / step.LengthSquared(), 0f, 1f) : 0f;
                    var distance = Vector3.DistanceSquared(from + step * t, vertex.Pos);
                    if (distance < nearest)
                        (leg, along, nearest) = (j, t, distance);
                }

                // a path that only starts or ends next to the vertex does not pass it
                if (leg < 0 || leg == 0 && along == 0f || leg == waypoints.Count - 2 && along == 1f)
                    continue;

                var index = leg + 1;
                waypoints.Insert(index, vertex);

                var arms = PinchArms.GetOrAdd(terrain, FindPinchArms);
                var entry = GetPinchArm(arms, waypoints[index - 1].Pos - vertex.Pos, -1);
                var exit = GetPinchArm(arms, waypoints[index + 1].Pos - vertex.Pos, entry);
                var hasEntry = TryGetPinchApproach(query, filter, vertex, arms, entry, out var before);
                var hasExit = TryGetPinchApproach(query, filter, vertex, arms, exit, out var after);

                bool IsBendNextToVertex(int j) => IsMergeable(waypoints, j) && Flatten(waypoints[j].Pos - vertex.Pos).Length() < PinchBendDistance;

                // the approach is left out for a path coming from or ending closer to the vertex, where it would turn back
                bool IsBeyond(int j, bool hasApproach, Waypoint approach) => hasApproach && Vector3.Dot(waypoints[j].Pos - approach.Pos, approach.Pos - vertex.Pos) > 0f;

                // a run of bends goes as a whole, back to the farthest waypoint with a straight leg: one of them alone often has none
                var start = index - 1;
                while (start > 0 && IsBendNextToVertex(start))
                    start--;
                for (; start < index - 1; start++)
                {
                    if (!HasLineOfSight(query, filter, waypoints[start], IsBeyond(start, hasEntry, before) ? before : vertex))
                        continue;

                    waypoints.RemoveRange(start + 1, index - start - 1);
                    index = start + 1;
                    break;
                }

                var end = index + 1;
                while (end < waypoints.Count - 1 && IsBendNextToVertex(end))
                    end++;
                for (; end > index + 1; end--)
                {
                    if (!HasLineOfSight(query, filter, waypoints[end], IsBeyond(end, hasExit, after) ? after : vertex))
                        continue;

                    waypoints.RemoveRange(index + 1, end - index - 1);
                    break;
                }

                if (IsBeyond(index + 1, hasExit, after))
                    waypoints.Insert(index + 1, after);
                if (IsBeyond(index - 1, hasEntry, before))
                    waypoints.Insert(index, before);
            }
        }

        /// <summary>
        /// The arm directions of the pinch on a terrain vertex (see TerrainPinch). The vertex and the result have Z up.
        /// </summary>
        private static Vector3[] FindPinchArms(Vector3 vertex)
        {
            var gridX = (int)MathF.Round(vertex.X / LandDefs.CellLength);
            var gridY = (int)MathF.Round(vertex.Y / LandDefs.CellLength);

            // the vertex's triangles are in the landblocks of the four cells around it
            var triangles = new List<(Vector3 a, Vector3 b, Vector3 c)>();
            foreach (var blockX in new[] { (gridX - 1) / LandDefs.BlockSide, gridX / LandDefs.BlockSide }.Distinct())
            {
                foreach (var blockY in new[] { (gridY - 1) / LandDefs.BlockSide, gridY / LandDefs.BlockSide }.Distinct())
                {
                    var polys = ReadTerrain((uint)(blockX << 24 | blockY << 16));
                    if (polys == null)
                        continue;

                    AddTerrainTriangles(triangles, polys, new Vector3(blockX * LandDefs.BlockLength, blockY * LandDefs.BlockLength, 0f));
                }
            }

            var position = new Vector2(vertex.X, vertex.Y);
            return TerrainPinch.Find(triangles, position, position).Select(p => p.Direction).ToArray();
        }

        /// <summary>
        /// The arm, other than the excluded one, that points most towards an offset from the vertex (y up); -1 if none.
        /// </summary>
        private static int GetPinchArm(Vector3[] arms, Vector3 towards, int excluded)
        {
            var best = -1;
            var bestDot = float.MinValue;
            for (var i = 0; i < arms.Length; i++)
            {
                var dot = arms[i].X * towards.X + arms[i].Y * towards.Z;
                if (i != excluded && dot > bestDot)
                    (best, bestDot) = (i, dot);
            }
            return best;
        }

        /// <summary>
        /// The waypoint on a pinch's arm, if the mesh reaches there at about the arm's height.
        /// </summary>
        private static bool TryGetPinchApproach(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint vertex, Vector3[] arms, int arm, out Waypoint approach)
        {
            approach = default;
            if (arm < 0)
                return false;

            var pos = vertex.Pos + new Vector3(arms[arm].X, arms[arm].Z, arms[arm].Y) * PinchApproachDistance;
            if (!TryFindFloorAt(query, filter, pos, CornerClearance, PinchHeightTolerance, out var floor))
                return false;

            approach = new Waypoint(floor.Pos, floor.PolyRef, isPinch: true);
            return true;
        }

        /// <summary>
        /// The points of the straight path found along a corridor. With markDoors, a corridor over doors also gets a point
        /// where it enters a door's floor (of the crossings between polys only these are kept), carrying the doors entered.
        /// A door under the start only counts if the path goes through to its other side.
        /// </summary>
        private static List<(DtStraightPath point, uint[] doors)> GetStraightPoints(DtNavMeshQuery query, RcVec3f start, RcVec3f end, long[] polys, int polyCount, DtStraightPath[] path, int pathCount, bool markDoors)
        {
            var mesh = query.GetAttachedNavMesh();
            DoorPlacement[] DoorsOf(long polyRef) => polyRef != 0 && mesh.GetTileAndPolyByRef(polyRef, out _, out var poly).Succeeded() ? GetPolyDoors(poly) : Array.Empty<DoorPlacement>();

            var corners = path.AsSpan(0, pathCount).ToArray();
            var points = new List<(DtStraightPath, uint[])>(pathCount);

            var crossingCount = 0;
            var overDoors = markDoors && Array.FindIndex(polys, 0, polyCount, r => DoorsOf(r).Length > 0) >= 0 &&
                query.FindStraightPath(start, end, polys, polyCount, path, out crossingCount, MaxPolys, DtStraightPathOptions.DT_STRAIGHTPATH_ALL_CROSSINGS).Succeeded();

            if (!overDoors)
            {
                foreach (var corner in corners)
                    points.Add((corner, null));
                return points;
            }

            bool IsBehind(DoorPlacement door, int i) => DoorArea.IsBehind(door, new Vector2(path[i].pos.X, path[i].pos.Z)); // Recast space: y up

            bool GoesThrough(DoorPlacement door)
            {
                var startsBehind = IsBehind(door, 0);
                for (var i = 1; i < crossingCount; i++)
                {
                    if (IsBehind(door, i) != startsBehind)
                        return true;
                    if (Array.IndexOf(DoorsOf(path[i].refs), door) < 0)
                        break;
                }
                return false;
            }

            var next = 0;
            var current = Array.Empty<DoorPlacement>();
            for (var i = 0; i < crossingCount; i++)
            {
                var point = path[i];
                var here = DoorsOf(point.refs);
                var entered = here.Where(door => i == 0 ? GoesThrough(door) : Array.IndexOf(current, door) < 0).Select(door => door.Guid).ToArray();
                current = here;

                var guids = entered.Length > 0 ? entered : null;
                var isCorner = next < corners.Length && Vector3.DistanceSquared(ToVector3(point.pos), ToVector3(corners[next].pos)) < 0.0001f;
                if (isCorner)
                    points.Add((corners[next++], guids));
                else if (guids != null)
                    points.Add((point, guids));
            }

            // a long path's crossings can fill the buffer before its end
            while (next < corners.Length)
                points.Add((corners[next++], null));

            return points;
        }

        /// <summary>
        /// The landing of a ledge drop or jump (an off-mesh connection) on a path corridor, on the poly after it.
        /// </summary>
        private static bool TryGetLinkLanding(DtNavMeshQuery query, long[] polys, int polyCount, long linkRef, out Waypoint landing)
        {
            landing = default;

            var index = Array.IndexOf(polys, linkRef, 0, polyCount);
            if (index <= 0 || index + 1 >= polyCount)
                return false;

            var start = RcVec3f.Zero;
            var end = RcVec3f.Zero;
            var status = query.GetAttachedNavMesh().GetOffMeshConnectionPolyEndPoints(polys[index - 1], linkRef, ref start, ref end);
            if (status.Failed())
                return false;

            landing = new Waypoint(ToVector3(end), polys[index + 1]);
            return true;
        }

        private static float GetPathLength(RcVec3f start, List<Waypoint> waypoints)
        {
            var length = 0f;
            var previous = ToVector3(start);
            foreach (var waypoint in waypoints)
            {
                length += Vector3.Distance(previous, waypoint.Pos);
                previous = waypoint.Pos;
            }
            return length;
        }

        /// <summary>
        /// The most openings FindRoute paths to when picking one.
        /// </summary>
        private const int MaxOpeningCandidates = 3;

        /// <summary>
        /// How many batches of MaxOpeningCandidates a leg tries, the next one only when no opening of the batch before
        /// can be reached: openings that lead nowhere (around an open roof) can rank ahead of the real doorway.
        /// </summary>
        private const int MaxOpeningBatches = 2;

        /// <summary>
        /// Openings closer together than this count as one (e.g. the portals of a double doorway).
        /// </summary>
        private const float SameOpeningDistance = 1.0f;

        /// <summary>
        /// The most legs a route follows. Each crossing between mesh groups starts one: leaving a building, entering one,
        /// or stepping through touching openings into the next building of a compound.
        /// </summary>
        private const int MaxRouteLegs = 12;

        /// <summary>
        /// A leg must end this close to the crossing it was headed for (see Crossing.Near) for the route to continue on
        /// the other side.
        /// </summary>
        private const float OpeningReachDistance = 2.0f;

        /// <summary>
        /// How far onto the outdoor mesh an opening's outdoor side is placed (see GetOpeningOutsidePoint).
        /// </summary>
        private const float OpeningOutsideMargin = 0.3f;

        /// <summary>
        /// Where a route meets an opening on the outdoor mesh, in landblock coordinates. The outdoor mesh keeps an agent
        /// radius from the building's walls, so in front of an opening in a wall it starts about that far out from the
        /// threshold: the point is there, a little onto the mesh, at threshold height.
        /// </summary>
        private static Vector3 GetOpeningOutsidePoint(CellGroupOpening opening, AgentSize agentSize)
        {
            return opening.Position + opening.Normal * (GetAgentRadius(agentSize) + OpeningOutsideMargin);
        }

        /// <summary>
        /// A doorway higher above the terrain than this is no entrance (a balcony or an upper floor).
        /// </summary>
        private const float MaxEntranceHeight = 2.0f;

        /// <summary>
        /// For an outdoor position that is inside a building, the point outside the building's doorway nearest to from;
        /// null when it is in no building.
        /// </summary>
        /// <param name="onTerrain">True if the position has no height yet: it is taken to be on the terrain</param>
        public static Position GetBuildingEntrance(Position position, Position from, bool onTerrain)
        {
            var groups = GetGroups(position.Cell);
            var buildings = groups.ByIndex.Values.Where(g => g.ConnectsToOutside).ToList();
            if (buildings.Count == 0)
                return null;

            // from the dat: PositionExtensions.GetTerrainZ would load a far landblock on the command thread
            var terrain = ReadTerrain(position.Cell & 0xFFFF0000);
            if (terrain == null)
                return null;

            var height = onTerrain ? GetTerrainZ(terrain, position.Pos) : position.PositionZ;
            var point = new Vector3(position.PositionX, position.PositionY, height);
            var building = buildings.FirstOrDefault(g => new[] { CellProbeHeight, 1.5f }.Any(h => groups.FindCell(g.Index, 0, point + new Vector3(0f, 0f, h)) != 0));
            if (building == null)
                return null;

            var key = new MeshGroupKey(position.Cell, building.Index);
            var start = ToGlobal(from);
            var doorways = GetOpenings(key, building, PlayerAgentSize, out _, out _)
                .Where(d => !d.IsHoleEdge && IsOpeningBigEnough(d, PlayerAgentSize))
                .Select(d => GetOpeningOutsidePoint(d, PlayerAgentSize))
                .Where(d => d.Z - GetTerrainZ(terrain, Vector3.Clamp(d, Vector3.Zero, new Vector3(LandDefs.BlockLength - 0.001f, LandDefs.BlockLength - 0.001f, float.MaxValue))) <= MaxEntranceHeight)
                .Select(d => ToGlobal(key.LandblockId, d))
                .ToList();

            return doorways.Count > 0 ? RoadNetwork.ToPosition(doorways.MinBy(d => Vector3.DistanceSquared(start, d))) : null;
        }

        /// <summary>
        /// A way from one mesh group into another through an opening: between an interior group and the outdoors (either
        /// way), or between two interior groups through touching openings (see FindTouchingOpenings). Near is where a
        /// leg on From's mesh heads for it, Far where the next leg starts on To's mesh: the threshold on an interior
        /// mesh, the outdoor point (see GetOpeningOutsidePoint) on the outdoor mesh, whose opening apron reaches it.
        /// NearAt and FarAt are the same points in world coordinates. NearComponent and FarComponent are the mesh
        /// components of the opening at either end: on an interior side as FindPassableOpenings found them, outdoors the
        /// outdoor area in front (see WorldGraph.GetOutdoorArea), -1 when not known. FarDrops are To's component drops
        /// (see FindComponentDrops) the route may take, null outdoors.
        /// </summary>
        private readonly record struct Crossing(MeshGroupKey From, MeshGroupKey To, Position Near, Vector3 NearAt, Position Far, Vector3 FarAt, int NearComponent, int FarComponent, HashSet<(int from, int to)> FarDrops);

        /// <summary>
        /// True if two components (see Crossing) may be the same one: equal, or either not known.
        /// </summary>
        private static bool SameComponent(int a, int b) => a < 0 || b < 0 || a == b;

        /// <summary>
        /// True if a route on component from may get to component to: they may be the same one, or drops lead there.
        /// </summary>
        private static bool CanReachComponent(int from, int to, HashSet<(int from, int to)> drops) => SameComponent(from, to) || drops != null && drops.Contains((from, to));

        /// <summary>
        /// The crossings a route from the start's mesh group to the end's can take, by the group they leave, each with a
        /// straight-line estimate of the distance left from it to the end, through the crossings after it. They are the
        /// crossings of the two groups and of every group joined to them through touching openings, so a route also
        /// enters or leaves a building that only opens into its neighbours. Walks through the outdoors and inside a group
        /// between its openings are estimated as straight lines. Only openings an agent of the given size can get
        /// through are used (see GetOpenings), and as exits only those the reachability bake found outdoor floor in
        /// front of (while their tile has no Recast summary, all of them). EndComponent is the end's component as in
        /// Crossing. With one group for both start and end it plans a detour, for when the mesh doesn't connect the two:
        /// out of the group through one opening and back through another, outdoors through the buildings GetDetourGroups
        /// gives. The group is then only entered again through openings a path leads from to the end.
        /// </summary>
        private static ILookup<MeshGroupKey, (Crossing crossing, float remaining)> PlanCrossings(WorldGraph graph, Position start, MeshGroupKey startGroup, Position end, MeshGroupKey endGroup, int endComponent, AgentSize agentSize, RouteProfile profile, JumpAbility? jumps)
        {
            var detour = startGroup == endGroup;
            // road routes never take ledge drops (see RoadRouteFilter)
            var takesDrops = profile != RouteProfile.Road;
            var crossings = new List<Crossing>();
            var groups = new HashSet<MeshGroupKey> { startGroup, endGroup };
            if (detour && startGroup.IsOutdoor)
                groups.UnionWith(GetDetourGroups(graph, start, end));
            var pending = new Stack<MeshGroupKey>(groups);

            while (pending.TryPop(out var group))
            {
                // the outdoors is entered through the openings of the interior groups
                if (group.IsOutdoor || group.IsNone)
                    continue;

                // one lookup: an unloaded landblock's groups (and touching openings) are built anew on every call
                var landblockGroups = GetGroups(group.LandblockId);
                if (!landblockGroups.ByIndex.TryGetValue(group.Index, out var cellGroup))
                    continue;

                landblockGroups.TouchingOpenings.TryGetValue(group.Index, out var touching);
                var tileSummary = graph?.Summaries[group.LandblockId >> 16];

                var openings = GetOpenings(group, cellGroup, agentSize, out var components, out var drops);
                if (!takesDrops)
                    drops = null;
                for (var d = 0; d < openings.Count; d++)
                {
                    var opening = openings[d];
                    var component = components?[d] ?? -1;
                    var threshold = new Position(opening.CellId, opening.Position, Quaternion.Identity);
                    var thresholdAt = ToGlobal(group.LandblockId, opening.Position);

                    // an opening into another group's leads there, never outside
                    var pairs = touching?.Where(t => IsSameOpening(t.opening, opening)).ToList();
                    if (pairs == null || pairs.Count == 0)
                    {
                        var area = -1;
                        if (tileSummary?.Method == ReachabilityMethod.Recast)
                        {
                            // no outdoor floor in front of it, as the bake judged (a wall outside, a window above the ground)
                            var front = tileSummary.Openings.FindIndex(s => s.Group == group.Index && s.Opening < cellGroup.Openings.Count && IsSameOpening(cellGroup.Openings[s.Opening], opening));
                            if (front < 0)
                                continue;

                            area = graph.GetOutdoorArea(new GraphSpot((int)(group.LandblockId >> 16), GraphSpot.Outdoors, tileSummary.Openings[front].Piece));
                        }

                        var outsideAt = ToGlobal(group.LandblockId, GetOpeningOutsidePoint(opening, agentSize));
                        var outside = CreateOutdoorPosition(outsideAt);
                        crossings.Add(new Crossing(group, MeshGroupKey.Outdoors, threshold, thresholdAt, outside, outsideAt, component, area, null));
                        crossings.Add(new Crossing(MeshGroupKey.Outdoors, group, outside, outsideAt, threshold, thresholdAt, area, component, drops));
                        continue;
                    }

                    foreach (var (_, other, otherOpening) in pairs)
                    {
                        if (!TryGetCellGroup(other, out var otherCellGroup))
                            continue;

                        var otherOpenings = GetOpenings(other, otherCellGroup, agentSize, out var otherComponents, out var otherDrops);
                        if (!takesDrops)
                            otherDrops = null;
                        var otherIndex = otherOpenings.FindIndex(o => IsSameOpening(o, otherOpening));
                        if (otherIndex < 0)
                            continue;

                        var otherThreshold = new Position(otherOpening.CellId, otherOpening.Position, Quaternion.Identity);
                        crossings.Add(new Crossing(group, other, threshold, thresholdAt, otherThreshold, ToGlobal(other.LandblockId, otherOpening.Position), component, otherComponents?[otherIndex] ?? -1, otherDrops));

                        if (groups.Add(other))
                            pending.Push(other);
                    }
                }
            }

            // Dijkstra backwards from the end, measured between the points where legs meet the crossings
            var endAt = ToGlobal(end);
            var remaining = new float[crossings.Count];
            Array.Fill(remaining, float.MaxValue);
            var byTo = Enumerable.Range(0, crossings.Count).ToLookup(i => crossings[i].To);

            // the end's component only narrows the choice: an outdoor area comes from a 2 m map cell, which near a wall
            // or an edge can lie on the far side of it (see GetSummaryPiece)
            var queue = new PriorityQueue<int, float>();
            var into = Enumerable.Range(0, crossings.Count).Where(i => crossings[i].To == endGroup).ToList();
            var matching = into.Where(i => SameComponent(crossings[i].FarComponent, endComponent)).ToList();
            var exits = matching.Count > 0 ? matching : into;

            if (detour)
            {
                // a detour needs exits a path leads from to the end: an opening back onto the start's side often looks
                // the closest
                exits = LeadingToEnd(exits);
                if (exits.Count == 0)
                    exits = LeadingToEnd(into.Except(matching));
            }

            // those of the nearest few openings that a path leads from to the end
            List<int> LeadingToEnd(IEnumerable<int> candidates)
            {
                var tried = new List<Vector3>();
                var leading = new List<int>();
                foreach (var i in candidates.OrderBy(i => Vector3.Distance(crossings[i].FarAt, endAt)))
                {
                    var at = crossings[i].FarAt;
                    if (tried.Any(t => Vector3.Distance(t, at) < SameOpeningDistance))
                        continue;

                    tried.Add(at);
                    FindRoute(crossings[i].Far, endGroup, new List<(Position, float)> { (end, 0f) }, agentSize, profile, null, jumps, out var reached);
                    if (reached >= 0)
                        leading.Add(i);

                    if (tried.Count == MaxOpeningCandidates * MaxOpeningBatches)
                        break;
                }
                return leading;
            }

            foreach (var i in exits)
            {
                remaining[i] = Vector3.Distance(crossings[i].NearAt, endAt);
                queue.Enqueue(i, remaining[i]);
            }

            while (queue.TryDequeue(out var next, out var nextRemaining))
            {
                if (nextRemaining > remaining[next])
                    continue;

                foreach (var i in byTo[crossings[next].From])
                {
                    // a detour passes the group it starts and ends in only at those two ends
                    if (detour && crossings[i].To == endGroup)
                        continue;

                    // straight back where it came from never leads on, but its estimate would pass for a way through. A
                    // detour does come back, through another opening.
                    if (crossings[i].From == crossings[next].To && !(detour && crossings[next].To == endGroup && Vector3.Distance(crossings[i].FarAt, crossings[next].NearAt) >= SameOpeningDistance))
                        continue;

                    // inside a group, only on to an opening on the same mesh component, or one drops lead to
                    if (!CanReachComponent(crossings[i].FarComponent, crossings[next].NearComponent, crossings[i].FarDrops))
                        continue;

                    var through = nextRemaining + Vector3.Distance(crossings[i].NearAt, crossings[next].NearAt);
                    if (through < remaining[i])
                    {
                        remaining[i] = through;
                        queue.Enqueue(i, through);
                    }
                }
            }

            return Enumerable.Range(0, crossings.Count)
                .Where(i => remaining[i] < float.MaxValue)
                .ToLookup(i => crossings[i].From, i => (crossings[i], remaining[i]));
        }

        /// <summary>
        /// The buildings an outdoor detour (see PlanCrossings) may go through: those of the start's and end's landblocks
        /// with at least two openings onto the start's or end's outdoor area. Not every building around, as planning
        /// through one loads its mesh, and creatures chasing a target they can't reach plan detours.
        /// </summary>
        private static IEnumerable<MeshGroupKey> GetDetourGroups(WorldGraph graph, Position start, Position end)
        {
            var startArea = GetOutdoorArea(graph, start);
            var endArea = GetOutdoorArea(graph, end);

            foreach (var landblockId in new[] { start.Cell & 0xFFFF0000, end.Cell & 0xFFFF0000 }.Distinct())
            {
                var tileSummary = graph?.Summaries[landblockId >> 16];

                foreach (var cellGroup in GetGroups(landblockId).ByIndex.Values)
                {
                    var openings = cellGroup.Openings;
                    if (tileSummary?.Method == ReachabilityMethod.Recast)
                    {
                        openings = tileSummary.Openings
                            .Where(s => s.Group == cellGroup.Index && s.Opening < cellGroup.Openings.Count)
                            .Where(s =>
                            {
                                var area = graph.GetOutdoorArea(new GraphSpot((int)(landblockId >> 16), GraphSpot.Outdoors, s.Piece));
                                return SameComponent(area, startArea) || SameComponent(area, endArea);
                            })
                            .Select(s => cellGroup.Openings[s.Opening])
                            .ToList();
                    }

                    if (openings.Any(d => Vector3.Distance(d.Position, openings[0].Position) >= SameOpeningDistance))
                        yield return new MeshGroupKey(landblockId, cellGroup.Index);
                }
            }
        }

        /// <summary>
        /// The crossings out of a group a leg from start could head for (see PlanCrossings): the most promising few by
        /// straight-line estimate of the whole route, best first, for FindRoute to compare by actual path length, in
        /// batches of MaxOpeningCandidates. None leads back onto a group's component the route has walked (visited, -1
        /// for any of it): its estimate runs through that group's walls. Only openings the start's mesh component leads to
        /// are used, -1 for any (see Crossing and CanReachComponent).
        /// </summary>
        private static List<(Crossing crossing, float remaining)> GetCrossingCandidates(ILookup<MeshGroupKey, (Crossing crossing, float remaining)> plan, Position start, int component, HashSet<(int from, int to)> drops, MeshGroupKey group, List<(MeshGroupKey group, int component)> visited, DoorRules? doors)
        {
            var startAt = ToGlobal(start);
            var candidates = new List<(Crossing crossing, float remaining)>(MaxOpeningCandidates * MaxOpeningBatches);
            var reachable = plan[group].Where(c => CanReachComponent(component, c.crossing.NearComponent, drops) && !visited.Any(v => v.group == c.crossing.To && SameComponent(v.component, c.crossing.FarComponent)));
            if (doors is { BlockImpassable: true } blocking)
                reachable = reachable.Where(c => GetCrossingDoors(c.crossing).All(door => CanPassDoor(door, blocking.CanOpenDoors)));

            foreach (var candidate in reachable.OrderBy(c => Vector3.Distance(startAt, c.crossing.NearAt) + c.remaining))
            {
                if (candidates.Any(c => Vector3.Distance(c.crossing.NearAt, candidate.crossing.NearAt) < SameOpeningDistance))
                    continue;

                candidates.Add(candidate);
                if (candidates.Count == MaxOpeningCandidates * MaxOpeningBatches)
                    break;
            }

            return candidates;
        }

        /// <summary>
        /// The outdoor area of an outdoor position (see WorldGraph.GetOutdoorArea), -1 indoors or when not known.
        /// </summary>
        private static int GetOutdoorArea(WorldGraph graph, Position position) =>
            graph == null || position.Indoors ? -1 : graph.GetOutdoorArea(GetGraphSpot(graph.Summaries, graph.Interiors, position));

        /// <summary>
        /// The openings of a landblock's cell groups that open straight into another group's opening (see
        /// WorldGraph.OpeningsTouch: buildings built against each other, also across a landblock border), by group
        /// index. Their outdoor side lies inside the other group.
        /// </summary>
        private static Dictionary<int, List<(CellGroupOpening opening, MeshGroupKey other, CellGroupOpening otherOpening)>> FindTouchingOpenings(uint landblockId, IEnumerable<CellGroup> groups)
        {
            var touching = new Dictionary<int, List<(CellGroupOpening opening, MeshGroupKey other, CellGroupOpening otherOpening)>>();

            try
            {
                var (x, y) = GetLandblockCoords(landblockId);
                var own = groups.Select(g => (key: new MeshGroupKey(landblockId, g.Index), group: g)).ToList();

                // read from the dat once per scan: an unloaded neighbour's groups aren't cached
                var neighbours = new Dictionary<uint, List<(MeshGroupKey key, CellGroup group)>>();

                foreach (var (key, group) in own)
                {
                    foreach (var opening in group.Openings)
                    {
                        // the neighbouring landblocks only for an opening on their edge
                        var dx = opening.Position.X <= WorldGraph.TouchingOpeningDistance ? -1 : opening.Position.X >= Position.BlockLength - WorldGraph.TouchingOpeningDistance ? 1 : 0;
                        var dy = opening.Position.Y <= WorldGraph.TouchingOpeningDistance ? -1 : opening.Position.Y >= Position.BlockLength - WorldGraph.TouchingOpeningDistance ? 1 : 0;
                        var others = own.Where(o => o.key != key);
                        foreach (var (nx, ny) in new[] { (x + dx, y), (x, y + dy), (x + dx, y + dy) }.Distinct())
                        {
                            if ((nx, ny) == (x, y) || nx < 0 || ny < 0 || nx >= 0xFF || ny >= 0xFF)
                                continue;

                            var neighbourId = GetLandblockId(nx, ny);
                            if (!neighbours.TryGetValue(neighbourId, out var neighbourGroups))
                                neighbours[neighbourId] = neighbourGroups = GetGroups(neighbourId).ByIndex.Values.Select(g => (new MeshGroupKey(neighbourId, g.Index), g)).ToList();
                            others = others.Concat(neighbourGroups);
                        }

                        var at = ToGlobal(landblockId, opening.Position);
                        foreach (var (otherKey, otherGroup) in others)
                        {
                            foreach (var otherOpening in otherGroup.Openings)
                            {
                                if (!WorldGraph.OpeningsTouch(ToGlobal(otherKey.LandblockId, otherOpening.Position), otherOpening.Normal, at, opening.Normal))
                                    continue;

                                if (!touching.TryGetValue(group.Index, out var list))
                                    touching[group.Index] = list = new List<(CellGroupOpening, MeshGroupKey, CellGroupOpening)>();
                                list.Add((opening, otherKey, otherOpening));
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                // routes then treat these openings as leading outside, rather than failing on every query
                log.LogError($"Pathfinder: failed to find the touching openings of landblock 0x{landblockId:X8}: {e}");
            }

            return touching;
        }

        /// <summary>
        /// Finds a route that may cross between mesh groups through openings, by chaining FindRoute calls: each leg
        /// runs on one group's mesh, and when it ends at an opening the next leg starts on the other side of it. The
        /// openings are planned first (see PlanCrossings). Within one group the end is routed to directly, and through
        /// openings only if that doesn't reach it (see FindDetourLegs; not for RouteProfile.Road, whose follower would
        /// cut opening waypoints short). Returns the legs in order (the last one may be partial), or null if not even
        /// the first leg was found. Outdoor tiles load in the background, so a leg through the outdoors can be missing
        /// or partial the first time.
        /// </summary>
        /// <param name="reachesEnd">True if the legs lead all the way to the end position</param>
        /// <param name="doors">How closed doors are treated (see DoorRules); null ignores doors</param>
        /// <param name="jumps">What the walker can jump; null takes no jumps</param>
        public static List<List<Position>> FindRouteLegs(Position start, Position end, AgentSize agentSize, out bool reachesEnd, RouteProfile profile = RouteProfile.Default, DoorRules? doors = null, JumpAbility? jumps = null)
        {
            reachesEnd = false;

            try
            {
                var group = GetGroupKey(start);
                var endGroup = GetGroupKey(end);
                if (group.IsNone || endGroup.IsNone)
                    return null;

                // read once: a bake swaps in a new graph, and area numbers differ between graphs
                var graph = reachabilityGraph;
                var plan = group == endGroup ? null : PlanCrossings(graph, start, group, end, endGroup, GetOutdoorArea(graph, end), agentSize, profile, jumps);
                var legs = FollowPlan(graph, plan, start, group, end, endGroup, agentSize, profile, doors, jumps, out reachesEnd);

                // creatures replan towards targets they can't reach: no detour where the direct search already shows
                // none can help (not even a first leg, or an end beyond the search span)
                if (group == endGroup && !reachesEnd && legs != null && profile != RouteProfile.Road && (!group.IsOutdoor || IsWithinRouteSpan(start, end, profile)))
                {
                    var detourLegs = FindDetourLegs(graph, start, end, group, agentSize, profile, doors, jumps);
                    if (detourLegs != null)
                    {
                        reachesEnd = true;
                        return detourLegs;
                    }
                }

                return legs;
            }
            catch (Exception e)
            {
                // creatures call this from their ticks: a failed search is no route, rather than an exception that ends the server
                log.LogError($"Pathfinder: failed to find a route from {start.ToLOCString()} to {end.ToLOCString()}: {e}");

                reachesEnd = false;
                return null;
            }
        }

        /// <summary>
        /// The legs of a detour between two positions of one mesh group (see PlanCrossings), or null if none reaches the
        /// end.
        /// </summary>
        private static List<List<Position>> FindDetourLegs(WorldGraph graph, Position start, Position end, MeshGroupKey group, AgentSize agentSize, RouteProfile profile, DoorRules? doors, JumpAbility? jumps)
        {
            try
            {
                var plan = PlanCrossings(graph, start, group, end, group, GetOutdoorArea(graph, end), agentSize, profile, jumps);
                var legs = FollowPlan(graph, plan, start, group, end, group, agentSize, profile, doors, jumps, out var reachesEnd);
                return reachesEnd ? legs : null;
            }
            catch (Exception e)
            {
                // the direct search's partial route still stands
                log.LogError($"Pathfinder: failed to find a detour from {start.ToLOCString()} to {end.ToLOCString()}: {e}");
                return null;
            }
        }

        private static bool IsWithinRouteSpan(Position a, Position b, RouteProfile profile)
        {
            var (ax, ay) = GetLandblockCoords(a.Cell);
            var (bx, by) = GetLandblockCoords(b.Cell);
            var span = GetRouteLandblockSpan(profile);
            return Math.Abs(ax - bx) <= span && Math.Abs(ay - by) <= span;
        }

        /// <summary>
        /// The legs of a route along a plan (see PlanCrossings), or the single leg to the end without one. Null if not
        /// even the first leg was found.
        /// </summary>
        private static List<List<Position>> FollowPlan(WorldGraph graph, ILookup<MeshGroupKey, (Crossing crossing, float remaining)> plan, Position start, MeshGroupKey group, Position end, MeshGroupKey endGroup, AgentSize agentSize, RouteProfile profile, DoorRules? doors, JumpAbility? jumps, out bool reachesEnd)
        {
            reachesEnd = false;

            var visited = new List<(MeshGroupKey group, int component)>();
            var legs = new List<List<Position>>();
            var current = start;
            var component = plan == null ? -1 : GetOutdoorArea(graph, start);

            // as the end's (see PlanCrossings), the start's area only narrows the choice
            if (plan != null && !plan[group].Any(c => SameComponent(component, c.crossing.NearComponent)))
                component = -1;
            HashSet<(int from, int to)> drops = null;

            for (var i = 0; i < MaxRouteLegs; i++)
            {
                // a detour starts in the end's group, and heads for the end only once it is back
                var final = group == endGroup && (plan == null || i > 0);
                var candidates = final ? null : GetCrossingCandidates(plan, current, component, drops, group, visited, doors);
                var targets = candidates?.Select(c => (c.crossing.Near, c.remaining)).ToList() ?? new List<(Position, float)> { (end, 0f) };

                // a batch of targets at a time; if none reaches one, the partial route of the most promising batch stands
                List<Position> leg = null;
                var reached = -1;
                for (var first = 0; reached < 0 && first < targets.Count; first += MaxOpeningCandidates)
                {
                    var found = FindRoute(current, group, targets.GetRange(first, Math.Min(MaxOpeningCandidates, targets.Count - first)), agentSize, profile, doors, jumps, out var index);
                    if (index >= 0)
                        (leg, reached) = (found, first + index);
                    else
                        leg ??= found;
                }
                if (leg == null || leg.Count == 0)
                    break;

                // A route's first waypoint is where it starts, the mesh point nearest the start position. The route's
                // follower is already there, so it is left out of the first leg unless it carries a door to pass. Later
                // legs start on the other side of an opening, and that point is one of the two that take the follower
                // through it.
                if (i == 0 && leg.Count > 1 && RoutePosition.GetDoors(leg[0]).Length == 0 && RoutePosition.GetLink(leg[0]) == RouteLink.None)
                    leg.RemoveAt(0);

                legs.Add(leg);

                if (final)
                {
                    // the final leg, complete or as close as this mesh gets
                    reachesEnd = reached >= 0;
                    break;
                }

                if (reached < 0)
                    break; // the opening is out of reach on this mesh

                var crossing = candidates[reached].crossing;
                if (Vector3.Distance(ToGlobal(leg[^1]), crossing.NearAt) > OpeningReachDistance)
                    break; // the leg did not make it to the opening

                if (doors != null)
                    AddDoors(leg, GetCrossingDoors(crossing));

                // the group a detour starts in stays open, as the route comes back to it
                if (group != endGroup)
                {
                    visited.Add((group, crossing.NearComponent));
                    // after a drop, the component the route came in on was walked too
                    if (drops != null && component >= 0 && component != crossing.NearComponent)
                        visited.Add((group, component));
                }
                current = crossing.Far;
                component = crossing.FarComponent;
                drops = crossing.FarDrops;
                group = crossing.To;
            }

            return legs.Count > 0 ? legs : null;
        }

        /// <summary>
        /// The length of the route to the end (see GetRouteLength), following it through openings between mesh groups
        /// (see FindRouteLegs). Returns true if the route reaches the end; distance and legs are set either way.
        /// </summary>
        public static bool GetRouteLegsDistance(Position start, Position end, AgentSize agentSize, out float distance, out int legCount, out float endGap)
        {
            distance = 0f;
            legCount = 0;
            endGap = float.MaxValue;

            var legs = FindRouteLegs(start, end, agentSize, out var reachesEnd);
            if (legs == null)
                return false;

            legCount = legs.Count;
            var route = legs.SelectMany(l => l).ToList();
            distance = GetRouteLength(start, route);
            endGap = route[^1].DistanceTo(end);
            return reachesEnd;
        }

        /// <summary>
        /// The length of a route followed from start: the sum of the straight distances between its waypoints.
        /// </summary>
        public static float GetRouteLength(Position start, IEnumerable<Position> route)
        {
            var length = 0f;
            var previous = start;
            foreach (var point in route)
            {
                length += previous.DistanceTo(point);
                previous = point;
            }
            return length;
        }

        /// <summary>
        /// A route point in Recast space (Y up) and the poly it lies on. At the start of a ledge drop or jump, the poly
        /// is its off-mesh connection, and the next waypoint is its landing.
        /// </summary>
        private readonly struct Waypoint
        {
            public readonly Vector3 Pos;
            public readonly long PolyRef;
            public readonly RouteLink Link;
            public bool IsLinkStart => Link != RouteLink.None;
            public readonly uint[] Doors;

            /// <summary>
            /// On a terrain pinch's vertex or lined up with it, where it stays.
            /// </summary>
            public readonly bool IsPinch;

            /// <summary>
            /// See RoutePosition.LinkData.
            /// </summary>
            public readonly int LinkData;

            public Waypoint(Vector3 pos, long polyRef, RouteLink link = RouteLink.None, uint[] doors = null, bool isPinch = false, int linkData = 0)
            {
                LinkData = linkData;
                Pos = pos;
                PolyRef = polyRef;
                Link = link;
                Doors = doors;
                IsPinch = isPinch;
            }
        }

        /// <summary>
        /// Straight path points come from poly vertices, whose height is only approximate. Moves the point onto the
        /// detail mesh so its height matches the real floor, which matters on stairs and ramps.
        /// </summary>
        private static Waypoint SnapToFloor(DtNavMeshQuery query, Waypoint waypoint)
        {
            // a ledge drop or jump starts on its connection, which was placed on the floor when the mesh was built
            if (waypoint.PolyRef == 0 || waypoint.IsLinkStart || waypoint.IsPinch)
                return waypoint;

            var status = query.ClosestPointOnPoly(waypoint.PolyRef, ToRcVec3f(waypoint.Pos), out var closest, out _);
            if (status.Failed())
                return waypoint;

            return new Waypoint(ToVector3(closest), waypoint.PolyRef, doors: waypoint.Doors);
        }

        /// <summary>
        /// Moves along the mesh surface from a waypoint towards a target, stopping at the mesh boundary.
        /// Returns false if the move could not be started.
        /// </summary>
        private static bool MoveAlongSurface(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint from, Vector3 target, out Waypoint reached)
        {
            reached = from;

            Span<long> visited = stackalloc long[MaxSurfaceMovePolys];
            var status = query.MoveAlongSurface(from.PolyRef, ToRcVec3f(from.Pos), ToRcVec3f(target), filter, out var resultPos, visited, out int visitedCount, visited.Length);
            if (status.Failed() || visitedCount == 0)
                return false;

            reached = new Waypoint(ToVector3(resultPos), visited[visitedCount - 1]);
            return true;
        }

        /// <summary>
        /// True if a straight line between the two waypoints stays on the mesh.
        /// </summary>
        private static bool HasLineOfSight(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint from, Waypoint to)
        {
            // only the hit fraction is used, the visited polys don't need to fit
            Span<long> hitPath = stackalloc long[MaxSurfaceMovePolys];
            var status = query.Raycast(from.PolyRef, ToRcVec3f(from.Pos), ToRcVec3f(to.Pos), filter, out float t, out _, hitPath, out _, hitPath.Length);

            // t is float.MaxValue when the ray reaches the end; allow a little slack for end points on a boundary.
            return status.Succeeded() && t >= 0.99f;
        }

        /// <summary>
        /// Shifts each ledge drop's start and landing together along its ledge (see LedgeDropFinder.GetLedge) to where
        /// the route's straight line crosses it, so creatures coming from different places drop side by side instead of
        /// queuing at the drop's one spot. A drop stays where it is unless the legs to and from its new place are clear.
        /// </summary>
        private static void SlideLedgeDrops(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint start, List<Waypoint> waypoints)
        {
            // a drop whose landing ends the route stays, as the route's end would move with it
            for (var i = 0; i + 2 < waypoints.Count; i++)
            {
                var (takeoff, landing) = (waypoints[i], waypoints[i + 1]);
                // not in a chain of drops, where one's landing is the other's start, nor at a door or a pinch
                if (takeoff.Link != RouteLink.LedgeDrop || landing.IsLinkStart || i > 0 && waypoints[i - 1].IsLinkStart ||
                    takeoff.Doors != null || landing.Doors != null || takeoff.IsPinch || landing.IsPinch)
                    continue;

                if (query.GetAttachedNavMesh().GetTileAndPolyByRef(takeoff.PolyRef, out var tile, out var poly).Failed() || poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION)
                    continue;

                var (tangent, min, max) = LedgeDropFinder.GetLedge(tile.data.offMeshCons[poly.index - tile.data.header.offMeshBase].userId);
                var from = i == 0 ? start : waypoints[i - 1];
                var along = ToVector3(tangent);

                // where the line from the waypoint before to the one after crosses the ledge's line, seen from above
                var line = waypoints[i + 2].Pos - from.Pos;
                var crossing = along.X * line.Z - along.Z * line.X;
                if (MathF.Abs(crossing) < 0.001f)
                    continue;

                var offset = from.Pos - takeoff.Pos;
                // only where the leg itself crosses it: on a route doubling back under the ledge the lines meet beyond it
                var crossedAt = (offset.X * along.Z - offset.Z * along.X) / crossing;
                if (crossedAt < 0f || crossedAt > 1f)
                    continue;

                var shift = along * Math.Clamp((offset.X * line.Z - offset.Z * line.X) / crossing, min, max);

                if (!TryFindShifted(takeoff, out var newTakeoff) || !TryFindShifted(landing, out var newLanding) ||
                    !HasLineOfSight(query, filter, from, newTakeoff) || !HasLineOfSight(query, filter, newLanding, waypoints[i + 2]))
                    continue;

                // the takeoff stays on its connection's ref, as a ledge drop's start is
                waypoints[i] = new Waypoint(newTakeoff.Pos, takeoff.PolyRef, RouteLink.LedgeDrop);
                waypoints[i + 1] = newLanding;

                bool TryFindShifted(Waypoint waypoint, out Waypoint shifted) =>
                    TryFindFloorAt(query, filter, waypoint.Pos + shift, LedgeShiftTolerance, LedgeShiftHeightTolerance, out shifted);
            }
        }

        /// <summary>
        /// The floor at a point, as a waypoint, if there is some within these distances across and up or down.
        /// </summary>
        private static bool TryFindFloorAt(DtNavMeshQuery query, IDtQueryFilter filter, Vector3 pos, float across, float upDown, out Waypoint floor)
        {
            var found = TryFindNearestPoly(query, filter, ToRcVec3f(pos), out var polyRef, out var nearest) &&
                Flatten(ToVector3(nearest) - pos).Length() <= across && MathF.Abs(ToVector3(nearest).Y - pos.Y) <= upDown;
            floor = found ? new Waypoint(ToVector3(nearest), polyRef) : default;
            return found;
        }

        /// <summary>
        /// String pulling puts every turn exactly on the mesh boundary, at the corner the path bends around. Creatures
        /// overshoot turns, so they scrape that corner and get stuck. Pushes each turn waypoint away from its corner,
        /// along the open side of the bisector of the turn, by up to CornerClearance (or half the open space in narrow
        /// corridors).
        /// </summary>
        private static void OffsetCorners(DtNavMeshQuery query, IDtQueryFilter filter, List<Waypoint> waypoints)
        {
            for (int i = 1; i < waypoints.Count - 1; i++)
            {
                var current = waypoints[i];
                if (current.PolyRef == 0)
                    continue;

                // the ends of a ledge drop or jump stay where it was found: it was only checked from there; a door's entry stays at
                // its door, and a pinch's on its vertex and arms
                if (current.IsLinkStart || waypoints[i - 1].IsLinkStart || current.Doors != null || current.IsPinch)
                    continue;

                // already clear of every wall (e.g. the waypoint that replaced a corner cluster)
                if (HasRoom(query, filter, current))
                    continue;

                var toPrev = Flatten(waypoints[i - 1].Pos - current.Pos);
                var toNext = Flatten(waypoints[i + 1].Pos - current.Pos);
                if (toPrev.LengthSquared() < 0.0001f || toNext.LengthSquared() < 0.0001f)
                    continue;

                // The path wraps the corner, so the bisector of both legs points into the corner (the wedge between the
                // legs); the open side of the turn, away from it, is the other way.
                var dir = -(Vector3.Normalize(toPrev) + Vector3.Normalize(toNext));
                if (dir.LengthSquared() < 0.0001f)
                    continue; // no turn
                dir = Vector3.Normalize(dir);

                // Measure the open space so a narrow corridor doesn't push the waypoint onto the opposite wall.
                if (!MoveAlongSurface(query, filter, current, current.Pos + dir * (CornerClearance * 2f), out var probe))
                    continue;

                var push = Math.Min(CornerClearance, Flatten(probe.Pos - current.Pos).Length() * 0.5f);
                if (push < 0.05f)
                    continue;

                if (!MoveAlongSurface(query, filter, current, current.Pos + dir * push, out var moved))
                    continue;

                // The legs to the moved point must not cut through another obstacle.
                if (!HasLineOfSight(query, filter, waypoints[i - 1], moved) || !HasLineOfSight(query, filter, moved, waypoints[i + 1]))
                    continue;

                waypoints[i] = moved;
            }
        }

        /// <summary>
        /// Waypoints less than this far apart, in a row, are the bends of one corner (a chamfered or stepped corner of
        /// the mesh boundary makes the path bend two or three times within a metre or two).
        /// </summary>
        private const float CornerClusterDistance = 2.0f;

        /// <summary>
        /// How far from a corner cluster, towards the open side of its turn, the single waypoint that replaces it is looked
        /// for: from CornerMergeStep to CornerMergeMaxOffset, in steps of CornerMergeStep. A point nearer than that to a
        /// 90 degree corner has less than CornerClearance of room.
        /// </summary>
        private const float CornerMergeMaxOffset = 1.6f;

        private const float CornerMergeStep = 0.2f;

        /// <summary>
        /// How far (horizontally) a candidate waypoint may be from the mesh and still count as on it.
        /// </summary>
        private const float OnMeshTolerance = 0.05f;

        /// <summary>
        /// Replaces each cluster of corner waypoints (see CornerClusterDistance) with a single waypoint, placed on the
        /// open side of the turn so that both straight legs to and from it stay on the mesh and it has CornerClearance of
        /// room around it. Creatures stop and start a move at every waypoint, so fewer of them at a corner is smoother; the
        /// route gets a little longer (under 1% on average). A cluster no such waypoint exists for is left as it is. The
        /// first and last waypoint, the ends of a ledge drop or jump, the waypoints after their start and the ones on
        /// terrain pinches are never merged.
        /// </summary>
        private static void MergeCornerClusters(DtNavMeshQuery query, IDtQueryFilter filter, List<Waypoint> waypoints)
        {
            if (waypoints.Count < 4)
                return;

            var result = new List<Waypoint>(waypoints.Count) { waypoints[0] };

            var first = 1;
            while (first < waypoints.Count - 1)
            {
                var last = first;
                if (IsMergeable(waypoints, first))
                    while (last + 1 < waypoints.Count - 1 && IsMergeable(waypoints, last + 1) &&
                           Vector3.Distance(waypoints[last].Pos, waypoints[last + 1].Pos) < CornerClusterDistance)
                        last++;

                if (last > first && TryMergeCluster(query, filter, result[result.Count - 1], waypoints, first, last, out var single))
                    result.Add(single);
                else
                    for (var i = first; i <= last; i++)
                        result.Add(waypoints[i]);

                first = last + 1;
            }

            result.Add(waypoints[waypoints.Count - 1]);

            waypoints.Clear();
            waypoints.AddRange(result);
        }

        /// <summary>
        /// True if a waypoint can belong to a corner cluster: it is on a poly, and is neither a ledge drop's start nor
        /// the landing after one, nor a door's entry or a terrain pinch's waypoint.
        /// </summary>
        private static bool IsMergeable(List<Waypoint> waypoints, int index)
        {
            return waypoints[index].PolyRef != 0 && !waypoints[index].IsLinkStart && !waypoints[index - 1].IsLinkStart && waypoints[index].Doors == null && !waypoints[index].IsPinch;
        }

        private static bool TryMergeCluster(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint previous, List<Waypoint> waypoints, int first, int last, out Waypoint merged)
        {
            merged = default;

            var next = waypoints[last + 1];

            var count = last - first + 1;
            var centroid = Vector3.Zero;
            for (var i = first; i <= last; i++)
                centroid += waypoints[i].Pos;
            centroid /= count;

            // the open side of the turn: away from the bisector of the legs, which points into the corner
            var toPrevious = Flatten(previous.Pos - centroid);
            var toNext = Flatten(next.Pos - centroid);
            if (toPrevious.LengthSquared() < 0.0001f || toNext.LengthSquared() < 0.0001f)
                return false;

            var open = -(Vector3.Normalize(toPrevious) + Vector3.Normalize(toNext));
            var hasOpen = open.LengthSquared() >= 0.0001f;
            if (hasOpen)
                open = Vector3.Normalize(open);

            // the cluster's own waypoints and its centroid, and points out from them on the open side
            var bases = new List<Vector3>(count + 1) { centroid };
            for (var i = first; i <= last; i++)
                bases.Add(waypoints[i].Pos);

            var candidates = new List<(Vector3 pos, float length)>();
            foreach (var origin in bases)
            {
                candidates.Add((origin, Vector3.Distance(previous.Pos, origin) + Vector3.Distance(origin, next.Pos)));
                if (!hasOpen)
                    continue;

                for (var offset = CornerMergeStep; offset <= CornerMergeMaxOffset + 0.001f; offset += CornerMergeStep)
                {
                    var pos = origin + open * offset;
                    candidates.Add((pos, Vector3.Distance(previous.Pos, pos) + Vector3.Distance(pos, next.Pos)));
                }
            }

            // the shortest route through a valid candidate wins, so the cheap arithmetic goes first and the queries stop at the first valid one
            candidates.Sort((a, b) => a.length.CompareTo(b.length));

            foreach (var (pos, _) in candidates)
            {
                if (!TryFindNearestPoly(query, filter, ToRcVec3f(pos), out var polyRef, out var point))
                    continue;

                var found = ToVector3(point);
                if (Flatten(found - pos).LengthSquared() > OnMeshTolerance * OnMeshTolerance)
                    continue; // not on the mesh

                var candidate = new Waypoint(found, polyRef);
                if (!HasRoom(query, filter, candidate))
                    continue;

                if (!HasLineOfSight(query, filter, previous, candidate) || !HasLineOfSight(query, filter, candidate, next))
                    continue;

                merged = candidate;
                return true;
            }

            return false;
        }

        /// <summary>
        /// True if no mesh edge (a wall, or a drop) is closer to the waypoint than CornerClearance.
        /// </summary>
        private static bool HasRoom(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint waypoint)
        {
            // the distance found is the search radius when there is no edge within it
            var status = query.FindDistanceToWall(waypoint.PolyRef, ToRcVec3f(waypoint.Pos), CornerClearance, filter, out var distance, out _, out _);
            return status.Succeeded() && distance >= CornerClearance - 0.001f;
        }
    }
}
