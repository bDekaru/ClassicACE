using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

using ACE.Common;
using ACE.Server.Entity;
using Position = ACE.Entity.Position;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// The takeoffs creatures are about to jump from, one per creature, so that others take another jump or wait their
    /// turn instead of pushing for the same spot.
    /// </summary>
    internal static class JumpClaims
    {
        /// <summary>
        /// A claim not renewed for this long lapses, e.g. its creature got stuck on the way or died.
        /// </summary>
        private const double ClaimSeconds = 6.0;

        private const float RoomBetween = 0.2f;
        private const float MaxHeightApart = 2.0f;

        private static readonly ConcurrentDictionary<uint, (Position takeoff, float radius, double expires)> Claims = new();

        public static void Claim(uint walker, Position takeoff, float radius) =>
            Claims[walker] = (new Position(takeoff), radius, Time.GetUnixTime() + ClaimSeconds);

        public static void Release(uint walker) => Claims.TryRemove(walker, out _);

        public static IEnumerable<(Position takeoff, float radius)> GetOthers(uint walker)
        {
            var currentTime = Time.GetUnixTime();

            foreach (var (claimant, claim) in Claims)
            {
                if (claim.expires < currentTime)
                    Claims.TryRemove(KeyValuePair.Create(claimant, claim));
                else if (claimant != walker)
                    yield return (claim.takeoff, claim.radius);
            }
        }

        /// <summary>
        /// True if another creature's claim leaves no room for this one at the takeoff.
        /// </summary>
        public static bool IsClaimed(uint walker, Position takeoff, float radius)
        {
            foreach (var other in GetOthers(walker))
            {
                var offset = other.takeoff.ToGlobal() - takeoff.ToGlobal();
                if (Overlaps(MathF.Sqrt(offset.X * offset.X + offset.Y * offset.Y), offset.Z, radius + other.radius))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True if two takeoffs this far apart are too close for creatures with these radii added together.
        /// </summary>
        public static bool Overlaps(float across, float up, float radii) => across < radii + RoomBetween && MathF.Abs(up) < MaxHeightApart;
    }
}
