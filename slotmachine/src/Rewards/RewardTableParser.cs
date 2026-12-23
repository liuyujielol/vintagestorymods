using System;
using System.Collections.Generic;
using System.Globalization;

namespace SlotMachine.Rewards
{
    /// <summary>
    /// Parses the four plain-text reward lists. Invalid lines are recorded as
    /// <see cref="RewardParseIssue"/>s and skipped, so one typo never breaks a whole list.
    /// </summary>
    public static class RewardTableParser
    {
        private static readonly char[] Whitespace = { ' ', '\t', '\v', '\f', '\u00A0' };

        /// <summary>
        /// Grammar (one entry per line, # starts a comment):
        ///   item  &lt;code&gt; [count=1] [weight=1] [key=value ...]
        ///   block &lt;code&gt; [count=1] [weight=1] [key=value ...]
        ///   entity &lt;code&gt; [count=1] [weight=1]
        ///   event health &lt;delta|full&gt; [weight=1]
        ///   event hunger &lt;delta|full&gt; [weight=1]
        /// Which line kinds are allowed depends on the file kind.
        /// </summary>
        public static RewardTable Parse(string fileName, string contents, RewardFileKind kind)
        {
            RewardTable table = new RewardTable(fileName, kind);
            if (string.IsNullOrEmpty(contents)) return table;

            string normalized = contents.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                int lineNumber = i + 1;
                string line = lines[i];

                if (i == 0 && line.Length > 0 && line[0] == '\uFEFF')
                {
                    line = line.Substring(1);
                }

                int commentIndex = line.IndexOf('#');
                if (commentIndex >= 0)
                {
                    line = line.Substring(0, commentIndex);
                }

                line = line.Trim();
                if (line.Length == 0) continue;

                string[] parts = line.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                if (kind == RewardFileKind.Random)
                {
                    ParseRandomEventLine(table, parts, lineNumber);
                }
                else
                {
                    ParseRewardLine(table, kind, parts, lineNumber);
                }
            }

            return table;
        }

        private static void ParseRewardLine(RewardTable table, RewardFileKind fileKind, string[] parts, int lineNumber)
        {
            string keyword = parts[0].ToLowerInvariant();
            RewardEntryKind entryKind;

            switch (keyword)
            {
                case "item": entryKind = RewardEntryKind.Item; break;
                case "block": entryKind = RewardEntryKind.Block; break;
                case "entity": entryKind = RewardEntryKind.Entity; break;
                case "event":
                    AddIssue(table, lineNumber, "event lines are only allowed in random.txt");
                    return;
                default:
                    AddIssue(table, lineNumber, "unknown entry type '" + parts[0] + "' (expected item, block or entity)");
                    return;
            }

            if (!IsAllowed(fileKind, entryKind))
            {
                string message;
                if (fileKind == RewardFileKind.Jackpot)
                {
                    message = "entity entries are not allowed in jackpot.txt; use mediocre.txt or oops.txt";
                }
                else if (fileKind == RewardFileKind.Oops)
                {
                    message = "only entity entries are allowed in oops.txt";
                }
                else
                {
                    message = keyword + " entries are not allowed in this file";
                }

                AddIssue(table, lineNumber, message);
                return;
            }

            if (parts.Length < 2)
            {
                AddIssue(table, lineNumber, "missing code");
                return;
            }

            string code = parts[1];
            if (string.IsNullOrWhiteSpace(code))
            {
                AddIssue(table, lineNumber, "missing code");
                return;
            }

            int count = 1;
            if (parts.Length > 2 && !TryParseCount(parts[2], out count, out string countError))
            {
                AddIssue(table, lineNumber, countError);
                return;
            }

            double weight = 1;
            if (parts.Length > 3 && !TryParseWeight(parts[3], out weight, out string weightError))
            {
                AddIssue(table, lineNumber, weightError);
                return;
            }

            Dictionary<string, string> attributes = new Dictionary<string, string>(StringComparer.Ordinal);
            if (parts.Length > 4)
            {
                if (entryKind == RewardEntryKind.Entity)
                {
                    AddIssue(table, lineNumber, "entity entries do not support attributes");
                    return;
                }

                for (int i = 4; i < parts.Length; i++)
                {
                    string token = parts[i];
                    int equals = token.IndexOf('=');
                    if (equals <= 0 || equals == token.Length - 1)
                    {
                        AddIssue(table, lineNumber, "attribute must be key=value, got '" + token + "'");
                        return;
                    }

                    attributes[token.Substring(0, equals)] = token.Substring(equals + 1);
                }
            }

            table.Entries.Add(new RewardEntry
            {
                Kind = entryKind,
                Code = code,
                Count = count,
                Weight = weight,
                Attributes = attributes,
                LineNumber = lineNumber
            });
        }

