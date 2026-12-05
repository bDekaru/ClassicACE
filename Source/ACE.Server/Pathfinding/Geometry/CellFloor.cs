using ACE.DatLoader;
using DotRecast.Detour;
using DotRecast.Recast;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using EnvCell = ACE.DatLoader.FileTypes.EnvCell;
using Environment = ACE.DatLoader.FileTypes.Environment;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// A dungeon's floor is only walkable inside its cells: the tops of ceilings and roofs have floor-like polygons that
    /// nothing can ever stand on. The geometry stays solid.
    /// </summary>
    public static class CellFloor
    {
        /// <summary>
        /// The heights above a floor that are looked for in the cells, either of which will do.
        /// </summary>
        private static readonly float[] TestHeights = { 0.3f, 1.0f };

        /// <summary>
        /// Makes the floor outside every cell unwalkable, keeping the opening aprons, which lie outside by design.
        /// </summary>
        public static void Mark(RcHeightfield solid, IEnumerable<EnvCell> cells, IReadOnlyList<RcConvexVolume> aprons)
        {
            var inCell = new HashSet<RcSpan>();
            foreach (var cell in cells)
            {
                var environment = DatManager.PortalDat.ReadFromDat<Environment>(cell.EnvironmentId);
                var physicsCell = ACE.Server.Physics.Common.DBObj.GetEnvCell(cell.Id);
                if (physicsCell == null || environment?.Cells == null || !environment.Cells.TryGetValue(cell.CellStructure, out var cellStruct))
                    continue;

                // in landblock coordinates, z up
                var (min, max) = GeometryHelpers.GetBounds(cellStruct.VertexArray.Vertices.Values.Select(v => cell.Position.LocalToGlobal(v.Origin)));

                solid.ForEachSpan(min.X, max.X, min.Y, max.Y, (span, at) =>
                {
                    if (span.area != RcRecast.RC_NULL_AREA && !inCell.Contains(span) && at.Y >= min.Z - TestHeights[^1] && at.Y <= max.Z
                        && TestHeights.Any(h => physicsCell.point_in_cell(new Vector3(at.X, at.Z, at.Y + h))))
                        inCell.Add(span);
                });
            }

            solid.ForEachSpan(float.MinValue, float.MaxValue, float.MinValue, float.MaxValue, (span, at) =>
            {
                if (span.area != RcRecast.RC_NULL_AREA && !inCell.Contains(span)
                    && !aprons.Any(a => at.Y >= a.hmin && at.Y <= a.hmax && DtUtils.PointInPolygon(at, a.verts, a.verts.Length / 3)))
                    span.area = RcRecast.RC_NULL_AREA;
            });
        }
    }
}
