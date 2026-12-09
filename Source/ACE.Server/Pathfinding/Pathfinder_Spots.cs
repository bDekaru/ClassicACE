using Microsoft.Extensions.Logging;

using ACE.Entity;
using ACE.Server.Pathfinding.Geometry;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using System;
using System.Numerics;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// Questions about a spot on a mesh that decide whether a creature may stand there to shoot (see Creature.IsBadFiringSpot).
    /// </summary>
    public static partial class Pathfinder
    {
        /// <summary>
        /// How far above or below a spot a ledge drop or jump still starts at it.
        /// </summary>
        private const float LinkStartHeightReach = 2.0f;

        /// <summary>
        /// Boundary directions tried by IsLinkStartOrConfined: this many axes, each looked along both ways.
        /// </summary>
        private const int ConfinedAxes = 4;

        private const int MaxConfinedRayPolys = 16;

        /// <summary>
        /// Enough for the polygons within a spot's few metres, nearest first.
        /// </summary>
        private const int MaxLinkSearchPolys = 64;

        /// <summary>
        /// True if a ledge drop or a jump starts within linkRadius of a position, or if the mesh ends within confinedReach of it
        /// on both sides along one of a few directions (a doorway or a corridor). False too when there is no mesh there.
        /// </summary>
        public static bool IsLinkStartOrConfined(Position location, float linkRadius, float confinedReach, AgentSize agentSize)
        {
            try
            {
                var group = GetGroupKey(location);
                using var lease = AcquireMesh(location, group, agentSize);
                if (lease == null)
                    return false;

                var query = lease.Query;

                if (!TryFindNearestReachablePoly(query, lease.ToMesh(location), out var startRef, out var startPt, out _))
                    return false;

                return IsNearLinkStart(query, startRef, startPt, linkRadius) || IsConfined(query, startRef, startPt, confinedReach);
            }
            catch (Exception e)
            {
                log.LogError($"Pathfinder: failed to judge the spot {location.ToLOCString()} for shooting from: {e}");
                return false;
            }
        }

        private static bool IsNearLinkStart(DtNavMeshQuery query, long startRef, RcVec3f startPt, float radius)
        {
            Span<long> polys = stackalloc long[MaxLinkSearchPolys];
            Span<long> parents = stackalloc long[MaxLinkSearchPolys];
            Span<float> costs = stackalloc float[MaxLinkSearchPolys];

            if (query.FindPolysAroundCircle(startRef, startPt, radius, AllPolysFilter, polys, parents, costs, out var count, MaxLinkSearchPolys).Failed())
                return false;

            for (var i = 0; i < count; i++)
            {
                if (query.GetAttachedNavMesh().GetTileAndPolyByRef(polys[i], out var tile, out var poly).Failed() ||
                    poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION || poly.GetArea() != NavArea.LedgeDrop && poly.GetArea() != NavArea.Jump)
                    continue;

                var start = LedgeDropFinder.GetVertex(tile.data.verts, poly.verts[0]);
                if (Vector2.DistanceSquared(new Vector2(start.X, start.Z), new Vector2(startPt.X, startPt.Z)) <= radius * radius && MathF.Abs(start.Y - startPt.Y) <= LinkStartHeightReach)
                    return true;
            }

            return false;
        }

        private static bool IsConfined(DtNavMeshQuery query, long startRef, RcVec3f startPt, float reach)
        {
            for (var i = 0; i < ConfinedAxes; i++)
            {
                var angle = i * MathF.PI / ConfinedAxes;
                var (x, z) = (MathF.Cos(angle) * reach, MathF.Sin(angle) * reach);

                if (HitsBoundary(query, startRef, startPt, new RcVec3f(startPt.X + x, startPt.Y, startPt.Z + z)) &&
                    HitsBoundary(query, startRef, startPt, new RcVec3f(startPt.X - x, startPt.Y, startPt.Z - z)))
                    return true;
            }

            return false;
        }
        private static bool HitsBoundary(DtNavMeshQuery query, long startRef, RcVec3f from, RcVec3f to)
        {
            Span<long> polys = stackalloc long[MaxConfinedRayPolys];

            // t is float.MaxValue when the ray reaches the end
            return query.Raycast(startRef, from, to, AllPolysFilter, out var t, out _, polys, out _, polys.Length).Succeeded() && t < 1.0f;
        }
    }
}
