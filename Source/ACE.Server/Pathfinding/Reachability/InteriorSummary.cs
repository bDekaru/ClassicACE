using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace ACE.Server.Pathfinding.Reachability
{
    /// <summary>
    /// The pieces of an interior cell that has walkable floor, with the box (landblock-local) they span in it. A piece in
    /// no cell (a rim around an open roof) is listed in its openings' cells, at the opening's position.
    /// </summary>
    public struct SummaryCellPiece
    {
        /// <summary>
        /// The cell, in the format 0xBBBB (the landblock's part left out).
        /// </summary>
        public ushort Cell;
        public ushort Piece;
        public Vector3 Min;
        public Vector3 Max;
    }

    /// <summary>
    /// What the world graph needs of one interior cell group, from its Human (player) mesh: the connected pieces, the
    /// ledge drops between them, the piece each passable opening leads onto, and the pieces of each cell.
    /// </summary>
    public class GroupSummary
    {
        public ushort Index { get; set; }

        public List<SummaryPiece> Pieces { get; } = new List<SummaryPiece>();

        public List<(ushort from, ushort to)> LedgeDrops { get; } = new List<(ushort, ushort)>();

        /// <summary>
        /// The openings a player gets through, with the piece inside (Group is this group's Index, not written).
        /// </summary>
        public List<SummaryOpening> Openings { get; } = new List<SummaryOpening>();

        /// <summary>
        /// Ordered by cell. A cell without floor of its own has its nearest cell's pieces (through the cell portals).
        /// </summary>
        public List<SummaryCellPiece> Cells { get; } = new List<SummaryCellPiece>();

        /// <summary>
        /// The piece at a position in a cell (cell id 0xBBBB): the one whose heights there are nearest, then, as pieces
        /// can share a height, the one nearest across. NoPiece if the cell has none.
        /// </summary>
        public ushort GetPiece(ushort cell, Vector3 position)
        {
            var best = TileSummary.NoPiece;
            var bestDistance = (height: float.MaxValue, across: float.MaxValue);

            var i = Cells.BinarySearch(new SummaryCellPiece { Cell = cell, Piece = 0 }, CellOrder);
            for (i = i < 0 ? ~i : i; i < Cells.Count && Cells[i].Cell == cell; i++)
            {
                var outside = Vector3.Max(Vector3.Max(Cells[i].Min - position, position - Cells[i].Max), Vector3.Zero);
                var distance = (height: outside.Z, across: outside.X * outside.X + outside.Y * outside.Y);
                if (distance.CompareTo(bestDistance) < 0)
                {
                    best = Cells[i].Piece;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>
        /// By cell, then piece: the order Cells is kept in.
        /// </summary>
        internal static readonly Comparer<SummaryCellPiece> CellOrder = Comparer<SummaryCellPiece>.Create((a, b) => a.Cell != b.Cell ? a.Cell.CompareTo(b.Cell) : a.Piece.CompareTo(b.Piece));

        public void Write(BinaryWriter writer)
        {
            writer.Write(Index);
            SummaryFile.WritePieces(writer, Pieces, LedgeDrops);

            writer.Write(Openings.Count);
            foreach (var opening in Openings)
            {
                writer.Write(opening.Opening);
                writer.Write(opening.Piece);
                foreach (var value in new[] { opening.Position.X, opening.Position.Y, opening.Position.Z, opening.Normal.X, opening.Normal.Y, opening.Normal.Z })
                    writer.Write(value);
            }

            writer.Write(Cells.Count);
            foreach (var cell in Cells)
            {
                writer.Write(cell.Cell);
                writer.Write(cell.Piece);
                foreach (var value in new[] { cell.Min.X, cell.Min.Y, cell.Min.Z, cell.Max.X, cell.Max.Y, cell.Max.Z })
                    writer.Write(value);
            }
        }

        public static GroupSummary Read(BinaryReader reader, string label)
        {
            var group = new GroupSummary { Index = reader.ReadUInt16() };
            label += $" group {group.Index}";

            var pieceCount = SummaryFile.ReadPieces(reader, label, group.Pieces, group.LedgeDrops);

            var openingCount = SummaryFile.ReadCount(reader, label, ushort.MaxValue);
            for (var i = 0; i < openingCount; i++)
                group.Openings.Add(new SummaryOpening
                {
                    Group = group.Index,
                    Opening = reader.ReadUInt16(),
                    Piece = SummaryFile.ReadPiece(reader, label, pieceCount),
                    Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    Normal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                });

            var cellCount = SummaryFile.ReadCount(reader, label, ushort.MaxValue);
            for (var i = 0; i < cellCount; i++)
            {
                var cell = new SummaryCellPiece { Cell = reader.ReadUInt16(), Piece = SummaryFile.ReadPiece(reader, label, pieceCount), Min = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), Max = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()) };
                if (i > 0 && CellOrder.Compare(group.Cells[i - 1], cell) >= 0)
                    throw new InvalidDataException($"{label} has its cells out of order");
                group.Cells.Add(cell);
            }

            return group;
        }
    }

    /// <summary>
    /// The interior cell groups of one landblock (see GroupSummary), built and replaced together.
    /// </summary>
    public class InteriorSummary
    {
        /// <summary>
        /// Bump when the summaries built from the same input change, so they are built again.
        /// </summary>
        public const int Version = 7;

        private const uint FileMagic = 0x49524341; // "ACRI"

        public uint LandblockId { get; set; }

        /// <summary>
        /// The input fingerprint it was built from (see ReachabilityEntry.InteriorFingerprint).
        /// </summary>
        public ulong Fingerprint { get; set; }

        /// <summary>
        /// Ordered by group index; a group with no walkable floor has no pieces.
        /// </summary>
        public List<GroupSummary> Groups { get; } = new List<GroupSummary>();

        /// <summary>
        /// The group and piece at a position in a cell (cell id 0xBBBB): null and NoPiece if the cell has no piece.
        /// </summary>
        public (GroupSummary group, ushort piece) FindPiece(ushort cell, Vector3 position)
        {
            foreach (var group in Groups)
            {
                var piece = group.GetPiece(cell, position);
                if (piece != TileSummary.NoPiece)
                    return (group, piece);
            }
            return (null, TileSummary.NoPiece);
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write(LandblockId);
            writer.Write(Fingerprint);

            writer.Write(Groups.Count);
            foreach (var group in Groups)
                group.Write(writer);
        }

        public static InteriorSummary Read(BinaryReader reader)
        {
            var summary = new InteriorSummary { LandblockId = reader.ReadUInt32(), Fingerprint = reader.ReadUInt64() };
            var label = $"interior summary of 0x{summary.LandblockId:X8}";

            var groupCount = SummaryFile.ReadCount(reader, label, ushort.MaxValue);
            for (var i = 0; i < groupCount; i++)
            {
                var group = GroupSummary.Read(reader, label);
                if (i > 0 && group.Index <= summary.Groups[i - 1].Index)
                    throw new InvalidDataException($"{label} has its groups out of order");
                summary.Groups.Add(group);
            }

            return summary;
        }

        /// <summary>
        /// The summaries of the world by landblock index (see TileSummary.LoadAll).
        /// </summary>
        public static InteriorSummary[] LoadAll(string path) => SummaryFile.Load(path, FileMagic, Version, Read, s => s.LandblockId);

        public static bool SaveAll(string path, InteriorSummary[] summaries) => SummaryFile.Save(path, FileMagic, Version, summaries, (s, writer) => s.Write(writer));
    }
}
