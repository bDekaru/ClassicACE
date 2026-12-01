using System.Collections.Generic;
using System.IO;

using ACE.DatLoader.FileTypes;

namespace ACE.DatBuilder
{
    /// <summary>The CustomDM portal records that are made from other records.</summary>
    public static class CustomDMRecords
    {
        public const string ChargenEditsFile = "customdm-chargen.json";

        /// <summary>The EoR-only records the CustomDM world's DID properties reach that the Infiltration list lacks (56 setups, 48 icons, 10 clothing tables, 5 palettes and everything those name).</summary>
        public const string EoRRecordsFile = "customdm-eor-records.json";

        /// <summary>The EoR-only records the landblocks that <see cref="DatMapRecipes.CustomDM"/> takes from the EoR and ToD cell dats reference, and the island scenery of <see cref="RegionRecords.IslandScenery"/>, with everything those name.</summary>
        public const string MapEoRRecordsFile = "customdm-map-eor-records.json";

        public const string MiscModelsFile = "misc-models.json";

        /// <summary>The CustomDM steps a 2005-based portal needs: the Police Box, the sneaking scripts, the EoR effects and sounds the 2005 tables lack, and the brown underwear.</summary>
        public static DatRecordStep[] AdditionsTo2005(string date)
        {
            return new[]
            {
                ModelRecords.Step("Miscellaneous models from the 2001 dat", date, MiscModelsFile, DatBuildRecipes.Portal2001Dat),
                SneakScriptRecords.Step(date),
                EoREffectRecords.Step(date),
                UnderwearRecords.Step(date),
                CowTexture(date)
            };
        }

        /// <summary>The cow's body (GfxObj 01000075) goes back to the 2001 surfaces, whose map-like patches are subtler than the 2002 ones (08001AF8/08001AF9, which stay in the dat for the unused models 01000262/263).</summary>
        private static DatRecordStep CowTexture(string date)
        {
            return new DatRecordStep("Cow body texture of 2001", date, c =>
            {
                var body = c.ReadTarget<GfxObj>(0x01000075);
                var surfaces = new Dictionary<uint, uint> { [0x08001AF8] = 0x0800006B, [0x08001AF9] = 0x08000070 };

                for (var i = 0; i < body.Surfaces.Count; i++)
                    if (surfaces.TryGetValue(body.Surfaces[i], out var old))
                        body.Surfaces[i] = c.Writer.Contains(old) ? old : throw new InvalidDataException($"The dat has no surface {old:X8}.");

                c.Write(body.Id, body.Pack(), "cow body with the 2001 surfaces", true);
            });
        }
    }
}
