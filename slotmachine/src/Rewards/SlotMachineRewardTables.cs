namespace SlotMachine.Rewards
{
    /// <summary>All four parsed reward lists, as loaded from ModConfig/slotmachine.</summary>
    public sealed class SlotMachineRewardTables
    {
        public SlotMachineRewardTables(RewardTable jackpot, RewardTable mediocre, RewardTable oops, RewardTable random)
        {
            Jackpot = jackpot;
            Mediocre = mediocre;
            Oops = oops;
            Random = random;
        }

        public RewardTable Jackpot { get; }
        public RewardTable Mediocre { get; }
        public RewardTable Oops { get; }
        public RewardTable Random { get; }

        public int IssueCount =>
            Jackpot.IssueCount + Mediocre.IssueCount + Oops.IssueCount + Random.IssueCount;

        public RewardTable For(SlotOutcome outcome)
        {
            switch (outcome)
            {
                case SlotOutcome.ThreeGears: return Jackpot;
                case SlotOutcome.ThreeTurnips: return Mediocre;
                case SlotOutcome.ThreeLocusts: return Oops;
                default: return Random;
            }
        }

        public string Summary() =>
            "jackpot=" + Jackpot.OptionSummary +
            ", mediocre=" + Mediocre.OptionSummary +
            ", oops=" + Oops.OptionSummary +
            ", random=" + Random.OptionSummary +
            ", issues=" + IssueCount;
    }
}
