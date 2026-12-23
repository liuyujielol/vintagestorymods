using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using SlotMachine.Animation;
using SlotMachine.Blocks;
using SlotMachine.Interaction;
using SlotMachine.Rewards;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SlotMachine
{
    /// <summary>
    /// Registers the slot machine block / block entity, loads the mod configuration and
    /// the four editable reward lists, and forwards completed spins to the reward service.
    /// All gameplay rewards are decided on the server.
    /// </summary>
    public class SlotMachineModSystem : ModSystem
    {
        public const int SpinPacketId = 1017;

        // These timings are tied to the shape animations:
        //   - spin animations last 54 frames at 30 fps (1.8 s) and then hold the result
        //   - the reward is applied shortly after the reels have visually stopped and
        //     the payout flap has swung closed
        public const int RewardDelayMs = 1900;
        public const int SpinCooldownMs = 5000;

        public const string AnimThreeGears = SpinAnimation.ThreeGears;
        public const string AnimThreeTurnips = SpinAnimation.ThreeTurnips;
        public const string AnimThreeLocusts = SpinAnimation.ThreeLocusts;
        public const string AnimMixed = SpinAnimation.Mixed;

        public const string ConfigFileName = "slotmachine.json";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private ICoreServerAPI sapi;
        private SlotMachineRewardService rewardService;

        public SlotMachineConfig Config { get; private set; }
        public SlotMachineRewardTables RewardTables { get; private set; }
        public string RewardListDirectory { get; private set; }
        public ExchangeService ExchangeService { get; private set; }

        public static IReadOnlyList<string> SpinAnimationCodes => SpinAnimation.Codes;

        public override void Start(ICoreAPI api)
        {
            base.Start(api);
            api.RegisterBlockClass("BlockSlotMachine", typeof(BlockSlotMachine));
            api.RegisterBlockEntityClass("BlockEntitySlotMachine", typeof(BlockEntitySlotMachine));
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            sapi = api;

            Config = api.LoadModConfig<SlotMachineConfig>(ConfigFileName);
            if (Config == null)
            {
                Config = new SlotMachineConfig();
                api.StoreModConfig(Config, ConfigFileName);
                api.Logger.Notification("[slotmachine] created default config ModConfig/" + ConfigFileName);
            }

            NormalizeConfig(Config);
            api.Logger.Notification("[slotmachine] config: " + Config);
            WarnAboutLegacyConfigFields();

            rewardService = new SlotMachineRewardService(api);
            ExchangeService = new ExchangeService(api);
            RewardListDirectory = ResolveRewardListDirectory(api);
            RewardTables = LoadRewardTables();
            RegisterCommands(api);
        }

        private void NormalizeConfig(SlotMachineConfig cfg)
        {
            if (cfg.TotalWeight <= 0)
            {
                sapi.Logger.Warning("[slotmachine] all outcome weights are <= 0 or invalid, using an even spread");
                cfg.WeightThreeGears = cfg.WeightThreeTurnips = cfg.WeightThreeLocusts = cfg.WeightMixed = 1;
            }

            if (cfg.RedmeatGears < 0)
            {
                sapi.Logger.Warning("[slotmachine] RedmeatGears is negative, using default " +
                                    ExchangeRules.DefaultRedmeatGears);
                cfg.RedmeatGears = ExchangeRules.DefaultRedmeatGears;
            }

            if (cfg.BushmeatGears < 0)
            {
                sapi.Logger.Warning("[slotmachine] BushmeatGears is negative, using default " +
                                    ExchangeRules.DefaultBushmeatGears);
                cfg.BushmeatGears = ExchangeRules.DefaultBushmeatGears;
            }
        }

        /// <summary>Warns when an existing slotmachine.json still has the 1.0.x reward fields.</summary>
        private void WarnAboutLegacyConfigFields()
        {
            try
            {
                string path = Path.Combine(sapi.GetOrCreateDataPath("ModConfig"), ConfigFileName);
                if (!File.Exists(path)) return;

                JObject json = JObject.Parse(File.ReadAllText(path));
                string[] legacy =
                {
                    "HighRewards", "MediumRewards", "PassiveCreatureChance",
                    "PassiveCreatures", "HostileCreatures", "HealthEvents"
                };

                List<string> found = new List<string>();
                foreach (string field in legacy)
                {
                    if (json[field] != null) found.Add(field);
                }

                if (found.Count > 0)
                {
                    sapi.Logger.Warning("[slotmachine] " + ConfigFileName + " still contains legacy reward fields (" +
                                        string.Join(", ", found) + "); they are ignored. Edit the txt lists under " +
                                        "ModConfig/" + RewardListFiles.ConfigFolder + "/ instead.");
                }
            }
            catch (Exception e)
            {
                sapi.Logger.Warning("[slotmachine] could not inspect " + ConfigFileName + " for legacy fields: " + e.Message);
            }
        }

        private string ResolveRewardListDirectory(ICoreServerAPI api)
        {
            string configRoot;
            try
            {
                configRoot = api.GetOrCreateDataPath("ModConfig");
            }
            catch (Exception e)
            {
                api.Logger.Error("[slotmachine] could not locate ModConfig: " + e.Message);
                configRoot = Path.Combine(api.DataBasePath, "ModConfig");
            }

            string directory = Path.Combine(configRoot, RewardListFiles.ConfigFolder);
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception e)
            {
                api.Logger.Error("[slotmachine] could not create reward list directory " + directory + ": " + e.Message);
            }

            return directory;
        }

        private SlotMachineRewardTables LoadRewardTables()
        {
            RewardTable jackpot = LoadRewardTable(SlotOutcome.ThreeGears);
            RewardTable mediocre = LoadRewardTable(SlotOutcome.ThreeTurnips);
            RewardTable oops = LoadRewardTable(SlotOutcome.ThreeLocusts);
            RewardTable random = LoadRewardTable(SlotOutcome.Mixed);

            SlotMachineRewardTables tables = new SlotMachineRewardTables(jackpot, mediocre, oops, random);
            sapi.Logger.Notification("[slotmachine] reward tables loaded: " + tables.Summary());
            return tables;
        }

        private RewardTable LoadRewardTable(SlotOutcome outcome)
        {
            string fileName = RewardListFiles.FileNameFor(outcome);
            RewardFileKind kind = RewardListFiles.KindFor(outcome);
            string path = string.IsNullOrEmpty(RewardListDirectory)
                ? null
                : Path.Combine(RewardListDirectory, fileName);

            string text = null;
            bool created = false;

            try
            {
                if (path != null && File.Exists(path))
                {
                    text = File.ReadAllText(path);
                }
                else
                {
                    string defaultText = ReadDefaultRewardList(fileName);
                    if (defaultText == null)
                    {
                        sapi.Logger.Error("[slotmachine] missing default reward list asset for " + fileName);
                        text = string.Empty;
                    }
                    else
                    {
                        if (path != null)
                        {
                            try
                            {
                                File.WriteAllText(path, defaultText, Utf8NoBom);
                                created = true;
                            }
                            catch (Exception e)
                            {
                                sapi.Logger.Error("[slotmachine] could not create " + path + ": " + e.Message);
                            }
                        }

                        text = defaultText;
                    }
                }
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[slotmachine] could not read reward list " + path + ": " + e.Message);
                text = null;
            }

            if (text == null)
            {
                // A read failure must not stop the machine from working: apply the default in memory,
                // but leave the user's file untouched so it can be fixed.
                string fallback = ReadDefaultRewardList(fileName);
                if (fallback == null)
                {
                    sapi.Logger.Error("[slotmachine] falling back to an empty reward list for " + fileName);
                    fallback = string.Empty;
                }
                else
                {
                    sapi.Logger.Warning("[slotmachine] using the default content for " + fileName +
                                        " in memory; the config file was not changed");
                }

                text = fallback;
            }

            if (created)
            {
                sapi.Logger.Notification("[slotmachine] created default reward list ModConfig/" +
                                         RewardListFiles.ConfigFolder + "/" + fileName);
            }

            RewardTable table = RewardTableParser.Parse(fileName, text, kind);
            foreach (RewardParseIssue issue in table.Issues)
            {
                sapi.Logger.Warning("[slotmachine] " + fileName + ":" + issue.LineNumber + ": " + issue.Message);
            }

            if (table.Entries.Count == 0 && table.Events.Count == 0)
            {
                sapi.Logger.Warning("[slotmachine] reward list " + fileName + " is empty");
            }

            sapi.Logger.Notification("[slotmachine] reward list " + fileName + ": " +
                                     table.OptionSummary + ", " + table.IssueCount + " issues");
            return table;
        }

        private string ReadDefaultRewardList(string fileName)
        {
            if (sapi == null) return null;

            try
            {
                IAsset asset = sapi.Assets.TryGet(
                    new AssetLocation(RewardListFiles.Domain, RewardListFiles.AssetFolder + "/" + fileName));
                return asset?.ToText();
            }
            catch (Exception e)
            {
                sapi.Logger.Warning("[slotmachine] could not read default reward list asset " + fileName + ": " + e.Message);
                return null;
            }
        }

        /// <summary>Reloads all four reward lists from disk. Returns the number of parse issues.</summary>
        public int ReloadRewardTables()
        {
            if (sapi == null) return 0;

            if (string.IsNullOrEmpty(RewardListDirectory))
            {
                RewardListDirectory = ResolveRewardListDirectory(sapi);
            }

            RewardTables = LoadRewardTables();
            return RewardTables.IssueCount;
        }

        private void RegisterCommands(ICoreServerAPI api)
        {
            api.ChatCommands.GetOrCreate("slotmachine")
                .WithDescription("Slot machine administration")
                .RequiresPrivilege(Privilege.controlserver)
                .BeginSubCommand("reload")
                    .WithDescription("Reload jackpot.txt, mediocre.txt, oops.txt and random.txt")
                    .HandleWith(args => ReloadCommand())
                .EndSubCommand();
        }

        private TextCommandResult ReloadCommand()
        {
            try
            {
                int issues = ReloadRewardTables();
                string summary = RewardTables?.Summary() ?? "reward tables not loaded";
                return TextCommandResult.Success("[slotmachine] " + summary +
                                                 (issues > 0 ? " - check the server log for parse issues" : ""));
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[slotmachine] reward list reload failed: " + e);
                return TextCommandResult.Error("[slotmachine] reload failed: " + e.Message);
            }
        }

        public static string AnimationCode(SlotOutcome outcome)
        {
            return SpinAnimation.CodeFor(outcome);
        }

        public SlotOutcome RollOutcome(Random rand)
        {
            double wGears = SlotMachineConfig.SanitizeWeight(Config.WeightThreeGears);
            double wTurnips = SlotMachineConfig.SanitizeWeight(Config.WeightThreeTurnips);
            double wLocusts = SlotMachineConfig.SanitizeWeight(Config.WeightThreeLocusts);
            double wMixed = SlotMachineConfig.SanitizeWeight(Config.WeightMixed);
            double total = wGears + wTurnips + wLocusts + wMixed;

            if (total <= 0) return SlotOutcome.Mixed;

            double r = rand.NextDouble() * total;
            if ((r -= wGears) < 0) return SlotOutcome.ThreeGears;
            if ((r -= wTurnips) < 0) return SlotOutcome.ThreeTurnips;
            if ((r -= wLocusts) < 0) return SlotOutcome.ThreeLocusts;
            return SlotOutcome.Mixed;
        }

        /// <summary>Sends a localized chat message to an online player.</summary>
        public static void NotifyPlayer(IPlayer player, string messageKey, params object[] args)
        {
            if (player is IServerPlayer serverPlayer)
            {
                serverPlayer.SendLocalisedMessage(GlobalConstants.GeneralChatGroup, "slotmachine:" + messageKey, args);
            }
        }

        /// <summary>
        /// Applies the reward after the reels have stopped. The player is looked up again
        /// because they might have disconnected during the ~1.7 second spin.
        /// </summary>
        public void ApplyOutcome(BlockPos machinePos, string playerUid, SlotOutcome outcome)
        {
            if (sapi == null) return;
            rewardService?.ApplyOutcome(machinePos, playerUid, outcome, RewardTables);
        }
    }
}
