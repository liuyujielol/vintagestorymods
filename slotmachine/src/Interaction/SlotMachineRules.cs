using System;
using Vintagestory.API.Common;

namespace SlotMachine.Interaction
{
    /// <summary>
    /// Small, game-independent rules shared by the block entity and the development tests.
    /// </summary>
    public static class SlotMachineRules
    {
        public const string CoinDomain = "game";
        public const string CoinPath = "gear-rusty";

        /// <summary>
        /// The slot machine only accepts the base-game rusty gear. Checking the full
        /// domain+path prevents an unrelated mod item named "gear-rusty" from being used.
        /// </summary>
        public static bool IsAcceptedCoinCode(AssetLocation code)
        {
            return code != null &&
                   string.Equals(code.Domain, CoinDomain, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(code.Path, CoinPath, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAcceptedCoin(ItemStack stack)
        {
            return stack?.Collectible?.Code != null && IsAcceptedCoinCode(stack.Collectible.Code);
        }

        /// <summary>
        /// Classifies an item code as a meat exchange input (red meat or bushmeat,
        /// including all of their variant items). Everything else returns
        /// <see cref="ExchangeKind.None"/>.
        /// </summary>
        public static ExchangeKind ClassifyExchangeCode(AssetLocation code)
        {
            if (code == null) return ExchangeKind.None;
            return ExchangeRules.Classify(code.Domain, code.Path);
        }

        public static ExchangeKind ClassifyExchangeInput(ItemStack stack)
        {
            return stack?.Collectible?.Code == null
                ? ExchangeKind.None
                : ClassifyExchangeCode(stack.Collectible.Code);
        }

        /// <summary>
        /// A machine is busy while a spin is waiting for its reward, or while the
        /// post-spin cooldown has not elapsed yet.
        /// </summary>
        public static bool IsBusy(bool spinInProgress, long nowMs, long nextSpinAllowedMs)
        {
            return spinInProgress || nowMs < nextSpinAllowedMs;
        }
    }
}
