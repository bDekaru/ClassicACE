using System;
using System.IO;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ACE.DatLoader.Tests")]

namespace ACE.DatLoader
{
    public enum DatSaveOutcome
    {
        Added,
        Replaced,
        RefusedOlderIteration,
    }

    public class DatAudit
    {
        public int Records { get; set; }
        public uint FreeBlocks { get; set; }
        public uint OwnedBlocks { get; set; }
        public uint OrphanedBlocks { get; set; }
    }

    /// <summary>
    /// Writes records into an existing post-ToD (client_*.dat) container, keeping the free list, the B-tree and the header the way the retail client keeps them:
    /// allocation is FIFO off the free-list head, freed chains go to the free-list tail, the file grows by appending pre-linked free blocks,
    /// the directory is an order-62 B-tree split top-down (30 / 1 / 30), and a replacement writes its new chain before the old one is freed.
    /// Directory changes are journaled as the client journals them, and a change interrupted by a crash is recovered when the dat is next opened.
    /// </summary>
    public partial class DatWriter : IDisposable
    {
        private const long HeaderOffset = 0x140;
        private const int HeaderBytes = 0x50;
        private const uint Magic = 0x5442;

        private const int FileSizeField = 0x08;
        private const int FreeHeadField = 0x14;
        private const int FreeTailField = 0x18;
        private const int FreeCountField = 0x1C;
        private const int BTreeRootField = 0x20;

        private const uint FirstBlock = 0x400;
        private const uint FreeBit = 0x80000000;

        private const int FanOut = 62;
        private const int MaxEntries = 61;
        private const int SplitHalf = 30;
        // a node with this many entries can give one up
        private const int SpareEntries = SplitHalf + 1;
        private const int EntryBytes = 24;
        private const int CountOffset = FanOut * 4;
        private const int EntriesOffset = CountOffset + 4;
        private const int NodeBytes = EntriesOffset + MaxEntries * EntryBytes;

        /// <summary>
        /// Version for a record added without one. The EoR dats hold records of version 2 and 3 only (version 1 is just the iteration list), and 2 is the
        /// more common.
        /// </summary>
        public const ushort NewRecordVersion = 2;

        /// <summary>The record that holds the dat's set of iteration numbers (see <see cref="SaveIterationRecord"/>).</summary>
        public const uint IterationRecordId = 0xFFFF0001;

        /// <summary>Unix time stored in every record saved without a date, new or replaced (a build sets it to the date of the step it is running, so
        /// building the same recipe twice writes the same bytes).
        /// 0 keeps the stored date on a replacement and uses the current time for a new record.</summary>
        public uint RecordDate { get; set; }

        /// <summary>
        /// Gives the entry iteration of a record saved with a date (its own or <see cref="RecordDate"/>) when the caller passes none; a result of 0
        /// leaves the iteration as it would be without it.
        /// </summary>
        public Func<uint, uint> IterationForDate { get; set; }

        private const uint RoomReserve = 0x33;
        private const uint ExpandBytes = 0x100000;

        private readonly FileStream stream;
        private readonly byte[] rawHeader = new byte[HeaderBytes];

        private uint blockSize;
        private uint fileSize;
        private uint freeHead;
        private uint freeTail;
        private uint freeCount;
        private uint btreeRoot;

        private readonly Action beforeWrite;

        private bool changePending;
        private bool replaying;

        public string FilePath { get; }

        public DatWriter(string filePath) : this(filePath, null)
        {
        }

        /// <param name="beforeWrite">Called before each write, those of the recovery included, so a test can interrupt one.</param>
        internal DatWriter(string filePath, Action beforeWrite)
        {
            FilePath = filePath;
            this.beforeWrite = beforeWrite;
            // Unbuffered: the journal relies on every write reaching the file whole and in order
            stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1);

