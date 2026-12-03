using System;

using ACE.Common;
using ACE.Entity;
using ACE.Server.Entity;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Physics.Common;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        private ObjectGuid? shownTreasureMap;

        /// <summary>
        /// Puts the map's spot on the treasure tab of the map window (CustomDM), until the map is no longer carried.
        /// </summary>
        public void ShowTreasureMap(TreasureMap map, Position spot)
        {
            // a map can also be used where it lies on the ground
            if (ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM || GetInventoryItem(map.Guid) == null)
                return;

            shownTreasureMap = map.Guid;

            Session.Network.EnqueueSend(new GameEventTreasureMap(Session, new TreasureMapView(map, spot)));
        }

        private void TreasureMapTick()
        {
            if (shownTreasureMap == null || GetInventoryItem(shownTreasureMap.Value) != null)
                return;

            shownTreasureMap = null;
            Session?.Network.EnqueueSend(new GameEventTreasureMap(Session, null));
        }
    }

    /// <summary>
    /// The part of the world picture the treasure tab shows for a map, as the client places it: only tiles and pixels, no coordinates.
    /// </summary>
    public class TreasureMapView
    {
        /// <summary>How close to the view's edges the X may be.</summary>
        private const int MarkInset = 40;

        public readonly string Name;

        /// <summary>The 2x2 tiles, row by row.</summary>
        public readonly uint[] Tiles = new uint[4];

        /// <summary>Where the first tile and the X go in the view.</summary>
        public readonly int TilesX, TilesY, MarkX, MarkY;

        public TreasureMapView(TreasureMap map, Position spot)
        {
            Name = map.Name;

            var global = spot.ToGlobal();
            var scale = TreasureMapLayout.PixelsPerVertex / (float)LandDefs.CellLength;
            var x = (int)(global.X * scale);
            var y = (int)(TreasureMapLayout.WorldPixels - global.Y * scale);

            // off center, but at the same place every time the map is used
            var random = new Random((int)map.Guid.Full);
            var left = Math.Clamp(x - random.Next(MarkInset, TreasureMapLayout.ViewWidth - MarkInset), 0, TreasureMapLayout.WorldPixels - TreasureMapLayout.ViewWidth);
            var top = Math.Clamp(y - random.Next(MarkInset, TreasureMapLayout.ViewHeight - MarkInset), 0, TreasureMapLayout.WorldPixels - TreasureMapLayout.ViewHeight);

            var column = Math.Min(left / TreasureMapLayout.TileSize, TreasureMapLayout.TilesPerSide - 2);
            var row = Math.Min(top / TreasureMapLayout.TileSize, TreasureMapLayout.TilesPerSide - 2);

            for (var i = 0; i < Tiles.Length; i++)
                Tiles[i] = TreasureMapLayout.FirstTileId + (uint)((row + i / 2) * TreasureMapLayout.TilesPerSide + column + i % 2);

            TilesX = column * TreasureMapLayout.TileSize - left;
            TilesY = row * TreasureMapLayout.TileSize - top;
            MarkX = x - left - TreasureMapLayout.MarkSize / 2;
            MarkY = y - top - TreasureMapLayout.MarkSize / 2;
        }
    }
}
