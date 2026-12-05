using ACE.Server.Physics.Common;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ACE.Server.Pathfinding.Geometry
{
    /// <summary>
    /// How far below the terrain physics holds a walker in water (see LandblockStruct.calc_water_depth), by quarter of a
    /// terrain cell. Physics steps between the depths; here they ramp across the border, as a step in a mesh would be
    /// limited by the agent's climb, which physics doesn't limit on terrain.
    /// </summary>
    public class WaterDepthField
    {
        /// <summary>
        /// How far to either side of a border between two depths the ramp reaches.
        /// </summary>
        public const float RampReach = 1.0f;

        public const float Deepest = 0.9f;

        private const float QuarterLength = LandDefs.CellLength / 2;

        private readonly Dictionary<(int x, int y), float> quarters = new Dictionary<(int, int), float>();

        /// <summary>
        /// Adds a landblock's quarters; origin is its world position.
        /// </summary>
        public void Add(LandblockStruct landblock, Vector2 origin)
        {
            var sideCells = landblock.SideCellCount;
            var sideVerts = landblock.SideVertexCount;
            var firstX = (int)MathF.Round(origin.X / QuarterLength);
            var firstY = (int)MathF.Round(origin.Y / QuarterLength);

            bool IsWater(int vx, int vy) => LandblockStruct.SurfChar[landblock.Terrain[vx * sideVerts + vy] >> 2 & 0x1F] == 1;

            for (var x = 0; x < sideCells; x++)
            {
                for (var y = 0; y < sideCells; y++)
                {
                    bool sw = IsWater(x, y), se = IsWater(x + 1, y), nw = IsWater(x, y + 1), ne = IsWater(x + 1, y + 1);
                    if (!sw && !se && !nw && !ne)
                        continue;

                    var flooded = sw && se && nw && ne;

                    // the quarter nearest each corner of the cell
                    for (var i = 0; i < 2; i++)
                    {
                        for (var j = 0; j < 2; j++)
                            quarters[(firstX + x * 2 + i, firstY + y * 2 + j)] = flooded ? Deepest : IsWater(x + i, y + j) ? 0.45f : 0.1f;
                    }
                }
            }
        }

        /// <summary>
        /// The depth at a world position.
        /// </summary>
        public float GetDepth(float x, float y)
        {
            var (x0, x1, tx) = GetBlend(x);
            var (y0, y1, ty) = GetBlend(y);

            var south = float.Lerp(GetQuarter(x0, y0), GetQuarter(x1, y0), tx);
            var north = float.Lerp(GetQuarter(x0, y1), GetQuarter(x1, y1), tx);
            return float.Lerp(south, north, ty);
        }

        /// <summary>
        /// True if the depth is the same all over a cell, ramps from its neighbors included; origin is the cell's world
        /// position.
        /// </summary>
        public bool IsLevel(Vector2 origin, out float depth)
        {
            var firstX = (int)MathF.Round(origin.X / QuarterLength);
            var firstY = (int)MathF.Round(origin.Y / QuarterLength);
            depth = GetQuarter(firstX, firstY);

            for (var x = firstX - 1; x <= firstX + 2; x++)
            {
                for (var y = firstY - 1; y <= firstY + 2; y++)
                {
                    if (GetQuarter(x, y) != depth)
                        return false;
                }
            }

            return true;
        }

        private float GetQuarter(int x, int y)
        {
            return quarters.TryGetValue((x, y), out var depth) ? depth : 0f;
        }

        /// <summary>
        /// The two quarters a coordinate takes its depth from, and the weight of the second.
        /// </summary>
        private static (int first, int second, float weight) GetBlend(float coordinate)
        {
            var border = (int)MathF.Round(coordinate / QuarterLength);
            var weight = Math.Clamp((coordinate - border * QuarterLength + RampReach) / (2 * RampReach), 0f, 1f);
            return (border - 1, border, weight);
        }
    }
}
