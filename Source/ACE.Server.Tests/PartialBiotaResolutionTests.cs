using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Database.Models.World;
using ACE.Entity.Enum.Properties;
using ACE.Server.Factories;

namespace ACE.Server.Tests
{
    [TestClass]
    public class PartialBiotaResolutionTests
    {
        [TestMethod]
        public void ExactMatch_ProducesNoOrphansOrRematches()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 100),
                Instance(0x70010002, 200),
            };
            var biotas = new List<Biota>
            {
                PartialBiota(0x70010001, 100),
                PartialBiota(0x70010002, 200),
            };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(0, rematched.Count);
            Assert.AreEqual(0, orphans.Count);
        }

        [TestMethod]
        public void ShiftedGuid_RematchesUnambiguously()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010002, 100),
            };
            var oldBiota = PartialBiota(0x70010001, 100);
            var biotas = new List<Biota> { oldBiota };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(1, rematched.Count);
            Assert.AreSame(oldBiota, rematched[0x70010002]);
            CollectionAssert.AreEquivalent(new[] { oldBiota }, orphans);
        }

        [TestMethod]
        public void ReusedGuidByDifferentWcid_RematchesOriginalWcidToNewGuid()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 500),
                Instance(0x70010002, 100),
            };
            var oldVendor = PartialBiota(0x70010001, 100);
            var biotas = new List<Biota> { oldVendor };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(1, rematched.Count);
            Assert.IsFalse(rematched.ContainsKey(0x70010001));
            Assert.AreSame(oldVendor, rematched[0x70010002]);
            CollectionAssert.AreEquivalent(new[] { oldVendor }, orphans);
        }

        [TestMethod]
        public void SwappedGuids_BothRematchCorrectly()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 200),
                Instance(0x70010002, 100),
            };
            var biotaA = PartialBiota(0x70010001, 100);
            var biotaB = PartialBiota(0x70010002, 200);
            var biotas = new List<Biota> { biotaA, biotaB };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(2, rematched.Count);
            Assert.AreSame(biotaB, rematched[0x70010001]);
            Assert.AreSame(biotaA, rematched[0x70010002]);
            CollectionAssert.AreEquivalent(new[] { biotaA, biotaB }, orphans);
        }

        [TestMethod]
        public void CascadingShift_AllRematchCorrectly()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 500),
                Instance(0x70010002, 100),
                Instance(0x70010003, 200),
            };
            var biotaA = PartialBiota(0x70010001, 100);
            var biotaB = PartialBiota(0x70010002, 200);
            var biotas = new List<Biota> { biotaA, biotaB };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(2, rematched.Count);
            Assert.AreSame(biotaA, rematched[0x70010002]);
            Assert.AreSame(biotaB, rematched[0x70010003]);
            CollectionAssert.AreEquivalent(new[] { biotaA, biotaB }, orphans);
        }

        [TestMethod]
        public void RemovedWcid_DiscardedWithoutRematch()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 500),
            };
            var oldVendor = PartialBiota(0x70010001, 100);
            var biotas = new List<Biota> { oldVendor };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(0, rematched.Count);
            CollectionAssert.AreEquivalent(new[] { oldVendor }, orphans);
        }

        [TestMethod]
        public void AmbiguousDuplicateWcids_AreDiscardedNotGuessed()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010010, 1387),
                Instance(0x70010011, 1387),
            };
            var biota1 = PartialBiota(0x70010001, 1387);
            var biota2 = PartialBiota(0x70010002, 1387);
            var biotas = new List<Biota> { biota1, biota2 };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(0, rematched.Count);
            CollectionAssert.AreEquivalent(new[] { biota1, biota2 }, orphans);
        }

        [TestMethod]
        public void DuplicateWcids_OneExactMatchOneShifted_RematchesTheShiftedOne()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 1387),
                Instance(0x70010010, 1387),
            };
            var keptBiota = PartialBiota(0x70010001, 1387);
            var shiftedBiota = PartialBiota(0x70010002, 1387);
            var biotas = new List<Biota> { keptBiota, shiftedBiota };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(1, rematched.Count);
            Assert.AreSame(shiftedBiota, rematched[0x70010010]);
            CollectionAssert.AreEquivalent(new[] { shiftedBiota }, orphans);
        }

        [TestMethod]
        public void FullBiota_IsNeverOrphanedAndBlocksRematchIntoItsGuid()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 100),
            };
            var fullBiota = new Biota { Id = 0x70010001, WeenieClassId = 999, IsPartialCollection = false };
            var orphanPartial = PartialBiota(0x70010002, 100);
            var biotas = new List<Biota> { fullBiota, orphanPartial };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(0, rematched.Count);
            CollectionAssert.AreEquivalent(new[] { orphanPartial }, orphans);
        }

        [TestMethod]
        public void LinkChildren_AreIgnoredForBothOrphansAndRematchCandidates()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010001, 100, isLinkChild: true),
                Instance(0x70010002, 200, isLinkChild: true),
            };
            var childPartial = PartialBiota(0x70010001, 999);
            var orphanPartial = PartialBiota(0x70010003, 200);
            var biotas = new List<Biota> { childPartial, orphanPartial };

            var (rematched, orphans) = WorldObjectFactory.ResolvePartialBiotas(instances, biotas);

            Assert.AreEqual(0, rematched.Count);
            Assert.AreEqual(1, orphans.Count);
            Assert.AreSame(orphanPartial, orphans.Single());
        }

        [TestMethod]
        public void KeptOrphan_DoesNotMakeANewOneAmbiguous()
        {
            var instances = new List<LandblockInstance>
            {
                Instance(0x70010003, 100),
            };
            var keptBiota = PartialBiota(0x70010001, 100);
            keptBiota.SetProperty(PropertyFloat.OrphanedSinceTimestamp, 1000);
            var newOrphan = PartialBiota(0x70010002, 100);

            var (rematched, _) = WorldObjectFactory.ResolvePartialBiotas(instances, new List<Biota> { keptBiota, newOrphan });

            Assert.AreSame(newOrphan, rematched[0x70010003]);
        }

        [TestMethod]
        public void StampedOrphan_KeepsEveryPropertyThroughThePartialSave()
        {
            var orphan = PartialBiota(0x70010001, 100);
            orphan.SetProperty(PropertyInt.MoneyIncome, 5);
            orphan.SetProperty(PropertyFloat.VendorIncomeDecayTimestamp, 7);

            var stamped = WorldObjectFactory.StampOrphanedPartialBiota(orphan, 1000);
            new ShardDatabase().ProcessPartialSave(ref stamped);

            Assert.IsTrue(stamped.IsPartiallyPersistant);
            Assert.AreEqual(5, stamped.PropertiesInt[PropertyInt.MoneyIncome]);
            Assert.AreEqual(7, stamped.PropertiesFloat[PropertyFloat.VendorIncomeDecayTimestamp]);
            Assert.AreEqual(1000, stamped.PropertiesFloat[PropertyFloat.OrphanedSinceTimestamp]);
        }

        private static LandblockInstance Instance(uint guid, uint wcid, bool isLinkChild = false) => new()
        {
            Guid = guid,
            WeenieClassId = wcid,
            IsLinkChild = isLinkChild,
        };

        private static Biota PartialBiota(uint id, uint wcid) => new()
        {
            Id = id,
            WeenieClassId = wcid,
            IsPartialCollection = true,
        };
    }
}
