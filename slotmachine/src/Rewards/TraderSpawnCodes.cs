using System;

namespace SlotMachine.Rewards
{
    /// <summary>
    /// Resolves the concrete trader variant that is spawned for a trader reward
    /// entry. A trader code has the form
    /// <c>domain:trader-{male|female}-{type}-{cold|temperate|desert}</c>.
    /// The nine vanilla types are listed in <see cref="Types"/>; the gender is
    /// randomized and the climate variant follows the vanilla rule based on the
    /// temperature and rainfall at the spawn position.
    /// This type has no game API dependency so it can be covered by offline unit tests.
    /// </summary>
    public static class TraderSpawnCodes
    {
        public static readonly string[] Types =
        {
            "agriculture",
            "artisan",
            "buildmaterials",
            "clothing",
            "commodities",
            "furniture",
            "luxuries",
            "survivalgoods",
            "treasurehunter"
        };

        private static readonly string[] Genders = { "male", "female" };

        /// <summary>
        /// Vanilla climate variant selection (see ModSystemClimateSpecificTraderTypes):
        /// hot and dry is desert, below -4C is cold, everything else is temperate.
        /// </summary>
        public static string ClimateFor(float temperature, float rainfall)
        {
            if (temperature >= 15f && rainfall <= 0.4f) return "desert";
            if (temperature < -4f) return "cold";
            return "temperate";
        }

        /// <summary>
        /// True when <paramref name="code"/> is a valid vanilla-style trader variant code.
        /// </summary>
        public static bool IsTraderCode(string code)
        {
            return TryParse(code, out _, out _, out _);
        }

        /// <summary>
        /// Replaces the gender and climate parts of a trader code with a random gender
        /// and the climate matching the spawn position. Returns false and leaves
        /// <paramref name="variant"/> unchanged when the code is not a vanilla trader variant.
        /// </summary>
        public static bool TryResolveVariant(
            string code,
            float temperature,
            float rainfall,
            Random rand,
            out string variant)
        {
            variant = code;
            if (!TryParse(code, out string domain, out string type, out _)) return false;
            if (rand == null) throw new ArgumentNullException(nameof(rand));

            string gender = Genders[rand.Next(Genders.Length)];
            variant = domain + ":trader-" + gender + "-" + type + "-" + ClimateFor(temperature, rainfall);
            return true;
        }

        private static bool TryParse(string code, out string domain, out string type, out string climate)
        {
            domain = null;
            type = null;
            climate = null;
            if (string.IsNullOrWhiteSpace(code)) return false;

            string path = code.Trim();
            int colon = path.IndexOf(':');
            if (colon >= 0)
            {
                domain = path.Substring(0, colon);
                path = path.Substring(colon + 1);
                if (domain.Length == 0) return false;
            }
            else
            {
                domain = "game";
            }

            string[] parts = path.Split('-');
            if (parts.Length != 4 || parts[0] != "trader") return false;
            if (parts[1] != "male" && parts[1] != "female") return false;
            if (Array.IndexOf(Types, parts[2]) < 0) return false;
            if (parts[3] != "cold" && parts[3] != "temperate" && parts[3] != "desert") return false;

            type = parts[2];
            climate = parts[3];
            return true;
        }
    }
}