            try
            {
                ReadAt(HeaderOffset, rawHeader, rawHeader.Length);

                if (BitConverter.ToUInt32(rawHeader, 0) != Magic)
                    throw new InvalidDataException($"{filePath} is not a post-ToD dat (no header magic at 0x{HeaderOffset:X}).");

                blockSize = BitConverter.ToUInt32(rawHeader, 4);
                fileSize = BitConverter.ToUInt32(rawHeader, FileSizeField);
                freeHead = BitConverter.ToUInt32(rawHeader, FreeHeadField);
                freeTail = BitConverter.ToUInt32(rawHeader, FreeTailField);
                freeCount = BitConverter.ToUInt32(rawHeader, FreeCountField);
                btreeRoot = BitConverter.ToUInt32(rawHeader, BTreeRootField);

                if (blockSize < 0x100 || fileSize > stream.Length)
                    throw new InvalidDataException($"{filePath}: header block size {blockSize} / file size {fileSize} do not match the file ({stream.Length} bytes).");

                var journal = ReadJournal();

                if (fileSize < stream.Length)
                    TrimInterruptedExpansion();

                RecoverTransaction(journal);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Creates an empty post-ToD dat at <paramref name="path"/> the way the client's DiskController::InitFile does: a zeroed first 0x400 bytes holding the
        /// header values of <paramref name="spec"/> (DiskFileInfo_t at 0x140) and an idle journal (type 0, magic 0x4C50 at 0x100), a pre-linked free list
        /// and an empty directory root. Nothing is copied from another dat.
        /// </summary>
        public static void CreateEmpty(string path, DatContainerSpec spec)
        {
            const uint initialBlocks = 64;

            if (File.Exists(path))
                throw new ArgumentException($"{path} already exists.");

            var size = spec.BlockSize;

            if (size < 0x100)
                throw new ArgumentException($"Implausible block size {size}.", nameof(spec));

            if (spec.VersionMajor.Length != 16)
                throw new ArgumentException("The version stamp is 16 bytes.", nameof(spec));

            var head = new byte[FirstBlock];

            Array.Copy(BitConverter.GetBytes(TransactionMagic), 0, head, JournalOffset + 1, 4);

            // DiskFileInfo_t in file order: the 15 dwords, then the stamp.
            var fields = new uint[]
            {
                Magic,
                size,
                FirstBlock + initialBlocks * size,      // file size
                (uint)spec.DataSet,
                spec.DataSubset,
                FirstBlock,                             // first free block
                FirstBlock + (initialBlocks - 1) * size, // last free block
                initialBlocks,                          // free blocks
                0,                                      // directory root, allocated below
                0,                                      // young and old LRU, use LRU: the client clears them
                0,
                0,
                spec.MasterMapId,
                spec.EnginePackVersion,
                spec.GamePackVersion,
            };

            for (var i = 0; i < fields.Length; i++)
                Array.Copy(BitConverter.GetBytes(fields[i]), 0, head, HeaderOffset + i * 4, 4);

            Array.Copy(spec.VersionMajor, 0, head, HeaderOffset + fields.Length * 4, 16);
            Array.Copy(BitConverter.GetBytes(spec.VersionMinor), 0, head, HeaderOffset + fields.Length * 4 + 16, 4);

            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    file.Write(head, 0, head.Length);

                    var block = new byte[size];

                    for (uint i = 0; i < initialBlocks; i++)
                    {
                        var next = i == initialBlocks - 1 ? 0 : FirstBlock + (i + 1) * size;
                        Array.Copy(BitConverter.GetBytes(next | FreeBit), 0, block, 0, 4);
                        file.Write(block, 0, block.Length);
                    }
                }

                using (var writer = new DatWriter(path))
                {
                    writer.btreeRoot = writer.AllocateEmptyNode();
                    writer.SaveFileInfo();
                    writer.ClearTransaction();
                }
            }
            catch
            {
                File.Delete(path);
                throw;
            }
        }

        public void Dispose()
        {
            stream.Flush();
            stream.Dispose();
        }

        private uint PayloadPerBlock => blockSize - 4;

        private void ReadAt(long offset, byte[] buffer, int count)
        {
            stream.Seek(offset, SeekOrigin.Begin);

            var read = 0;
            while (read < count)
            {
                var n = stream.Read(buffer, read, count - read);
                if (n <= 0)
                    throw new EndOfStreamException($"{FilePath}: read past the end at 0x{offset:X}.");
                read += n;
            }
        }

