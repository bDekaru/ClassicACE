using System;
using System.IO;

namespace ACE.DatLoader
{
    /// <summary>The directory of the container: an order-62 B-tree of entries, split top-down.</summary>
    public partial class DatWriter
    {
        private struct Entry
        {
            public uint Bits;
            public uint Id;
            public uint Offset;
            public uint Size;
            public uint Date;
            public uint Iteration;
        }

        private class Node
        {
            public readonly byte[] Bytes = new byte[NodeBytes];

            public uint Child(int i) => BitConverter.ToUInt32(Bytes, i * 4);

            public void SetChild(int i, uint value) => Array.Copy(BitConverter.GetBytes(value), 0, Bytes, i * 4, 4);

            public bool IsLeaf => Child(0) == 0;

            public int Count => (int)BitConverter.ToUInt32(Bytes, CountOffset);

            public void SetCount(int n) => Array.Copy(BitConverter.GetBytes((uint)n), 0, Bytes, CountOffset, 4);

            // The first entry whose id is not below this one, or Count
            public int LowerBound(uint id)
            {
                var lo = 0;
                var hi = Count;

                while (lo < hi)
                {
                    var mid = (lo + hi) / 2;

                    if (GetEntry(mid).Id < id)
                        lo = mid + 1;
                    else
                        hi = mid;
                }

                return lo;
            }

            public Entry GetEntry(int i)
            {
                var at = EntriesOffset + i * EntryBytes;

                return new Entry
                {
                    Bits = BitConverter.ToUInt32(Bytes, at),
                    Id = BitConverter.ToUInt32(Bytes, at + 4),
                    Offset = BitConverter.ToUInt32(Bytes, at + 8),
                    Size = BitConverter.ToUInt32(Bytes, at + 12),
                    Date = BitConverter.ToUInt32(Bytes, at + 16),
                    Iteration = BitConverter.ToUInt32(Bytes, at + 20),
                };
            }

            public void SetEntry(int i, Entry entry)
            {
                var at = EntriesOffset + i * EntryBytes;

                Array.Copy(BitConverter.GetBytes(entry.Bits), 0, Bytes, at, 4);
                Array.Copy(BitConverter.GetBytes(entry.Id), 0, Bytes, at + 4, 4);
                Array.Copy(BitConverter.GetBytes(entry.Offset), 0, Bytes, at + 8, 4);
                Array.Copy(BitConverter.GetBytes(entry.Size), 0, Bytes, at + 12, 4);
                Array.Copy(BitConverter.GetBytes(entry.Date), 0, Bytes, at + 16, 4);
                Array.Copy(BitConverter.GetBytes(entry.Iteration), 0, Bytes, at + 20, 4);
            }

            public void MoveEntry(int to, int from) => Array.Copy(Bytes, EntriesOffset + from * EntryBytes, Bytes, EntriesOffset + to * EntryBytes, EntryBytes);
        }

        private Node ReadNode(uint offset)
        {
            var node = new Node();
            Array.Copy(LoadData(0, offset, NodeBytes), node.Bytes, NodeBytes);

            if (node.Count >= FanOut)
                throw new InvalidDataException($"{FilePath}: the node at 0x{offset:X} claims {node.Count} entries.");

            return node;
        }

        /// <summary>
        /// A node's chain was allocated for exactly its size, so a write only rewrites that chain's payload and leaves the links.
        /// </summary>
        private void WriteNode(uint offset, Node node)
        {
            var per = (int)PayloadPerBlock;
            var blocks = new uint[(NodeBytes + per - 1) / per];
            var image = new byte[NodeBytes + blocks.Length * 4];
            var adjacent = true;
            var dest = offset;

            for (var i = 0; i < blocks.Length; i++)
            {
                var last = i == blocks.Length - 1;
                var link = last ? 0 : LinkAt(dest);

                if ((link & FreeBit) != 0 || (link == 0 && !last))
                    throw new InvalidDataException($"{FilePath}: the node at 0x{offset:X} has a broken chain.");

                blocks[i] = dest;
                adjacent &= dest == offset + i * blockSize;
                Array.Copy(BitConverter.GetBytes(link), 0, image, i * (int)blockSize, 4);
                Array.Copy(node.Bytes, i * per, image, i * (int)blockSize + 4, Math.Min(NodeBytes - i * per, per));
                dest = link;
            }

            // One write when the chain allows it, so that an interruption cannot leave half a node. A scattered chain still can, as in the client,
            // and the journal cannot always repair that
            if (adjacent)
                WriteAt(offset, image, image.Length);
            else
                for (var i = 0; i < blocks.Length; i++)
                    WriteAt(blocks[i], image, Math.Min(image.Length - i * (int)blockSize, (int)blockSize), i * (int)blockSize);
        }

        private uint AllocateEmptyNode()
        {
            var offset = freeHead;
            CheckBlock(offset);
            StoreData(new byte[NodeBytes], offset);
            return offset;
        }

