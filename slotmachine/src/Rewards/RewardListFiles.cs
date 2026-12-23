using System;

namespace SlotMachine.Rewards
{
    /// <summary>
    /// Mapping between the four spin outcomes and the reward list files.
    /// Defaults live in the mod assets under <see cref="AssetFolder"/> and are copied
    /// to <c>ModConfig/&lt;modid&gt;/</c> on first server start.
    /// </summary>
    public static class RewardListFiles
    {
        public const string Domain = "slotmachine";
        public const string AssetFolder = "config/rewards";
        public const string ConfigFolder = "slotmachine";

        public const string Jackpot = "jackpot.txt";
        public const string Mediocre = "mediocre.txt";
        public const string Oops = "oops.txt";
        public const string Random = "random.txt";

        public static readonly SlotOutcome[] Outcomes =
        {
            SlotOutcome.ThreeGears,
            SlotOutcome.ThreeTurnips,
            SlotOutcome.ThreeLocusts,
            SlotOutcome.Mixed
        };

        public static string FileNameFor(SlotOutcome outcome)
        {
            switch (outcome)
            {
                case SlotOutcome.ThreeGears: return Jackpot;
                case SlotOutcome.ThreeTurnips: return Mediocre;
                case SlotOutcome.ThreeLocusts: return Oops;
                default: return Random;
            }
        }

        public static RewardFileKind KindFor(SlotOutcome outcome)
        {
            switch (outcome)
            {
                case SlotOutcome.ThreeGears: return RewardFileKind.Jackpot;
                case SlotOutcome.ThreeTurnips: return RewardFileKind.Mediocre;
                case SlotOutcome.ThreeLocusts: return RewardFileKind.Oops;
                default: return RewardFileKind.Random;
            }
        }

        public static string AssetPathFor(SlotOutcome outcome) =>
            AssetFolder + "/" + FileNameFor(outcome);

        public static string[] AllFileNames() =>
            new[] { Jackpot, Mediocre, Oops, Random };
    }
}
