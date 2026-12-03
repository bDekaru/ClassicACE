using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

using ACE.Entity;

using static ACE.Entity.TreasureMapLayout;

namespace ACE.DatBuilder
{
    /// <summary>
    /// Draws Dereth as a sepia hand-drawn paper map from the cell dat's terrain, as square tiles of one world picture, plus the frame and the X that go over them.
    /// <para />
    /// The vertex to pixel mapping is in <see cref="TreasureMapLayout"/>. Everything is drawn from world coordinates and world-wide lists, so neighbouring tiles join without seams.
    /// </summary>
    public class TreasureMapRenderer
    {
        private const int SuperSampling = 3;

        /// <summary>How far around a tile is drawn and cut off again, wider than any symbol and than the lines offshore.</summary>
        private const int Margin = 24;

        private const int CanvasSize = TileSize + 2 * Margin;

        // the cell dat's terrain types that are drawn differently
        private const byte Grassland = 1, LushGrass = 3, Marsh = 4, PatchyGrassland = 9, SandYellow = 10, SandRockStrewn = 12, Snow = 15, FirstWater = 16, LastWater = 20;

        /// <summary>Close to the map window's own parchment, a little lighter so the ink reads.</summary>
        private static readonly Color Paper = Color.FromArgb(194, 160, 102), SeaPaper = Color.FromArgb(171, 139, 89), SettlementPaper = Color.FromArgb(212, 182, 124);

        private enum Symbol { Mountain, Hill, Marsh, Sand, Pine, Grass }

        private readonly byte[,] _type;
        private readonly bool[,] _road;
        private readonly float[,] _height;
        private readonly bool[,] _wet = new bool[Vertices, Vertices];
        private readonly bool[,] _marsh = new bool[Vertices, Vertices];

        /// <summary>In drawing order, north to south, so nearer symbols overlap the ones behind.</summary>
        private readonly List<(Symbol Symbol, int X, int Y)> _symbols = new List<(Symbol, int, int)>();

        private readonly List<(float X, float Y, int Count)> _settlements = new List<(float, float, int)>();

        /// <param name="type">Terrain type per vertex, [gx, gy].</param>
        /// <param name="buildings">Building positions in vertex units.</param>
        public TreasureMapRenderer(byte[,] type, bool[,] road, float[,] height, IEnumerable<(float X, float Y)> buildings)
        {
            _type = type;
            _road = road;
            _height = height;

            FindWater();
            PlaceSymbols();
            GroupSettlements(buildings);
        }

        /// <summary>Water bodies smaller than a lake are drawn as marsh, not as sea.</summary>
        private void FindWater()
        {
            const int SmallestLake = 60;

            var seen = new bool[Vertices, Vertices];
            bool Water(int x, int y) => _type[x, y] >= FirstWater && _type[x, y] <= LastWater;

            for (var x = 0; x < Vertices; x++)
            for (var y = 0; y < Vertices; y++)
            {
                if (seen[x, y] || !Water(x, y))
                    continue;

                var body = new List<(int X, int Y)> { (x, y) };
                seen[x, y] = true;

                for (var n = 0; n < body.Count; n++)
                    foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    {
                        int a = body[n].X + dx, b = body[n].Y + dy;

                        if (a < 0 || b < 0 || a >= Vertices || b >= Vertices || seen[a, b] || !Water(a, b))
                            continue;

                        seen[a, b] = true;
                        body.Add((a, b));
                    }

                foreach (var (a, b) in body)
                {
                    if (body.Count >= SmallestLake)
                        _wet[a, b] = true;
                    else
                        _marsh[a, b] = true;
                }
            }
        }

        /// <summary>The vertices of the square that far around one, repeating the world's edge beyond it.</summary>
        private static IEnumerable<(int X, int Y)> Around(int x, int y, int distance)
        {
            for (var a = -distance; a <= distance; a++)
            for (var b = -distance; b <= distance; b++)
                yield return (Math.Clamp(x + a, 0, Vertices - 1), Math.Clamp(y + b, 0, Vertices - 1));
        }