        private void WriteAt(long offset, byte[] buffer, int count, int from = 0)
        {
            beforeWrite?.Invoke();
            stream.Seek(offset, SeekOrigin.Begin);
            stream.Write(buffer, from, count);
        }

        private uint LinkAt(uint block)
        {
            CheckBlock(block);

            var buffer = new byte[4];
            ReadAt(block, buffer, 4);
            return BitConverter.ToUInt32(buffer, 0);
        }

        private void WriteLink(uint block, uint link)
        {
            WriteAt(block, BitConverter.GetBytes(link), 4);
        }

        private void CheckBlock(uint block)
        {
            if (block < FirstBlock || block >= fileSize || block % blockSize != 0)
                throw new InvalidDataException($"{FilePath}: block 0x{block:X} is not a valid block offset.");
        }

        private void SaveFileInfo()
        {
            Array.Copy(BitConverter.GetBytes(fileSize), 0, rawHeader, FileSizeField, 4);
            Array.Copy(BitConverter.GetBytes(freeHead), 0, rawHeader, FreeHeadField, 4);
            Array.Copy(BitConverter.GetBytes(freeTail), 0, rawHeader, FreeTailField, 4);
            Array.Copy(BitConverter.GetBytes(freeCount), 0, rawHeader, FreeCountField, 4);
            Array.Copy(BitConverter.GetBytes(btreeRoot), 0, rawHeader, BTreeRootField, 4);

            WriteAt(HeaderOffset, rawHeader, rawHeader.Length);
        }

        /// <summary>
        /// Stores the payload in the first blocks of the free list, starting at its head. The header goes to disk before the chain's last block.
        /// </summary>
        private void StoreData(byte[] payload, uint head)
        {
            var per = (int)PayloadPerBlock;
            var remaining = payload.Length;
            var source = 0;
            var dest = head;
            uint taken = 1;
            var next = LinkAt(dest) & ~FreeBit;
            var block = new byte[blockSize];

            while (remaining > 0)
            {
                uint link;
                int chunk;

                if (per < remaining)
                {
                    if (next == 0)
                        throw new InvalidDataException($"{FilePath}: the free list ran out.");

                    var after = LinkAt(next) & ~FreeBit;
                    taken++;
                    link = next;
                    next = after;
                    chunk = per;
                }
                else
                {
                    if (taken > freeCount)
                        throw new InvalidDataException($"{FilePath}: the free list ran out.");

                    freeCount -= taken;
                    freeHead = next;
                    SaveFileInfo();
                    link = 0;
                    chunk = remaining;
                }

                Array.Copy(BitConverter.GetBytes(link), 0, block, 0, 4);
                Array.Copy(payload, source, block, 4, chunk);
                WriteAt(dest, block, chunk + 4);

                remaining -= chunk;
                source += chunk;
                dest = link;
            }
        }

        private byte[] LoadData(uint id, uint offset, int size)
        {
            var per = (int)PayloadPerBlock;
            var result = new byte[size];
            var remaining = size;
            var position = 0;
            var block = new byte[blockSize];

            while (remaining > 0 && offset != 0)
            {
                CheckBlock(offset);

                var take = Math.Min(remaining, per);
                ReadAt(offset, block, take + 4);

                var link = BitConverter.ToUInt32(block, 0);
                if ((link & FreeBit) != 0)
                    throw new InvalidDataException($"{FilePath}: record {id:X8} runs into a free block at 0x{offset:X}.");

                Array.Copy(block, 4, result, position, take);
                position += take;
                remaining -= take;
                offset = link;
            }

            if (remaining != 0)
                throw new InvalidDataException($"{FilePath}: the chain of record {id:X8} is {remaining} bytes short.");

            return result;
        }

