namespace ACE.Entity
{
    /// <summary>
    /// What the treasure map tab's dat images (ACE.DatBuilder) and the server that places them share (CustomDM).
    /// <para />
    /// Terrain vertex (gx, gy), counted from the south west corner, is at pixel (gx * <see cref="PixelsPerVertex"/>, (<see cref="Vertices"/> - 1 - gy) * <see cref="PixelsPerVertex"/>)
    /// of the world picture, which is cut into <see cref="TilesPerSide"/> squared tiles.
    /// </summary>
    public static class TreasureMapLayout
    {
        public const int BlocksPerSide = 255;
        public const int CellsPerBlock = 8;
        public const int Vertices = BlocksPerSide * CellsPerBlock + 1;
        public const int PixelsPerVertex = 2;

        /// <summary>The width and height of the world picture without the padding that fills the last tiles.</summary>
        public const int WorldPixels = (Vertices - 1) * PixelsPerVertex;

        public const int TileSize = 256;
        public const int TilesPerSide = 16;

        /// <summary>The first tile; the others follow row by row, north first.</summary>
        public const uint FirstTileId = 0x06021000;

        /// <summary>The size of the part of the tab's picture that shows the tiles, no larger than a tile, so 2x2 of them always cover it.</summary>
        public const int ViewWidth = 244;
        public const int ViewHeight = 244;

        public const int MarkSize = 29;
    }
}
