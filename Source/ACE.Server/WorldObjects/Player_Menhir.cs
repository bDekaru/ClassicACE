using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        // Menhir ring landblock -> tier
        private static readonly Dictionary<ushort, int> MenhirRingTiers = new Dictionary<ushort, int>()
        {
            { 0xA9B3, 1 }, { 0xC990, 1 }, { 0xB571, 1 }, { 0x866D, 1 },
            { 0x8193, 2 }, { 0x9854, 2 }, { 0x8689, 2 },
            { 0xAACC, 3 }, { 0xC8A3, 3 },
            { 0x9597, 4 }, { 0xC02D, 4 }, { 0x94D6, 4 },
            { 0x3346, 5 }, { 0x2545, 5 }, { 0xB128, 5 },
            { 0xBC11, 6 },
        };

        private static readonly int[] MenhirManaCaps = { 250, 600, 1200, 2500, 6000, 15000 };

        private const int MenhirTicksPerCap = 20;

        public static int GetMenhirStoneCap(int tier, double efficiency)
        {
            if (tier < 1 || tier > MenhirManaCaps.Length || efficiency <= 0)
                return 0;

            var stoneCap = efficiency switch
            {
                <= 0.15 => 150,
                <= 0.40 => 400,
                <= 0.90 => 1000,
                <= 1.60 => 2500,
                <= 2.50 => 6000,
                _ => 15000
            };

            return Math.Min(MenhirManaCaps[tier - 1], stoneCap);
        }

        public void RechargeAtMenhirRing(Hotspot manaField)
        {
            var movementData = CurrentMovementData;
            var forwardCommand = movementData.MovementType == MovementType.Invalid && movementData.Invalid != null ? movementData.Invalid.State.ForwardCommand : MotionCommand.Invalid;
            if (forwardCommand != MotionCommand.MeditateState)
                return;

            if (!MenhirRingTiers.TryGetValue(manaField.Location.LandblockId.Landblock, out var tier))
                return;

            var tierCap = MenhirManaCaps[tier - 1];
            var manaPerTick = (int)Math.Ceiling((double)tierCap / MenhirTicksPerCap);

            // main pack first, then each side pack, one stone at a time
            var sidePacks = Inventory.Values.OfType<Container>().OrderBy(i => i.PlacementPosition);
            var manaStones = Inventory.Values.OfType<ManaStone>().OrderBy(i => i.PlacementPosition)
                .Concat(sidePacks.SelectMany(i => i.Inventory.Values.OfType<ManaStone>().OrderBy(j => j.PlacementPosition)));

            foreach (var manaStone in manaStones)
            {
                // a ManaStone with a max mana is a single use Mana Charge
                if (manaStone.ItemMaxMana != null || manaStone.UnlimitedUse)
                    continue;

                var efficiency = manaStone.GetProperty(PropertyFloat.ItemEfficiency) ?? 0;
                var currentMana = manaStone.ItemCurMana ?? 0;
                var missingMana = GetMenhirStoneCap(tier, efficiency) - currentMana;
                if (missingMana <= 0)
                    continue;

                manaStone.ItemCurMana = currentMana + Math.Min(manaPerTick, missingMana);
                manaStone.SetUiEffect(this, ACE.Entity.Enum.UiEffects.Magical);

                var msg = missingMana <= manaPerTick ? $"The {manaStone.NameWithMaterial} has absorbed as much as it can from this ring." : "Your mana stones are absorbing mana.";
                Session.Network.EnqueueSend(new GameMessageSystemChat(msg, ChatMessageType.Magic));
                return;
            }
        }
    }
}
