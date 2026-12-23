using System;

namespace SlotMachine.Interaction
{
    /// <summary>
    /// The items the slot machine converts into rusty gears.
    /// <see cref="None"/> means the item is not accepted for exchange.
    /// </summary>
    public enum ExchangeKind
    {
        None = 0,
        Redmeat = 1,
        Bushmeat = 2
    }

    /// <summary>
    /// Game-independent exchange rules shared by the server code and the offline tests.
    ///
    /// Only full base-game codes are accepted:
    ///   game:redmeat and game:redmeat-{raw,cooked,vintage,cured} -&gt; 10 rusty gears
    ///   game:bushmeat and game:bushmeat-{raw,cooked,cured}        -&gt; 1 rusty gear
    ///
    /// The base-game meat items are variant items (redmeat-raw, redmeat-cooked, ...);
    /// every variant of a base item exchanges the same way. Items from other mods with a
    /// matching path, or any other item, are rejected.
    /// </summary>
    public static class ExchangeRules
    {
        public const string Domain = "game";
        public const string RedmeatPath = "redmeat";
        public const string BushmeatPath = "bushmeat";

        public const int DefaultRedmeatGears = 10;
        public const int DefaultBushmeatGears = 1;

        /// <summary>
        /// Classifies a full item code (domain and path) as an exchange input.
        /// Returns <see cref="ExchangeKind.None"/> for every item the machine must not accept.
        /// </summary>
        public static ExchangeKind Classify(string domain, string path)
        {
            if (!string.Equals(domain, Domain, StringComparison.OrdinalIgnoreCase)) return ExchangeKind.None;
            if (IsBaseOrVariant(path, RedmeatPath)) return ExchangeKind.Redmeat;
            if (IsBaseOrVariant(path, BushmeatPath)) return ExchangeKind.Bushmeat;
            return ExchangeKind.None;
        }

        /// <summary>
        /// Matches the item base path itself ("redmeat") or one of its variants
        /// ("redmeat-raw", "redmeat-cooked", ...). A bare trailing dash is not a variant.
        /// </summary>
        public static bool IsBaseOrVariant(string path, string basePath)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(basePath)) return false;
            if (string.Equals(path, basePath, StringComparison.OrdinalIgnoreCase)) return true;

            return path.Length > basePath.Length + 1 &&
                   path[basePath.Length] == '-' &&
                   path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Number of rusty gears paid for one exchange input. Returns 0 when the item is
        /// not exchangeable or the exchange was disabled with a configured value of 0.
        /// Negative configured values fall back to the default payout.
        /// </summary>
        public static int GetPayout(ExchangeKind kind, SlotMachineConfig config)
        {
            if (config == null) return 0;

            switch (kind)
            {
                case ExchangeKind.Redmeat:
                    return SanitizePayout(config.RedmeatGears, DefaultRedmeatGears);
                case ExchangeKind.Bushmeat:
                    return SanitizePayout(config.BushmeatGears, DefaultBushmeatGears);
                default:
                    return 0;
            }
        }

        /// <summary>
        /// 0 disables the exchange; negative or otherwise invalid values use the default.
        /// </summary>
        public static int SanitizePayout(int configured, int fallback)
        {
            if (configured < 0) return fallback;
            return configured;
        }
    }
}