        private void DeleteBlocks(uint head)
        {
            if (head == 0)
                return;

            uint freed = 0;
            var current = head;
            uint tail;

            while (true)
            {
                var link = LinkAt(current);
                if ((link & FreeBit) != 0 && !replaying)
                    throw new InvalidDataException($"{FilePath}: block 0x{current:X} is freed twice.");

                WriteLink(current, link | FreeBit);

                if (++freed > fileSize / blockSize)
                    throw new InvalidDataException($"{FilePath}: the chain at 0x{head:X} has no end.");

                var next = link & ~FreeBit;
                if (next == 0)
                {
                    tail = current;
                    break;
                }

                current = next;
            }

            // A replayed operation can find the chain already at the end of the free list
            if (tail == freeTail)
                return;

            WriteLink(freeTail, head | FreeBit);
            freeTail = tail;
            freeCount += freed;
            SaveFileInfo();
        }

        private void ExpandFile(uint bytes)
        {
            var count = bytes / blockSize;
            if (count == 0 || freeTail == 0)
                throw new InvalidDataException($"{FilePath}: cannot grow the file.");

            changePending = true;
            freeCount += count;

            var current = fileSize;
            var last = current;
            var block = new byte[blockSize];

            for (uint i = 0; i < count; i++)
            {
                last = current;
                current = checked(last + blockSize);

                Array.Copy(BitConverter.GetBytes(current | FreeBit), 0, block, 0, 4);
                WriteAt(last, block, block.Length);
            }

            var oldTail = freeTail;
            var firstNew = fileSize;

            WriteLink(last, FreeBit);
            fileSize = current;
            freeTail = last;
            WriteLink(oldTail, firstNew | FreeBit);
            SaveFileInfo();
            changePending = false;
        }

        /// <summary>Cuts off the blocks of an <see cref="ExpandFile"/> that was interrupted before the header counted them.</summary>
        private void TrimInterruptedExpansion()
        {
            var link = stream.Length - fileSize <= ExpandBytes ? LinkAt(freeTail) : 0;

            // The old tail either still ends the free list or already leads to the first new block
            if (link != FreeBit && link != (fileSize | FreeBit))
                throw new InvalidDataException($"{FilePath}: header file size {fileSize} does not match the file ({stream.Length} bytes).");

            WriteLink(freeTail, FreeBit);
            stream.SetLength(fileSize);
        }

        // Writing on after a failed change would lose its journal record and save a header that no longer matches the file
        private void RequireNoFailedChange()
        {
            if (changePending)
                throw new InvalidOperationException($"{FilePath}: a change failed partway; open the dat again to recover it.");
        }

        private void CheckRoom(int size)
        {
            var need = (uint)(size / (int)PayloadPerBlock) + RoomReserve;

            while (freeCount <= need)
                ExpandFile(ExpandBytes);
        }

