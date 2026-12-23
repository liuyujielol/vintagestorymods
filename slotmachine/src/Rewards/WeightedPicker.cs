using System;
using System.Collections.Generic;

namespace SlotMachine.Rewards
{
    /// <summary>
    /// Weighted random selection shared by reward tables and random event lists.
    /// Entries with non-finite or non-positive weights are ignored.
    /// </summary>
    public static class WeightedPicker
    {
        public static T Pick<T>(IList<T> items, Func<T, double> weight, Random rand) where T : class
        {
            if (items == null || items.Count == 0) return null;
            if (weight == null) throw new ArgumentNullException(nameof(weight));
            if (rand == null) throw new ArgumentNullException(nameof(rand));

            double total = 0;
            for (int i = 0; i < items.Count; i++)
            {
                total += SafeWeight(weight(items[i]));
            }

            if (!(total > 0) || !double.IsFinite(total)) return null;

            double roll = rand.NextDouble() * total;
            for (int i = 0; i < items.Count; i++)
            {
                roll -= SafeWeight(weight(items[i]));
                if (roll < 0) return items[i];
            }

            // Floating point rounding can leave the roll at exactly total; fall back
            // to the last entry that can actually be selected.
            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (SafeWeight(weight(items[i])) > 0) return items[i];
            }

            return null;
        }

        /// <summary>Returns a usable weight: finite and strictly positive.</summary>
        public static double SafeWeight(double weight)
        {
            return double.IsFinite(weight) && weight > 0 ? weight : 0;
        }
    }
}
