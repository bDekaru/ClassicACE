using System;
using System.Buffers.Binary;
using System.Text;

using Mag_ACClient.UI;

namespace CustomDM.ClientMod
{
    /// <summary>
    /// CustomDM Treasure Map tab payload (GameEvent 0x400).
    /// </summary>
    public sealed class TreasureMapState
    {
        public const uint GameEventId = 0x400u;
        public const int TileSize = 256;

        private const uint MapWindowRootId = 0x100001F2u;
        private const uint TreasureTabPageId = 0x1000070Cu;
        private const uint TreasureParchmentId = 0x100001E9u;
        private const uint TreasureCaptionId = 0x10000702u;
        private const uint TreasureEmptyTextId = 0x10000703u;
        private const uint TreasureFirstTileId = 0x10000706u;
        private const uint TreasureMarkId = 0x1000070Au;

        public bool HasMap { get; init; }
        public uint[] TileTextureIds { get; init; } = Array.Empty<uint>();
        public int TilesX { get; init; }
        public int TilesY { get; init; }
        public int MarkX { get; init; }
        public int MarkY { get; init; }
        public string Name { get; init; } = string.Empty;

        public static TreasureMapState Empty { get; } = new TreasureMapState { HasMap = false };

        public static TreasureMapState ParseGameEventPayload(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 4)
                return Empty;

            var hasMap = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0, 4)) != 0;
            if (!hasMap || payload.Length < 36)
                return Empty;

            var tiles = new uint[4];
            for (var i = 0; i < 4; i++)
                tiles[i] = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4 + i * 4, 4));

            var tilesX = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(20, 4));
            var tilesY = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(24, 4));
            var markX = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(28, 4));
            var markY = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(32, 4));

            var name = string.Empty;
            if (payload.Length > 36)
            {
                var nameSpan = payload.Slice(36);
                var charBytes = nameSpan.Length & ~1;
                name = Encoding.Unicode.GetString(nameSpan.Slice(0, charBytes));
                var nul = name.IndexOf('\0');
                if (nul >= 0)
                    name = name.Substring(0, nul);
            }

            return new TreasureMapState
            {
                HasMap = true,
                TileTextureIds = tiles,
                TilesX = tilesX,
                TilesY = tilesY,
                MarkX = markX,
                MarkY = markY,
                Name = name
            };
        }

        public static void SyncToHud(HudController hud, TreasureMapState state, bool enabled)
        {
            var mapPanel = hud?.RootElement?.FindById(MapWindowRootId);
            if (mapPanel == null)
                return;

            var page = mapPanel.FindById(TreasureTabPageId);
            if (page == null)
                return;

            var parchment = page.FindById(TreasureParchmentId);
            var emptyText = page.FindById(TreasureEmptyTextId);
            if (!enabled || state == null || !state.HasMap)
            {
                if (parchment != null)
                    parchment.Visible = false;
                if (emptyText != null)
                    emptyText.Visible = true;
                return;
            }

            if (parchment != null)
                parchment.Visible = true;
            if (emptyText != null)
                emptyText.Visible = false;

            for (var i = 0; i < 4; i++)
            {
                var tileEl = page.FindById(TreasureFirstTileId + (uint)i);
                if (tileEl == null || i >= state.TileTextureIds.Length)
                    continue;

                tileEl.ImageTextureId = state.TileTextureIds[i];
                tileEl.AuthoredX = (i & 1) * TileSize + state.TilesX;
                tileEl.AuthoredY = (i >> 1) * TileSize + state.TilesY;
            }

            var mark = page.FindById(TreasureMarkId);
            if (mark != null)
            {
                mark.AuthoredX = state.MarkX;
                mark.AuthoredY = state.MarkY;
            }

            var caption = page.FindById(TreasureCaptionId);
            if (caption != null)
                caption.Text = state.Name;
        }
    }
}