        /// <summary>
        /// Walks every directory node, record chain and the free list. Throws when a block is owned twice, a chain has the wrong length or end,
        /// the keys are not strictly ascending, or the free list does not match the header. Blocks reachable from nowhere are counted, not rejected.
        /// </summary>
        public DatAudit Audit()
        {
            var per = PayloadPerBlock;
            var owner = new System.Collections.Generic.Dictionary<uint, string>();
            var keys = new System.Collections.Generic.List<uint>();

            void Claim(uint head, long size, string who)
            {
                var blocks = (uint)((size + per - 1) / per);
                var block = head;

                for (uint i = 0; i < blocks; i++)
                {
                    CheckBlock(block);

                    if (owner.TryGetValue(block, out var other))
                        throw new InvalidDataException($"{FilePath}: block 0x{block:X} is in both {other} and {who}.");

                    owner[block] = who;

                    var link = LinkAt(block);
                    var last = i == blocks - 1;

                    if ((link & FreeBit) != 0 || (last && link != 0) || (!last && link == 0))
                        throw new InvalidDataException($"{FilePath}: the chain of {who} has a bad link 0x{link:X} at block 0x{block:X}.");

                    block = link;
                }
            }

            void Walk(uint offset, int depth)
            {
                if (depth > 64)
                    throw new InvalidDataException($"{FilePath}: the directory is deeper than 64 levels.");

                Claim(offset, NodeBytes, $"node 0x{offset:X}");

                var node = ReadNode(offset);
                var count = node.Count;

                for (var i = 0; i < count; i++)
                {
                    if (!node.IsLeaf)
                        Walk(node.Child(i), depth + 1);

                    var entry = node.GetEntry(i);
                    keys.Add(entry.Id);
                    Claim(entry.Offset, entry.Size, $"record {entry.Id:X8}");
                }

                if (!node.IsLeaf)
                    Walk(node.Child(count), depth + 1);
            }

            if (fileSize != stream.Length)
                throw new InvalidDataException($"{FilePath}: header file size {fileSize} is not the real size {stream.Length}.");

            Walk(btreeRoot, 0);

            for (var i = 1; i < keys.Count; i++)
                if (keys[i - 1] >= keys[i])
                    throw new InvalidDataException($"{FilePath}: the directory keys are not strictly ascending at {keys[i]:X8}.");

            var free = freeHead;
            for (uint i = 0; i < freeCount; i++)
            {
                CheckBlock(free);

                var link = LinkAt(free);
                if ((link & FreeBit) == 0)
                    throw new InvalidDataException($"{FilePath}: block 0x{free:X} on the free list is not flagged free.");

                if (owner.TryGetValue(free, out var other))
                    throw new InvalidDataException($"{FilePath}: free block 0x{free:X} is also in {other}.");

                owner[free] = "free list";

                if (i == freeCount - 1)
                {
                    if (free != freeTail || link != FreeBit)
                        throw new InvalidDataException($"{FilePath}: the free list does not end at the free tail 0x{freeTail:X}.");
                }
                else
                    free = link & ~FreeBit;
            }

            var total = (fileSize - FirstBlock) / blockSize;

            return new DatAudit
            {
                Records = keys.Count,
                FreeBlocks = freeCount,
                OwnedBlocks = (uint)owner.Count,
                OrphanedBlocks = total - (uint)owner.Count,
            };
        }

        public bool Contains(uint id)
        {
            return Find(id, out _, out _, out _);
        }

        /// <summary>
        /// Removes the record and frees its data blocks, keeping the directory balanced as the client does: no node below the root is left with fewer
        /// entries than a split gives it.
        /// </summary>
        /// <returns>False when the id is not in the dat.</returns>
        public bool Delete(uint id)
        {
            RequireNoFailedChange();

            // looked up first, so that a missing id moves nothing
            if (!Contains(id))
                return false;

            DeleteFrom(btreeRoot, id);
            return true;
        }

        // retail: BTree::Delete
        private void DeleteFrom(uint start, uint id)
        {
            DescendToDelete(start, id, out var nodeOffset, out var index);
            var node = ReadNode(nodeOffset);

            if (node.IsLeaf)
            {
                SaveTransaction(Transaction.DeleteLeaf, id, nodeOffset, (uint)index);
                DeleteLeafExec(nodeOffset, index, id);
                ClearTransaction();
                return;
            }

            // An inner node's entry gives its place to the neighbouring one, from a side that can spare it
            var leftOffset = node.Child(index);
            var rightOffset = node.Child(index + 1);
            var fromLeft = ReadNode(leftOffset).Count >= SpareEntries;

            if (!fromLeft && ReadNode(rightOffset).Count < SpareEntries)
            {
                MergeNodes(nodeOffset, leftOffset, rightOffset, index);
                DeleteFrom(leftOffset, id);
                return;
            }

            // a search for an id past every key ends in the leaf that holds the neighbour
            DescendToDelete(fromLeft ? leftOffset : rightOffset, fromLeft ? uint.MaxValue : 0, out var donorOffset, out _);
            var donor = ReadNode(donorOffset);
            var donorIndex = fromLeft ? donor.Count - 1 : 0;
            var donorId = donor.GetEntry(donorIndex).Id;

            SaveTransaction(Transaction.DeleteInternal, id, donorId, nodeOffset, donorOffset, (uint)index, (uint)donorIndex);
            DeleteInternalExec(nodeOffset, index, id, donorOffset, donorIndex, donorId);
            ClearTransaction();
        }