        /// <summary>Height difference within three vertices.</summary>
        private float Relief(int x, int y)
        {
            float low = float.MaxValue, high = float.MinValue;

            foreach (var (a, b) in Around(x, y, 3))
            {
                var h = _height[a, b];
                low = Math.Min(low, h);
                high = Math.Max(high, h);
            }

            return high - low;
        }

        /// <summary>One symbol at most per cell of a jittered grid, none on or next to roads and lakes.</summary>
        private void PlaceSymbols()
        {
            const int Step = 7;

            var sample = new List<float>();

            for (var x = 0; x < Vertices; x += 7)
            for (var y = 0; y < Vertices; y += 7)
                if (!_wet[x, y])
                    sample.Add(Relief(x, y));

            sample.Sort();
            float hill = sample[(int)(sample.Count * .72)], mountain = sample[(int)(sample.Count * .92)];

            var peaks = new List<(int X, int Y)>();

            for (var sy = (Vertices - 1) / Step * Step; sy >= 0; sy -= Step)
            for (var sx = 0; sx < Vertices; sx += Step)
            {
                int x = sx + (int)(Hash(sx, sy) * 5) - 2, y = sy + (int)(Hash(sy, sx + 5) * 5) - 2;

                if (x < 0 || y < 0 || x >= Vertices || y >= Vertices || Around(x, y, 2).Any(p => _road[p.X, p.Y] || _wet[p.X, p.Y]))
                    continue;

                int ix = x * PixelsPerVertex, iy = (Vertices - 1 - y) * PixelsPerVertex;
                var relief = Relief(x, y);
                var type = _type[x, y];
                Symbol symbol;

                if (relief >= mountain)
                {
                    if (peaks.Exists(p => Math.Abs(p.X - ix) < 17 && Math.Abs(p.Y - iy) < 11))
                        continue;

                    peaks.Add((ix, iy));
                    symbol = Symbol.Mountain;
                }
                else if (relief >= hill)
                    symbol = Symbol.Hill;
                else if (type == Marsh || Around(x, y, 3).Any(p => _marsh[p.X, p.Y]))
                    symbol = Symbol.Marsh;
                else if (type is >= SandYellow and <= SandRockStrewn)
                    symbol = Symbol.Sand;
                else if (type is Grassland or LushGrass or PatchyGrassland or Snow && Noise(x / 38f, y / 38f) > .56f)
                    symbol = Symbol.Pine;
                else if (Hash(x + 17, y + 3) < .12f)
                    symbol = Symbol.Grass;
                else
                    continue;

                _symbols.Add((symbol, x, y));
            }
        }

        private void GroupSettlements(IEnumerable<(float X, float Y)> buildings)
        {
            foreach (var (gx, gy) in buildings)
            {
                float ix = gx * PixelsPerVertex, iy = (Vertices - 1 - gy) * PixelsPerVertex;
                var g = _settlements.FindIndex(p => MathF.Abs(p.X - ix) < 16 && MathF.Abs(p.Y - iy) < 16);

                if (g < 0)
                    _settlements.Add((ix, iy, 1));
                else
                {
                    var p = _settlements[g];
                    _settlements[g] = ((p.X * p.Count + ix) / (p.Count + 1), (p.Y * p.Count + iy) / (p.Count + 1), p.Count + 1);
                }
            }
        }

        /// <summary>The tile of the world picture at that column and row (row 0 is the northern one). The world's outermost vertices and beyond are sea.</summary>
        public Bitmap RenderTile(int column, int row)
        {
            var canvas = new Canvas(column * TileSize - Margin, row * TileSize - Margin);
            var water = canvas.Parchment(IsSea);
            var paper = (float[])canvas.Pixels.Clone();

            canvas.Coast(water);
            DrawSymbols(canvas, paper);
            DrawRoads(canvas);
            DrawSettlements(canvas);

            return canvas.ToBitmap(Margin, TileSize);
        }

        private bool IsSea(float gx, float gy)
        {
            if (gx < 1 || gy < 1 || gx > Vertices - 2 || gy > Vertices - 2)
                return true;

            int x = Math.Min((int)gx, Vertices - 2), y = Math.Min((int)gy, Vertices - 2);
            float fx = gx - x, fy = gy - y;
            var wet = (_wet[x, y] ? (1 - fx) * (1 - fy) : 0) + (_wet[x + 1, y] ? fx * (1 - fy) : 0) + (_wet[x, y + 1] ? (1 - fx) * fy : 0) + (_wet[x + 1, y + 1] ? fx * fy : 0);

            return wet > .5f;
        }

