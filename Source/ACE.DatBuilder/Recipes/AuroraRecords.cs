using System;
using System.IO;

using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;

namespace ACE.DatBuilder
{
    /// <summary>The aurora of the sky (Setup 02000714): large additive particle quads with a blue, a green and a red glow.</summary>
    public static class AuroraRecords
    {
        /// <summary>The glows fade to black before the border, which otherwise shows as a straight line across the sky.</summary>
        public static DatRecordStep Step(string date)
        {
            return new DatRecordStep("Aurora glows without a visible edge", date, c =>
            {
                foreach (var id in new uint[] { 0x06007CB5, 0x06007CB1, 0x06007CA6 })
                {
                    var texture = c.ReadTarget<Texture>(id);

                    if (texture.Format != SurfacePixelFormat.PFID_R5G6B5)
                        throw new InvalidDataException($"Texture {id:X8} is {texture.Format}, not R5G6B5.");

                    FadeBorder(texture);
                    c.Write(id, texture.Pack(), "aurora glow faded at the border", true);
                }
            });
        }

        // Full strength within 0.7 half-widths of the centre, black from 0.95 on.
        private static void FadeBorder(Texture texture)
        {
            var data = (byte[])texture.SourceData.Clone();

            for (var y = 0; y < texture.Height; y++)
            {
                for (var x = 0; x < texture.Width; x++)
                {
                    var dx = (x + 0.5) / texture.Width * 2 - 1;
                    var dy = (y + 0.5) / texture.Height * 2 - 1;
                    var strength = Math.Clamp((0.95 - Math.Sqrt(dx * dx + dy * dy)) / 0.25, 0, 1);

                    var i = (y * texture.Width + x) * 2;
                    var pixel = data[i] | data[i + 1] << 8;
                    var faded = (int)((pixel >> 11) * strength) << 11 | (int)((pixel >> 5 & 63) * strength) << 5 | (int)((pixel & 31) * strength);

                    data[i] = (byte)faded;
                    data[i + 1] = (byte)(faded >> 8);
                }
            }

            texture.SourceData = data;
        }
    }
}