        /// <summary>
        /// Finds the node that holds the id, or the leaf where the search for it ends. Each node is filled up before it is entered, so that taking an
        /// entry out of it never leaves it short.
        /// retail: BTree::DescendToDelete
        /// </summary>
        private void DescendToDelete(uint offset, uint id, out uint nodeOffset, out int index)
        {
            while (true)
            {
                var node = ReadNode(offset);
                var count = node.Count;
                var i = node.LowerBound(id);

                if (node.IsLeaf || (i < count && node.GetEntry(i).Id == id))
                {
                    nodeOffset = offset;
                    index = i;
                    return;
                }

                var childOffset = node.Child(i);
                var childCount = ReadNode(childOffset).Count;

                if (childCount < SpareEntries)
                {
                    var leftCount = i > 0 ? ReadNode(node.Child(i - 1)).Count : 0;
                    var rightCount = i < count ? ReadNode(node.Child(i + 1)).Count : 0;

                    if (leftCount >= SpareEntries)
                        RotateEntry(offset, i, childCount, leftCount, true);
                    else if (rightCount >= SpareEntries)
                        RotateEntry(offset, i, childCount, rightCount, false);
                    else if (i < count)
                        MergeNodes(offset, childOffset, node.Child(i + 1), i);
                    else
                    {
                        childOffset = node.Child(i - 1);
                        MergeNodes(offset, childOffset, node.Child(i), i - 1);
                    }
                }

                offset = childOffset;
            }
        }

        private void MergeNodes(uint nodeOffset, uint leftOffset, uint rightOffset, int index)
        {
            var count = ReadNode(nodeOffset).Count;

            SaveTransaction(Transaction.MergeNodes, nodeOffset, leftOffset, rightOffset, (uint)index, (uint)count);
            MergeNodesExec(nodeOffset, leftOffset, rightOffset, index, count);
            ClearTransaction();
        }

        private void RotateEntry(uint parentOffset, int index, int nodeCount, int siblingCount, bool leftSibling)
        {
            var parent = ReadNode(parentOffset);
            var id = index < parent.Count ? parent.GetEntry(index).Id : 0;

            SaveTransaction(Transaction.Rotate, parentOffset, id, (uint)index, (uint)nodeCount, (uint)siblingCount, leftSibling ? 1u : 0u);
            RotateEntryExec(parentOffset, index, nodeCount, siblingCount, leftSibling);
            ClearTransaction();
        }

        private void DeleteLeafExec(uint nodeOffset, int index, uint id)
        {
            var node = ReadNode(nodeOffset);

            if (index >= node.Count || node.GetEntry(index).Id != id)
                return;

            FreeRecord(node.GetEntry(index));
            RemoveEntry(node, index);
            WriteNode(nodeOffset, node);
        }

        /// <summary>Removes a record held by an inner node, filling its place with the donor entry of a leaf.</summary>
        private void DeleteInternalExec(uint nodeOffset, int index, uint id, uint donorOffset, int donorIndex, uint donorId)
        {
            var node = ReadNode(nodeOffset);
            var donor = ReadNode(donorOffset);

            if (node.GetEntry(index).Id == id)
            {
                FreeRecord(node.GetEntry(index));
                node.SetEntry(index, donor.GetEntry(donorIndex));
                WriteNode(nodeOffset, node);
            }

            if (donorIndex < donor.Count && donor.GetEntry(donorIndex).Id == donorId)
            {
                RemoveEntry(donor, donorIndex);
                WriteNode(donorOffset, donor);
            }
        }

        // The client's replay of an interrupted add leaves an empty record pointing at a block it does not own
        private void FreeRecord(Entry entry)
        {
            if (entry.Size != 0)
                DeleteBlocks(entry.Offset);
        }

