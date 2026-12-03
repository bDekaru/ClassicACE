using System;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Physics.Common;
using Position = ACE.Entity.Position;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        private ObjectGuid? shownTreasureMap;

        public double LastTreasureDigTimestamp;

        /// <summary>
        /// A recent dig delays logging out like PvP does, so that relogging between digs doesn't shake off the monsters they wake.
        /// </summary>
        public bool TreasureDigLogoutActive => Time.GetUnixTime() - LastTreasureDigTimestamp < PKLogoffTimer.TotalSeconds;

        /// <summary>
        /// Puts the map's spot on the treasure tab of the map window, until the map is no longer carried.
        /// </summary>
        public void ShowTreasureMap(TreasureMap map, Position spot)
        {
            // only when the tab was empty: a player who already has a map showing knows where to look
            if (shownTreasureMap == null)
                Session.Network.EnqueueSend(new GameMessageSystemChat("You can now see this map in the Treasure tab of your map window.", ChatMessageType.Broadcast));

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

        /// <summary>The view's top left corner in the world picture.</summary>
        private readonly int left, top;

        public TreasureMapView(TreasureMap map, Position spot)
        {
            Name = map.Name;

            var (x, y) = WorldPixel(spot);

            // off center, but at the same place every time the map is used
            var random = new Random((int)map.Guid.Full);
            left = Math.Clamp(x - random.Next(MarkInset, TreasureMapLayout.ViewWidth - MarkInset), 0, TreasureMapLayout.WorldPixels - TreasureMapLayout.ViewWidth);
            top = Math.Clamp(y - random.Next(MarkInset, TreasureMapLayout.ViewHeight - MarkInset), 0, TreasureMapLayout.WorldPixels - TreasureMapLayout.ViewHeight);

            var column = Math.Min(left / TreasureMapLayout.TileSize, TreasureMapLayout.TilesPerSide - 2);
            var row = Math.Min(top / TreasureMapLayout.TileSize, TreasureMapLayout.TilesPerSide - 2);

            for (var i = 0; i < Tiles.Length; i++)
                Tiles[i] = TreasureMapLayout.FirstTileId + (uint)((row + i / 2) * TreasureMapLayout.TilesPerSide + column + i % 2);

            TilesX = column * TreasureMapLayout.TileSize - left;
            TilesY = row * TreasureMapLayout.TileSize - top;
            MarkX = x - left - TreasureMapLayout.MarkSize / 2;
            MarkY = y - top - TreasureMapLayout.MarkSize / 2;
        }

        /// <summary>Whether the location is outdoors in the area the view shows.</summary>
        public bool Shows(Position location)
        {
            if (location.Indoors)
                return false;

            var (x, y) = WorldPixel(location);

            return x >= left && x < left + TreasureMapLayout.ViewWidth && y >= top && y < top + TreasureMapLayout.ViewHeight;
        }

        private static (int X, int Y) WorldPixel(Position position)
        {
            var global = position.ToGlobal();
            var scale = TreasureMapLayout.PixelsPerVertex / (float)LandDefs.CellLength;

            return ((int)(global.X * scale), (int)(TreasureMapLayout.WorldPixels - global.Y * scale));
        }
    }
}
