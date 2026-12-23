using System.Collections.Generic;

namespace SlotMachine.Rewards
{
    /// <summary>What a reward list line grants.</summary>
    public enum RewardEntryKind
    {
        Item,
        Block,
        Entity
    }

    /// <summary>The kinds of random events supported by <c>random.txt</c>.</summary>
    public enum RandomEventType
    {
        Health,
        Hunger
    }

    /// <summary>One line of jackpot.txt, mediocre.txt or oops.txt.</summary>
    public sealed class RewardEntry
    {
        public RewardEntryKind Kind { get; set; }

        /// <summary>Full collectible / entity code, e.g. <c>game:pickaxe-steel</c>.</summary>
        public string Code { get; set; }

        public int Count { get; set; } = 1;

        /// <summary>Relative selection weight inside the same file.</summary>
        public double Weight { get; set; } = 1;

        /// <summary>Optional ItemStack attributes (mainly for block rewards).</summary>
        public Dictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>();

        public int LineNumber { get; set; }
    }

    /// <summary>One line of random.txt.</summary>
    public sealed class RandomEventEntry
    {
        public RandomEventType Type { get; set; }

        /// <summary>Numeric argument: health delta for health events, saturation delta for hunger events.</summary>
        public float Value { get; set; }

        /// <summary>When true, fills health to max or satiety to max.</summary>
        public bool Full { get; set; }

        public double Weight { get; set; } = 1;

        public int LineNumber { get; set; }
    }
}
