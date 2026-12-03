using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;

namespace ACE.DatBuilder
{
    /// <summary>The language records that are made from the EoR record with the edits of a data file.</summary>
    public static class LanguageRecords
    {
        public const uint ChargenHeritageUiId = 0x21000046;
        public const uint TextId = 0x23000001;
        public const uint ChargenTextId = 0x23000002;
        public const uint TextStringsId = 0x23000003;

        /// <summary>The heritage layout edits are the same in every ruleset.</summary>
        public const string ChargenHeritageUiFile = "chargen-heritage-ui.json";
        public const string InfiltrationHeritageUiMovedFile = "infiltration-heritage-ui-moved.json";
        public const string InfiltrationChargenTextFile = "infiltration-chargen-text.json";
        public const string CustomDMChargenTextFile = "customdm-chargen-text.json";
        public const string CustomDMTextStringsFile = "customdm-text-strings.json";
        public const string ClientOptionStringsFile = "client-option-strings.json";

        /// <summary>The element the client patch (ACE.ClientPatcher, hunger-ticks entry) looks for under each vitals meter.</summary>
        private const uint HungerTickElementId = 0x10000700;
        private const uint HungerTickImageId = 0x06020041;

        /// <summary>The vitals windows: the docked bar, the stacked floating window and the side by side floating window.</summary>
        private static readonly uint[] VitalsUiIds = { 0x21000014, 0x2100006C, 0x21000075 };

        /// <summary>The health, stamina and mana meters of a vitals window.</summary>
        private static readonly uint[] VitalsMeterIds = { 0x100000E6, 0x100000EC, 0x100000EE };

        // Source dats of the steps below (MD5 of the files):
        //   EoR language dat (heritage layout, character generation text): language - 2015-06-18 - Iteration 994 - EoR.dat, MD5 b55f7465dbf4fa94fc919d51afcb70da
        //   EoR portal dat (property table the layout is read with): portal - 2017-01-29 - Iteration 2072 - EoR.dat, MD5 2c89662a44fcdc2a3c31fe8f6677d265
        public static DatRecordStep[] Infiltration(string date)
        {
            return new[] { ChargenHeritageUi(date), ChargenText(date, InfiltrationChargenTextFile), ChargenHeritageUiMoved(date), OptionStringEdits(date) };
        }

        public static DatRecordStep[] CustomDM(string date)
        {
            return new[] { ChargenHeritageUi(date), ChargenText(date, CustomDMChargenTextFile), TextStringEdits(date, CustomDMTextStringsFile), OptionStringEdits(date), HungerTicks(date) }.Concat(TreasureMapTab.Steps(date)).ToArray();
        }

        /// <summary>The bucket counts the client's hash tables are sized from; the size byte of a dat table is an index into this list.</summary>
        private static readonly uint[] HashBucketCounts =
        {
            11, 23, 47, 89, 191, 383, 761, 1531, 3067, 6143, 12287, 24571, 49139, 98299, 196597, 393209, 786431, 1572859, 3145721, 6291449, 12582893, 25165811, 50331599
        };

        /// <summary>A layout's elements or properties as the client's packed hash table needs them: it rejects the record when one is not in bucket order, like a string table.</summary>
        public static Dictionary<uint, T> InBucketOrder<T>(IEnumerable<T> entries, Func<T, uint> id, byte sizeByte)
        {
            var buckets = HashBucketCounts[sizeByte];
            return entries.OrderBy(e => id(e) % buckets).ToDictionary(id);
        }

        /// <summary>The client adds the entries of a record to its hash table in file order and rejects the whole record when an entry's bucket is lower than the previous one's, so new entries go in at their bucket position, not at the end.</summary>
        public static void InsertInBucketOrder(StringTable table, StringTableData entry)
        {
            if (table.Unknown >= HashBucketCounts.Length)
                throw new InvalidDataException($"String table size byte {table.Unknown} is not a known bucket count index.");

            var buckets = HashBucketCounts[table.Unknown];
            var entries = table.StringTableData;

            for (var i = 1; i < entries.Count; i++)
                if (entries[i].Id % buckets < entries[i - 1].Id % buckets)
                    throw new InvalidDataException($"String table {table.Id:X8} is not in bucket order at entry {i}.");

            if (entries.Any(e => e.Id == entry.Id))
                throw new InvalidDataException($"String {entry.Id:X8} already exists in {table.Id:X8}.");

            var bucket = entry.Id % buckets;
            var position = entries.Count;

            while (position > 0 && entries[position - 1].Id % buckets > bucket)
                position--;

            entries.Insert(position, entry);
        }