        private static void ParseRandomEventLine(RewardTable table, string[] parts, int lineNumber)
        {
            if (!string.Equals(parts[0], "event", StringComparison.OrdinalIgnoreCase))
            {
                AddIssue(table, lineNumber, "only event lines are allowed in random.txt");
                return;
            }

            if (parts.Length < 2)
            {
                AddIssue(table, lineNumber, "missing event type");
                return;
            }

            string eventType = parts[1].ToLowerInvariant();

            RandomEventType type;
            if (eventType == "health")
            {
                type = RandomEventType.Health;
            }
            else if (eventType == "hunger")
            {
                type = RandomEventType.Hunger;
            }
            else
            {
                AddIssue(table, lineNumber, "unknown event type '" + parts[1] + "' (expected health or hunger)");
                return;
            }

            if (parts.Length < 3)
            {
                AddIssue(table, lineNumber, eventType + " events need a value (a number or 'full')");
                return;
            }

            float delta = 0;
            bool full = string.Equals(parts[2], "full", StringComparison.OrdinalIgnoreCase);
            if (!full && !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out delta))
            {
                AddIssue(table, lineNumber, "invalid " + eventType + " value '" + parts[2] + "' (expected a number or 'full')");
                return;
            }

            if (!full && !float.IsFinite(delta))
            {
                AddIssue(table, lineNumber, eventType + " value must be finite");
                return;
            }

            double weight = 1;
            if (parts.Length > 3 && !TryParseWeight(parts[3], out weight, out string weightError))
            {
                AddIssue(table, lineNumber, weightError);
                return;
            }

            if (parts.Length > 4)
            {
                AddIssue(table, lineNumber, "too many fields; expected: event <health|hunger> <delta|full> [weight]");
                return;
            }

            table.Events.Add(new RandomEventEntry
            {
                Type = type,
                Value = delta,
                Full = full,
                Weight = weight,
                LineNumber = lineNumber
            });
        }

        private static bool IsAllowed(RewardFileKind fileKind, RewardEntryKind entryKind)
        {
            switch (fileKind)
            {
                case RewardFileKind.Jackpot:
                    return entryKind == RewardEntryKind.Item || entryKind == RewardEntryKind.Block;
                case RewardFileKind.Mediocre:
                    return true;
                case RewardFileKind.Oops:
                    return entryKind == RewardEntryKind.Entity;
                default:
                    return false;
            }
        }

        private static bool TryParseCount(string text, out int count, out string error)
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out count))
            {
                error = "invalid count '" + text + "' (expected a positive integer)";
                return false;
            }

            if (count <= 0)
            {
                error = "count must be positive, got " + count;
                return false;
            }

            error = null;
            return true;
        }

        private static bool TryParseWeight(string text, out double weight, out string error)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out weight))
            {
                error = "invalid weight '" + text + "' (expected a non-negative number)";
                return false;
            }

            if (!double.IsFinite(weight) || weight < 0)
            {
                error = "weight must be a finite non-negative number, got '" + text + "'";
                return false;
            }

            error = null;
            return true;
        }

        private static void AddIssue(RewardTable table, int lineNumber, string message)
        {
            table.Issues.Add(new RewardParseIssue(lineNumber, message));
        }
    }
}
