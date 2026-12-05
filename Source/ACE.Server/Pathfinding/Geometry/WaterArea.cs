using DotRecast.Recast;
using System;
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
                // the columns whose centre is in the patch
                var minX = Math.Max(0, (int)MathF.Ceiling((patch.Min.X - solid.bmin.X) / solid.cs - 0.5f));
                var maxX = Math.Min(solid.width - 1, (int)MathF.Floor((patch.Max.X - solid.bmin.X) / solid.cs - 0.5f));
                var minZ = Math.Max(0, (int)MathF.Ceiling((patch.Min.Z - solid.bmin.Z) / solid.cs - 0.5f));
                var maxZ = Math.Min(solid.height - 1, (int)MathF.Floor((patch.Max.Z - solid.bmin.Z) / solid.cs - 0.5f));

                for (var z = minZ; z <= maxZ; z++)
                {
                    for (var x = minX; x <= maxX; x++)
                    {
                        for (var span = solid.spans[x + z * solid.width]; span != null; span = span.next)
                        {
                            var top = solid.bmin.Y + span.smax * solid.ch;
                            if (span.area == NavArea.Walkable && top >= patch.Min.Y && top <= patch.Max.Y)
                                span.area = NavArea.Water;
                        }
                    }
                }
            }
        }
    }
}