        private static DatRecordStep ChargenHeritageUi(string date)
        {
            return new DatRecordStep("Character generation heritage layout from the EoR record", date, c =>
            {
                var master = c.ReadSource<MasterProperty>(DatBuildRecipes.PortalBaseDat, MasterProperty.FILE_ID);
                var layout = DatLayoutEdits.Unpack(c.ReadTarget(ChargenHeritageUiId), master);
                DatLayoutEdits.Apply(layout, DatRecipeData.Load<List<DatLayoutMediaEdit>>(ChargenHeritageUiFile));
                c.Write(ChargenHeritageUiId, layout.Pack(), "character generation heritage layout", true);
            });
        }

        /// <summary>Infiltration has the first three heritages: the buttons of the others stay in the layout (the heritage page reads all 13 without a null check) but outside the page.</summary>
        private static DatRecordStep ChargenHeritageUiMoved(string date)
        {
            return new DatRecordStep("Unused heritage buttons moved out of the heritage layout", date, c =>
            {
                var master = c.ReadSource<MasterProperty>(DatBuildRecipes.PortalBaseDat, MasterProperty.FILE_ID);
                var layout = DatLayoutEdits.Unpack(c.ReadTarget(ChargenHeritageUiId), master);
                DatLayoutEdits.Move(layout, DatRecipeData.Load<List<DatLayoutMoveEdit>>(InfiltrationHeritageUiMovedFile));
                c.Write(ChargenHeritageUiId, layout.Pack(), "character generation heritage layout with the unused heritages out of sight", true);
            });
        }

        private static DatRecordStep TextStringEdits(string date, string editsFile)
        {
            return new DatRecordStep("Vitae and gameplay mode texts from the EoR record", date, c =>
            {
                var table = c.ReadTarget<StringTable>(TextId);
                DatStringEdits.Apply(table, DatRecipeData.Load<List<DatStringEdit>>(editsFile));
                c.Write(TextId, table.Pack(), "vitae and gameplay mode texts", true);
            });
        }

        /// <summary>The Fullscreen option is a borderless window in the CustomDM and Infiltration clients (ACE.ClientPatcher, borderless entry), so its label and help text say so; the texture detail options of its patch get their labels as new entries.</summary>
        private static DatRecordStep OptionStringEdits(string date)
        {
            return new DatRecordStep("Option texts from the EoR record", date, c =>
            {
                var table = c.ReadTarget<StringTable>(TextStringsId);
                DatStringEdits.Apply(table, DatRecipeData.Load<List<DatStringEdit>>(ClientOptionStringsFile));
                c.Write(TextStringsId, table.Pack(), "borderless windowed and texture detail option texts", true);
            });
        }

        /// <summary>A marker on each vitals bar for the food pool of that vital. It starts hidden; the client patch shows and moves it.</summary>
        private static DatRecordStep HungerTicks(string date)
        {
            return new DatRecordStep("Hunger ticks on the vitals bars", date, c =>
            {
                var master = c.ReadSource<MasterProperty>(DatBuildRecipes.PortalBaseDat, MasterProperty.FILE_ID);

                foreach (var id in VitalsUiIds)
                {
                    var layout = DatLayoutEdits.Unpack(c.ReadTarget(id), master);

                    foreach (var meterId in VitalsMeterIds)
                    {
                        var meter = layout.Elements.Values.SelectMany(e => e.Children.Values).Single(e => e.ElementId == meterId);
                        meter.Children = InBucketOrder(meter.Children.Values.Append(HungerTick()), e => e.ElementId, meter.ChildrenBucketSize);
                    }

                    c.Write(id, layout.Pack(), "vitals layout with hunger ticks", true);
                }
            });
        }

        private static ElementDesc HungerTick()
        {
            return new ElementDesc
            {
                UiIncorporationFlags = IncorporationFlags.X | IncorporationFlags.Y | IncorporationFlags.Width | IncorporationFlags.Height,
                // Property 0x3B hides the element.
                Properties = { { 0x3B, new BaseProperty { Id = 0x3B, PropertyType = BasePropertyType.Bool, ValueBool = true } } },
                Media = { new MediaDesc { Type = MediaType.Image, TypeAgain = (uint)MediaType.Image, File = HungerTickImageId, DrawMode = 3 } },
                UiReadOrder = 4, // above the bar and its text
                ElementId = HungerTickElementId,
                Type = 3,
                Width = 9,
                Height = 7,
                LeftEdge = 1,
                TopEdge = 1,
                RightEdge = 2,
                BottomEdge = 1,
                StatesBucketSize = 1,
                ChildrenBucketSize = 1
            };
        }

        private static DatRecordStep ChargenText(string date, string editsFile)
        {
            return new DatRecordStep("Character generation text from the EoR record", date, c =>
            {
                var table = c.ReadTarget<StringTable>(ChargenTextId);
                DatStringEdits.Apply(table, DatRecipeData.Load<List<DatStringEdit>>(editsFile));
                c.Write(ChargenTextId, table.Pack(), "character generation text", true);
            });
        }
    }
}
