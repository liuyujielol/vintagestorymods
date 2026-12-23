using System;
using System.Collections.Generic;
using System.Linq;
using SlotMachine.Items;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SlotMachine.Rewards
{
    /// <summary>
    /// Applies the server-side consequences of a finished spin: item/block rewards,
    /// creature spawns and random events. All logic that needs the game world lives here,
    /// so <see cref="SlotMachineModSystem"/> only manages configuration and the reward lists.
    /// </summary>
    public sealed class SlotMachineRewardService
    {
        private readonly ICoreServerAPI sapi;
        private readonly RandomEventService randomEvents;

        public SlotMachineRewardService(ICoreServerAPI sapi)
        {
            this.sapi = sapi ?? throw new ArgumentNullException(nameof(sapi));
            randomEvents = new RandomEventService(sapi);
        }

        private sealed class RewardFeedback
        {
            public string ItemMessageKey;
            public string EntityMessageKey;
            public string EmptyMessageKey;
            public string ItemFailureMessageKey;
            public string EntityFailureMessageKey;
            public bool PreferFarFromPlayer;
        }

        private static readonly RewardFeedback JackpotFeedback = new RewardFeedback
        {
            ItemMessageKey = "msg-high-reward",
            EntityMessageKey = "msg-trader-arrived",
            EmptyMessageKey = "msg-reward-error",
            ItemFailureMessageKey = "msg-reward-error",
            EntityFailureMessageKey = "msg-creature-failed",
            PreferFarFromPlayer = false
        };

        private static readonly RewardFeedback MediocreFeedback = new RewardFeedback
        {
            ItemMessageKey = "msg-medium-reward",
            EntityMessageKey = "msg-passive-creature",
            EmptyMessageKey = "msg-reward-error",
            ItemFailureMessageKey = "msg-reward-error",
            EntityFailureMessageKey = "msg-creature-failed",
            PreferFarFromPlayer = false
        };

        private static readonly RewardFeedback HostileFeedback = new RewardFeedback
        {
            EntityMessageKey = "msg-hostile-creature",
            EmptyMessageKey = "msg-hostile-failed",
            ItemFailureMessageKey = "msg-hostile-failed",
            EntityFailureMessageKey = "msg-hostile-failed",
            PreferFarFromPlayer = true
        };

        public void ApplyOutcome(BlockPos machinePos, string playerUid, SlotOutcome outcome, SlotMachineRewardTables tables)
        {
            if (sapi == null) return;
            if (tables == null)
            {
                sapi.Logger.Error("[slotmachine] reward tables are not loaded, cannot apply outcome " + outcome);
                return;
            }

            IPlayer player = null;
            if (!string.IsNullOrEmpty(playerUid))
            {
                player = sapi.World.AllOnlinePlayers.FirstOrDefault(
                    p => string.Equals(p.PlayerUID, playerUid, StringComparison.Ordinal));
            }

            switch (outcome)
            {
                case SlotOutcome.ThreeGears:
                    ApplyRewardTable(machinePos, player, tables.Jackpot, JackpotFeedback);
                    break;

                case SlotOutcome.ThreeTurnips:
                    ApplyRewardTable(machinePos, player, tables.Mediocre, MediocreFeedback);
                    break;

                case SlotOutcome.ThreeLocusts:
                    ApplyRewardTable(machinePos, player, tables.Oops, HostileFeedback);
                    break;

                case SlotOutcome.Mixed:
                    randomEvents.Apply(player, tables.Random);
                    break;
            }
        }

        private void ApplyRewardTable(BlockPos machinePos, IPlayer player, RewardTable table, RewardFeedback feedback)
        {
            if (table == null || table.Entries.Count == 0)
            {
                sapi.Logger.Warning("[slotmachine] reward list '" + (table?.FileName ?? "?") + "' has no usable entries");
                Notify(player, feedback.EmptyMessageKey);
                return;
            }

            RewardEntry entry = WeightedPicker.Pick(table.Entries, e => e.Weight, sapi.World.Rand);
            if (entry == null)
            {
                sapi.Logger.Warning("[slotmachine] reward list '" + table.FileName + "' has no entry with a positive weight");
                Notify(player, feedback.EmptyMessageKey);
                return;
            }

            if (entry.Kind == RewardEntryKind.Entity)
            {
                ApplyEntityReward(machinePos, player, entry, feedback);
            }
            else
            {
                ApplyCollectibleReward(machinePos, player, entry, feedback);
            }
        }

        private void ApplyCollectibleReward(BlockPos machinePos, IPlayer player, RewardEntry entry, RewardFeedback feedback)
        {
            CollectibleObject collectible = null;
            string unknownMessageKey = "msg-unknown-item";

            try
            {
                AssetLocation location = new AssetLocation(entry.Code);

                if (entry.Kind == RewardEntryKind.Item)
                {
                    collectible = sapi.World.GetItem(location);
                }
                else
                {
                    unknownMessageKey = "msg-unknown-block";
                    Block block = sapi.World.GetBlock(location);
                    if (block != null && block.Id != 0 && block.Code != null)
                    {
                        collectible = block;
                    }
                }
            }
            catch (Exception e)
            {
                sapi.Logger.Warning("[slotmachine] invalid " + entry.Kind.ToString().ToLowerInvariant() +
                                    " code '" + entry.Code + "': " + e.Message);
                Notify(player, feedback.ItemFailureMessageKey);
                return;
            }

            if (collectible == null)
            {
                sapi.Logger.Warning("[slotmachine] unknown " + entry.Kind.ToString().ToLowerInvariant() +
                                    " code '" + entry.Code + "'");
                Notify(player, unknownMessageKey, entry.Code);
                return;
            }

            int configuredTotal = Math.Max(1, entry.Count);
            int maxStack = Math.Max(1, collectible.MaxStackSize);
            int total = RewardQuantity.Resolve(configuredTotal, maxStack, sapi.World.Rand);
            sapi.Logger.Notification("[slotmachine] dispensing " + entry.Code + " x" + total +
                                     " (configured " + configuredTotal + ", max stack " + maxStack + ")");

            ItemStack nameStack = CreateStack(collectible, 1, entry.Attributes);
            string itemName = nameStack.GetName();

            int remaining = total;
            while (remaining > 0)
            {
                int give = Math.Min(remaining, maxStack);
                ItemStack stack = CreateStack(collectible, give, entry.Attributes);

                if (player?.InventoryManager != null && player.InventoryManager.TryGiveItemstack(stack, true))
                {
                    remaining -= give;
                    continue;
                }

                // Offline player or full inventory: dispense the rest in front of the machine.
                Vec3d dropPos = ItemDelivery.FindDropPos(sapi.World, machinePos);
                while (remaining > 0)
                {
                    int dropCount = Math.Min(remaining, maxStack);
                    sapi.World.SpawnItemEntity(CreateStack(collectible, dropCount, entry.Attributes), dropPos);
                    remaining -= dropCount;
                }
            }

            Notify(player, feedback.ItemMessageKey, itemName, total);
        }

        private void ApplyEntityReward(BlockPos machinePos, IPlayer player, RewardEntry entry, RewardFeedback feedback)
        {
            EntityProperties type;
            try
            {
                type = sapi.World.GetEntityType(new AssetLocation(entry.Code));
            }
            catch (Exception e)
            {
                sapi.Logger.Warning("[slotmachine] invalid entity code '" + entry.Code + "': " + e.Message);
                Notify(player, feedback.EntityFailureMessageKey);
                return;
            }

            if (type == null)
            {
                sapi.Logger.Warning("[slotmachine] unknown entity code '" + entry.Code + "'");
                Notify(player, feedback.EntityFailureMessageKey);
                return;
            }

            int wanted = Math.Max(1, entry.Count);
            int spawned = 0;
            string lastSpawnCode = entry.Code;
            Vec3d lastSpawnPos = null;

            for (int i = 0; i < wanted; i++)
            {
                try
                {
                    Vec3d pos = FindSpawnPos(machinePos, player, feedback.PreferFarFromPlayer, i);
                    EntityProperties spawnType = ResolveEntityType(entry.Code, type, pos, out string spawnCode);
                    lastSpawnCode = spawnCode;

                    Entity entity = sapi.World.ClassRegistry.CreateEntity(spawnType);
                    if (entity == null)
                    {
                        sapi.Logger.Warning("[slotmachine] could not create entity '" + spawnCode + "'");
                        break;
                    }

                    entity.Pos.SetPos(pos);
                    entity.Pos.Yaw = (float)(sapi.World.Rand.NextDouble() * 360);
                    sapi.World.SpawnEntity(entity);
                    lastSpawnPos = pos;
                    spawned++;
                }
                catch (Exception e)
                {
                    sapi.Logger.Warning("[slotmachine] failed to spawn entity '" + entry.Code + "': " + e.Message);
                    break;
                }
            }

            if (spawned > 0)
            {
                sapi.Logger.Notification("[slotmachine] spawned " + lastSpawnCode + " x" + spawned +
                                         " near " + machinePos + " at " + lastSpawnPos);
                Notify(player, feedback.EntityMessageKey);
            }
            else
            {
                Notify(player, feedback.EntityFailureMessageKey);
            }
        }

        /// <summary>
        /// Resolves traders to a random gender and the climate variant matching the
        /// spawn position. Non-trader entities keep their configured type.
        /// </summary>
        private EntityProperties ResolveEntityType(string configuredCode, EntityProperties configuredType, Vec3d pos, out string spawnCode)
        {
            spawnCode = configuredCode;
            if (!TraderSpawnCodes.IsTraderCode(configuredCode)) return configuredType;

            try
            {
                BlockPos blockPos = new BlockPos(
                    (int)Math.Floor(pos.X),
                    (int)Math.Floor(pos.Y),
                    (int)Math.Floor(pos.Z));
                ClimateCondition climate = sapi.World.BlockAccessor.GetClimateAt(blockPos, EnumGetClimateMode.NowValues);
                float temperature = climate?.Temperature ?? 4f;
                float rainfall = climate?.Rainfall ?? 0f;

                if (TraderSpawnCodes.TryResolveVariant(configuredCode, temperature, rainfall, sapi.World.Rand, out string variantCode))
                {
                    EntityProperties variant = sapi.World.GetEntityType(new AssetLocation(variantCode));
                    if (variant != null)
                    {
                        spawnCode = variantCode;
                        return variant;
                    }

                    sapi.Logger.Warning("[slotmachine] resolved trader variant '" + variantCode +
                                        "' does not exist, using '" + configuredCode + "'");
                }
            }
            catch (Exception e)
            {
                sapi.Logger.Warning("[slotmachine] could not resolve trader variant for '" + configuredCode + "': " + e.Message);
            }

            return configuredType;
        }

        private static ItemStack CreateStack(
            CollectibleObject collectible,
            int count,
            Dictionary<string, string> attributes)
        {
            ItemStack stack = new ItemStack(collectible, count);
            if (attributes != null)
            {
                foreach (KeyValuePair<string, string> pair in attributes)
                {
                    stack.Attributes.SetString(pair.Key, pair.Value);
                }
            }

            return stack;
        }

        private static void Notify(IPlayer player, string messageKey, params object[] args)
        {
            if (string.IsNullOrEmpty(messageKey)) return;
            SlotMachineModSystem.NotifyPlayer(player, messageKey, args);
        }

        private Vec3d FindSpawnPos(BlockPos machinePos, IPlayer player, bool preferFarFromPlayer, int ordinal)
        {
            List<Vec3d> candidates = ItemDelivery.FindGroundCandidates(sapi.World, machinePos);
            if (candidates.Count == 0)
            {
                // Fall back to the block above the machine.
                return new Vec3d(machinePos.X + 0.5, machinePos.Y + 1.5, machinePos.Z + 0.5);
            }

            if (player?.Entity != null)
            {
                double px = player.Entity.Pos.X;
                double pz = player.Entity.Pos.Z;
                candidates.Sort((a, b) =>
                {
                    double da = (a.X - px) * (a.X - px) + (a.Z - pz) * (a.Z - pz);
                    double db = (b.X - px) * (b.X - px) + (b.Z - pz) * (b.Z - pz);
                    return preferFarFromPlayer ? db.CompareTo(da) : da.CompareTo(db);
                });
            }

            // Prefer a free spot so large entities (for example traders) do not spawn
            // inside the player or another creature.
            candidates.RemoveAll(c => sapi.World.GetEntitiesAround(c, 1.0f, 2.0f,
                e => e.Alive && !(e is EntityItem)).Length > 0);
            if (candidates.Count > 0)
            {
                return candidates[ordinal % candidates.Count];
            }

            return new Vec3d(machinePos.X + 0.5, machinePos.Y + 1.5, machinePos.Z + 0.5);
        }

    }
}
