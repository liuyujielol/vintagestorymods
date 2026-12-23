using System.Collections.Generic;

namespace SlotMachine.Rewards
{
    /// <summary>Identifies one of the four reward list files.</summary>
    public enum RewardFileKind
    {
        Jackpot,
        Mediocre,
        Oops,
        Random
    }

    /// <summary>The parsed contents and parse issues of one reward list file.</summary>
    public sealed class RewardTable
    {
        public RewardTable(string fileName, RewardFileKind kind)
        {
            FileName = fileName;
            Kind = kind;
        }

        public string FileName { get; }

        public RewardFileKind Kind { get; }

        /// <summary>item / block / entity entries (jackpot, mediocre, oops).</summary>
        public List<RewardEntry> Entries { get; } = new List<RewardEntry>();

        /// <summary>event entries (random.txt).</summary>
        public List<RandomEventEntry> Events { get; } = new List<RandomEventEntry>();

        /// <summary>Lines that were skipped because they could not be parsed.</summary>
        public List<RewardParseIssue> Issues { get; } = new List<RewardParseIssue>();

        public int IssueCount => Issues.Count;

        public string OptionSummary =>
            Kind == RewardFileKind.Random
                ? Events.Count + " events"
                : Entries.Count + " entries";

        public override string ToString() => FileName + ": " + OptionSummary + ", " + IssueCount + " issues";
    }

    public sealed class RewardParseIssue
    {
        public RewardParseIssue(int lineNumber, string message)
        {
            LineNumber = lineNumber;
            Message = message;
        }

        public int LineNumber { get; }

        public string Message { get; }

        public override string ToString() => "line " + LineNumber + ": " + Message;
    }
}
