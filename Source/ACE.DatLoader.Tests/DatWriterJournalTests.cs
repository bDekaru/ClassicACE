using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.DatLoader.Tests
{
    /// <summary>Cuts a write at every point of each directory operation and checks that opening the dat again recovers it.</summary>
    [TestClass]
    public class DatWriterJournalTests
    {
        private class Interrupted : Exception
        {
        }

        private static byte[] Payload(uint id, int length = 600)
        {
            var bytes = new byte[length];
            new Random((int)id + length).NextBytes(bytes);
            return bytes;
        }

        /// <summary>A cell dat (7 block nodes) holding the ids 10, 20 ... 10 * records.</summary>
        private static string Build(int records)
        {
            var path = TestSourceDats.TempPath("DatWriterJournalTests", ".dat");
            DatWriter.CreateEmpty(path, DatContainerSpec.Cell);

            using (var writer = new DatWriter(path))
            {
                for (var i = 1u; i <= records; i++)
                    writer.Save(i * 10, Payload(i * 10));
            }

            return path;
        }

        private static string Copy(string path)
        {
            var copy = TestSourceDats.TempPath("DatWriterJournalTests", ".dat");
            File.Copy(path, copy);
            return copy;
        }

        /// <summary>Opens the dat and runs the operation, stopping before the given write. False when it finished without reaching it.</summary>
        private static bool Interrupt(string path, int write, Action<DatWriter> operation)
        {
            var armed = operation == null;
            var writes = 0;

            void BeforeWrite()
            {
                if (armed && writes++ == write)
                    throw new Interrupted();
            }

            try
            {
                using (var writer = new DatWriter(path, BeforeWrite))
                {
                    armed = true;
                    operation?.Invoke(writer);
                }
            }
            catch (Interrupted)
            {
                return true;
            }

            return false;
        }

        private static Dictionary<uint, byte[]> Records(int count)
        {
            return Enumerable.Range(1, count).ToDictionary(i => (uint)i * 10, i => Payload((uint)i * 10));
        }

        private static void AssertHolds(DatWriter writer, Dictionary<uint, byte[]> expected, string at)
        {
            foreach (var kvp in expected)
                CollectionAssert.AreEqual(kvp.Value, writer.Read(kvp.Key), $"{kvp.Key:X8} differs, {at}");
        }

        /// <param name="extra">Ids saved before the operation.</param>
        /// <param name="gone">Ids deleted before the operation.</param>
        /// <param name="target">The id the operation adds, replaces or (with a null payload) deletes.</param>
        /// <param name="strayFreeFlags">The allocation of a new root is not journaled (the client's is not either): interrupting it can leave blocks of
        /// the free list without their flag, which the audit rejects and allocation ignores.</param>
        /// <param name="emptied">Turns the target into an empty record at the block this returns, as the client's redo of an add leaves one.</param>
        private static void InterruptEverywhere(int records, uint target, byte[] payload, bool strayFreeFlags = false, Func<string, uint> emptied = null,
            uint[] extra = null, uint[] gone = null)
        {
            var basePath = Build(records);
            var before = Records(records);

            using (var writer = new DatWriter(basePath))
            {
                foreach (var id in extra ?? Array.Empty<uint>())
                    writer.Save(id, before[id] = Payload(id));

                foreach (var id in gone ?? Array.Empty<uint>())
                {
                    writer.Delete(id);
                    before.Remove(id);
                }
            }

            if (emptied != null)
            {
                MakeEmpty(basePath, target, emptied(basePath));
                before[target] = Array.Empty<byte>();
            }

            var after = new Dictionary<uint, byte[]>(before);

            if (payload == null)
                after.Remove(target);
            else
                after[target] = payload;

            void Operation(DatWriter writer)
            {
                if (payload == null)
                    writer.Delete(target);
                else
                    writer.Save(target, payload);
            }

            try
            {
                var points = 0;

                for (var write = 0; ; write++)
                {
                    var path = Copy(basePath);

                    try
                    {
                        if (!Interrupt(path, write, Operation))
                            break;

                        points++;

                        // Interrupt the recovery too, at each of its writes, and recover what that leaves
                        for (var again = 0; ; again++)
                        {
                            var twice = Copy(path);

                            try
                            {
                                var interrupted = Interrupt(twice, again, null);
                                Check(twice, $"write {write}, recovery write {again}");

                                if (!interrupted)
                                    break;
                            }
                            finally
                            {
                                File.Delete(twice);
                            }
                        }
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }

                Assert.IsTrue(points > 0);
            }
            finally
            {
                File.Delete(basePath);
            }

            void Check(string path, string at)
            {
                using (var writer = new DatWriter(path))
                {
                    AssertHolds(writer, before.Where(kvp => kvp.Key != target).ToDictionary(kvp => kvp.Key, kvp => kvp.Value), at);

                    // The target is in its old or its new state
                    var found = writer.Read(target);
                    var old = before.GetValueOrDefault(target);
                    var updated = after.GetValueOrDefault(target);
                    Assert.IsTrue(Same(found, old) || Same(found, updated), $"{target:X8} is neither old nor new, {at}");

                    try
                    {
                        writer.Audit();
                    }
                    catch (InvalidDataException ex) when (strayFreeFlags && ex.Message.Contains("not flagged free"))
                    {
                    }

                    // The dat can still be written
                    Operation(writer);
                    AssertHolds(writer, after, at);
                }
            }
        }

        /// <summary>The offset of the root's entry: the root of a freshly built dat is in adjacent blocks of 4 + 252 bytes.</summary>
        private static long EntryAt(string path, int index)
        {
            var at = 62 * 4 + 4 + index * 24;
            return ReadDword(path, 0x160) + at / 252 * 256 + 4 + at % 252;
        }

        private static void MakeEmpty(string path, uint id, uint block)
        {
            // A root of 3 records holds them all
            var index = (int)id / 10 - 1;

            var at = EntryAt(path, index) + 8;

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                stream.Position = at;
                stream.Write(BitConverter.GetBytes(block));
                stream.Write(BitConverter.GetBytes(0u));
            }
        }

        private static bool Same(byte[] a, byte[] b) => a == null ? b == null : b != null && a.SequenceEqual(b);

        // With 92 records the root holds id 310 between a leaf of 30 (10 ... 300) and a full one of 61 (320 ... 920)

        [TestMethod]
        public void Add_Recovers() => InterruptEverywhere(92, 5, Payload(5));

        [TestMethod]
        public void AddSplittingALeaf_Recovers() => InterruptEverywhere(92, 930, Payload(930));

        [TestMethod]
        public void AddSplittingTheRoot_Recovers() => InterruptEverywhere(61, 620, Payload(620), true);

        [TestMethod]
        public void Replace_Recovers() => InterruptEverywhere(92, 320, Payload(320, 900));

        [TestMethod]
        public void DeleteFromALeaf_Recovers() => InterruptEverywhere(92, 10, null);

        [TestMethod]
        public void DeleteTheLastOfALeaf_Recovers() => InterruptEverywhere(92, 920, null);

        [TestMethod]
        public void DeleteFromAnInnerNode_Recovers() => InterruptEverywhere(92, 310, null);

        // With 62 records less 620 the root holds id 310 between two leaves of 30
        [TestMethod]
        public void DeleteMergingTwoLeaves_Recovers() => InterruptEverywhere(62, 10, null, gone: new uint[] { 620 });

        [TestMethod]
        public void DeleteFromAnInnerNodeMergingItsLeaves_Recovers() => InterruptEverywhere(62, 310, null, gone: new uint[] { 620 });

        [TestMethod]
        public void DeleteBorrowingFromTheLeft_Recovers() => InterruptEverywhere(62, 610, null, extra: new uint[] { 5 }, gone: new uint[] { 620 });

        // Three levels, and runs long enough to empty whole leaves
        [TestMethod]
        public void DeletingLongRuns_KeepsTheDirectoryBalanced()
        {
            var path = Build(2500);

            try
            {
                var expected = Records(2500);

                using (var writer = new DatWriter(path))
                {
                    var runs = Enumerable.Range(300, 900).Concat(Enumerable.Range(1500, 600).Reverse()).Concat(Enumerable.Range(1, 2500));
                    var deleted = 0;

                    foreach (var id in runs.Select(i => (uint)i * 10))
                    {
                        Assert.AreEqual(expected.Remove(id), writer.Delete(id), $"{id:X8}");

                        if (++deleted % 250 == 0)
                        {
                            Assert.AreEqual(expected.Count, writer.Audit().Records);
                            AssertHolds(writer, expected, $"after {deleted} deletes");
                        }
                    }

                    Assert.AreEqual(0, writer.Audit().Records);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void ReplaceOfAnEmptyRecordAtTheFreeHead_Recovers() =>
            InterruptEverywhere(3, 10, Payload(10, 900), emptied: path => ReadDword(path, 0x154));

        // The block the empty record points at has since gone to the next record
        [TestMethod]
        public void ReplaceOfAnEmptyRecordOverAnothersBlock_Recovers() =>
            InterruptEverywhere(3, 10, Payload(10, 900), emptied: path => ReadDword(path, EntryAt(path, 1) + 8));

        // A save that grows the file writes one block at a time: 4096 new ones, the two links, the header
        [TestMethod]
        public void InterruptedExpansion_Recovers()
        {
            var basePath = Build(0);

            try
            {
                foreach (var write in new[] { 1, 2000, 4096, 4097, 4098 })
                {
                    var path = Copy(basePath);

                    try
                    {
                        Assert.IsTrue(Interrupt(path, write, writer => writer.Save(10, Payload(10, 2000))));
                        Assert.IsTrue(new FileInfo(path).Length > new FileInfo(basePath).Length, $"the save did not grow the file, write {write}");

                        using (var writer = new DatWriter(path))
                        {
                            writer.Audit();
                            writer.Save(10, Payload(10, 2000));
                            CollectionAssert.AreEqual(Payload(10, 2000), writer.Read(10));
                            writer.Audit();
                        }
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }
            }
            finally
            {
                File.Delete(basePath);
            }
        }

        [TestMethod]
        public void LongerThanAnExpansionCouldMakeIt_IsRefusedUnchanged()
        {
            var path = Build(3);

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
                    stream.SetLength(stream.Length + 0x200000);

                var length = new FileInfo(path).Length;

                Assert.ThrowsExactly<InvalidDataException>(() => new DatWriter(path));
                Assert.AreEqual(length, new FileInfo(path).Length);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void AfterAFailedChange_TheWriterRefusesMore()
        {
            var path = Build(3);

            try
            {
                var fail = false;

                using (var writer = new DatWriter(path, () => { if (fail) throw new Interrupted(); }))
                {
                    fail = true;
                    Assert.ThrowsExactly<Interrupted>(() => writer.Save(10, Payload(10, 900)));
                    fail = false;

                    Assert.ThrowsExactly<InvalidOperationException>(() => writer.Save(40, Payload(40)));
                    Assert.ThrowsExactly<InvalidOperationException>(() => writer.Delete(20));
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static uint ReadDword(string path, long offset)
        {
            using (var stream = File.OpenRead(path))
            {
                var bytes = new byte[4];
                stream.Position = offset;
                stream.ReadExactly(bytes);
                return BitConverter.ToUInt32(bytes, 0);
            }
        }

        /// <summary>Writes a journal record as the client would leave it: the type, the magic, then the arguments.</summary>
        private static void Journal(string path, byte type, params uint[] fields)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                stream.Position = 0x100;
                stream.WriteByte(type);
                stream.Write(BitConverter.GetBytes(0x4C50u));

                foreach (var field in fields)
                    stream.Write(BitConverter.GetBytes(field));
            }
        }

        /// <summary>The entry counts of the root and of the nodes under it.</summary>
        private static int[] Shape(string path)
        {
            const int count = 4 + 62 * 4;

            var root = ReadDword(path, 0x160);
            var shape = new List<int> { (int)ReadDword(path, root + count) };

            if (ReadDword(path, root + 4) != 0)
                for (var i = 0; i <= shape[0]; i++)
                    shape.Add((int)ReadDword(path, ReadDword(path, root + 4 + i * 4) + count));

            return shape.ToArray();
        }

        /// <summary>Replays a record only the client writes over a prepared tree, also with the replay itself interrupted.</summary>
        private static void ReplaysEverywhere(int records, Action<DatWriter, Dictionary<uint, byte[]>> prepare, byte type, Func<uint, uint, uint, uint[]> fields,
            params int[] shape)
        {
            var path = Build(records);
            var expected = Records(records);

            try
            {
                if (prepare != null)
                {
                    using (var writer = new DatWriter(path))
                        prepare(writer, expected);
                }

                var root = ReadDword(path, 0x160);
                Journal(path, type, fields(root, ReadDword(path, root + 4), ReadDword(path, root + 8)));

                for (var write = 0; ; write++)
                {
                    var copy = Copy(path);

                    try
                    {
                        var interrupted = Interrupt(copy, write, null);

                        using (var writer = new DatWriter(copy))
                        {
                            AssertHolds(writer, expected, $"replay write {write}");
                            Assert.AreEqual(expected.Count, writer.Audit().Records, $"replay write {write}");
                        }

                        CollectionAssert.AreEqual(shape, Shape(copy), $"replay write {write}");

                        if (!interrupted)
                            break;
                    }
                    finally
                    {
                        File.Delete(copy);
                    }
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static void Delete(DatWriter writer, Dictionary<uint, byte[]> expected, int first, int last)
        {
            for (var i = first; i <= last; i++)
            {
                Assert.IsTrue(writer.Delete((uint)i * 10));
                expected.Remove((uint)i * 10);
            }
        }

        // Record type 4, merge: node, left, right, index, node count

        [TestMethod]
        public void MergeEmptyingTheRoot_Replays() =>
            ReplaysEverywhere(92, (writer, expected) => Delete(writer, expected, 62, 92), 4, (root, left, right) => new[] { root, left, right, 0u, 1u }, 61);

        // 123 records: the root holds 310 and 620 over leaves of 30, 30 and 61
        [TestMethod]
        public void MergeBelowAKeptRoot_Replays() => ReplaysEverywhere(123, null, 4, (root, left, right) => new[] { root, left, right, 0u, 2u }, 1, 61, 61);

        // Record type 7, rotate: parent, id, index, node count, sibling count, left sibling

        [TestMethod]
        public void RotateFromTheRightSibling_Replays() => ReplaysEverywhere(92, null, 7, (root, left, right) => new[] { root, 310u, 0u, 30u, 61u, 0u }, 1, 31, 60);

        // Nine more below and 31 fewer above: a left leaf of 39 and a right one of 30
        [TestMethod]
        public void RotateFromTheLeftSibling_Replays() => ReplaysEverywhere(92, (writer, expected) =>
        {
            for (var i = 1u; i <= 9; i++)
                writer.Save(i, expected[i] = Payload(i));

            Delete(writer, expected, 62, 92);
        }, 7, (root, left, right) => new[] { root, 0u, 1u, 30u, 39u, 1u }, 1, 38, 31);
    }
}
