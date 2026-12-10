using DotRecast.Detour;
using ACE.Server.Pathfinding.Geometry;
using ACE.Server.Physics;
using System;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// What a creature can jump: the apex height of a full jump and its run speed. A creature jumps from standing, but
    /// reaches as far as a running jump. Walker and Radius say whose it is and its size, so a route avoids the takeoffs
    /// others have claimed (see JumpClaims). A flyer (Flies) takes every jump, and flights.
    /// </summary>
    public readonly record struct JumpAbility(float Apex, float RunSpeed, uint Walker = 0, float Radius = 0, bool Flies = false)
    {
        /// <summary>
        /// A launch can be this much farther from the landing than the link's takeoff is.
        /// </summary>
        private const float TakeoffMargin = 0.35f;

        /// <summary>
        /// True if a jump's off-mesh connection (see JumpFinder) is within this ability: high enough for the lowest arc
        /// that clears it, and fast enough along its highest arc the creature reaches.
        /// </summary>
        public bool CanTake(DtMeshTile tile, DtPoly poly)
        {
            if (Flies)
                return true;

            var connection = tile.data.offMeshCons[poly.index - tile.data.header.offMeshBase];
            var (minApex, maxApex) = Unpack(connection.userId);
            if (Apex < minApex)
                return false;

            var (start, end) = (connection.pos[0], connection.pos[1]);
            var distance = GeometryHelpers.HorizontalDistance(start, end);
            return GetSpeed(distance + TakeoffMargin, end.Y - start.Y, MathF.Min(Apex, maxApex)) <= RunSpeed;
        }

        /// <summary>
        /// The lowest apex this ability flies a jump of this userId with, or null if it can't.
        /// </summary>
        public float? GetLaunchApex(float distance, float rise, int userId)
        {
            var (minApex, maxApex) = Unpack(userId);
            var highest = MathF.Min(Apex, maxApex);

            for (var apex = minApex; apex < highest; apex += 0.1f)
            {
                if (GetSpeed(distance, rise, apex) <= RunSpeed)
                    return apex;
            }

            // the steps can miss the highest
            return highest >= minApex - 0.001f && GetSpeed(distance, rise, highest) <= RunSpeed ? highest : null;
        }

        /// <summary>
        /// The time in the air of a jump of this apex height, landing rise above its takeoff.
        /// </summary>
        public static float GetDuration(float rise, float apex) =>
            MathF.Sqrt(2f * apex / -PhysicsGlobals.Gravity) + MathF.Sqrt(2f * MathF.Max(0f, apex - rise) / -PhysicsGlobals.Gravity);

        public static float GetSpeed(float distance, float rise, float apex) => distance / GetDuration(rise, apex);

        /// <summary>
        /// A jump's userId: the lowest and highest apex that clear it, in decimeters.
        /// </summary>
        public static int Pack(float minApex, float maxApex) => (int)MathF.Round(minApex * 10f) << 8 | (int)MathF.Round(maxApex * 10f);

        public static (float minApex, float maxApex) Unpack(int userId) => (((userId >> 8) & 0xFF) * 0.1f, (userId & 0xFF) * 0.1f);
    }
}
