using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;

using static ACE.Entity.TreasureMapLayout;

namespace ACE.DatBuilder
{
    /// <summary>
    /// The images of the treasure map tab (CustomDM): the world drawn as a paper map in <see cref="TreasureMapRenderer"/> tiles, its frame, the frame's shadow and the X.
    /// The server places them with the same <see cref="TreasureMapLayout"/>.
    /// </summary>
    public static class TreasureMapRecords
    {
        public const uint FrameId = 0x06021100;
        public const uint MarkId = 0x06021101;
        public const uint ShadowId = 0x06021102;

        private static readonly Color MarkInk = Color.FromArgb(138, 34, 20);
        private const long JpegQuality = 90;
        private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);

        /// <summary>The in-game map picture, and the part inside its frame that shows the tiles.</summary>
        public static readonly Size FrameSize = new Size(257, 267);
        public static readonly Rectangle View = new Rectangle(6, 11, ViewWidth, ViewHeight);

        /// <summary>Runs after the region step, whose height table the drawing uses.</summary>
        public static DatRecordStep Step(string date)
        {
            return new DatRecordStep("Treasure map images", date, c =>
            {
                var (renderer, mapDate) = LoadWorld(c);
                var tiles = new byte[TilesPerSide * TilesPerSide][];

                Parallel.For(0, tiles.Length, n =>
                {
                    using (var picture = renderer.RenderTile(n % TilesPerSide, n / TilesPerSide))
                    {
                        var texture = Texture.Create(FirstTileId + (uint)n, 0, 0, SurfacePixelFormat.PFID_CUSTOM_RAW_JPEG, Jpeg(picture));
                        texture.DataCategory = Texture.ToDHeaderValue;
                        tiles[n] = texture.Pack();
                    }
                });

                c.Write(tiles.Select((record, n) => new KeyValuePair<uint, byte[]>(FirstTileId + (uint)n, record)), "treasure map tiles", date: Math.Max(c.Step.Time, mapDate));

                using (var frame = TreasureMapRenderer.RenderFrame(FrameSize.Width, FrameSize.Height, View))
                    c.Write(FrameId, Texture.FromBitmap(FrameId, frame, SurfacePixelFormat.PFID_R8G8B8).Pack(), "treasure map frame");

                using (var shadow = TreasureMapRenderer.RenderShadow(View.Width, View.Height))
                    c.Write(ShadowId, Texture.FromBitmap(ShadowId, shadow, SurfacePixelFormat.PFID_A8R8G8B8).Pack(), "treasure map frame shadow");

                using (var mark = TreasureMapRenderer.RenderMark(MarkSize, MarkInk))
                    c.Write(MarkId, Texture.FromBitmap(MarkId, mark, SurfacePixelFormat.PFID_A8R8G8B8).Pack(), "treasure map X");
            });
        }

        /// <summary>The terrain and buildings of the CustomDM cells, made in memory as the cell recipe makes them (the cell dat is built after this one), and the date of the newest map edit.</summary>
        private static (TreasureMapRenderer Renderer, uint MapDate) LoadWorld(DatRecordContext c)
        {
            // only cell surfaces would need the map, and none are read
            var store = DatCellBuildRunner.EditedStore(DatBuildRecipes.CellCustomDM, c.SourceDats, new Dictionary<ushort, ushort>(), new DatCellConversionReport(), null).Store;

            var heightTable = c.ReadTarget<RegionDesc>(RegionDesc.FILE_ID).LandDefs.LandHeightTable;

            var type = new byte[Vertices, Vertices];
            var road = new bool[Vertices, Vertices];
            var height = new float[Vertices, Vertices];
            var buildings = new List<(float, float)>();

            const int VertexDim = CellsPerBlock + 1;

            for (uint bx = 0; bx < BlocksPerSide; bx++)
            for (uint by = 0; by < BlocksPerSide; by++)
            {
                var id = (bx << 24) | (by << 16) | 0xFFFF;

                if (!store.TryGet(id, out var data))
                    continue;

                var landblock = FileType.Unpack<CellLandblock>(data);

                for (var x = 0; x < VertexDim; x++)
                for (var y = 0; y < VertexDim; y++)
                {
                    var terrain = landblock.Terrain[x * VertexDim + y];
                    int gx = (int)bx * CellsPerBlock + x, gy = (int)by * CellsPerBlock + y;
                    type[gx, gy] = (byte)CellLandblock.GetType(terrain);
                    road[gx, gy] = CellLandblock.GetRoad(terrain) != 0;
                    height[gx, gy] = heightTable[landblock.Height[x * VertexDim + y]];
                }

                if (store.TryGet(id - 1, out var info))
                    foreach (var building in FileType.Unpack<LandblockInfo>(info).Buildings)
                        buildings.Add((bx * CellsPerBlock + building.Frame.Origin.X / Position.CellLength, by * CellsPerBlock + building.Frame.Origin.Y / Position.CellLength));
            }

            return (new TreasureMapRenderer(type, road, height, buildings), store.CurrentDate);
        }

        private static byte[] Jpeg(Bitmap picture)
        {
            using (var parameters = new EncoderParameters(1))
            using (var stream = new MemoryStream())
            {
                parameters.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
                picture.Save(stream, JpegCodec, parameters);
                return stream.ToArray();
            }
        }
    }
}