        private void DrawSymbols(Canvas canvas, float[] paper)
        {
            foreach (var (symbol, x, y) in _symbols)
            {
                float ix = x * PixelsPerVertex - canvas.Left, iy = (Vertices - 1 - y) * PixelsPerVertex - canvas.Top;

                if (ix < -Margin || iy < -Margin || ix > CanvasSize + Margin || iy > CanvasSize + Margin)
                    continue;

                var random = Hash(x + 17, y + 3);

                switch (symbol)
                {
                    case Symbol.Mountain:
                    {
                        float s = 10 + random * 4, top = iy - s * .8f, bottom = iy + s * .5f;

                        // solid, so it hides what is behind it; the eastern flank is shaded
                        for (var q = (int)(top * SuperSampling); q <= (int)(bottom * SuperSampling); q++)
                        {
                            var f = (q / (float)SuperSampling - top) / (bottom - top);

                            for (var p = (int)((ix - s * f) * SuperSampling); p <= (int)((ix + s * f) * SuperSampling); p++)
                                canvas.Shade(p, q, paper, p > ix * SuperSampling ? .84f : 1.03f);
                        }

                        canvas.Line(ix - s, bottom, ix, top, 1.3f, .85f);
                        canvas.Line(ix, top, ix + s, bottom, 1.5f, .9f);
                        canvas.Line(ix, top, ix - s * .12f, top + s * .45f, 1f, .7f);
                        canvas.Line(ix - s * .12f, top + s * .45f, ix + s * .1f, top + s * .9f, 1f, .6f);
                        break;
                    }

                    case Symbol.Hill:
                    {
                        var s = 5 + random * 4;
                        float lx = ix - s, ly = iy + 2;

                        for (var k = 1; k <= 8; k++)
                        {
                            var a = MathF.PI * (1 - k / 8f);
                            float nx = ix + MathF.Cos(a) * s, ny = iy + 2 - MathF.Sin(a) * s * .7f;
                            canvas.Line(lx, ly, nx, ny, 1f, .65f);
                            lx = nx;
                            ly = ny;
                        }

                        canvas.Line(ix + s * .35f, iy - s * .25f, ix + s * .2f, iy + 1, .7f, .45f);
                        canvas.Line(ix + s * .65f, iy - s * .05f, ix + s * .52f, iy + 2, .7f, .45f);
                        break;
                    }

                    case Symbol.Marsh:
                        canvas.Line(ix - 5, iy + 2, ix + 5, iy + 2, .8f, .6f);
                        canvas.Line(ix, iy + 1, ix, iy - 4, .8f, .65f);
                        canvas.Line(ix - 2, iy + 1, ix - 4, iy - 3, .8f, .6f);
                        canvas.Line(ix + 2, iy + 1, ix + 4, iy - 3, .8f, .6f);
                        break;

                    case Symbol.Sand:
                        if (random < .5f)
                        {
                            canvas.Line(ix - 6, iy + 1, ix - 2, iy - 2, .8f, .45f);
                            canvas.Line(ix - 2, iy - 2, ix + 6, iy + 2, .8f, .45f);
                        }
                        else
                            for (var k = 0; k < 4; k++)
                            {
                                float px = ix + Hash(x, k) * 12 - 6, py = iy + Hash(k, y) * 10 - 5;
                                canvas.Line(px, py, px, py, 1.2f, .5f);
                            }

                        break;

                    case Symbol.Pine:
                    {
                        var s = 5 + random * 3;
                        canvas.Line(ix, iy - s, ix - s * .55f, iy + s * .2f, 1f, .75f);
                        canvas.Line(ix, iy - s, ix + s * .55f, iy + s * .2f, 1f, .75f);
                        canvas.Line(ix - s * .55f, iy + s * .2f, ix + s * .55f, iy + s * .2f, 1f, .75f);
                        canvas.Line(ix, iy + s * .2f, ix, iy + s * .6f, 1f, .75f);
                        canvas.Line(ix + 1, iy - s * .5f, ix + s * .3f, iy, 1.2f, .55f);
                        break;
                    }

                    case Symbol.Grass:
                        canvas.Line(ix - 2, iy - 2, ix - 1, iy + 1, .7f, .4f);
                        canvas.Line(ix + 1, iy + 1, ix + 2, iy - 2, .7f, .4f);
                        break;
                }
            }
        }

