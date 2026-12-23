using System;

namespace SlotMachine.Rewards
{
    /// <summary>
    /// Resolves how many items or blocks a reward entry actually dispenses.
    /// Entries configured with a count of 1 whose collectible is stackable
    /// (max stack size greater than 1) receive a random quantity in
    /// <see cref="RandomMin"/>..<see cref="RandomMax"/> inclusive. Fixed counts
    /// (any count other than 1) and unstackable collectibles keep their
    /// configured count. This type has no game API dependency so it can be
    /// covered by the offline unit tests.
    /// </summary>
    public static class RewardQuantity
    {
        /// <summary>The configured count that triggers the random stack quantity.</summary>
        public const int SingletonCount = 1;

        /// <summary>Smallest randomized quantity (inclusive).</summary>
        public const int RandomMin = 1;

        /// <summary>Largest randomized quantity (inclusive).</summary>
        public const int RandomMax = 32;

        /// <summary>
        /// True when a reward entry with this configured count and collectible
        /// stack limit must receive a random quantity between 1 and 32.
        /// </summary>
        public static bool IsRandomized(int configuredCount, int maxStackSize)
        {
            return configuredCount == SingletonCount && maxStackSize > 1;
        }

        /// <summary>
        /// Returns the total quantity to dispense for one reward roll. Counts
        /// below 1 are clamped to 1, matching how rewards are sanitized when
        /// they are dispensed.
        /// </summary>
        public static int Resolve(int configuredCount, int maxStackSize, Random rand)
        {
            int count = Math.Max(1, configuredCount);
            if (!IsRandomized(count, maxStackSize)) return count;
            if (rand == null) throw new ArgumentNullException(nameof(rand));

            // Random.Next's upper bound is exclusive.
            return rand.Next(RandomMin, RandomMax + 1);
        }
    }
}
