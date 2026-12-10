using ACE.Entity;
using System;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// How a route gets from a waypoint to the next one, when not by walking.
    /// </summary>
    public enum RouteLink
    {
        None,
        LedgeDrop,
        Jump,
        Flight
    }

    /// <summary>
    /// A waypoint of a route found by the Pathfinder. At the start of a ledge drop, jump or flight, Link says which and
    /// the next waypoint is where it lands: for a ledge drop the creature walks off the ledge towards it and falls. Where
    /// the route enters the floor under doors, Doors holds their guids: the creature opens them there.
    /// </summary>
    public class RoutePosition : Position
    {
        public RouteLink Link { get; }

        public uint[] Doors { get; }

        /// <summary>
        /// At a link's start, its off-mesh connection's userId (see JumpAbility), or a flight's corner distance (see
        /// LedgeDropFinder.GetFlightCorner).
        /// </summary>
        public int LinkData { get; }

        public RoutePosition(Position position, RouteLink link, uint[] doors = null, int linkData = 0)
            : base(position)
        {
            Link = link;
            Doors = doors;
            LinkData = linkData;
        }

        /// <summary>
        /// True if this waypoint of a route is the start of a ledge drop.
        /// </summary>
        public static bool IsLedgeDrop(Position waypoint) => GetLink(waypoint) == RouteLink.LedgeDrop;

        public static RouteLink GetLink(Position waypoint) => (waypoint as RoutePosition)?.Link ?? RouteLink.None;

        /// <summary>
        /// The doors a route enters at this waypoint, mostly none.
        /// </summary>
        public static uint[] GetDoors(Position waypoint) => (waypoint as RoutePosition)?.Doors ?? Array.Empty<uint>();
    }
}
