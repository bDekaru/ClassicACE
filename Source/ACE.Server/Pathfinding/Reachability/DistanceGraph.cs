using ACE.Server.Pathfinding.Geometry;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ACE.Server.Pathfinding.Reachability
{
    /// <summary>
    /// A travel link with where it starts and lands, in world metres (unused indoors).
    /// </summary>
    public record struct DistanceLink
    {
        public GraphSpot From;
        public GraphSpot To;
        public Vector2 FromPosition;
        public Vector2 ToPosition;
        public int MinLevel;
        public int MaxLevel;
    }

    /// <summary>
    /// Rough travel distances over the summaries' outdoor and interior pieces: straight lines across a piece between
    /// where it is entered and left (landblock borders, openings, travel links), ledge drops and travel links one way,
    /// nothing for walking inside interiors.
    /// </summary>
    public class DistanceGraph
    {
        /// <summary>
        /// What taking a travel link counts as, in metres.
        /// </summary>
        private const float TravelCost = 40f;

        /// <summary>
        /// Per node, its place in world metres; unused for an interior node.
        /// </summary>
        private readonly List<Vector2> positions = new List<Vector2>();

        /// <summary>
        /// Per node, the outdoor pieces it stands on.
        /// </summary>
        private readonly List<List<int>> standsOn = new List<List<int>>();

        private readonly List<List<(int to, float cost, int minLevel, int maxLevel)>> edges = new List<List<(int, float, int, int)>>();

        private readonly Dictionary<int, List<int>> pieceNodes = new Dictionary<int, List<int>>();

        private readonly Dictionary<int, List<int>> pieceDrops = new Dictionary<int, List<int>>();

        private readonly Dictionary<GraphSpot, int> interiorNodes = new Dictionary<GraphSpot, int>();

        private readonly ILookup<int, int> landblockInteriorNodes;

        private static int PieceKey(int landblock, int piece) => landblock * (ushort.MaxValue + 1) + piece;

        public DistanceGraph(TileSummary[] summaries, InteriorSummary[] interiors, IEnumerable<DistanceLink> links, float climb)
        {
            foreach (var (vertex, pieces) in WorldGraph.FindPinchJoins(summaries))
            {
                var node = AddNode(new Vector2(vertex.x, vertex.y) * Physics.Common.LandDefs.CellLength);
                foreach (var key in pieces.Select(p => PieceKey(p.landblock, p.piece)).Distinct())
                    Stand(node, key);
            }

            for (var i = 0; i < summaries.Length; i++)
            {
                if (i >> 8 < 0xFF)
                    AddBorder(summaries, i, i + 0x100, 0, climb);
                if ((i & 0xFF) < 0xFF)
                    AddBorder(summaries, i, i + 1, 1, climb);

                var tile = summaries[i];
                if (tile != null)
                    foreach (var (from, to) in tile.LedgeDrops)
                        AddToList(pieceDrops, PieceKey(i, from), PieceKey(i, to));

                var interior = interiors[i];
                if (interior == null)
                    continue;

                var outside = tile?.Openings.ToDictionary(d => (d.Group, d.Opening), d => d.Piece);
                var corner = GeometryHelpers.GetLandblockOrigin((uint)i << 16);
                var origin = new Vector2(corner.X, corner.Y);
                foreach (var group in interior.Groups)
                {
                    foreach (var (from, to) in group.LedgeDrops)
                        AddEdge(GetInteriorNode(i, group.Index, from), GetInteriorNode(i, group.Index, to));

                    foreach (var opening in group.Openings)
                    {
                        var inside = GetInteriorNode(i, group.Index, opening.Piece);
                        if (outside != null && outside.TryGetValue((group.Index, opening.Opening), out var piece))
                        {
                            var door = AddNode(origin + new Vector2(opening.Position.X, opening.Position.Y));
                            Stand(door, PieceKey(i, piece));
                            AddEdge(door, inside);
                            AddEdge(inside, door);
                        }
                    }
                }
            }

            foreach (var (a, b) in WorldGraph.FindTouchingOpenings(interiors))
            {
                var nodeA = GetInteriorNode(a.landblock, a.opening.Group, a.opening.Piece);
                var nodeB = GetInteriorNode(b.landblock, b.opening.Group, b.opening.Piece);
                AddEdge(nodeA, nodeB);
                AddEdge(nodeB, nodeA);
            }

            var ends = new Dictionary<(int, Vector2), int>();
            int GetEnd(GraphSpot spot, Vector2 position)
            {
                if (spot.Group != GraphSpot.Outdoors)
                    return GetInteriorNode(spot.Landblock, spot.Group, spot.Piece);

                var piece = PieceKey(spot.Landblock, spot.Piece);
                if (!ends.TryGetValue((piece, position), out var node))
                {
                    ends[(piece, position)] = node = AddNode(position);
                    Stand(node, piece);
                }
                return node;
            }

            foreach (var link in links)
            {
                if (link.From.Piece != TileSummary.NoPiece && link.To.Piece != TileSummary.NoPiece)
                    AddEdge(GetEnd(link.From, link.FromPosition), GetEnd(link.To, link.ToPosition), TravelCost, link.MinLevel, link.MaxLevel);
            }

            landblockInteriorNodes = interiorNodes.ToLookup(n => n.Key.Landblock, n => n.Value);
        }

        /// <summary>
        /// The distance in metres from a spot to the nearest part of each of the landblocks' interiors for a player of
        /// the level, float.MaxValue for one with no way there.
        /// </summary>
        /// <param name="position">The spot's place in world metres, unused indoors</param>
        public Dictionary<int, float> GetInteriorDistances(GraphSpot start, Vector2 position, int level, IEnumerable<int> landblocks)
        {
            var distances = new float[positions.Count];
            Array.Fill(distances, float.MaxValue);
            var queue = new PriorityQueue<int, float>();

            void Relax(int node, float distance)
            {
                if (distance < distances[node])
                {
                    distances[node] = distance;
                    queue.Enqueue(node, distance);
                }
            }

            // to every node of the piece, and of the pieces below its ledges
            void Cross(int piece, Vector2 from, float distance)
            {
                void Reach(int key)
                {
                    if (pieceNodes.TryGetValue(key, out var nodes))
                        foreach (var node in nodes)
                            Relax(node, distance + Vector2.Distance(from, positions[node]));
                }

                Reach(piece);
                if (!pieceDrops.ContainsKey(piece))
                    return;

                var reached = new HashSet<int> { piece };
                var pending = new Stack<int>(reached);
                while (pending.TryPop(out var above))
                    if (pieceDrops.TryGetValue(above, out var below))
                        foreach (var key in below)
                            if (reached.Add(key))
                            {
                                Reach(key);
                                pending.Push(key);
                            }
            }

            if (start.Group == GraphSpot.Outdoors)
                Cross(PieceKey(start.Landblock, start.Piece), position, 0);
            else if (interiorNodes.TryGetValue(start, out var inside))
                Relax(inside, 0);

            while (queue.TryDequeue(out var node, out var distance))
            {
                if (distance > distances[node])
                    continue;

                if (standsOn[node] != null)
                    foreach (var piece in standsOn[node])
                        Cross(piece, positions[node], distance);

                if (edges[node] != null)
                    foreach (var (to, cost, minLevel, maxLevel) in edges[node])
                        if (level >= minLevel && (maxLevel == 0 || level <= maxLevel))
                            Relax(to, distance + cost);
            }

            return landblocks.Distinct().ToDictionary(l => l, l => landblockInteriorNodes[l].Select(n => distances[n]).DefaultIfEmpty(float.MaxValue).Min());
        }

        /// <summary>
        /// One node per pair of pieces meeting at a border, at the middle of where they overlap.
        /// </summary>
        private void AddBorder(TileSummary[] summaries, int a, int b, int sideA, float climb)
        {
            if (summaries[a] == null || summaries[b] == null)
                return;

            var crossings = new Dictionary<(int, int), (float sum, float weight)>();
            foreach (var (spanA, spanB) in WorldGraph.FindBorderOverlaps(summaries[a], summaries[b], sideA, climb))
            {
                var start = Math.Max(spanA.Start, spanB.Start);
                var end = Math.Min(spanA.End, spanB.End);
                var weight = Math.Max(end - start, 0.1f);
                var (sum, total) = crossings.GetValueOrDefault((spanA.Piece, spanB.Piece));
                crossings[(spanA.Piece, spanB.Piece)] = (sum + (start + end) / 2 * weight, total + weight);
            }

            const int length = Physics.Common.LandDefs.BlockLength;
            var corner = GeometryHelpers.GetLandblockOrigin((uint)a << 16);
            var origin = new Vector2(corner.X, corner.Y);
            foreach (var ((pieceA, pieceB), (sum, weight)) in crossings)
            {
                var along = sum / weight;
                var node = AddNode(origin + (sideA == 0 ? new Vector2(length, along) : new Vector2(along, length)));
                Stand(node, PieceKey(a, pieceA));
                Stand(node, PieceKey(b, pieceB));
            }
        }

        private int AddNode(Vector2 position)
        {
            positions.Add(position);
            standsOn.Add(null);
            edges.Add(null);
            return positions.Count - 1;
        }

        private int GetInteriorNode(int landblock, int group, ushort piece)
        {
            var spot = new GraphSpot(landblock, group, piece);
            if (!interiorNodes.TryGetValue(spot, out var node))
                interiorNodes[spot] = node = AddNode(default);
            return node;
        }

        private void Stand(int node, int piece)
        {
            (standsOn[node] ??= new List<int>()).Add(piece);
            AddToList(pieceNodes, piece, node);
        }

        private void AddEdge(int from, int to, float cost = 0, int minLevel = 0, int maxLevel = 0)
        {
            (edges[from] ??= new List<(int, float, int, int)>()).Add((to, cost, minLevel, maxLevel));
        }

        private static void AddToList(Dictionary<int, List<int>> lists, int key, int value)
        {
            if (!lists.TryGetValue(key, out var list))
                lists[key] = list = new List<int>();
            list.Add(value);
        }
    }
}
