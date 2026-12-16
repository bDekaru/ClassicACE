using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Managers;
using ACE.Server.Factories.Enum;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.WorldObjects
{
    public class VendorItemComparer : IComparer<WorldObject>
    {
        public VendorItemComparer()
        {
        }

        public int Compare(WorldObject a, WorldObject b)
        {
            var result = a.WeenieType.CompareTo(b.WeenieType);

            if (result == 0)
            {
                result = a.ItemType.CompareTo(b.ItemType);
                if (result == 0)
                {
                    result = a.WeaponSkill.CompareTo(b.WeaponSkill);
                    if (result == 0)
                    {
                        int armorTypeA = a.ArmorType ?? 0;
                        int armorTypeB = b.ArmorType ?? 0;
                        result = armorTypeA.CompareTo(armorTypeB);
                    }

                    if (result == 0)
                    {
                        result = a.WeenieClassId.CompareTo(b.WeenieClassId);
                        if (result == 0)
                        {
                            result = a.Name.CompareTo(b.Name);
                        }
                    }
                }
            }

            return result;
        }
    }

    /// <summary>
    /// ** Buy Data Flow **
    ///
    /// Player.HandleActionBuyItem -> Vendor.BuyItems_ValidateTransaction -> Player.FinalizeBuyTransaction -> Vendor.BuyItems_FinalTransaction
    ///     
    /// </summary>
    public class Vendor : Creature
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly VendorItemComparer VendorItemComparer = new VendorItemComparer();

        public readonly Dictionary<ObjectGuid, WorldObject> DefaultItemsForSale = new Dictionary<ObjectGuid, WorldObject>();

        // unique items purchased from other players
        public Dictionary<ObjectGuid, WorldObject> UniqueItemsForSale = new Dictionary<ObjectGuid, WorldObject>();

        private bool inventoryloaded { get; set; }

        /// <summary>
        ///  The last player who used this vendor
        /// </summary>
        private WorldObjectInfo lastPlayerInfo { get; set; }

        private DateTime LastRestockTime;

        public uint? AlternateCurrency
        {
            get => GetProperty(PropertyDataId.AlternateCurrency);
            set { if (!value.HasValue) RemoveProperty(PropertyDataId.AlternateCurrency); else SetProperty(PropertyDataId.AlternateCurrency, value.Value); }
        }

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public Vendor(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            Biota.PartialPersitanceFilter = new List<PartialPersistanceEntry>()
            {
                { new PartialPersistanceEntry(PropertyInt.MoneyIncome)  },
                { new PartialPersistanceEntry(PropertyInt.MoneyOutflow) },
                { new PartialPersistanceEntry(PropertyInt.RecentMoneyIncome) },
                { new PartialPersistanceEntry(PropertyInt.RecentMoneyOutflow) },
                { new PartialPersistanceEntry(PropertyInt.NumItemsSold) },
                { new PartialPersistanceEntry(PropertyInt.NumItemsBought) },
                { new PartialPersistanceEntry(PropertyInt.NumServicesSold) },
                { new PartialPersistanceEntry(PropertyFloat.VendorIncomeDecayTimestamp) },
            };

            SetEphemeralValues();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public Vendor(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
            ObjectDescriptionFlags |= ObjectDescriptionFlag.Vendor;

            if (!PropertyManager.GetBool("vendor_shop_uses_generator").Item)
            {
                GeneratorProfiles.RemoveAll(p => p.Biota.WhereCreate.HasFlag(RegenLocationType.Shop));
            }

            LastRestockTime = DateTime.UnixEpoch;
            OpenForBusiness = ValidateVendorRequirements();

            if (VendorIncomeDecayTimestamp == 0)
                VendorIncomeDecayTimestamp = Time.GetUnixTime();
        }

        private bool ValidateVendorRequirements()
        {
            var success = true;

            var currencyWCID = AlternateCurrency ?? (uint)ACE.Entity.Enum.WeenieClassName.W_COINSTACK_CLASS;
            var currencyWeenie = DatabaseManager.World.GetCachedWeenie(currencyWCID);
            if (currencyWeenie == null)
            {
                var errorMsg = $"WCID {currencyWCID}{(AlternateCurrency.HasValue ? ", which comes from PropertyDataId.AlternateCurrency," : "")} is not found in the database, Vendor has been disabled as a result!";
                log.LogError("[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) Currency {ErrorMsg}", Name, Guid, WeenieClassId, errorMsg);
                success = false;
            }

            if (!MerchandiseItemTypes.HasValue)
            {
                log.LogError("[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) MerchandiseItemTypes is NULL, Vendor has been disabled as a result!", Name, Guid, WeenieClassId);
                success = false;
            }

            if (!MerchandiseMinValue.HasValue)
            {
                log.LogError("[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) MerchandiseMinValue is NULL, Vendor has been disabled as a result!", Name, Guid, WeenieClassId);
                success = false;
            }

            if (!MerchandiseMaxValue.HasValue)
            {
                log.LogError("[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) MerchandiseMaxValue is NULL, Vendor has been disabled as a result!", Name, Guid, WeenieClassId);
                success = false;
            }

            if (!BuyPrice.HasValue)
            {
                log.LogError("[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) BuyPrice is NULL, Vendor has been disabled as a result!", Name, Guid, WeenieClassId);
                success = false;
            }

            if (!SellPrice.HasValue)
            {
                log.LogError("[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) SellPrice is NULL, Vendor has been disabled as a result!", Name, Guid, WeenieClassId);
                success = false;
            }

            return success;
        }

        /// <summary>
        /// Populates this vendor's DefaultItemsForSale
        /// </summary>
        private void LoadInventory()
        {
            if (inventoryloaded) return;

            var itemsForSale = new Dictionary<(uint weenieClassId, int paletteTemplate, double shade), uint>();

            foreach (var item in Biota.PropertiesCreateList.Where(x => x.DestinationType == DestinationType.Shop))
                LoadInventoryItem(itemsForSale, item.WeenieClassId, item.Palette, item.Shade, item.StackSize);

            //if (Biota.PropertiesGenerator != null && !PropertyManager.GetBool("vendor_shop_uses_generator").Item)
            //{
            //    foreach (var item in Biota.PropertiesGenerator.Where(x => x.WhereCreate.HasFlag(RegenLocationType.Shop)))
            //        LoadInventoryItem(itemsForSale, item.WeenieClassId, (int?)item.PaletteId, item.Shade, item.StackSize);
            //}

            inventoryloaded = true;
        }

        private void LoadInventoryItem(Dictionary<(uint weenieClassId, int paletteTemplate, double shade), uint> itemsForSale,
            uint weenieClassId, int? palette, float? shade, int? stackSize)
        {
            //var itemProfile = (weenieClassId, palette ?? 0, shade ?? 0);

            // let's skip dupes if there are any
            //if (itemsForSale.ContainsKey(itemProfile))
            //    return;

            var wo = WorldObjectFactory.CreateNewWorldObject(weenieClassId);

            if (wo == null) return;

            if (palette > 0)
                wo.PaletteTemplate = palette;

            if (shade > 0)
                wo.Shade = shade;

            wo.ContainerId = Guid.Full;

            wo.ExtraItemChecks();

            SetShopSalvageProperties(wo);

            wo.CalculateObjDesc();

            //itemsForSale.Add(itemProfile, wo.Guid.Full);

            wo.VendorShopCreateListStackSize = stackSize ?? -1;

            DefaultItemsForSale.Add(wo.Guid, wo);
        }

        public void AddDefaultItem(WorldObject item)
        {
            var existing = GetDefaultItemsByWcid(item.WeenieClassId, item.GameplayMode, item.GameplayModeExtraIdentifier);

            // add to existing stack?
            if (existing.Count > 0)
            {
                // vendors do not respect MaxStackSize, this fixes items such as mortar and pestles having a lot of entries.
                var stack = existing.First();
                stack.MaxStackSize = (ushort)((stack.StackSize ?? 1) + (item.StackSize ?? 1));
                stack.SetStackSize((stack.StackSize ?? 1) + (item.StackSize ?? 1));
                item.Destroy();
                return;

                //var stackLeft = existing.FirstOrDefault(i => (i.StackSize ?? 1) < (i.MaxStackSize ?? 1));
                //if (stackLeft != null)
                //{
                //    stackLeft.SetStackSize((stackLeft.StackSize ?? 1) + 1);
                //    return;
                //}
            }

            // create new item
            item.ContainerId = Guid.Full;

            item.CalculateObjDesc();

            DefaultItemsForSale.Add(item.Guid, item);
        }

        public int GetDefaultItemStock(uint wcid, GameplayModes gameplayMode, long gameplayModeExtraIdentifier)
        {
            var existing = GetDefaultItemsByWcid(wcid, gameplayMode, gameplayModeExtraIdentifier);

            var stock = 0;
            foreach (var item in existing)
            {
                if (item.Generator == null && item.SoldTimestamp == null)
                    return int.MaxValue; // Null generator and timestamp means infinite stock

                stock += item.StackSize ?? 1;
            }

            return stock;
        }

        public void RemoveFromDefaultItemStock(uint wcid, int amountToRemove, GameplayModes gameplayMode, long gameplayModeExtraIdentifier)
        {
            var existing = GetDefaultItemsByWcid(wcid, gameplayMode, gameplayModeExtraIdentifier);

            foreach(var item in existing)
            {
                if (item.Generator == null && item.SoldTimestamp == null)
                    continue; // Null generator and timestamp means infinite stock

                var stackAmount = item.StackSize ?? 1;
                if (stackAmount > amountToRemove)
                {
                    item.SetStackSize(stackAmount - amountToRemove);
                    amountToRemove = 0;
                }
                else
                {
                    amountToRemove -= stackAmount;
                    DefaultItemsForSale.Remove(item.Guid);
                    item.Destroy();
                }

                if (amountToRemove <= 0)
                    return;
            }
        }

        /// <summary>
        /// Helper function to replace the previous 'AllItemsForSale' combiner
        /// While AllItemsForSale was a useful concept, it was only used in 2 places, and was inefficient
        /// </summary>
        public void forEachItem(Action<WorldObject> action)
        {
            foreach (var kvp in DefaultItemsForSale)
                action(kvp.Value);

            foreach (var kvp in UniqueItemsForSale)
                action(kvp.Value);
        }

        public List<WorldObject> GetDefaultItemsByWcid(uint wcid, GameplayModes gameplayMode, long gameplayModeExtraIdentifier)
        {
            return DefaultItemsForSale.Values.Where(i => i.WeenieClassId == wcid && i.GameplayMode == gameplayMode && i.GameplayModeExtraIdentifier == gameplayModeExtraIdentifier).ToList();
        }

        public List<WorldObject> GetUniqueItemsByWcid(uint wcid, GameplayModes gameplayMode, long gameplayModeExtraIdentifier)
        {
            return UniqueItemsForSale.Values.Where(i => i.WeenieClassId == wcid && i.GameplayMode == gameplayMode && i.GameplayModeExtraIdentifier == gameplayModeExtraIdentifier).ToList();
        }

        /// <summary>
        /// Searches the vendor's inventory for an item
        /// </summary>
        public bool TryGetItemForSale(ObjectGuid itemGuid, out WorldObject itemForSale)
        {
            return DefaultItemsForSale.TryGetValue(itemGuid, out itemForSale) || UniqueItemsForSale.TryGetValue(itemGuid, out itemForSale);
        }

        /// <summary>
        /// This is raised by Player.HandleActionUseItem.<para />
        /// The item does not exist in the players possession.<para />
        /// If the item was outside of range, the player will have been commanded to move using DoMoveTo before ActOnUse is called.<para />
        /// When this is called, it should be assumed that the player is within range.
        /// </summary>
        public override void ActOnUse(WorldObject wo)
        {
            var player = wo as Player;
            if (player == null) return;

            if (player.IsBusy)
            {
                player.SendWeenieError(WeenieError.YoureTooBusy);
                return;
            }

            if (!OpenForBusiness || !ValidateVendorRequirements())
            {
                // should there be some sort of feedback to player here?
                return;
            }

            var rotateTime = Rotate(player);    // vendor rotates towards player

            // TODO: remove this when DelayManager is not forward propagating current tick time

            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(0.001f);  // force to run after rotate.EnqueueBroadcastAction
            actionChain.AddAction(this, LoadInventory);
            actionChain.AddDelaySeconds(rotateTime);
            actionChain.AddAction(this, () => ApproachVendor(player, VendorType.Open));
            actionChain.EnqueueChain();

            if (lastPlayerInfo == null)
            {
                var closeChain = new ActionChain();
                closeChain.AddDelaySeconds(closeInterval);
                closeChain.AddAction(this, CheckClose);
                closeChain.EnqueueChain();
            }

            lastPlayerInfo = new WorldObjectInfo(player);
        }

        private void PrepareResetToHome()
        {
            // Reset to Home position
            var resetInterval = ResetInterval ?? 300;
            ResetTimestamp = Time.GetFutureUnixTime(resetInterval);

            var autoResetTimer = new ActionChain();
            autoResetTimer.AddDelaySeconds(resetInterval);
            autoResetTimer.AddAction(this, () => CheckResetToHome());
            autoResetTimer.EnqueueChain();
        }

        private double BuyPriceMod;
        private double SellPriceMod;

        public void AddMoneyIncome(int value)
        {
            MoneyIncome += value;
            RecentMoneyIncome += value;

            if (MoneyIncome < 0)
                MoneyIncome = int.MaxValue;

            if (RecentMoneyIncome < 0)
                RecentMoneyIncome = int.MaxValue;
        }

        public void AddMoneyOutflow(int value)
        {
            MoneyOutflow += value;
            RecentMoneyOutflow += value;

            if (MoneyOutflow < 0)
                MoneyOutflow = int.MaxValue;

            if (RecentMoneyOutflow < 0)
                RecentMoneyOutflow = int.MaxValue;
        }

        public void UpdateHappyVendor()
        {
            if (IsStarterOutpostVendor)
                return;

            int vendorHappyMean = ((VendorHappyMean ?? 0) * 20) + 400000;
            int vendorHappyVariance = ((VendorHappyVariance ?? 0) * 20) + 200000;
            if (vendorHappyMean == 0)
            {
                BuyPriceMod = 0.0f;
                SellPriceMod = 0.0f;
                return;
            }

            int currentVendorHappyThreshold = ThreadSafeRandom.Next(vendorHappyMean, vendorHappyMean + vendorHappyVariance);
            double priceMod = Math.Clamp(((long)RecentMoneyIncome + (long)RecentMoneyOutflow) / (float)currentVendorHappyThreshold * 0.1f, 0.0f, 0.1f);

            SellPriceMod = -priceMod * 3;
            BuyPriceMod = 0.1f - priceMod;
        }

        /// <summary>
        /// Sends the latest vendor inventory list to player, rotates vendor towards player, and performs the appropriate emote.
        /// </summary>
        /// <param name="action">The action performed by the player</param>
        public void ApproachVendor(Player player, VendorType action = VendorType.Undef, uint altCurrencySpent = 0)
        {
            if(VendorPKOnly && player.PlayerKillerStatus != PlayerKillerStatus.PK)
            {
                player.Session.Network.EnqueueSend(new GameEventTell(this, "Come back when you're not under Asheron's protection or Bael'Zharon's respite.", player, ChatMessageType.Tell));
                return;
            }

            bool isFireSale = EventManager.FireSaleTownName != "" && EventManager.FireSaleTownName == GetProperty(PropertyString.TownName);
            RotUniques(isFireSale);

            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                RestockRandomItems();

            player.Session.Network.EnqueueSend(new GameEventApproachVendor(player.Session, this, altCurrencySpent));

            var rotateTime = Rotate(player); // vendor rotates to player

            if (action != VendorType.Undef)
                DoVendorEmote(action, player);

            player.LastOpenedContainerId = Guid;

            PrepareResetToHome();
        }

        public void DoVendorEmote(VendorType vendorType, WorldObject player)
        {
            switch (vendorType)
            {
                case VendorType.Open:
                    EmoteManager.DoVendorEmote(vendorType, player);
                    break;

                case VendorType.Buy:    // player buys item from vendor
                    EmoteManager.DoVendorEmote(vendorType, player);
                    if (DefaultItemsForSale.Count == 0 && UniqueItemsForSale.Count == 0)
                        EmoteManager.ExecuteEmoteSet(EmoteManager.GetEmoteSet(EmoteCategory.Vendor, null, VendorType.SoldOut), player, true);
                    break;

                case VendorType.Sell:   // player sells item to vendor
                    EmoteManager.DoVendorEmote(vendorType, player);
                    break;

                default:
                    log.LogWarning("Vendor.DoVendorEmote - Encountered Unhandled VendorType {VendorType} for {Name} ({WeenieClassId})", vendorType, Name, WeenieClassId);
                    break;
            }
        }

        private const float closeInterval = 1.5f;

        /// <summary>
        /// After a player approaches a vendor, this is called every closeInterval seconds
        /// to see if the player is still within the UseRadius of the vendor.
        /// 
        /// If the player has moved away, the vendor Close emote is called (waving goodbye, saying farewell)
        /// </summary>
        public void CheckClose()
        {
            if (lastPlayerInfo == null)
                return;

            var lastPlayer = lastPlayerInfo.TryGetWorldObject() as Player;

            if (lastPlayer == null)
            {
                lastPlayerInfo = null;
                return;
            }

            // handles player logging out at vendor
            if (lastPlayer.CurrentLandblock == null)
            {
                lastPlayerInfo = null;
                return;
            }

            var dist = GetCylinderDistance(lastPlayer);

            if (dist > UseRadius)
            {
                if (lastPlayer.LastOpenedContainerId == Guid)
                    lastPlayer.LastOpenedContainerId = ObjectGuid.Invalid;

                EmoteManager.DoVendorEmote(VendorType.Close, lastPlayer);
                lastPlayerInfo = null;

                return;
            }

            var closeChain = new ActionChain();
            closeChain.AddDelaySeconds(closeInterval);
            closeChain.AddAction(this, CheckClose);
            closeChain.EnqueueChain();
        }

        public void CheckResetToHome()
        {
            if (Time.GetUnixTime() >= ResetTimestamp)
            {
                // are we already at home origin?
                if (Location.Pos.Equals(Home.Pos))
                {
                    // just turnto if required?
                    if (!Location.Rotation.Equals(Home.Rotation))
                    {
                        TurnTo(Home);
                    }
                }
                else
                {
                    MoveTo(Home);
                }
            }
        }

        /// <summary>
        /// Creates world objects for generic items
        /// </summary>
        private List<WorldObject> ItemProfileToWorldObjects(ItemProfile itemProfile)
        {
            var results = new List<WorldObject>();

            var remaining = itemProfile.Amount;

            while (remaining > 0)
            {
                var wo = WorldObjectFactory.CreateNewWorldObject(itemProfile.WeenieClassId);

                if (itemProfile.Palette != null)
                    wo.PaletteTemplate = itemProfile.Palette;

                if (itemProfile.Shade != null)
                    wo.Shade = itemProfile.Shade;

                if (itemProfile.gameplayMode != null)
                {
                    wo.GameplayMode = itemProfile.gameplayMode ?? GameplayModes.InitialMode;
                    wo.GameplayModeExtraIdentifier = itemProfile.gameplayModeExtraIdentifier;
                    wo.GameplayModeIdentifierString = itemProfile.GameplayModeIdentifierString;
                }

                SetShopSalvageProperties(wo);

                if ((wo.MaxStackSize ?? 0) > 0)
                {
                    // stackable
                    var currentStackSize = Math.Min(remaining, wo.MaxStackSize.Value);

                    wo.SetStackSize(currentStackSize);
                    results.Add(wo);
                    remaining -= currentStackSize;
                }
                else
                {
                    // non-stackable
                    wo.StackSize = null;
                    results.Add(wo);
                    remaining--;
                }
            }
            return results;
        }

        private void SetShopSalvageProperties(WorldObject wo)
        {
            var workmanship = GetProperty(PropertyInt.VendorSalvageWorkmanship);
            if (workmanship != null && wo.ItemType == ItemType.TinkeringMaterial)
                LootGenerationFactory.MutateShopSalvage(wo, workmanship.Value, GetProperty(PropertyInt.VendorSalvageBasePrice) ?? 1);
        }

        /// <summary>
        /// Handles validation for player buying items from vendor
        /// </summary>
        public bool BuyItems_ValidateTransaction(List<ItemProfile> itemProfiles, Player player)
        {
            // one difference between buy and sell currently
            // is that if *any* items in the buy transactions are detected as invalid,
            // we reject the entire transaction.
            // this seems to be the "safest" route, however in terms of player convenience
            // where only 1 item has an error from a large purchase set,
            // this might not be the most convenient for the player.

            var defaultItemProfiles = new List<ItemProfile>();
            var uniqueItems = new List<WorldObject>();

            var requestedGuids = new HashSet<uint>();

            // find item profiles in default and unique items
            foreach (var itemProfile in itemProfiles)
            {
                if (!itemProfile.IsValidAmount)
                {
                    // reject entire transaction immediately
                    player.SendTransientError($"Invalid amount");
                    return false;
                }

                if (!requestedGuids.Add(itemProfile.ObjectGuid))
                {
                    log.LogWarning("[VENDOR] {PlayerName} tried to buy duplicate item {ObjectGuid:X8} from {Name}", player.Name, itemProfile.ObjectGuid, Name);
                    player.SendTransientError($"Invalid item");
                    return false;
                }

                var itemGuid = new ObjectGuid(itemProfile.ObjectGuid);

                // check default items
                if (DefaultItemsForSale.TryGetValue(itemGuid, out var defaultItemForSale))
                {
                    // services are not limited by pack space, so only allow one per request
                    if (itemProfile.Amount > 1 && (defaultItemForSale.GetProperty(PropertyBool.VendorService) ?? false))
                    {
                        player.SendTransientError($"Invalid amount");
                        return false;
                    }

                    itemProfile.WeenieClassId = defaultItemForSale.WeenieClassId;
                    itemProfile.Palette = defaultItemForSale.PaletteTemplate;
                    itemProfile.Shade = defaultItemForSale.Shade;
                    itemProfile.gameplayMode = defaultItemForSale.GameplayMode;
                    itemProfile.gameplayModeExtraIdentifier = defaultItemForSale.GameplayModeExtraIdentifier;
                    itemProfile.GameplayModeIdentifierString = defaultItemForSale.GameplayModeIdentifierString;
                    itemProfile.Amount = Math.Min(itemProfile.Amount, GetDefaultItemStock(itemProfile.WeenieClassId, defaultItemForSale.GameplayMode, defaultItemForSale.GameplayModeExtraIdentifier)); // Cap amount to what we have available at the moment.

                    defaultItemProfiles.Add(itemProfile);
                }
                // check unique items
                else if (UniqueItemsForSale.TryGetValue(itemGuid, out var uniqueItemForSale))
                {
                    uniqueItems.Add(uniqueItemForSale);
                }
            }

            // ensure player has enough free inventory slots / container slots / available burden to receive items
            var itemsToReceive = new ItemsToReceive(player);

            foreach (var defaultItemProfile in defaultItemProfiles)
            {
                itemsToReceive.Add(defaultItemProfile.WeenieClassId, defaultItemProfile.Amount);

                if (itemsToReceive.PlayerExceedsLimits)
                    break;
            }

            if (!itemsToReceive.PlayerExceedsLimits)
            {
                foreach (var uniqueItem in uniqueItems)
                {
                    itemsToReceive.Add(uniqueItem.WeenieClassId, uniqueItem.StackSize ?? 1);

                    if (itemsToReceive.PlayerExceedsLimits)
                        break;
                }
            }

            if (itemsToReceive.PlayerExceedsLimits)
            {
                if (itemsToReceive.PlayerExceedsAvailableBurden)
                    player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, "You are too encumbered to buy that!"));
                else if (itemsToReceive.PlayerOutOfInventorySlots)
                    player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, "You do not have enough pack space to buy that!"));
                else if (itemsToReceive.PlayerOutOfContainerSlots)
                    player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, "You do not have enough container slots to buy that!"));

                return false;
            }

            // ideally the creation of the wo's would be delayed even further,
            // and all validations would be performed on weenies beforehand
            // this would require:
            // - a forEach helper function to iterate through both defaultItemProfiles (ItemProfiles) and uniqueItems (WorldObjects),
            //   so that 2 foreach iterators don't have to be written each time
            // - weenie to have more functions that mimic the functionality of WorldObject

            // create world objects for default items
            var defaultItems = new List<WorldObject>();

            foreach (var defaultItemProfile in defaultItemProfiles)
                defaultItems.AddRange(ItemProfileToWorldObjects(defaultItemProfile));

            var purchaseItems = defaultItems.Concat(uniqueItems).ToList();

            if (IsBusy && purchaseItems.Any(i => i.GetProperty(PropertyBool.VendorService) == true))
            {
                player.SendWeenieErrorWithString(WeenieErrorWithString._IsTooBusyToAcceptGifts, Name);
                CleanupCreatedItems(defaultItems);
                return false;
            }

            // check uniques
            if (!player.CheckUniques(purchaseItems, this))
            {
                CleanupCreatedItems(defaultItems);
                return false;
            }

            // calculate price
            long totalPrice = 0;
            long totalPriceAfterHaggling = 0;

            List<(CreatureSkill Skill, uint Difficulty)> haggleSuccesses = null;
            foreach (var item in purchaseItems)
            {
                var cost = GetSellCost(item);

                totalPrice += cost;

                if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && AlternateCurrency == null)
                {
                    CreatureSkill appraisalSkill = player.GetCreatureSkill(Skill.Appraise);
                    if (appraisalSkill.AdvancementClass >= SkillAdvancementClass.Trained)
                    {
                        if (item.ItemType != ItemType.PromissoryNote)
                        {
                            var unitCost = cost / (uint)(item.StackSize ?? 1);
                            var (diff1, diff2, diff3) = MagnifyingGlass.GetBuyHaggleDifficulties(unitCost);
                            var chance1 = SkillCheck.GetSkillChance(appraisalSkill.Current, diff1);
                            var chance2 = SkillCheck.GetSkillChance(appraisalSkill.Current, diff2);
                            var chance3 = SkillCheck.GetSkillChance(appraisalSkill.Current, diff3);
                            var roll = ThreadSafeRandom.Next(0.0f, 1.0f);

                            if (chance3 > roll)
                            {
                                haggleSuccesses ??= new List<(CreatureSkill, uint)>();
                                haggleSuccesses.Add((appraisalSkill, diff3));

                                totalPriceAfterHaggling += (uint)Math.Max(Math.Ceiling(cost * 0.85f), 1);
                            }
                            else if (chance2 > roll)
                            {
                                haggleSuccesses ??= new List<(CreatureSkill, uint)>();
                                haggleSuccesses.Add((appraisalSkill, diff2));

                                totalPriceAfterHaggling += (uint)Math.Max(Math.Ceiling(cost * 0.90f), 1);
                            }
                            else if (chance1 > roll)
                            {
                                haggleSuccesses ??= new List<(CreatureSkill, uint)>();
                                haggleSuccesses.Add((appraisalSkill, diff1));

                                totalPriceAfterHaggling += (uint)Math.Max(Math.Ceiling(cost * 0.95f), 1);
                            }
                            else
                                totalPriceAfterHaggling += cost;
                        }
                        else
                            totalPriceAfterHaggling += cost;
                    }
                    else
                        totalPriceAfterHaggling += cost;
                }
                else
                    totalPriceAfterHaggling += cost;
            }

            if (totalPrice > uint.MaxValue)
            {
                CleanupCreatedItems(defaultItems);
                return false;
            }

            var haggleDiscount = totalPriceAfterHaggling != totalPrice ? totalPrice - totalPriceAfterHaggling : 0;
            if (haggleDiscount > 0)
                totalPrice = totalPriceAfterHaggling;

            // verify player has enough currency
            if (AlternateCurrency == null)
            {
                if (player.CoinValue < totalPrice)
                {
                    CleanupCreatedItems(defaultItems);
                    return false;
                }
            }
            else
            {
                var playerAltCurrency = player.GetNumInventoryItemsOfWCID(AlternateCurrency.Value, true);

                if (playerAltCurrency < totalPrice)
                {
                    CleanupCreatedItems(defaultItems);
                    return false;
                }
            }

            // everything is verified at this point
            if (haggleSuccesses != null)
            {
                foreach (var (skill, diff) in haggleSuccesses)
                    Proficiency.OnSuccessUse(player, skill, diff);
            }

            if (haggleDiscount > 0)
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Your appraisal skill allows you to haggle for a discount of {haggleDiscount:N0} Pyreals!", ChatMessageType.Broadcast));

            // send transaction to player for further processing
            player.FinalizeBuyTransaction(this, defaultItems, uniqueItems, (uint)totalPrice);

            return true;
        }

        public uint GetSellCost(WorldObject item) => GetSellCost(item.Value, item.ItemType);

        public uint GetSellCost(Weenie item) => GetSellCost(item.GetValue(), item.GetItemType());

        private uint GetSellCost(int? value, ItemType? itemType)
        {
            var sellRate = SellPrice ?? 1.0;
            if (itemType == ItemType.PromissoryNote)
                sellRate = 1.15;

            var cost = Math.Max(1, (uint)Math.Ceiling(((float)sellRate * (value ?? 0)) - 0.1));
            return cost;
        }

        public int GetBuyCost(WorldObject item) => GetBuyCost(item.Value, item.ItemType);

        public int GetBuyCost(Weenie item) => GetBuyCost(item.GetValue(), item.GetItemType());

        private int GetBuyCost(int? value, ItemType? itemType)
        {
            var buyRate = BuyPrice ?? 1;
            if (itemType == ItemType.PromissoryNote)
                buyRate = 1.0;

            var cost = Math.Max(1, (int)Math.Floor(((float)buyRate * (value ?? 0)) + 0.1));
            return cost;
        }

        public int CalculatePayoutCoinAmount(Dictionary<uint, WorldObject> items, Player player, bool performAppraisal)
        {
            var payout = 0;

            foreach (WorldObject item in items.Values)
            {
                if (performAppraisal && Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    MagnifyingGlass.PerformAppraisal(player, item, true);
                payout += GetBuyCost(item);
            }

            return payout;
        }

        /// <summary>
        /// This will either add the item to the vendors temporary sellables, or destroy it.<para />
        /// In both cases, the item will be removed from the database.<para />
        /// The item should already have been removed from the players inventory
        /// </summary>
        public void ProcessItemsForPurchase(Player player, Dictionary<uint, WorldObject> items)
        {
            // one queued task for all the deletes, so a large sale doesn't fill the serialized database queue
            var biotaIdsToRemove = new List<uint>();

            foreach (var item in items.Values)
            {
                var resellItem = true;

                // don't resell DestroyOnSell
                if (item.GetProperty(PropertyBool.DestroyOnSell) ?? false)
                    resellItem = false;

                // don't resell Attuned items that can be sold
                if (item.Attuned == AttunedStatus.Attuned)
                    resellItem = false;

                if (item.ItemType == ItemType.MissileWeapon && item.Workmanship.HasValue)
                {
                    if(item.StackSize > 1)
                        item.SetStackSize(1); // Remove ammo from thrown weapon stacks.
                }
                else if ((item.MaxStackSize != null && Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM) || item.MaxStructure != null) // don't resell stackables?
                    resellItem = false;

                if (resellItem)
                {
                    if (item.WeenieType == WeenieType.Food && item.MaxStackSize != null && Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        item.SoldTimestamp = Time.GetUnixTime();
                        if (item.BiotaOriginatedFromOrHasBeenSavedToDatabase())
                            biotaIdsToRemove.Add(item.Biota.Id);
                        item.RemoveBiotaFromDatabase(false);
                        AddDefaultItem(item); // Sold food and potions are incorporated into the vendor's base stockpile.
                    }
                    else
                    {
                        item.ContainerId = Guid.Full;

                        if (!UniqueItemsForSale.TryAdd(item.Guid, item))
                        {
                            var sellItems = string.Join(", ", items.Values.Select(i => $"{i.Name} ({i.Guid})"));
                            log.LogError($"[VENDOR] {Name}.ProcessItemsForPurchase({player.Name}): duplicate item found, sell list: {sellItems}");
                        }

                        item.SoldTimestamp = Time.GetUnixTime();

                        // verify no gap: even though the guid is technically free in the database at this point,
                        // is it still marked as consumed in guid manager, and not marked as freed here?
                        // if player repurchases item sometime later, we must ensure the guid is still marked as consumed for re-add

                        // remove object from shard db, but keep a reference to it in memory
                        // for DestroyOnSell items, these will effectively be destroyed immediately
                        // for other items, if a player re-purchases, it will be added to the shard db again
                        if (item.BiotaOriginatedFromOrHasBeenSavedToDatabase())
                            biotaIdsToRemove.Add(item.Biota.Id);
                        item.RemoveBiotaFromDatabase(false);
                    }
                }
                else
                    item.Destroy();

                NumItemsBought++;
            }

            if (biotaIdsToRemove.Count > 0)
                DatabaseManager.Shard.RemoveBiotasInParallel(biotaIdsToRemove, null, null);

            ApproachVendor(player, VendorType.Sell);
        }

        public void ApplyService(WorldObject item, Player target)
        {
            // verify -- players purchasing multiple services in 1 transaction, and IsBusy state?
            var spell = new Spell(item.SpellDID ?? 0);

            if (spell.NotFound)
                return;

            IsBusy = true;

            var preCastTime = PreCastMotion(target);

            var castChain = new ActionChain();
            castChain.AddDelaySeconds(preCastTime);
            castChain.AddAction(this, () =>
            {
                TryCastSpell(spell, target, this);
                PostCastMotion();
            });

            var postCastTime = GetPostCastTime(spell);

            castChain.AddDelaySeconds(postCastTime);
            castChain.AddAction(this, () => IsBusy = false);

            castChain.EnqueueChain();

            NumServicesSold++;
        }

        private int ShopRandomItemStockAmount = 0;
        private float ShopQualityMod = 0.0f;
        private bool RandomItemGenerationInitialized = false;
        private bool IsStarterOutpostVendor = false;
        private bool IsWildernessVendor = false;

        private bool sellsRandomArmor;
        private bool sellsRandomMeleeWeapons;
        private bool sellsRandomMissileWeapons;
        private bool sellsRandomCasters;
        private bool sellsRandomClothing;
        private bool sellsRandomJewelry;
        private bool sellsRandomGems;
        private bool sellsRandomScrolls;
        private bool sellsSalvage;
        private bool sellsSpecialItems;

        private TreasureHeritageGroup ShopHeritage;

        private void SetupRandomItemShop()
        {
            RandomItemGenerationInitialized = true;

            if (!Tier.HasValue)
            {
                string townName = GetProperty(PropertyString.TownName);
                switch (townName)
                {
                    case "South Holtburg Outpost":
                    case "West Holtburg Outpost":
                    case "East Lytelthorpe Outpost":
                    case "West Lytelthorpe Outpost":
                    case "East Rithwic Outpost":
                    case "South Rithwic Outpost":
                    case "East Nanto Outpost":
                    case "North Nanto Outpost":
                    case "Southeast Shoushi Outpost":
                    case "West Shoushi Outpost":
                    case "North Yanshi Outpost":
                    case "South Yanshi Outpost":
                    case "North Al-Arqas Outpost":
                    case "West Al-Arqas Outpost":
                    case "East Samsur Outpost":
                    case "Northwest Samsur Outpost":
                    case "East Yaraq Outpost":
                    case "North Yaraq Outpost":
                        Tier = 1;
                        ShopQualityMod = -0.5f;
                        IsStarterOutpostVendor = true;
                        break;
                    case "Al-Arqas":
                    case "Bluespire":
                    case "Greenspire":
                    case "Holtburg":
                    case "Lytelthorpe":
                    case "Martine's Retreat":
                    case "Nanto":
                    case "Redspire":
                    case "Rithwic":
                    case "Samsur":
                    case "Shoushi":
                    case "Tufa":
                    case "Underground City":
                    case "Xarabydun":
                    case "Yanshi":
                    case "Yaraq":
                    // The following 3 outposts are not starter outposts
                    case "East Glenden Wood Outpost":
                    case "West Glenden Wood Outpost":
                    case "Southwest Yanshi Outpost":
                        Tier = 1;
                        ShopQualityMod = 0.0f;
                        break;
                    case "Al-Jalima":
                    case "Ahurenga":
                    case "Arwic":
                    case "Baishi":
                    case "Cragstone":
                    case "Eastham":
                    case "Glenden Wood":
                    case "Hebian-to":
                    case "Khayyaban":
                    case "Kryst":
                    case "Lin":
                    case "Mayoi":
                    case "Oolutanga's Refuge":
                    case "Sawato":
                    case "Tou-Tou":
                    case "Uziz":
                    case "Zaikhal":
                        Tier = 2;
                        ShopQualityMod = 0.0f;
                        break;
                    case "Bandit Castle":
                    case "Crater Lake":
                    case "Dryreach":
                    case "Danby's Outpost":
                    case "Kara":
                    case "Linvak Tukal":
                    case "MacNiall's Freehold":
                    case "Neydisa Castle":
                    case "Plateau":
                    case "Qalaba'r":
                    case "Timaru":
                        Tier = 3;
                        ShopQualityMod = 0.0f;
                        break;
                    case "Candeth Keep":
                    case "Fort Tethana":
                    case "Ayan Baqur":
                    case "Wai Jhou":
                    case "Stonehold":
                        Tier = 4;
                        ShopQualityMod = 0.0f;
                        break;
                    default:
                        IsWildernessVendor = true;
                        break;
                }
            }

            if (!Tier.HasValue) // We're not in a town and no defined shop tier! See what's around us.
            {
                float maxDistance;
                if (InDungeon)
                    maxDistance = 50;
                else
                    maxDistance = 500;
                Tier = Math.Max(GetHighestTierAroundObject(maxDistance), 1); // Fallback to tier 1 if there's nothing around us.
            }

            if (IsStarterOutpostVendor)
                MerchandiseItemTypes &= ~(int)ItemType.Misc;

            sellsRandomArmor = ((ItemType)MerchandiseItemTypes & ItemType.Armor) == ItemType.Armor;
            sellsRandomMeleeWeapons = ((ItemType)MerchandiseItemTypes & ItemType.MeleeWeapon) == ItemType.MeleeWeapon;
            sellsRandomMissileWeapons = ((ItemType)MerchandiseItemTypes & ItemType.MissileWeapon) == ItemType.MissileWeapon;
            sellsRandomCasters = ((ItemType)MerchandiseItemTypes & ItemType.Caster) == ItemType.Caster;
            sellsSalvage = VendorSellsSalvage;
            sellsSpecialItems = VendorSellsSpecialItems;

            if (!IsStarterOutpostVendor)
            {
                sellsRandomClothing = ((ItemType)MerchandiseItemTypes & ItemType.Clothing) == ItemType.Clothing;
                sellsRandomJewelry = ((ItemType)MerchandiseItemTypes & ItemType.Jewelry) == ItemType.Jewelry;
                sellsRandomGems = ((ItemType)MerchandiseItemTypes & ItemType.Gem) == ItemType.Gem;
                sellsRandomScrolls = ((ItemType)MerchandiseItemTypes & ItemType.Writable) == ItemType.Writable && sellsRandomCasters; // Check if we also sell casters to prevent scribes from carrying scrolls
            }

            int categoriesSold = 0;
            if (sellsRandomArmor)
                categoriesSold += 2; // Armor counts as 2 to account for the huge variety.
            if (sellsRandomMeleeWeapons)
                categoriesSold++;
            if (sellsRandomMissileWeapons)
                categoriesSold++;
            if (sellsRandomCasters)
                categoriesSold++;
            if (sellsRandomClothing)
                categoriesSold++;
            if (sellsRandomJewelry)
                categoriesSold++;
            if (sellsRandomGems)
                categoriesSold++;
            if (sellsRandomScrolls)
                categoriesSold++;
            if (sellsSalvage)
                categoriesSold++;
            if (sellsSpecialItems)
                categoriesSold++;

            if (VendorStockMaxAmount == 0)
                ShopRandomItemStockAmount = categoriesSold * ThreadSafeRandom.Next(5, 10);
            else
                ShopRandomItemStockAmount = categoriesSold * VendorStockMaxAmount;

            ShopHeritage = (TreasureHeritageGroup)(Heritage ?? 0);

            if (ShopHeritage > TreasureHeritageGroup.Sho)
                ShopHeritage = TreasureHeritageGroup.Invalid;

            // Let's overwrite the database values for MerchandiseMaxValue depending on our tier.
            if (IsStarterOutpostVendor)
                MerchandiseMaxValue = 1000;
            else
            {
                var extraValueMod = Tier % 1;
                switch (Math.Floor(Tier ?? 1))
                {
                    case <= 1:
                        MerchandiseMaxValue = 3000 + (int)(extraValueMod * 9000);
                        break;
                    case 2:
                        MerchandiseMaxValue = 12000 + (int)(extraValueMod * 6000);
                        break;
                    case 3:
                        MerchandiseMaxValue = 18000 + (int)(extraValueMod * 12000);
                        break;
                    case 4:
                        MerchandiseMaxValue = 30000 + (int)(extraValueMod * 10000);
                        break;
                    case 5:
                        MerchandiseMaxValue = 40000 + (int)(extraValueMod * 10000);
                        break;
                    default:
                        MerchandiseMaxValue = 50000;
                        break;
                }
            }
        }

        bool IsSetupForFireSale = false;
        private void RestockRandomItems()
        {
            if (!RandomItemGenerationInitialized)
                SetupRandomItemShop();

            if ((Tier ?? 0) == 0)
                return;

            double interval;
            bool isFireSale = EventManager.FireSaleTownName != "" && EventManager.FireSaleTownName == GetProperty(PropertyString.TownName);
            if (isFireSale && !IsSetupForFireSale)
            {
                IsSetupForFireSale = true;
                interval = 0;
            }
            else
            {
                if (!isFireSale && IsSetupForFireSale)
                    IsSetupForFireSale = false;
                interval = VendorRestockInterval != 0 ? VendorRestockInterval : PropertyManager.GetDouble("vendor_unique_rot_time", 300).Item;

                if (isFireSale)
                    interval /= 6;
            }

            if ((DateTime.UtcNow - LastRestockTime).TotalSeconds < interval)
                return;
            LastRestockTime = DateTime.UtcNow;

            RotUniques(isFireSale);

            // Decay our recent income and outflow so prices can change accordingly.
            var currentTime = Time.GetUnixTime();
            var minutesSinceLastDecay = (currentTime - VendorIncomeDecayTimestamp) / 60;
            if (minutesSinceLastDecay > 0)
            {
                var decayAmount = Math.Abs(ThreadSafeRandom.Next(VendorHappyMean ?? 125, (VendorHappyMean ?? 125) + (VendorHappyVariance ?? 125)) * minutesSinceLastDecay / 100);
                RecentMoneyOutflow = (int)Math.Max(RecentMoneyOutflow - decayAmount, 0);
                RecentMoneyIncome = (int)Math.Max(RecentMoneyIncome - decayAmount, 0);
                VendorIncomeDecayTimestamp = currentTime;
            }

            UpdateHappyVendor();

            int randomItemStockAmount;
            if (isFireSale)
                randomItemStockAmount = ShopRandomItemStockAmount * EventManager.FireSaleItemStockAmountMultiplier;
            else
                randomItemStockAmount = ShopRandomItemStockAmount;

            if (UniqueItemsForSale.Count >= randomItemStockAmount)
                return;

            int itemsToGenerate = randomItemStockAmount - UniqueItemsForSale.Count;

            if (itemsToGenerate <= 0)
                return;

            int added = 0;
            while(added < itemsToGenerate)
            {
                if (!sellsRandomMeleeWeapons && !sellsRandomMissileWeapons && !sellsRandomCasters && sellsRandomArmor && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Armor, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                }
                if (sellsRandomMeleeWeapons && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Weapon, TreasureArmorType.Undef, TreasureWeaponType.MeleeWeapon, isFireSale);
                    added++;
                    if (sellsRandomArmor && added < itemsToGenerate)
                    {
                        AddRandomItem(TreasureItemType.Armor, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                        added++;
                    }
                }
                if (sellsRandomMissileWeapons && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Weapon, TreasureArmorType.Undef, TreasureWeaponType.MissileWeapon, isFireSale);
                    added++;
                    if (sellsRandomArmor && added < itemsToGenerate)
                    {
                        AddRandomItem(TreasureItemType.Armor, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                        added++;
                    }
                }
                if (sellsRandomCasters && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Caster, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                    if (sellsRandomArmor && added < itemsToGenerate)
                    {
                        AddRandomItem(TreasureItemType.Armor, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                        added++;
                    }
                }
                if (sellsRandomClothing && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Clothing, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                    if (added < itemsToGenerate)
                    {
                        AddRandomItem(TreasureItemType.Armor, TreasureArmorType.Cloth, TreasureWeaponType.Undef, isFireSale);
                        added++;
                    }
                }
                if (sellsRandomJewelry && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Jewelry, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                }
                if (sellsRandomGems && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Gem, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                }
                if (sellsRandomScrolls && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Scroll, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                }
                if (sellsSalvage && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.Salvage, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                }
                if (sellsSpecialItems && added < itemsToGenerate)
                {
                    AddRandomItem(TreasureItemType.SpecialItem, TreasureArmorType.Undef, TreasureWeaponType.Undef, isFireSale);
                    added++;
                }
            }
            
            UniqueItemsForSale = new Dictionary<ObjectGuid, WorldObject>(UniqueItemsForSale.OrderBy(key => key.Value, VendorItemComparer));
        }
        public void BroadcastStock(bool world = false)
        {
            RestockRandomItems();

            if (UniqueItemsForSale.Count == 0)
                return;

            var message = GetProperty(PropertyString.VendorBroadcastPrepend) ?? "";
            if (message.Length == 0)
                message = $"{Name} is now selling";

            var itemsForSale = new List<WorldObject>();
            var seenUnmutatedWcids = new HashSet<uint>();

            // Concatenate non mutated entries.
            foreach(var itemEntry in UniqueItemsForSale)
            {
                var item = itemEntry.Value;
                if (item.Workmanship.HasValue || seenUnmutatedWcids.Add(item.WeenieClassId))
                    itemsForSale.Add(item);
            }

            for (int i = 0; i < itemsForSale.Count; i++)
            {
                var item = itemsForSale[i];
                int value;
                if (item.MaxStackSize > 1)
                    value = item.StackUnitValue ?? 0;
                else
                    value = item.Value ?? 0;

                if (i == 0)
                    message = $"{message} {item.NameWithMaterial}{(item.ItemType == ItemType.TinkeringMaterial ? $" (Workmanship {(item.Workmanship ?? 0):#.00})" : "")} for {(int)Math.Round(value * SellPrice ?? 0):N0} Pyreals";
                else if (i == itemsForSale.Count - 1)
                    message = $"{message} and {item.NameWithMaterial}{(item.ItemType == ItemType.TinkeringMaterial ? $" (Workmanship {(item.Workmanship ?? 0):#.00})" : "")} for {(int)Math.Round(value * SellPrice ?? 0):N0} Pyreals";
                else
                    message = $"{message}, {item.NameWithMaterial}{(item.ItemType == ItemType.TinkeringMaterial ? $" (Workmanship {(item.Workmanship ?? 0):#.00})" : "")} for {(int)Math.Round(value * SellPrice ?? 0):N0} Pyreals";
            }
            var append = GetProperty(PropertyString.VendorBroadcastAppend) ?? "";
            if(append.Length > 0)
                message += append;
            else
                message += ".";

            if (world)
            {
                PlayerManager.BroadcastToAll(new GameMessageSystemChat(message, ChatMessageType.WorldBroadcast));
                PlayerManager.LogBroadcastChat(Channel.AllBroadcast, this, message);
            }
            else
            {
                EnqueueBroadcast(new GameMessageSystemChat(message, ChatMessageType.Broadcast));
            }
        }

        private void AddRandomItem(TreasureItemType treasureItemType, TreasureArmorType armorType = TreasureArmorType.Undef, TreasureWeaponType weaponType = TreasureWeaponType.Undef, bool isFireSaleItem = false)
        {
            var shopQualityMod = ShopQualityMod;
            var allowSpecialProperties = false;

            if (isFireSaleItem)
            {
                shopQualityMod = Math.Max(ShopQualityMod, 0.4f);
                allowSpecialProperties = true;
            }

            var itemTier = RollTier(Tier ?? 1);
            var item = LootGenerationFactory.CreateRandomLootObjects(itemTier, shopQualityMod, (DealMagicalItems ?? false) ? TreasureItemCategory.MagicItem : TreasureItemCategory.Item, treasureItemType, armorType, weaponType, ShopHeritage, allowSpecialProperties);
            if (item == null)
                return;

            item.IsFireSaleItem = isFireSaleItem;
            item.IsVendorGeneratedItem = true;

            if (!isFireSaleItem && !IsWildernessVendor)
            {
                if (item.HasSpells)
                    item.BlockSpellExtraction = true;
            }

            var amount = item.StackSize ?? 1;
            if (amount > 1)
            {
                if (item.ItemType == ItemType.MissileWeapon && item.Workmanship.HasValue)
                    item.SetStackSize(1); // Remove ammo from thrown weapon stacks.

                if (VendorSellsSpecialItems) // Special item vendors will split stackable uniques.
                {
                    for (int i = 0; i < amount; i++)
                    {
                        var newItem = WorldObjectFactory.CreateNewWorldObject(item.WeenieClassId);
                        newItem.ContainerId = Guid.Full;

                        UniqueItemsForSale.Add(newItem.Guid, newItem);

                        newItem.SoldTimestamp = Time.GetUnixTime();
                        newItem.IsFireSaleItem = isFireSaleItem;
                        newItem.RemoveBiotaFromDatabase();
                    }
                    item.Destroy();

                    return;
                }
            }

            item.ContainerId = Guid.Full;

            UniqueItemsForSale.Add(item.Guid, item);

            item.SoldTimestamp = Time.GetUnixTime();

            item.RemoveBiotaFromDatabase();
        }

        /// <summary>
        /// Unique items in the vendor's inventory sold to the vendor by players
        /// expire after vendor_unique_rot_time seconds
        /// </summary>
        private void RotUniques(bool isFireSale)
        {
            List<WorldObject> itemsToRemove = null;

            foreach (var uniqueItem in UniqueItemsForSale.Values)
            {
                var soldTime = uniqueItem.SoldTimestamp;

                if (soldTime == null)
                {
                    log.LogWarning("[VENDOR] Vendor {Name} has unique item {UniqueItemName} ({Guid}) without a SoldTimestamp -- this shouldn't happen", Name, uniqueItem.Name, uniqueItem.Guid);
                    continue;   // keep in list?
                }

                var rotTime = Time.GetDateTimeFromTimestamp(soldTime.Value);

                if (VendorStockTimeToRot != 0)
                    rotTime = rotTime.AddSeconds(VendorStockTimeToRot);
                else
                {
                    var time = PropertyManager.GetDouble("vendor_unique_rot_time", 300).Item;
                    if (uniqueItem.IsFireSaleItem)
                        time /= 6;
                    
                    rotTime = rotTime.AddSeconds(time);
                }

                if (DateTime.UtcNow >= rotTime)
                {
                    if (itemsToRemove == null)
                        itemsToRemove = new List<WorldObject>();

                    itemsToRemove.Add(uniqueItem);
                }
                else if(!isFireSale && uniqueItem.IsFireSaleItem)
                {
                    if (itemsToRemove == null)
                        itemsToRemove = new List<WorldObject>();

                    itemsToRemove.Add(uniqueItem);
                }
            }
            if (itemsToRemove != null)
            {
                foreach (var itemToRemove in itemsToRemove)
                {
                    log.LogDebug("[VENDOR] Vendor {Name} has discontinued sale of {ItemToRemoveName} and removed it from its UniqueItemsForSale list.", Name, itemToRemove.Name);
                    UniqueItemsForSale.Remove(itemToRemove.Guid);

                    itemToRemove.Destroy();     // even though it has already been removed from the db at this point, we want to mark as freed in guid manager now
                }
            }
        }

        private static void CleanupCreatedItems(List<WorldObject> createdItems)
        {
            foreach (var createdItem in createdItems)
                createdItem.Destroy();
        }

        public bool OpenForBusiness
        {
            get => GetProperty(PropertyBool.OpenForBusiness) ?? true;
            set { if (value) RemoveProperty(PropertyBool.OpenForBusiness); else SetProperty(PropertyBool.OpenForBusiness, value); }
        }

        //public int? MerchandiseItemTypes
        //{
        //    get => GetProperty(PropertyInt.MerchandiseItemTypes);
        //    set { if (!value.HasValue) RemoveProperty(PropertyInt.MerchandiseItemTypes); else SetProperty(PropertyInt.MerchandiseItemTypes, value.Value); }
        //}

        public int? MerchandiseMinValue
        {
            get => GetProperty(PropertyInt.MerchandiseMinValue);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.MerchandiseMinValue); else SetProperty(PropertyInt.MerchandiseMinValue, value.Value); }
        }

        public int? MerchandiseMaxValue
        {
            get => GetProperty(PropertyInt.MerchandiseMaxValue);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.MerchandiseMaxValue); else SetProperty(PropertyInt.MerchandiseMaxValue, value.Value); }
        }

        public double? BuyPrice
        {
            get { return BuyPriceBase != null ? BuyPriceBase + BuyPriceMod : null; }
        }

        public double? SellPrice
        {
            get
            {
                var ourSellPrice = SellPriceBase != null ? SellPriceBase + SellPriceMod : null;
                if (EventManager.FireSaleTownName != "" && EventManager.FireSaleTownName == GetProperty(PropertyString.TownName))
                    return EventManager.FireSaleSellPrice < ourSellPrice ? EventManager.FireSaleSellPrice : ourSellPrice;
                return ourSellPrice;
            }
        }

        public double? BuyPriceBase
        {
            get => GetProperty(PropertyFloat.BuyPrice);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.BuyPrice); else SetProperty(PropertyFloat.BuyPrice, value.Value); }
        }

        public double? SellPriceBase
        {
            get => GetProperty(PropertyFloat.SellPrice);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.SellPrice); else SetProperty(PropertyFloat.SellPrice, value.Value); }
        }

        public bool? DealMagicalItems
        {
            get => GetProperty(PropertyBool.DealMagicalItems);
            set { if (!value.HasValue) RemoveProperty(PropertyBool.DealMagicalItems); else SetProperty(PropertyBool.DealMagicalItems, value.Value); }
        }

        public bool? VendorService
        {
            get => GetProperty(PropertyBool.VendorService);
            set { if (!value.HasValue) RemoveProperty(PropertyBool.VendorService); else SetProperty(PropertyBool.VendorService, value.Value); }
        }

        public int? VendorHappyMean
        {
            get => GetProperty(PropertyInt.VendorHappyMean);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.VendorHappyMean); else SetProperty(PropertyInt.VendorHappyMean, value.Value); }
        }

        public int? VendorHappyVariance
        {
            get => GetProperty(PropertyInt.VendorHappyVariance);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.VendorHappyVariance); else SetProperty(PropertyInt.VendorHappyVariance, value.Value); }
        }

        public int? VendorHappyMaxItems
        {
            get => GetProperty(PropertyInt.VendorHappyMaxItems);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.VendorHappyMaxItems); else SetProperty(PropertyInt.VendorHappyMaxItems, value.Value); }
        }

        public int NumItemsSold
        {
            get => GetProperty(PropertyInt.NumItemsSold) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.NumItemsSold); else SetProperty(PropertyInt.NumItemsSold, value); }
        }

        public int NumItemsBought
        {
            get => GetProperty(PropertyInt.NumItemsBought) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.NumItemsBought); else SetProperty(PropertyInt.NumItemsBought, value); }
        }

        public int NumServicesSold
        {
            get => GetProperty(PropertyInt.NumServicesSold) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.NumServicesSold); else SetProperty(PropertyInt.NumServicesSold, value); }
        }

        public int MoneyIncome
        {
            get => GetProperty(PropertyInt.MoneyIncome) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.MoneyIncome); else SetProperty(PropertyInt.MoneyIncome, value); }
        }

        public int MoneyOutflow
        {
            get => GetProperty(PropertyInt.MoneyOutflow) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.MoneyOutflow); else SetProperty(PropertyInt.MoneyOutflow, value); }
        }

        public int RecentMoneyIncome
        {
            get => GetProperty(PropertyInt.RecentMoneyIncome) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.RecentMoneyIncome); else SetProperty(PropertyInt.RecentMoneyIncome, value); }
        }

        public int RecentMoneyOutflow
        {
            get => GetProperty(PropertyInt.RecentMoneyOutflow) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.RecentMoneyOutflow); else SetProperty(PropertyInt.RecentMoneyOutflow, value); }
        }

        public bool VendorSellsSalvage
        {
            get => GetProperty(PropertyBool.VendorSellsSalvage) ?? false;
            set { if (value == false) RemoveProperty(PropertyBool.VendorSellsSalvage); else SetProperty(PropertyBool.VendorSellsSalvage, value); }
        }

        public bool VendorSellsSpecialItems
        {
            get => GetProperty(PropertyBool.VendorSellsSpecialItems) ?? false;
            set { if (value == false) RemoveProperty(PropertyBool.VendorSellsSpecialItems); else SetProperty(PropertyBool.VendorSellsSpecialItems, value); }
        }

        public bool VendorPKOnly
        {
            get => GetProperty(PropertyBool.VendorPKOnly) ?? false;
            set { if (value == false) RemoveProperty(PropertyBool.VendorPKOnly); else SetProperty(PropertyBool.VendorPKOnly, value); }
        }

        protected double VendorRestockInterval
        {
            get => GetProperty(PropertyFloat.VendorRestockInterval) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyFloat.VendorRestockInterval); else SetProperty(PropertyFloat.VendorRestockInterval, value); }
        }

        protected double VendorStockTimeToRot
        {
            get => GetProperty(PropertyFloat.VendorStockTimeToRot) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyFloat.VendorStockTimeToRot); else SetProperty(PropertyFloat.VendorStockTimeToRot, value); }
        }

        protected int VendorStockMaxAmount
        {
            get => GetProperty(PropertyInt.VendorStockMaxAmount) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.VendorStockMaxAmount); else SetProperty(PropertyInt.VendorStockMaxAmount, value); }
        }

        public double VendorIncomeDecayTimestamp
        {
            get => GetProperty(PropertyFloat.VendorIncomeDecayTimestamp) ?? 0.0;
            set { if (value == 0.0) RemoveProperty(PropertyFloat.VendorIncomeDecayTimestamp); else SetProperty(PropertyFloat.VendorIncomeDecayTimestamp, value); }
        }

    }
}