        /// <summary>Takes out the entry and, in an inner node, the child to its right.</summary>
        private static void RemoveEntry(Node node, int index)
        {
            var count = node.Count;
            var isLeaf = node.IsLeaf;

            for (var i = index; i < count - 1; i++)
            {
                node.MoveEntry(i, i + 1);

                if (!isLeaf)
                    node.SetChild(i + 1, node.Child(i + 2));
            }

            node.SetCount(count - 1);
        }

        /// <summary>The version, iteration and date stored in the record's directory entry, or false when the id is not in the dat.</summary>
        public bool TryGetEntryInfo(uint id, out ushort version, out uint iteration, out uint date)
        {
            var found = Find(id, out _, out _, out var entry);

            version = (ushort)(entry.Bits >> 16);
            iteration = entry.Iteration;
            date = entry.Date;
            return found;
        }

        /// <summary>
        /// The record's bytes exactly as stored, or null when the id is not in the dat.
        /// </summary>
        public byte[] Read(uint id)
        {
            if (!Find(id, out _, out _, out var entry))
                return null;

            return LoadData(id, entry.Offset, (int)entry.Size);
        }

        /// <summary>
        /// Adds the record, or replaces it when the id is already there.
        /// </summary>
        /// <param name="version">The entry's version (its flags word is version &lt;&lt; 16), which the client uses to choose how the payload is
        /// unpacked. Null keeps the stored version on a replacement and uses <see cref="NewRecordVersion"/> for a new record.</param>
        /// <param name="iteration">The entry's iteration. 0 keeps the stored iteration on a replacement (a new record gets 0); a non-zero value older
        /// than the stored one refuses the write.</param>
        /// <param name="date">Unix time stored in the entry. 0 uses <see cref="RecordDate"/>; when that is 0 too, a replacement keeps the stored date and
        /// a new record gets the current time.</param>
        public DatSaveOutcome Save(uint id, byte[] payload, uint iteration = 0, ushort? version = null, uint date = 0)
        {
            if (id == 0)
                throw new ArgumentException("Record id 0 is not valid.", nameof(id));

            if (payload == null || payload.Length == 0)
                throw new ArgumentException($"Record {id:X8} has no data.", nameof(payload));

            if (version == 0)
                throw new ArgumentException($"Record {id:X8} cannot have version 0.", nameof(version));

            RequireNoFailedChange();
            CheckRoom(payload.Length);

            var found = Find(id, out var nodeOffset, out var index, out var old);

            if (date == 0)
                date = RecordDate;

            if (date != 0 && iteration == 0 && IterationForDate != null)
                iteration = IterationForDate(date);

            if (date == 0)
                date = found ? old.Date : (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var entry = new Entry
            {
                Bits = (uint)(version ?? (found ? (ushort)(old.Bits >> 16) : NewRecordVersion)) << 16,
                Id = id,
                Size = (uint)payload.Length,
                Date = date,
                Iteration = iteration != 0 || !found ? iteration : old.Iteration,
            };

            DatSaveOutcome outcome;

            if (!found)
            {
                DescendToAdd(entry, payload);
                outcome = DatSaveOutcome.Added;
            }
            else
            {
                if (iteration != 0 && iteration < old.Iteration)
                    return DatSaveOutcome.RefusedOlderIteration;

                ReplaceEntry(nodeOffset, index, entry, payload, old);
                outcome = DatSaveOutcome.Replaced;
            }

            return outcome;
        }

        /// <summary>
        /// Writes the iteration record the retail dats carry: the dat holds iterations 1 to <paramref name="total"/> as one run (total, minus total,
        /// first number 1), version 1, entry iteration 1.
        /// </summary>
        public void SaveIterationRecord(uint total, uint date = 0)
        {
            var payload = new byte[12];

            BitConverter.GetBytes(total).CopyTo(payload, 0);
            BitConverter.GetBytes(-(int)total).CopyTo(payload, 4);
            BitConverter.GetBytes(1).CopyTo(payload, 8);

            if (Save(IterationRecordId, payload, 1, 1, date) == DatSaveOutcome.RefusedOlderIteration)
                throw new InvalidDataException($"{FilePath}: the iteration record is newer than the one being written.");
        }
    }
}
