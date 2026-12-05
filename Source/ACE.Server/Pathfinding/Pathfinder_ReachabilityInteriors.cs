using ACE.Server.Pathfinding.Geometry;
using ACE.Server.Pathfinding.Reachability;
using DotRecast.Detour;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace ACE.Server.Pathfinding
{
    /// <summary>
    /// The reachability of interiors: each landblock's cell groups summarized from their Human (player) meshes.
    /// </summary>
    public static partial class Pathfinder
    {
        /// <summary>
        /// Whether a landblock has interior cell groups, and the fingerprint of their Human mesh geometry, the same one
        /// their cache files are named by (see TryLoadInteriorMesh).
        /// </summary>
        private static (ReachabilityMethod method, ulong fingerprint) GetInteriorInput(uint landblockId)
        {
            var groups = CellGroupLoader.LoadCellGroups(landblockId).Where(g => g.Index <= MaxGroup).ToList();
            if (groups.Count == 0)
                return (ReachabilityMethod.None, 0);

            return (ReachabilityMethod.Recast, GetInteriorFingerprint(groups.Select(g => (g.Index, LoadPlayerInteriorGeometry(g)?.GetFingerprint() ?? 0))));
        }

        private static NavMeshGeometry LoadPlayerInteriorGeometry(CellGroup group)
        {
            return NavMeshGeometry.LoadGeometry(group.Cells, group.Openings, DoorArea.GetDoors(group.Cells[0].Id), new[] { PlayerAgentSize })?[PlayerAgentSize];
        }

        /// <summary>
        /// One fingerprint for a landblock's groups, from each group's index and geometry fingerprint (0 for none).
        /// </summary>
        private static ulong GetInteriorFingerprint(IEnumerable<(int index, ulong fingerprint)> groups)
        {
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                Span<byte> entry = stackalloc byte[sizeof(int) + sizeof(ulong)];
                foreach (var (index, fingerprint) in groups)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(entry, index);
                    BinaryPrimitives.WriteUInt64LittleEndian(entry.Slice(sizeof(int)), fingerprint);
                    hash.AppendData(entry);
                }
                return BitConverter.ToUInt64(hash.GetHashAndReset(), 0);
            }
        }

        /// <summary>
        /// The summary of a landblock's interior cell groups, from their Human meshes, cached or built (and saved for
        /// the creatures' routing too). A group with no geometry or no walkable floor has no pieces.
        /// </summary>
        private static InteriorSummary BuildInteriorSummary(uint landblockId)
        {
            // not the cached groups: the bake reads landblocks that aren't loaded
            var groups = new LandblockGroups(landblockId);
            var summary = new InteriorSummary { LandblockId = landblockId };
            var fingerprints = new List<(int, ulong)>();

            foreach (var group in groups.ByIndex.Values.OrderBy(g => g.Index))
            {
                var groupSummary = new GroupSummary { Index = (ushort)group.Index };
                summary.Groups.Add(groupSummary);

                var geom = LoadPlayerInteriorGeometry(group);
                var fingerprint = geom?.GetFingerprint() ?? 0;
                fingerprints.Add((group.Index, fingerprint));
                if (geom == null)
                    continue;

                var meshId = GetMeshId(landblockId, group.Index, PlayerAgentSize);
                var meshPath = GetMeshPath(InteriorMeshDirectory, meshId, false, PlayerAgentSize, fingerprint);
                if (!TryReadMeshFile(meshPath, out var mesh))
                    mesh = BuildAndSaveMesh(geom, GetMeshSettings(false, PlayerAgentSize), meshId, meshPath, $"{PlayerAgentSize} mesh for cell group {group.Index} at landblock 0x{landblockId:X8}");

                if (mesh != null)
                    SummarizeGroup(groupSummary, mesh, group, groups);
            }

            summary.Fingerprint = GetInteriorFingerprint(fingerprints);
            return summary;
        }

        /// <summary>
        /// A group's connected components and ledge drops, the piece inside each opening a player gets through, and the
        /// pieces of each cell, found from the cell around each poly's middle.
        /// </summary>
        private static void SummarizeGroup(GroupSummary summary, DtNavMesh mesh, CellGroup group, LandblockGroups groups)
        {
            var tile = mesh.GetTile(0);
            var data = tile.data;
            var component = AddSummaryPieces(mesh, tile, Vector3.Zero, summary.Pieces, summary.LedgeDrops);

            var bounds = new Dictionary<(uint cell, ushort piece), (Vector3 min, Vector3 max)>();
            var vertices = new Vector3[DtDetour.DT_VERTS_PER_POLYGON];
            uint lastCell = 0;
            for (var i = 0; i < data.header.polyCount; i++)
            {
                if (component[i] < 0)
                    continue;

                var poly = data.polys[i];
                var middle = Vector3.Zero;
                Vector3 polyMin = new Vector3(float.MaxValue), polyMax = new Vector3(float.MinValue);
                for (var j = 0; j < poly.vertCount; j++)
                {
                    vertices[j] = GetLocalVertex(data, poly.verts[j], Vector3.Zero);
                    middle += vertices[j];
                    polyMin = Vector3.Min(polyMin, vertices[j]);
                    polyMax = Vector3.Max(polyMax, vertices[j]);
                }
                middle /= poly.vertCount;

                // a poly can span cells: each cell under its middle or a corner (pulled in a little, off the cell walls)
                // gets it. The cell of the last point is searched from first: neighboring points are in the same area.
                for (var j = -1; j < poly.vertCount; j++)
                {
                    var point = j < 0 ? middle : Vector3.Lerp(vertices[j], middle, 0.1f);
                    var cell = groups.FindCell(group.Index, lastCell, point + new Vector3(0f, 0f, CellProbeHeight));
                    if (cell == 0)
                        continue; // on an opening apron outside, or over a gap between cells

                    lastCell = cell;
                    var key = (cell, (ushort)component[i]);
                    var (min, max) = bounds.TryGetValue(key, out var known) ? known : (polyMin, polyMax);
                    bounds[key] = (Vector3.Min(min, polyMin), Vector3.Max(max, polyMax));
                }
            }

            // a cell without floor of its own (a doorway cell, a ramp over a gap) takes its nearest cell's pieces
            var cellPieces = bounds.GroupBy(b => b.Key.cell).ToDictionary(g => g.Key, g => g.Select(b => (piece: b.Key.piece, b.Value.min, b.Value.max)).ToList());
            var queue = new Queue<uint>(cellPieces.Keys);
            while (queue.Count > 0)
            {
                var cellId = queue.Dequeue();
                foreach (var portal in groups.CellsById[cellId].CellPortals)
                {
                    var other = (cellId & 0xFFFF0000) | portal.OtherCellId;
                    if (group.CellIds.Contains(other) && !cellPieces.ContainsKey(other))
                    {
                        cellPieces[other] = cellPieces[cellId];
                        queue.Enqueue(other);
                    }
                }
            }

            using (var lease = new MeshLease(mesh))
            {
                for (var d = 0; d < group.Openings.Count; d++)
                {
                    var openingRef = FindOpeningPoly(lease.Query, group, group.Openings[d], PlayerAgentSize, OpeningFilter);
                    if (openingRef == 0)
                        continue;

                    mesh.GetTileAndPolyByRefUnsafe(openingRef, out _, out var poly);
                    // an opening apron with no floor of its own can't be reached from inside (a window), as MarkIslands
                    // judges it
                    if (poly != null && component[poly.index] >= 0 && summary.Pieces[component[poly.index]].Area >= MinOpeningFloorArea)
                        summary.Openings.Add(new SummaryOpening { Group = summary.Index, Opening = (ushort)d, Piece = (ushort)component[poly.index], Position = group.Openings[d].Position, Normal = group.Openings[d].Normal });
                }
            }

            // a piece only at openings can lie outside every cell (a rim around an open roof): its openings' cells list
            // it, or a spot on it would answer for the floor below. At the opening's position, as the piece's whole range
            // could take over spots on a floor in the cell
            var listed = cellPieces.Values.SelectMany(c => c.Select(p => p.piece)).ToHashSet();
            foreach (var opening in summary.Openings.Where(d => !listed.Contains(d.Piece)))
            {
                var (cellId, sill) = (group.Openings[opening.Opening].CellId, group.Openings[opening.Opening].Position);
                var pieces = cellPieces.TryGetValue(cellId, out var known) ? known : new List<(ushort piece, Vector3 min, Vector3 max)>();
                // a new list: cells without floor of their own share their neighbor's
                if (!pieces.Any(p => p.piece == opening.Piece))
                    cellPieces[cellId] = pieces.Append((opening.Piece, sill, sill)).ToList();
            }

            summary.Cells.AddRange(cellPieces.SelectMany(c => c.Value.Select(p => new SummaryCellPiece { Cell = (ushort)c.Key, Piece = p.piece, Min = p.min, Max = p.max })));
            summary.Cells.Sort(GroupSummary.CellOrder);
        }
    }
}
