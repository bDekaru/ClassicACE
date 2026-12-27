using System;
using System.Collections.Generic;
using System.IO;

namespace ACE.DatLoader
{
    /// <summary>
    /// The client's transaction journal (DiskTransactInfo): before a directory operation its arguments are stored at 0x100, and a record still there when
    /// the dat is opened is redone (BTree::RecoverTransaction). Record bytes are not journaled, so an interrupted add or replace is taken back instead;
    /// the client's redo of an add leaves an empty record there.
    /// </summary>
    public partial class DatWriter
    {
        private enum Transaction : byte
        {
            None,
            Add,
            DeleteLeaf,
            DeleteInternal,
            MergeNodes,
            Update,
            SplitNode,
            Rotate,
        }

        private const long JournalOffset = 0x100;
        private const int JournalBytes = 0x40;
        private const int JournalFields = 5;
        private const uint TransactionMagic = 0x4C50;

        /// <summary>Size the client journals for an update that only changes the entry's version, date and iteration.</summary>
        private const uint RestampSize = 0xFFFFFFFE;

        private void SaveTransaction(Transaction type, params uint[] fields)
        {
            var record = new byte[JournalFields + fields.Length * 4];

            record[0] = (byte)type;
            BitConverter.GetBytes(TransactionMagic).CopyTo(record, 1);

            for (var i = 0; i < fields.Length; i++)
                BitConverter.GetBytes(fields[i]).CopyTo(record, JournalFields + i * 4);

            changePending = true;
            WriteAt(JournalOffset, record, record.Length);
        }

        private void ClearTransaction()
        {
            SaveTransaction(Transaction.None);
            changePending = false;
        }

        private byte[] ReadJournal()
        {
            var record = new byte[JournalBytes];
            ReadAt(JournalOffset, record, record.Length);

            var magic = BitConverter.ToUInt32(record, 1);
            if (magic != TransactionMagic)
                throw new InvalidDataException($"{FilePath}: the transaction journal has the magic 0x{magic:X}, not 0x{TransactionMagic:X}.");

            return record;
        }

        private void RecoverTransaction(byte[] record)
        {
            if ((Transaction)record[0] == Transaction.None)
                return;

            replaying = true;

            uint Field(int i) => BitConverter.ToUInt32(record, JournalFields + i * 4);

            // Add and Update start with the 6 dword entry, whose offset is that of the node holding it
            switch ((Transaction)record[0])
            {
                case Transaction.Add:
                    if (ReadNode(Field(2)).Count == (int)Field(7))
                        StoreDataRollback(Field(6));
                    break;
                case Transaction.Update:
                    RecoverUpdate(Field(2), (int)Field(8), Field(0), Field(3), Field(4), Field(5), Field(6), Field(9));
                    break;
                case Transaction.DeleteLeaf:
                    DeleteLeafExec(Field(1), (int)Field(2), Field(0));
                    break;
                case Transaction.DeleteInternal:
                    DeleteInternalExec(Field(2), (int)Field(4), Field(0), Field(3), (int)Field(5), Field(1));
                    break;
                case Transaction.SplitNode:
                    RecoverSplit(Field(0), (int)Field(1), (int)Field(2), Field(3));
                    break;
                case Transaction.MergeNodes:
                    MergeNodesExec(Field(0), Field(1), Field(2), (int)Field(3), (int)Field(4));
                    break;
                case Transaction.Rotate:
                    RotateEntryExec(Field(0), (int)Field(2), (int)Field(3), (int)Field(4), record[JournalFields + 5 * 4] != 0);
                    break;
                default:
                    throw new InvalidDataException($"{FilePath}: a transaction of type {record[0]} is pending in the journal and cannot be replayed.");
            }

            ClearTransaction();
            replaying = false;
        }

        /// <summary>Returns to the head of the free list the chain an interrupted <see cref="StoreData"/> began taking there.</summary>
        private void StoreDataRollback(uint head)
        {
            var taken = new List<uint>();
            var current = head;
            var headerMoved = head != freeHead;

            // Once the header is past the chain it ends at the free head; before that, the blocks written so far have lost their free flag
            while (headerMoved ? current != freeHead : (LinkAt(current) & FreeBit) == 0)
            {
                var next = LinkAt(current) & ~FreeBit;
                taken.Add(current);
                current = next != 0 ? next : freeHead;

                if (taken.Count > fileSize / blockSize)
                    throw new InvalidDataException($"{FilePath}: the chain at 0x{head:X} never rejoins the free list.");
            }

            // Last block first, so that running this again after another interruption finds the same chain
            for (var i = taken.Count - 1; i >= 0; i--)
                WriteLink(taken[i], (i == taken.Count - 1 ? current : taken[i + 1]) | FreeBit);

            if (headerMoved)
            {
                freeHead = head;
                freeCount += (uint)taken.Count;
                SaveFileInfo();
            }
        }

