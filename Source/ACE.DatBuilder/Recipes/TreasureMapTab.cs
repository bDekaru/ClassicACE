using System;
using System.Collections.Generic;
using System.Linq;

using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;

using static ACE.Entity.TreasureMapLayout;

namespace ACE.DatBuilder
{
    /// <summary>
    /// The third tab of the map window (CustomDM): its texts, the layout of its page and the tab added to the map window layout.
    /// The page is plain elements with no class of its own; it looks like the empty House page until the client patch, finding the elements by id, fills in and shows the parchment.
    /// </summary>
    public static class TreasureMapTab
    {
        public const uint PageLayoutId = 0x21000077;
        public const string StringsFile = "customdm-treasure-map-strings.json";

        public const uint PageRootId = 0x10000701;
        public const uint CaptionId = 0x10000702;
        public const uint EmptyTextId = 0x10000703;
        public const uint FrameElementId = 0x10000704;
        public const uint ViewId = 0x10000705;
        public const uint FirstTileElementId = 0x10000706; // four tiles, two by two
        public const uint MarkElementId = 0x1000070A;
        public const uint TabButtonId = 0x1000070B;
        public const uint TabPageId = 0x1000070C;
        public const uint ShadowElementId = 0x1000070D;

        private const uint MapPageLayoutId = 0x21000026;
        private const uint MapPageRootId = 0x100001E8;
        private const uint ParchmentId = 0x100001E9;
        private const uint HolderId = 0x100001EA;
        private const uint DateTextId = 0x100001EB;
        private const uint MapPictureId = 0x100001EC;
        private const uint MarkerId = 0x100001ED;

        private const uint HousePageLayoutId = 0x21000025;
        private const uint HousePageRootId = 0x100001E5;
        private const uint HouseTextId = 0x100001E7;

        private const uint MapWindowLayoutId = 0x21000027;
        private const uint MapWindowRootId = 0x100001F2;
        private const uint MapTabId = 0x100001F3;
        private const uint HouseTabId = 0x100001F4;
        private const uint MapTabPageId = 0x100001F6;

        // Properties of the elements: the tab container's tab array (each entry a button and a page), a label's text, hidden.
        private const uint TabsProperty = 0x2E;
        private const uint TabButtonField = 0x30;
        private const uint TabPageField = 0x31;
        private const uint TabDefaultField = 0x32;
        private const uint TextProperty = 0x17;
        private const uint HiddenProperty = 0x3B;

        private const uint TabWidth = 92;

        /// <summary>A new UI layout record must be version 3 (version 2 is the older element format).</summary>
        private const ushort LayoutRecordVersion = 3;

        public static DatRecordStep[] Steps(string date)
        {
            return new[] { Strings(date), Layouts(date) };
        }

        private static DatRecordStep Strings(string date)
        {
            return new DatRecordStep("Treasure map tab texts", date, c =>
            {
                var table = c.ReadTarget<StringTable>(LanguageRecords.TextId);
                DatStringEdits.Apply(table, DatRecipeData.Load<List<DatStringEdit>>(StringsFile));
                c.Write(LanguageRecords.TextId, table.Pack(), "treasure map tab texts", true);
            });
        }

        private static DatRecordStep Layouts(string date)
        {
            return new DatRecordStep("Treasure map tab layouts", date, c =>
            {
                var master = c.ReadSource<MasterProperty>(DatBuildRecipes.PortalBaseDat, MasterProperty.FILE_ID);
                var mapPage = DatLayoutEdits.Unpack(c.ReadTarget(MapPageLayoutId), master);
                var housePage = DatLayoutEdits.Unpack(c.ReadTarget(HousePageLayoutId), master);
                var window = DatLayoutEdits.Unpack(c.ReadTarget(MapWindowLayoutId), master);

                var tabs = window.Elements[MapWindowRootId];
                var page = MakePage(mapPage, housePage, tabs.Children[HouseTabId].Properties[TextProperty], master);
                AddTab(window, master);

                c.Write(PageLayoutId, page.Pack(), "treasure map page layout", version: LayoutRecordVersion);
                c.Write(MapWindowLayoutId, window.Pack(), "map window layout with the treasure map tab", true);
            });
        }