        /// <summary>Dashed and gently wavering.</summary>
        private void DrawRoads(Canvas canvas)
        {
            (float, float) Wobble(float gx, float gy)
            {
                var wx = gx + (Noise(gx / 2.3f, gy / 2.3f) - .5f) * .9f;
                var wy = gy + (Noise(gx / 2.3f + 50, gy / 2.3f) - .5f) * .9f;
                return (wx * PixelsPerVertex - canvas.Left, (Vertices - 1 - wy) * PixelsPerVertex - canvas.Top);
            }

            var west = canvas.Left / PixelsPerVertex - 2;
            var east = (canvas.Left + CanvasSize) / PixelsPerVertex + 2;
            var south = Vertices - 1 - (canvas.Top + CanvasSize) / PixelsPerVertex - 2;
            var north = Vertices - 1 - canvas.Top / PixelsPerVertex + 2;

            for (var x = Math.Max(0, west); x < Math.Min(Vertices - 1, east); x++)
            for (var y = Math.Max(1, south); y < Math.Min(Vertices - 1, north); y++)
            {
                if (!_road[x, y])
                    continue;

                foreach (var (dx, dy) in new[] { (1, 0), (0, 1), (1, 1), (1, -1) })
                {
                    // a diagonal only where the road does not already turn the corner
                    if (!_road[x + dx, y + dy] || dx != 0 && dy != 0 && (_road[x + dx, y] || _road[x, y + dy]))
                        continue;

                    for (var s = 0; s < 8; s++)
                    {
                        if (((x + y) * 8 + s * (dx + Math.Abs(dy))) % 11 >= 8)
                            continue;

                        float a = s / 8f, b = (s + 1) / 8f;
                        var (x0, y0) = Wobble(x + dx * a, y + dy * a);
                        var (x1, y1) = Wobble(x + dx * b, y + dy * b);
                        canvas.Line(x0, y0, x1, y1, 1.9f, .85f);
                    }
                }
            }
        }

        /// <summary>On top of everything: a ringed dot for a group of buildings, a dot for a lone one.</summary>
        private void DrawSettlements(Canvas canvas)
        {
            foreach (var (worldX, worldY, count) in _settlements)
            {
                float x = worldX - canvas.Left, y = worldY - canvas.Top;

                if (x < -Margin || y < -Margin || x > CanvasSize + Margin || y > CanvasSize + Margin)
                    continue;

                if (count >= 3)
                {
                    canvas.Disc(x, y, 5.5f, 66, 38, 20);
                    canvas.Disc(x, y, 4f, SettlementPaper.R, SettlementPaper.G, SettlementPaper.B);
                    canvas.Disc(x, y, 2.2f, 140, 48, 30);
                }
                else
                {
                    canvas.Disc(x, y, 3f, SettlementPaper.R, SettlementPaper.G, SettlementPaper.B);
                    canvas.Disc(x, y, 2f, 66, 38, 20);
                }
            }
        }

        /// <summary>
        /// The frame around the picture, measured from the in-game map's: a band of dark and orange blocks reaching in to <paramref name="view"/>, with a plain margin above and below.
        /// </summary>
        public static Bitmap RenderFrame(int width, int height, Rectangle view)
        {
            const int Block = 20;
            const int TopMargin = 5, BottomMargin = 4;

            var neatline = Rectangle.Inflate(view, 1, 1);
            var pixels = new byte[width * height * 3];

            for (var j = 0; j < height; j++)
            for (var i = 0; i < width; i++)
            {
                // the blocks run along the top and bottom, corners included, and down the sides
                var along = j < view.Top || j >= view.Bottom ? i : j;

                var (r, g, b) = view.Contains(i, j) ? (Paper.R, Paper.G, Paper.B)
                    : j < TopMargin || j >= height - BottomMargin ? (150, 119, 72)
                    : neatline.Contains(i, j) ? (50, 36, 20)
                    : (along / Block & 1) == 1 ? (164, 93, 55)
                    : (89, 71, 41);
                var grain = 1 + (Noise(i / 2f, j / 2f) - .5f) * .16f + (Noise(i / 13f, j / 13f) - .5f) * .18f;
                var o = (j * width + i) * 3;

                pixels[o] = (byte)Math.Clamp(b * grain, 0, 255);
                pixels[o + 1] = (byte)Math.Clamp(g * grain, 0, 255);
                pixels[o + 2] = (byte)Math.Clamp(r * grain, 0, 255);
            }

            return ToBitmap(width, height, pixels, PixelFormat.Format24bppRgb);
        }

