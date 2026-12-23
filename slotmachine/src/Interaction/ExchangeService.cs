using System;
using SlotMachine.Items;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SlotMachine.Interaction
{
    /// <summary>
    /// Server-side meat exchange: one red meat or bushmeat is consumed from the player's
    /// active hotbar slot and the configured number of rusty gears is paid out. The
    /// exchange is independent of the spin cooldown and never starts a spin.
    /// </summary>
    public sealed class ExchangeService
    {
        private readonly ICoreServerAPI sapi;

        public ExchangeService(ICoreServerAPI sapi)
        {
            this.sapi = sapi ?? throw new ArgumentNullException(nameof(sapi));
        }

        /// <summary>
        /// Attempts to exchange one item from <paramref name="slot"/> for
        /// <paramref name="payout"/> rusty gears. Returns true only when an item was
        /// actually consumed and the payout was delivered (inventory or ground).
        /// The player may be null (offline delivery falls back to the machine's ground).
        /// </summary>
        public bool TryExchange(BlockPos machinePos, IPlayer player, ItemSlot slot, ExchangeKind kind, int payout)
        {
            if (kind == ExchangeKind.None || payout <= 0) return false;

            ItemStack held = slot?.Itemstack;
            if (held?.Collectible?.Code == null) return false;

            // Re-check the slot content right before consuming so a stale interaction can
            // never turn an unrelated item into gears.
            if (SlotMachineRules.ClassifyExchangeInput(held) != kind) return false;

            Item gear = sapi.World.GetItem(new AssetLocation(SlotMachineRules.CoinDomain, SlotMachineRules.CoinPath));
            if (gear == null)
            {
                sapi.Logger.Error("[slotmachine] cannot exchange: item game:" +
                                  SlotMachineRules.CoinPath + " is not available");
                Notify(player, "msg-exchange-error");
                return false;
            }

            // Only a successful TakeOut consumes the input; nothing is lost if the slot
            // was changed concurrently.
            ItemStack consumed = slot.TakeOut(1);
            if (consumed == null) return false;
            slot.MarkDirty();

            string inputName = consumed.GetName();
            ItemDeliveryResult delivery;
            try
            {
                delivery = ItemDelivery.GiveOrDrop(
                    sapi.World, machinePos, player, new ItemStack(gear, payout));
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[slotmachine] exchange payout failed: " + e);
                // Give the consumed item back rather than losing it when the payout fails.
                try
                {
                    ItemDelivery.GiveOrDrop(sapi.World, machinePos, player, consumed);
                }
                catch (Exception refundError)
                {
                    sapi.Logger.Error("[slotmachine] could not return the exchange input: " + refundError);
                }

                Notify(player, "msg-exchange-error");
                return false;
            }

            sapi.Logger.Notification("[slotmachine] exchanged " + consumed.Collectible.Code +
                                     " for " + payout + " gear-rusty (given " + delivery.Given +
                                     ", dropped " + delivery.Dropped + ")");
            Notify(player, "msg-exchange", inputName, payout);
            return true;
        }

        private static void Notify(IPlayer player, string messageKey, params object[] args)
        {
            SlotMachineModSystem.NotifyPlayer(player, messageKey, args);
        }
    }
}
