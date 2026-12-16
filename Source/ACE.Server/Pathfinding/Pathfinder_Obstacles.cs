using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Pathfinding.Geometry;
using ACE.Server.WorldObjects;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// Solid objects in routes: chests, vendors, NPCs, lifestones and the like are not in the meshes, so a route can lead
    /// through one. The landblocks register them as they take them in; after a route is found, each leg that passes
    /// within a walker's radius of one is bent round it (see SteerAroundObstacles). Their positions are read as they are
    /// when a route is planned, so an object that is moved, removed or spawned needs no update here. CustomDM only: only
    /// its landblocks register.
    /// </summary>
    public static partial class Pathfinder
    {
        /// <summary>
        /// How much farther from an object than the walker's radius the points of a bend go, so that they are not
        /// found on the edge of its outline.
        /// </summary>
        private const float ObstacleClearance = 0.15f;

        /// <summary>
        /// How far a bend's point may be moved to the mesh. A bend whose point is not within this of the mesh is not
        /// made: there is no room to pass on that side.
        /// </summary>
        private const float ObstacleSnapTolerance = 0.5f;

        /// <summary>
        /// How close to an object a leg that starts in its clearance (see GetObstacleBend) must pass to be bent. The
        /// walker's body is smaller than its mesh's agent radius, so one that stands near an object is not in it.
        /// </summary>
        private const float ObstacleStartMargin = 0.25f;

        /// <summary>
        /// The most bends one route gets. Objects standing side by side can have one leg bend round each in turn.
        /// </summary>
        private const int MaxObstacleBends = 16;

        /// <summary>
        /// How far into the landblock next to its own an object's footprint can reach, at most, for finding the objects
        /// that reach into a leg's landblocks.
        /// </summary>
        private const float ObstacleLandblockReach = 2.0f;

        /// <summary>
        /// A registered object: the footprint of its model in its own frame. Where it stands is read from the object.
        /// </summary>
        private sealed class PlacedObstacle
        {
            public readonly WeakReference<WorldObject> Object;
            public readonly Vector2 Min;
            public readonly Vector2 Max;

            /// <summary>
            /// The lowest and highest the shape reaches, from the object's origin.
            /// </summary>
            public readonly float Bottom;
            public readonly float Top;
            public readonly bool Round;

            /// <summary>
            /// How far the footprint reaches from the object's origin.
            /// </summary>
            public readonly float Reach;

            public PlacedObstacle(WorldObject worldObject, Vector3 min, Vector3 max)
            {
                Object = new WeakReference<WorldObject>(worldObject);
                Min = new Vector2(min.X, min.Y);
                Max = new Vector2(max.X, max.Y);
                (Bottom, Top) = (min.Z, max.Z);

                // a creature stands on a circle, whatever the box round its model
                Round = worldObject is Creature;
                var middle = (Min + Max) / 2f;
                Reach = Round ? middle.Length() + MathF.Max(Max.X - Min.X, Max.Y - Min.Y) / 2f : new Vector2(MathF.Max(-Min.X, Max.X), MathF.Max(-Min.Y, Max.Y)).Length();
            }
        }

        /// <summary>
        /// An obstacle where it stands now, on the ground plane: its centre relative to the start of the leg it was
        /// looked up for (mesh coordinates run to 50000 m, where a float is 4 mm coarse: the geometry works near zero).
        /// </summary>
        private readonly record struct ObstacleSpot(PlacedObstacle Obstacle, Vector2 Center, Quaternion Rotation);

        /// <summary>
        /// The registered objects by landblock (0xAAAA0000), then guid.
        /// </summary>
        private static readonly ConcurrentDictionary<uint, ConcurrentDictionary<uint, PlacedObstacle>> PlacedObstacles = new ConcurrentDictionary<uint, ConcurrentDictionary<uint, PlacedObstacle>>();

        private static readonly ConcurrentDictionary<(uint Setup, float Scale), (Vector3 Min, Vector3 Max)?> ObstacleShapes = new ConcurrentDictionary<(uint Setup, float Scale), (Vector3 Min, Vector3 Max)?>();

        /// <summary>
        /// Called when a landblock takes an object in. Takes the ones that stand where they are put and that creatures
        /// can't walk through: not monsters, players, doors (see RegisterDoor), things that are picked up or are
        /// ethereal.
        /// </summary>
        public static void RegisterObstacle(WorldObject worldObject)
        {
            try
            {
                if (!IsObstacle(worldObject))
                    return;

                var shape = ObstacleShapes.GetOrAdd((worldObject.SetupTableId, worldObject.ObjScale ?? 1f), key => GetObstacleShape(key.Setup, key.Scale));
                if (shape is not { } bounds)
                    return;

                PlacedObstacles.GetOrAdd(worldObject.Location.Cell & 0xFFFF0000, _ => new ConcurrentDictionary<uint, PlacedObstacle>())[worldObject.Guid.Full] = new PlacedObstacle(worldObject, bounds.Min, bounds.Max);
            }
            catch (Exception e)
            {
                // an object that can't be registered is one that routes don't avoid, rather than one that can't spawn
                log.LogError($"Pathfinder: failed to register 0x{worldObject.Guid.Full:X8} {worldObject.Name} as an obstacle: {e}");
            }
        }

        /// <summary>
        /// The shape of a model, or null if it has none or can't be read (cached either way, so a bad model is logged once).
        /// </summary>
        private static (Vector3 Min, Vector3 Max)? GetObstacleShape(uint setupId, float scale)
        {
            try
            {
                return DoorArea.GetShapeBounds(setupId, scale);
            }
            catch (Exception e)
            {
                log.LogError($"Pathfinder: failed to read the shape of model 0x{setupId:X8} for obstacles: {e}");
                return null;
            }
        }

        /// <summary>
        /// What never changes about an object that stands in the way: not whether it is ethereal now (see
        /// GetObstacleSpots).
        /// </summary>
        private static bool IsObstacle(WorldObject worldObject)
        {
            if (worldObject is Player || worldObject.Location == null)
                return false;

            switch (worldObject.WeenieType)
            {
                case WeenieType.Vendor:
                case WeenieType.Creature:
                    return !worldObject.Attackable;
                case WeenieType.Chest:
                case WeenieType.Storage:
                case WeenieType.Container:
                case WeenieType.Switch:
                case WeenieType.Generic:
                case WeenieType.LifeStone:
                    return worldObject.Stuck;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Where the registered objects are that a leg passes within a margin of, and that a walker of that agent size
        /// can't step over or walk under at the leg's height. Not ethereal ones. A route's legs are on the mesh of a
        /// group, in its coordinates: the outdoors only has the outdoor objects, a group of interior cells those of its
        /// landblock. Centres are relative to the leg's start.
        /// </summary>
        private static List<ObstacleSpot> GetObstacleSpots(MeshGroupKey group, Vector3 from, Vector3 to, float margin, AgentSize agentSize)
        {
            List<ObstacleSpot> spots = null;
            var (a, b) = (new Vector2(from.X, from.Z), new Vector2(to.X, to.Z));
            var (low, high) = (Vector2.Min(a, b), Vector2.Max(a, b));
            var leg = b - a;
            var (climb, height) = (GetProfile(agentSize).MaxClimb, GetAgentHeight(agentSize));

            // an object registered in the next landblock can reach in
            foreach (var landblockId in GetObstacleLandblocks(group, low - new Vector2(margin + ObstacleLandblockReach), high + new Vector2(margin + ObstacleLandblockReach)))
            {
                if (!PlacedObstacles.TryGetValue(landblockId, out var obstacles))
                    continue;

                foreach (var (guid, obstacle) in obstacles)
                {
                    if (!obstacle.Object.TryGetTarget(out var worldObject) || worldObject.CurrentLandblock == null)
                    {
                        obstacles.TryRemove(guid, out _);
                        continue;
                    }

                    var location = worldObject.Location;
                    var physicsObj = worldObject.PhysicsObj;
                    if (location == null || location.Indoors == group.IsOutdoor || physicsObj == null || physicsObj.State.HasFlag(PhysicsState.Ethereal))
                        continue;

                    var origin = group.IsOutdoor ? ToGlobal(location) : location.Pos;
                    var center = new Vector2(origin.X, origin.Y) - a;
                    var reach = obstacle.Reach + margin;
                    if (center.X < low.X - a.X - reach || center.X > high.X - a.X + reach || center.Y < low.Y - a.Y - reach || center.Y > high.Y - a.Y + reach)
                        continue;

                    var along = leg.LengthSquared() < 0.0001f ? 0f : Math.Clamp(Vector2.Dot(center, leg) / leg.LengthSquared(), 0f, 1f);
                    if (Vector2.Distance(center, leg * along) > reach)
                        continue;

                    // the floor there is at the leg's height: a walker steps onto a low object or passes under a high one
                    var floor = from.Y + (to.Y - from.Y) * along;
                    if (origin.Z + obstacle.Top < floor + climb || origin.Z + obstacle.Bottom > floor + height)
                        continue;

                    (spots ??= new List<ObstacleSpot>()).Add(new ObstacleSpot(obstacle, center, location.Rotation));
                }
            }

            return spots;
        }

        /// <summary>
        /// True if the leg from one position to another goes through an object's clearance with neither end inside it:
        /// an object has moved in since the route was planned (SteerAroundObstacles bends such a leg round it). A leg that
        /// starts or ends in a clearance is not counted, as routes keep those. Positions on different meshes are not checked.
        /// </summary>
        public static bool IsLegBlockedByObstacle(Position from, Position to, AgentSize agentSize)
        {
            if (PlacedObstacles.IsEmpty)
                return false;

            try
            {
                var group = GetGroupKey(from);
                if (group.IsNone || !GetGroupKey(to).Equals(group))
                    return false;

                var (a, b) = (ToVector3(ToMeshPoint(from.Cell, from.Pos, group.IsOutdoor)), ToVector3(ToMeshPoint(to.Cell, to.Pos, group.IsOutdoor)));
                var radius = GetAgentRadius(agentSize);
                var spots = GetObstacleSpots(group, a, b, radius, agentSize);
                if (spots == null)
                    return false;

                var end = new Vector2(b.X - a.X, b.Z - a.Z);
                foreach (var spot in spots)
                {
                    if (ObstacleDetour.Crosses(Vector2.Zero, end, GetObstacleOutline(spot, radius), out _))
                        return true;
                }

                return false;
            }
            catch (Exception e)
            {
                // creatures check from their ticks: the route as it is stands
                log.LogError($"Pathfinder: failed to check a leg against objects: {e}");
                return false;
            }
        }

        private static IEnumerable<uint> GetObstacleLandblocks(MeshGroupKey group, Vector2 low, Vector2 high)
        {
            if (!group.IsOutdoor)
            {
                yield return group.LandblockId;
                yield break;
            }

            for (var x = Math.Max(0, (int)MathF.Floor(low.X / Position.BlockLength)); x <= Math.Min(0xFF, (int)MathF.Floor(high.X / Position.BlockLength)); x++)
            {
                for (var y = Math.Max(0, (int)MathF.Floor(low.Y / Position.BlockLength)); y <= Math.Min(0xFF, (int)MathF.Floor(high.Y / Position.BlockLength)); y++)
                    yield return GetLandblockId(x, y);
            }
        }

        private static Vector2[] GetObstacleOutline(ObstacleSpot spot, float margin) =>
            ObstacleDetour.GetOutline(spot.Center, spot.Rotation, spot.Obstacle.Min, spot.Obstacle.Max, spot.Obstacle.Round, margin);

        /// <summary>
        /// Bends each leg of a route that goes within the walker's radius of a registered object round it, on the side
        /// that is shorter and has room: the bend's points are on the mesh and the legs to and from them stay on it. A
        /// leg stays as it is if no side has room (an object filling a doorway, as before), and so does an object a leg
        /// ends within the radius of: the route's walker goes there. A leg that starts within the radius, beside the
        /// object, and heads for it first steps out of that clearance (see TryPlaceBypassFromInside). A ledge drop's
        /// own leg is never bent.
        /// </summary>
        private static void SteerAroundObstacles(DtNavMeshQuery query, IDtQueryFilter filter, MeshGroupKey group, AgentSize agentSize, List<Waypoint> waypoints)
        {
            if (PlacedObstacles.IsEmpty)
                return;

            try
            {
                var radius = GetAgentRadius(agentSize);
                var bends = 0;

                for (var i = 0; i + 1 < waypoints.Count && bends < MaxObstacleBends;)
                {
                    var (from, to) = (waypoints[i], waypoints[i + 1]);
                    var points = from.IsLinkStart ? null : GetObstacleBend(query, filter, group, agentSize, radius, from, to);
                    if (points == null)
                    {
                        i++;
                        continue;
                    }

                    // the leg to the first point may pass another object
                    waypoints.InsertRange(i + 1, points);
                    bends++;
                }
            }
            catch (Exception e)
            {
                // creatures plan routes from their ticks: the route as it is stands
                log.LogError($"Pathfinder: failed to steer a route round objects: {e}");
            }
        }

        /// <summary>
        /// The waypoints that take a leg round the first object it passes (in the order it meets them) that has room on
        /// either side, or null if there is none.
        /// </summary>
        private static List<Waypoint> GetObstacleBend(DtNavMeshQuery query, IDtQueryFilter filter, MeshGroupKey group, AgentSize agentSize, float radius, Waypoint from, Waypoint to)
        {
            // the leg runs from the origin to b
            var spots = GetObstacleSpots(group, from.Pos, to.Pos, radius, agentSize);
            if (spots == null)
                return null;

            var origin = new Vector2(from.Pos.X, from.Pos.Z);
            var (a, b) = (Vector2.Zero, new Vector2(to.Pos.X, to.Pos.Z) - origin);
            var hits = new List<(float enter, Vector2[] outline, ObstacleSpot spot)>();

            foreach (var spot in spots)
            {
                var outline = GetObstacleOutline(spot, radius);
                if (ObstacleDetour.Contains(a, outline))
                {
                    // a walker that starts in the clearance, beside the object (not in it), and heads for it (not the
                    // short leg out of the clearance that this bends it to)
                    if (Vector2.Dot(b, spot.Center) > 0f && !ObstacleDetour.Contains(a, GetObstacleOutline(spot, 0f)) && ObstacleDetour.Overlaps(a, b, GetObstacleOutline(spot, ObstacleStartMargin)))
                        hits.Add((0f, outline, spot));
                }
                else if (ObstacleDetour.Crosses(a, b, outline, out var enter))
                    hits.Add((enter, outline, spot));
            }

            foreach (var (_, outline, spot) in hits.OrderBy(hit => hit.enter))
            {
                if (ObstacleDetour.Contains(a, outline))
                {
                    // first out of the clearance, then round the object as from outside it
                    if (TryPlaceBypassFromInside(query, filter, from, to, a, b, spot, outline, radius, out var outPoints))
                        return outPoints;

                    continue;
                }

                // a leg that starts or ends in the clearance bends round the outline itself
                var bend = GetObstacleOutline(spot, radius + ObstacleClearance);
                if (ObstacleDetour.Contains(a, bend) || ObstacleDetour.Contains(b, bend))
                    bend = outline;

                foreach (var bypass in ObstacleDetour.GetBypasses(a, b, bend))
                {
                    if (TryPlaceBypass(query, filter, from, to, bypass, outline, out var points))
                        return points;
                }
            }

            return null;
        }

        /// <summary>
        /// A bypass for a leg that starts in an object's clearance and heads for the object: a point just outside the
        /// clearance, nearest the start, then the way round from there. A leg that ends in the clearance stays as it is,
        /// as the walker goes there.
        /// </summary>
        private static bool TryPlaceBypassFromInside(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint from, Waypoint to, Vector2 a, Vector2 b, ObstacleSpot spot, Vector2[] outline, float radius, out List<Waypoint> points)
        {
            points = null;
            if (ObstacleDetour.Contains(b, outline))
                return false;

            var bend = GetObstacleOutline(spot, radius + ObstacleClearance);
            if (ObstacleDetour.Contains(b, bend))
                bend = outline;

            var exit = ObstacleDetour.GetExitPoint(a, bend);
            var ways = ObstacleDetour.GetBypasses(exit, b, bend);

            // from the exit point the leg may clear the object without a bend
            if (ways.Count == 0)
                ways.Add(new List<Vector2>());

            foreach (var way in ways)
            {
                way.Insert(0, exit);
                if (TryPlaceBypass(query, filter, from, to, way, outline, out points))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Puts the points of a bypass (relative to the leg's start) on the mesh. Fails if one is not within
        /// ObstacleSnapTolerance of it or ends up inside the outline, or if a leg between the points leaves the mesh or
        /// still crosses the outline.
        /// </summary>
        private static bool TryPlaceBypass(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint from, Waypoint to, List<Vector2> bypass, Vector2[] outline, out List<Waypoint> points)
        {
            points = new List<Waypoint>(bypass.Count);
            var origin = new Vector2(from.Pos.X, from.Pos.Z);
            var leg = new Vector2(to.Pos.X, to.Pos.Z) - origin;
            var previous = from;

            foreach (var corner in bypass)
            {
                // the height on the straight leg is where to look for the floor
                var along = leg.LengthSquared() < 0.0001f ? 0f : Math.Clamp(Vector2.Dot(corner, leg) / leg.LengthSquared(), 0f, 1f);
                var at = new RcVec3f(origin.X + corner.X, from.Pos.Y + (to.Pos.Y - from.Pos.Y) * along, origin.Y + corner.Y);
                // a door's floor is for the legs that carry the door
                if (!TryFindNearestPoly(query, filter, at, out var polyRef, out var found) ||
                    query.GetAttachedNavMesh().GetTileAndPolyByRef(polyRef, out _, out var poly).Failed() || poly.GetArea() == NavArea.Door)
                    return false;

                var (point, flat) = (new Waypoint(ToVector3(found), polyRef), new Vector2(found.X, found.Z) - origin);
                if (Vector2.Distance(flat, corner) > ObstacleSnapTolerance || ObstacleDetour.Contains(flat, outline) || !IsObstacleLegClear(query, filter, previous, point, origin, outline))
                    return false;

                points.Add(point);
                previous = point;
            }

            return IsObstacleLegClear(query, filter, previous, to, origin, outline);
        }

        private static bool IsObstacleLegClear(DtNavMeshQuery query, IDtQueryFilter filter, Waypoint from, Waypoint to, Vector2 origin, Vector2[] outline) =>
            HasLineOfSight(query, filter, from, to) && !ObstacleDetour.Crosses(new Vector2(from.Pos.X, from.Pos.Z) - origin, new Vector2(to.Pos.X, to.Pos.Z) - origin, outline, out _);
    }
}