        /// <summary>The shadow the frame casts on the picture, deeper under the top and left like on the in-game map: black, clear toward the middle, rounded in the corners.</summary>
        public static Bitmap RenderShadow(int width, int height)
        {
            const float Depth = 8, Solid = 2, Corner = 12;
            const float Deep = .34f, Shallow = .22f;

            var pixels = new byte[width * height * 4];

            for (var j = 0; j < height; j++)
            for (var i = 0; i < width; i++)
            {
                // the nearer side across and down, and how far into a corner's rounding the pixel is
                float across = Math.Min(i, width - 1 - i), down = Math.Min(j, height - 1 - j);
                float sideStrength = i <= width - 1 - i ? Deep : Shallow, endStrength = j <= height - 1 - j ? Deep : Shallow;
                float a = Math.Max(0, Corner - across), b = Math.Max(0, Corner - down);
                var corner = a > 0 && b > 0;
                var distance = corner ? Corner - MathF.Sqrt(a * a + b * b) : Math.Min(across, down);
                var strength = corner ? (sideStrength * a * a + endStrength * b * b) / (a * a + b * b) : across < down ? sideStrength : endStrength;
                var shade = strength * Math.Clamp((Depth - distance) / (Depth - Solid), 0, 1);
                pixels[(j * width + i) * 4 + 3] = (byte)(shade * 255);
            }

            return ToBitmap(width, height, pixels, PixelFormat.Format32bppArgb);
        }

        /// <summary>The X that marks the treasure: two quick pen strokes, bent and tapering, on a clear background.</summary>
        public static Bitmap RenderMark(int size, Color ink)
        {
            // strokes as quadratic curves in fractions of the size: start, bend, end, and the widest pen radius
            var strokes = new[]
            {
                (From: new PointF(.88f, .07f), Bend: new PointF(.52f, .40f), To: new PointF(.10f, .94f), Radius: .095f),
                (From: new PointF(.15f, .22f), Bend: new PointF(.50f, .46f), To: new PointF(.84f, .83f), Radius: .085f)
            };

            const int Steps = 64;
            var dots = new List<(float X, float Y, float Radius)>();

            foreach (var (from, bend, to, radius) in strokes)
                for (var s = 0; s <= Steps; s++)
                {
                    float t = s / (float)Steps, u = 1 - t;
                    var x = (u * u * from.X + 2 * u * t * bend.X + t * t * to.X) * size;
                    var y = (u * u * from.Y + 2 * u * t * bend.Y + t * t * to.Y) * size;

                    // the pen lands heavy and lifts off to a thin tail
                    var pressure = MathF.Min(1, .7f + t * 2) * (1 - .6f * t * t);
                    dots.Add((x, y, radius * size * pressure));
                }

            var pixels = new byte[size * size * 4];

            for (var j = 0; j < size; j++)
            for (var i = 0; i < size; i++)
            {
                var covered = 0;

                for (var a = 0; a < SuperSampling; a++)
                for (var b = 0; b < SuperSampling; b++)
                {
                    float x = i + (a + .5f) / SuperSampling, y = j + (b + .5f) / SuperSampling;

                    if (dots.Exists(d => (x - d.X) * (x - d.X) + (y - d.Y) * (y - d.Y) <= d.Radius * d.Radius))
                        covered++;
                }

                if (covered == 0)
                    continue;

                var o = (j * size + i) * 4;
                var grain = 1 + (Noise(i / 2f, j / 2f) - .5f) * .35f;
                pixels[o] = (byte)Math.Clamp(ink.B * grain, 0, 255);
                pixels[o + 1] = (byte)Math.Clamp(ink.G * grain, 0, 255);
                pixels[o + 2] = (byte)Math.Clamp(ink.R * grain, 0, 255);
                pixels[o + 3] = (byte)(covered * 255 / (SuperSampling * SuperSampling));
            }

            return ToBitmap(size, size, pixels, PixelFormat.Format32bppArgb);
        }