        private bool Find(uint id, out uint nodeOffset, out int index, out Entry entry)
        {
            nodeOffset = 0;
            index = 0;
            entry = default(Entry);

            if (id == 0)
                return false;

            var offset = btreeRoot;

            while (true)
            {
                var node = ReadNode(offset);
                var i = node.LowerBound(id);

                if (i < node.Count && node.GetEntry(i).Id == id)
                {
                    nodeOffset = offset;
                    index = i;
                    entry = node.GetEntry(i);
                    return true;
                }

                if (node.IsLeaf)
                    return false;

                offset = node.Child(i);
            }
        }

        private void SplitChild(uint parentOffset, int index)
        {
            SaveTransaction(Transaction.SplitNode, parentOffset, (uint)ReadNode(parentOffset).Count, (uint)index, freeHead);
            SplitChildExec(parentOffset, index);
            ClearTransaction();
        }

        private void SplitChildExec(uint parentOffset, int index)
        {
            var parent = ReadNode(parentOffset);
            var parentCount = parent.Count;
            var fullOffset = parent.Child(index);
            var full = ReadNode(fullOffset);

            if (full.Count != MaxEntries)
                throw new InvalidDataException($"{FilePath}: asked to split the node at 0x{fullOffset:X} holding {full.Count} entries.");

            var rightOffset = AllocateEmptyNode();
            var right = new Node();

            for (var k = 0; k < SplitHalf; k++)
                right.SetEntry(k, full.GetEntry(SplitHalf + 1 + k));

            if (!full.IsLeaf)
                for (var k = 0; k <= SplitHalf; k++)
                    right.SetChild(k, full.Child(SplitHalf + 1 + k));

            right.SetCount(SplitHalf);
            WriteNode(rightOffset, right);

            var promoted = full.GetEntry(SplitHalf);
            for (var k = parentCount; k >= index + 1; k--)
            {
                parent.SetChild(k + 1, parent.Child(k));
                parent.MoveEntry(k, k - 1);
            }

            parent.SetChild(index + 1, rightOffset);
            parent.SetEntry(index, promoted);
            parent.SetCount(parentCount + 1);
            WriteNode(parentOffset, parent);

            full.SetCount(SplitHalf);
            WriteNode(fullOffset, full);
        }

        private void DescendToAdd(Entry entry, byte[] payload)
        {
            var id = entry.Id;

            if (ReadNode(btreeRoot).Count == MaxEntries)
            {
                var oldRoot = btreeRoot;
                var newRoot = AllocateEmptyNode();
                var node = new Node();
                node.SetChild(0, oldRoot);
                node.SetCount(0);

                // The header must not point at the new root before it leads to the old one
                changePending = true;
                WriteNode(newRoot, node);
                btreeRoot = newRoot;
                SaveFileInfo();
                SplitChild(newRoot, 0);
            }

            var offset = btreeRoot;

            while (true)
            {
                var node = ReadNode(offset);
                var n = node.Count;

                if (node.IsLeaf)
                {
                    InsertIntoLeaf(offset, node, n, entry, payload);
                    return;
                }

                var i = n;
                while (i > 0 && node.GetEntry(i - 1).Id > id)
                    i--;

                var childOffset = node.Child(i);

                if (ReadNode(childOffset).Count == MaxEntries)
                {
                    SplitChild(offset, i);

                    var parent = ReadNode(offset);
                    if (parent.GetEntry(i).Id < id)
                        i++;

                    offset = parent.Child(i);
                }
                else
                    offset = childOffset;
            }
        }

        private void InsertIntoLeaf(uint offset, Node node, int count, Entry entry, byte[] payload)
        {
            SaveTransaction(Transaction.Add, entry.Bits, entry.Id, offset, entry.Size, entry.Date, entry.Iteration, freeHead, (uint)count);

            var i = count;
            while (i > 0 && node.GetEntry(i - 1).Id > entry.Id)
            {
                node.MoveEntry(i, i - 1);
                i--;
            }

            var head = freeHead;
            entry.Offset = head;
            entry.Size = (uint)payload.Length;
            node.SetEntry(i, entry);
            node.SetCount(count + 1);

            StoreData(payload, head);
            WriteNode(offset, node);
            ClearTransaction();
        }

        private void ReplaceEntry(uint nodeOffset, int index, Entry entry, byte[] payload, Entry old)
        {
            var head = freeHead;

            // The zero is the node count an update leaves unused. An empty record owns no blocks, which the client's replay reads from the old
            // offset being the new one
            var oldOffset = old.Size != 0 ? old.Offset : head;
            SaveTransaction(Transaction.Update, entry.Bits, entry.Id, nodeOffset, entry.Size, entry.Date, entry.Iteration, head, 0, (uint)index, oldOffset);
            var node = ReadNode(nodeOffset);
            entry.Offset = head;
            entry.Size = (uint)payload.Length;
            node.SetEntry(index, entry);

            StoreData(payload, head);
            WriteNode(nodeOffset, node);

            if (oldOffset != head)
                DeleteBlocks(oldOffset);

            ClearTransaction();
        }
    }
}
