using DotRecast.Recast;
using System.Collections.Generic;
using System.Numerics;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// A patch of fordable water, as a box in Recast space (y up): a quarter of a terrain cell, over the heights of its
    /// terrain. Marked on the heightfield rather than as a convex volume, which would also take narrow floor.
    /// </summary>
    public readonly record struct WaterArea(Vector3 Min, Vector3 Max)
    {
        /// <summary>
        /// Part of the geometry's fingerprint: bump when Mark changes.
        /// </summary>
        public const int Version = 1;

        /// <summary>
        /// Marks the ordinary floor in each patch as Water.
        /// </summary>
        public static void Mark(RcHeightfield solid, IEnumerable<WaterArea> patches)
        {
            foreach (var patch in patches)
            {
                solid.ForEachSpan(patch.Min.X, patch.Max.X, patch.Min.Z, patch.Max.Z, (span, at) =>
                {
                    if (span.area == NavArea.Walkable && at.Y >= patch.Min.Y && at.Y <= patch.Max.Y)
                        span.area = NavArea.Water;
                });
            }
        }
    }
}