        private static Bitmap ToBitmap(int width, int height, byte[] pixels, PixelFormat format)
        {
            var bitmap = new Bitmap(width, height, format);
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, format);
            var row = pixels.Length / height;

            for (var y = 0; y < height; y++)
                Marshal.Copy(pixels, y * row, data.Scan0 + y * data.Stride, row);

            bitmap.UnlockBits(data);
            return bitmap;
        }

        private static float Hash(int x, int y)
        {
            unchecked
            {
                var n = (uint)(x * 374761393 + y * 668265263);
                n = (n ^ (n >> 13)) * 1274126177;
                return (n ^ (n >> 16)) / (float)uint.MaxValue;
            }
        }

        private static float Noise(float x, float y)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = x - ix, fy = y - iy;
            float a = Hash(ix, iy) + (Hash(ix + 1, iy) - Hash(ix, iy)) * fx;
            float b = Hash(ix, iy + 1) + (Hash(ix + 1, iy + 1) - Hash(ix, iy + 1)) * fx;
            return a + (b - a) * fy;
        }

        /// <summary>The supersampled pixels of one tile and its margin. Drawing calls take final-picture pixels from the canvas's corner.</summary>
        private class Canvas
        {
            private const int Size = CanvasSize * SuperSampling;

            /// <summary>The canvas's corner in the world picture.</summary>
            public int Left { get; }
            public int Top { get; }

            /// <summary>Red, green and blue per supersampled pixel.</summary>
            public float[] Pixels { get; } = new float[Size * Size * 3];

            public Canvas(int left, int top)
            {
                Left = left;
                Top = top;
            }

            /// <summary>Mottled parchment with foxing spots, darker on water.</summary>
            /// <returns>Which supersampled pixels are water; the shore is jittered.</returns>
            public bool[] Parchment(Func<float, float, bool> isSea)
            {
                var water = new bool[Size * Size];

                for (var j = 0; j < Size; j++)
                for (var i = 0; i < Size; i++)
                {
                    float u = Left + i / (float)SuperSampling, v = Top + j / (float)SuperSampling;
                    float gx = u / PixelsPerVertex, gy = Vertices - 1 - v / PixelsPerVertex;
                    var wx = gx + (Noise(gx * 1.3f, gy * 1.3f) - .5f) * .7f;
                    var wy = gy + (Noise(gx * 1.3f + 91, gy * 1.3f) - .5f) * .7f;
                    var k = j * Size + i;
                    water[k] = isSea(wx, wy);

                    var m = (Noise(u / 60f, v / 60f) - .5f) * .22f + (Noise(u / 14f, v / 14f) - .5f) * .1f + (Noise(u / 2f, v / 2f) - .5f) * .07f;
                    var spot = Math.Max(0, Noise(u / 9f + 40, v / 9f + 7) - .78f) * 1.1f;
                    var colour = water[k] ? SeaPaper : Paper;

                    Pixels[k * 3] = colour.R * (1 + m - spot * .5f);
                    Pixels[k * 3 + 1] = colour.G * (1 + m - spot * .8f);
                    Pixels[k * 3 + 2] = colour.B * (1 + m * 1.2f - spot);
                }

                return water;
            }

            /// <summary>The coastline and two fading lines offshore.</summary>
            public void Coast(bool[] water)
            {
                var distance = new int[Size * Size];
                var queue = new Queue<int>();

                for (var k = 0; k < distance.Length; k++)
                {
                    distance[k] = water[k] ? int.MaxValue : 0;

                    if (!water[k])
                        queue.Enqueue(k);
                }

                while (queue.Count > 0)
                {
                    int k = queue.Dequeue(), i = k % Size, j = k / Size;

                    if (distance[k] > 14 * SuperSampling)
                        continue;

                    foreach (var n in new[] { i > 0 ? k - 1 : -1, i < Size - 1 ? k + 1 : -1, j > 0 ? k - Size : -1, j < Size - 1 ? k + Size : -1 })
                        if (n >= 0 && distance[n] > distance[k] + 1)
                        {
                            distance[n] = distance[k] + 1;
                            queue.Enqueue(n);
                        }
                }

                for (var k = 0; k < distance.Length; k++)
                {
                    if (!water[k])
                        continue;

                    var d = distance[k] / (float)SuperSampling;

                    if (d <= 1.4f)
                        Ink(k % Size, k / Size, .85f);
                    else if (MathF.Abs(d - 4.5f) < .5f)
                        Ink(k % Size, k / Size, .4f);
                    else if (MathF.Abs(d - 9f) < .4f)
                        Ink(k % Size, k / Size, .2f);
                }
            }

            private void Ink(int i, int j, float alpha)
            {
                if (i < 0 || j < 0 || i >= Size || j >= Size)
                    return;

                var o = (j * Size + i) * 3;
                Pixels[o] += (72 - Pixels[o]) * alpha;
                Pixels[o + 1] += (45 - Pixels[o + 1]) * alpha;
                Pixels[o + 2] += (22 - Pixels[o + 2]) * alpha;
            }

            /// <summary>Sets a supersampled pixel to the bare paper's, lightened or darkened.</summary>
            public void Shade(int i, int j, float[] paper, float factor)
            {
                if (i < 0 || j < 0 || i >= Size || j >= Size)
                    return;

                var o = (j * Size + i) * 3;

                for (var c = 0; c < 3; c++)
                    Pixels[o + c] = paper[o + c] * factor;
            }

            /// <summary>A pen stroke.</summary>
            public void Line(float x0, float y0, float x1, float y1, float width, float alpha)
            {
                var length = MathF.Max(MathF.Abs(x1 - x0), MathF.Abs(y1 - y0)) * SuperSampling + 1;
                var radius = width * SuperSampling / 2;
                var done = new HashSet<int>();

                for (var s = 0; s <= length; s++)
                {
                    float x = (x0 + (x1 - x0) * s / length) * SuperSampling, y = (y0 + (y1 - y0) * s / length) * SuperSampling;

                    for (var p = (int)(x - radius); p <= (int)(x + radius); p++)
                    for (var q = (int)(y - radius); q <= (int)(y + radius); q++)
                        if ((p - x) * (p - x) + (q - y) * (q - y) <= radius * radius && done.Add(q * Size + p))
                            Ink(p, q, alpha);
                }
            }

            public void Disc(float x, float y, float radius, float r, float g, float b)
            {
                for (var p = (int)((x - radius) * SuperSampling); p <= (int)((x + radius) * SuperSampling); p++)
                for (var q = (int)((y - radius) * SuperSampling); q <= (int)((y + radius) * SuperSampling); q++)
                {
                    float dx = p / (float)SuperSampling - x, dy = q / (float)SuperSampling - y;

                    if (p < 0 || q < 0 || p >= Size || q >= Size || dx * dx + dy * dy > radius * radius)
                        continue;

                    var o = (q * Size + p) * 3;
                    Pixels[o] = r;
                    Pixels[o + 1] = g;
                    Pixels[o + 2] = b;
                }
            }

            /// <summary>The downsampled square of that size at <paramref name="offset"/> from the corner.</summary>
            public Bitmap ToBitmap(int offset, int size)
            {
                var bgr = new byte[size * size * 3];

                for (var j = 0; j < size; j++)
                for (var i = 0; i < size; i++)
                for (var c = 0; c < 3; c++)
                {
                    float sum = 0;

                    for (var a = 0; a < SuperSampling; a++)
                    for (var b = 0; b < SuperSampling; b++)
                        sum += Pixels[(((j + offset) * SuperSampling + b) * Size + (i + offset) * SuperSampling + a) * 3 + c];

                    bgr[(j * size + i) * 3 + 2 - c] = (byte)Math.Clamp(sum / (SuperSampling * SuperSampling), 0, 255);
                }

                return TreasureMapRenderer.ToBitmap(size, size, bgr, PixelFormat.Format24bppRgb);
            }
        }
    }
}