        /// <summary>The House page's background and "no map" text in its style; over them, hidden, the Map page's parchment with a caption and the framed picture of tiles with the X.</summary>
        private static LayoutDesc MakePage(LayoutDesc mapPage, LayoutDesc housePage, BaseProperty textTemplate, MasterProperty master)
        {
            var mapRoot = mapPage.Elements[MapPageRootId];
            var mapHolder = mapRoot.Children[ParchmentId].Children[HolderId];
            var mapPicture = mapHolder.Children[MapPictureId];
            var imageTemplate = mapPicture.Children[MarkerId];

            var root = DatLayoutEdits.Clone(mapRoot, master);
            root.ElementId = PageRootId;
            root.Type = 3;
            root.Properties.Clear();
            root.Media = housePage.Elements[HousePageRootId].Media;

            // where the House page's list puts its first line
            var emptyText = Add(root, Copy(housePage.Elements[HouseTextId], EmptyTextId, 2, master));
            emptyText.X = 5;
            emptyText.Y = 5;
            var text = Copy(textTemplate, master);
            text.ValueString.StringId = SpellTable.ComputeHash("ID_TreasureMap_Empty");
            AddProperty(emptyText, text);

            var parchment = root.Children[ParchmentId];
            AddProperty(parchment, new BaseProperty { Id = HiddenProperty, PropertyType = BasePropertyType.Bool, ValueBool = true });

            var holder = parchment.Children[HolderId];
            holder.Children.Clear();

            var dateText = mapHolder.Children[DateTextId];
            Add(holder, Copy(dateText, CaptionId, 1, master));

            var frame = Add(holder, Image(imageTemplate, FrameElementId, 2, (int)mapPicture.X, (int)mapPicture.Y, TreasureMapRecords.FrameSize.Width, TreasureMapRecords.FrameSize.Height, TreasureMapRecords.FrameId, master));

            // the view only clips: the tiles hang over its edges
            var area = TreasureMapRecords.View;
            var view = Add(frame, Image(imageTemplate, ViewId, 1, area.X, area.Y, area.Width, area.Height, 0, master));

            for (var i = 0u; i < 4; i++)
                Add(view, Image(imageTemplate, FirstTileElementId + i, i + 1, (int)(i % 2) * TileSize, (int)(i / 2) * TileSize,
                    TileSize, TileSize, FirstTileId, master));

            Add(view, Image(imageTemplate, MarkElementId, 5, (area.Width - MarkSize) / 2, (area.Height - MarkSize) / 2, MarkSize, MarkSize, TreasureMapRecords.MarkId, master));
            Add(view, Image(imageTemplate, ShadowElementId, 6, 0, 0, area.Width, area.Height, TreasureMapRecords.ShadowId, master));

            var page = new LayoutDesc { Id = PageLayoutId, DisplayWidth = mapPage.DisplayWidth, DisplayHeight = mapPage.DisplayHeight, ElementsBucketSize = mapPage.ElementsBucketSize };
            page.Elements.Add(PageRootId, root);
            return page;
        }

        /// <summary>An element showing <paramref name="image"/> (none for 0), made from the map's position marker.</summary>
        private static ElementDesc Image(ElementDesc template, uint id, uint order, int x, int y, int width, int height, uint image, MasterProperty master)
        {
            var element = Copy(template, id, order, master);
            element.X = (uint)x;
            element.Y = (uint)y;
            element.Width = (uint)width;
            element.Height = (uint)height;
            element.Properties.Remove(HiddenProperty);

            if (image == 0)
                element.Media.Clear();
            else
                element.Media.Single().File = image;

            return element;
        }

        private static ElementDesc Copy(ElementDesc template, uint id, uint order, MasterProperty master)
        {
            var element = DatLayoutEdits.Clone(template, master);
            element.ElementId = id;
            element.UiReadOrder = order;
            element.Children.Clear();
            return element;
        }

        private static BaseProperty Copy(BaseProperty property, MasterProperty master)
        {
            var holder = new ElementDesc { StatesBucketSize = 1, ChildrenBucketSize = 1, Properties = { { property.Id, property } } };
            return DatLayoutEdits.Clone(holder, master).Properties[property.Id];
        }

        private static void AddProperty(ElementDesc element, BaseProperty property)
        {
            element.Properties = LanguageRecords.InBucketOrder(element.Properties.Values.Append(property), p => p.Id, element.PropertiesBucketSize);
        }

        /// <summary>Adds a child where the client's packed hash table needs it (see <see cref="LanguageRecords.InBucketOrder"/>).</summary>
        private static ElementDesc Add(ElementDesc parent, ElementDesc child)
        {
            if (parent.ChildrenBucketSize == 0)
                parent.ChildrenBucketSize = 1;

            parent.Children = LanguageRecords.InBucketOrder(parent.Children.Values.Append(child), e => e.ElementId, parent.ChildrenBucketSize);
            return child;
        }

        private static void AddTab(LayoutDesc window, MasterProperty master)
        {
            var panel = window.Elements[MapWindowRootId];
            var mapTab = panel.Children[MapTabId];
            var houseTab = panel.Children[HouseTabId];

            mapTab.Width = TabWidth;
            houseTab.X = TabWidth;
            houseTab.Width = TabWidth;

            var tab = DatLayoutEdits.Clone(houseTab, master);
            var page = DatLayoutEdits.Clone(panel.Children[MapTabPageId], master);

            tab.ElementId = TabButtonId;
            tab.UiReadOrder = 6;
            tab.X = 2 * TabWidth;
            tab.Properties[TextProperty].ValueString.StringId = SpellTable.ComputeHash("ID_TreasureMap_Tab");
            Add(panel, tab);

            page.ElementId = TabPageId;
            page.UiReadOrder = 7;
            page.BaseElement = PageRootId;
            page.BaseLayout = PageLayoutId;
            Add(panel, page);

            var tabs = panel.Properties[TabsProperty].ValueArray;
            var entry = Copy(panel.Properties[TabsProperty], master).ValueArray[1];
            entry.ValueStruct[TabButtonField].ValueEnum = TabButtonId;
            entry.ValueStruct[TabPageField].ValueEnum = TabPageId;
            entry.ValueStruct[TabDefaultField].ValueBool = false;
            tabs.Add(entry);
        }
    }
}