        private void RecoverUpdate(uint nodeOffset, int index, uint bits, uint size, uint date, uint iteration, uint head, uint oldOffset)
        {
            var node = ReadNode(nodeOffset);
            var entry = node.GetEntry(index);

            if (size == RestampSize)
            {
                entry.Bits = (entry.Bits & 0xFFFF) | (bits & 0xFFFF0000);
                entry.Date = date;
                entry.Iteration = iteration;
                node.SetEntry(index, entry);
                WriteNode(nodeOffset, node);
            }
            // An empty record left by the client can already point at the head, so the size tells whether the node was written
            else if (entry.Offset != head || entry.Size != size)
                StoreDataRollback(head);
            else if (oldOffset != head)
                DeleteBlocks(oldOffset);
        }

        private void RecoverSplit(uint parentOffset, int parentCount, int index, uint head)
        {
            var parent = ReadNode(parentOffset);

            // The parent is written after the new right node and before the split node is cut
            if (parent.Count == parentCount)
            {
                StoreDataRollback(head);
                SplitChildExec(parentOffset, index);
                return;
            }

            var fullOffset = parent.Child(index);
            var full = ReadNode(fullOffset);

            if (full.Count != SplitHalf)
            {
                full.SetCount(SplitHalf);
                WriteNode(fullOffset, full);
            }
        }

        /// <summary>Joins two children and the entry between them into the left one.</summary>
        private void MergeNodesExec(uint nodeOffset, uint leftOffset, uint rightOffset, int index, int nodeCount)
        {
            // The left node became the root: only the old root's blocks are left to free
            if (btreeRoot == leftOffset)
            {
                DeleteBlocks(nodeOffset);
                return;
            }

            var node = ReadNode(nodeOffset);

            if (node.Count != nodeCount)
                return;

            var separator = node.GetEntry(index);
            var left = ReadNode(leftOffset);
            var count = left.Count;

            if (count == 0 || left.GetEntry(count - 1).Id < separator.Id)
            {
                var right = ReadNode(rightOffset);
                left.SetEntry(count, separator);

                for (var i = 0; i < right.Count; i++)
                    left.SetEntry(count + 1 + i, right.GetEntry(i));

                if (!left.IsLeaf)
                    for (var i = 0; i <= right.Count; i++)
                        left.SetChild(count + 1 + i, right.Child(i));

                left.SetCount(count + 1 + right.Count);
                WriteNode(leftOffset, left);
            }

            DeleteBlocks(rightOffset);
            RemoveEntry(node, index);

            if (nodeOffset == btreeRoot && node.Count == 0)
            {
                btreeRoot = leftOffset;
                SaveFileInfo();
                DeleteBlocks(nodeOffset);
            }
            else
                WriteNode(nodeOffset, node);
        }

        /// <summary>Moves a sibling's edge entry up to the parent and the parent's down to the node.</summary>
        private void RotateEntryExec(uint parentOffset, int index, int nodeCount, int siblingCount, bool leftSibling)
        {
            var parent = ReadNode(parentOffset);
            var siblingOffset = parent.Child(leftSibling ? index - 1 : index + 1);
            var sibling = ReadNode(siblingOffset);

            // The sibling is written last
            if (sibling.Count != siblingCount)
                return;

            var separator = leftSibling ? index - 1 : index;
            var moved = sibling.GetEntry(leftSibling ? siblingCount - 1 : 0);
            var movedChild = sibling.Child(leftSibling ? siblingCount : 0);
            var nodeOffset = parent.Child(index);
            var node = ReadNode(nodeOffset);

            if (node.Count == nodeCount)
            {
                var isLeaf = node.IsLeaf;
                var at = nodeCount;

                if (leftSibling)
                {
                    for (var i = nodeCount; i > 0; i--)
                        node.MoveEntry(i, i - 1);

                    if (!isLeaf)
                    {
                        for (var i = nodeCount + 1; i > 0; i--)
                            node.SetChild(i, node.Child(i - 1));

                        node.SetChild(0, movedChild);
                    }

                    at = 0;
                }
                else if (!isLeaf)
                    node.SetChild(nodeCount + 1, movedChild);

                node.SetEntry(at, parent.GetEntry(separator));
                node.SetCount(nodeCount + 1);
                WriteNode(nodeOffset, node);
            }

            parent.SetEntry(separator, moved);
            WriteNode(parentOffset, parent);

            if (leftSibling)
                sibling.SetCount(siblingCount - 1);
            else
            {
                if (!sibling.IsLeaf)
                    sibling.SetChild(0, sibling.Child(1));

                RemoveEntry(sibling, 0);
            }

            WriteNode(siblingOffset, sibling);
        }
    }
}
