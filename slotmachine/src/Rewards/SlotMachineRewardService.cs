using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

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

        public SlotMachineRewardService(ICoreServerAPI sapi)
        {
            this.sapi = sapi ?? throw new ArgumentNullException(nameof(sapi));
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
            EmptyMessageKey = "msg-reward-error",
            ItemFailureMessageKey = "msg-reward-error",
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
                    ApplyRandomEvent(player, tables.Random);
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

            RewardEntry entry = PickWeighted(table.Entries, e => e.Weight, sapi.World.Rand);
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

            int total = Math.Max(1, entry.Count);
            int maxStack = Math.Max(1, collectible.MaxStackSize);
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
                Vec3d dropPos = FindDropPos(machinePos);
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

            for (int i = 0; i < wanted; i++)
            {
                try
                {
                    Entity entity = sapi.World.ClassRegistry.CreateEntity(type);
                    if (entity == null)
                    {
                        sapi.Logger.Warning("[slotmachine] could not create entity '" + entry.Code + "'");
                        break;
                    }

                    Vec3d pos = FindSpawnPos(machinePos, player, feedback.PreferFarFromPlayer, i);
                    entity.Pos.SetPos(pos);
                    entity.Pos.Yaw = (float)(sapi.World.Rand.NextDouble() * 360);
                    sapi.World.SpawnEntity(entity);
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
                sapi.Logger.Notification("[slotmachine] spawned " + entry.Code + " x" + spawned +
                                         " near " + machinePos);
                Notify(player, feedback.EntityMessageKey);
            }
            else
            {
                Notify(player, feedback.EntityFailureMessageKey);
            }
        }

        private void ApplyRandomEvent(IPlayer player, RewardTable table)
        {
            if (table == null || table.Events.Count == 0)
            {
                sapi.Logger.Warning("[slotmachine] random event list '" + (table?.FileName ?? "?") + "' has no usable events");
                Notify(player, "msg-random-event-error");
                return;
            }

            RandomEventEntry randomEvent = PickWeighted(table.Events, e => e.Weight, sapi.World.Rand);
            if (randomEvent == null)
            {
                sapi.Logger.Warning("[slotmachine] random event list '" + table.FileName + "' has no event with a positive weight");
                Notify(player, "msg-random-event-error");
                return;
            }

            if (player?.Entity == null)
            {
                sapi.Logger.Notification("[slotmachine] random event skipped, player is offline");
                return;
            }

            switch (randomEvent.Type)
            {
                case RandomEventType.Health:
                    ApplyHealthEvent(player, randomEvent);
                    return;
                case RandomEventType.Hunger:
                    ApplyHungerEvent(player, randomEvent);
                    return;
            }

            sapi.Logger.Warning("[slotmachine] unsupported random event type " + randomEvent.Type);
        }

        private void ApplyHealthEvent(IPlayer player, RandomEventEntry randomEvent)
        {
            if (!TryApplyHealthEventToEntity(player.Entity, randomEvent, out float before, out float after, out float max))
            {
                sapi.Logger.Warning("[slotmachine] player has no health behavior, health event skipped");
                Notify(player, "msg-random-event-error");
                return;
            }

            float delta = after - before;
            if (Math.Abs(delta) < 0.01f)
            {
                Notify(player, "msg-health-none");
            }
            else if (delta > 0)
            {
                Notify(player, "msg-health-up", Math.Round(delta, 1), Math.Round(after, 1), Math.Round(max, 1));
            }
            else
            {
                Notify(player, "msg-health-down", Math.Round(-delta, 1), Math.Round(after, 1), Math.Round(max, 1));
            }

            sapi.Logger.Notification("[slotmachine] health event on " + player.PlayerName + ": " +
                                     before.ToString("0.#") + " -> " + after.ToString("0.#") +
                                     " (max " + max.ToString("0.#") + ")");
        }

        private void ApplyHungerEvent(IPlayer player, RandomEventEntry randomEvent)
        {
            if (!TryApplyHungerEventToEntity(player.Entity, randomEvent, out float before, out float after, out float max))
            {
                sapi.Logger.Warning("[slotmachine] player has no hunger behavior, hunger event skipped");
                Notify(player, "msg-random-event-error");
                return;
            }

            float delta = after - before;
            if (Math.Abs(delta) < 0.01f)
            {
                Notify(player, "msg-hunger-none");
            }
            else if (delta > 0)
            {
                Notify(player, "msg-hunger-up", Math.Round(delta, 1), Math.Round(after, 1), Math.Round(max, 1));
            }
            else
            {
                Notify(player, "msg-hunger-down", Math.Round(-delta, 1), Math.Round(after, 1), Math.Round(max, 1));
            }

            sapi.Logger.Notification("[slotmachine] hunger event on " + player.PlayerName + ": " +
                                     before.ToString("0.#") + " -> " + after.ToString("0.#") +
                                     " (max " + max.ToString("0.#") + ")");
        }

        /// <summary>
        /// Applies a random event with health semantics to any entity that has the health behavior.
        /// Public so development tests can verify clamping without a connected client.
        /// </summary>
        public static bool TryApplyHealthEventToEntity(
            Entity entity,
            RandomEventEntry randomEvent,
            out float before,
            out float after,
            out float max)
        {
            before = 0;
            after = 0;
            max = 0;

            if (entity == null || randomEvent == null) return false;

            EntityBehaviorHealth health = entity.GetBehavior<EntityBehaviorHealth>();
            if (health == null) return false;

            max = Math.Max(1f, health.MaxHealth);
            before = health.Health;
            float target = randomEvent.Full ? max : before + randomEvent.Value;
            after = Math.Min(max, Math.Max(1f, target));

            health.Health = after;
            entity.WatchedAttributes.MarkPathDirty("health");
            return true;
        }

        /// <summary>
        /// Computes the new satiety value for a hunger event, clamped to 0..max.
        /// Public so development tests can verify the clamping without a connected client.
        /// </summary>
        public static float ComputeHungerAfter(float before, float max, RandomEventEntry randomEvent)
        {
            float target = randomEvent.Full ? max : before + randomEvent.Value;
            return Math.Min(max, Math.Max(0f, target));
        }

        /// <summary>
        /// Applies a random event with hunger semantics to any entity that has the hunger behavior.
        /// Public so development tests can verify the behavior without a connected client.
        /// </summary>
        public static bool TryApplyHungerEventToEntity(
            Entity entity,
            RandomEventEntry randomEvent,
            out float before,
            out float after,
            out float max)
        {
            before = 0;
            after = 0;
            max = 0;

            if (entity == null || randomEvent == null) return false;

            EntityBehaviorHunger hunger = entity.GetBehavior<EntityBehaviorHunger>();
            if (hunger == null) return false;

            max = Math.Max(1f, hunger.MaxSaturation);
            before = hunger.Saturation;
            after = ComputeHungerAfter(before, max, randomEvent);

            hunger.Saturation = after;
            entity.WatchedAttributes.MarkPathDirty("hunger");
            return true;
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

        private static T PickWeighted<T>(IList<T> list, System.Func<T, double> weight, Random rand) where T : class
        {
            if (list == null || list.Count == 0) return null;

            double total = 0;
            for (int i = 0; i < list.Count; i++)
            {
                total += SafeWeight(weight(list[i]));
            }

            if (total <= 0) return null;

            double roll = rand.NextDouble() * total;
            for (int i = 0; i < list.Count; i++)
            {
                roll -= SafeWeight(weight(list[i]));
                if (roll < 0) return list[i];
            }

            return list[list.Count - 1];
        }

        private static double SafeWeight(double weight)
        {
            return double.IsFinite(weight) && weight > 0 ? weight : 0;
        }

        private Vec3d FindSpawnPos(BlockPos machinePos, IPlayer player, bool preferFarFromPlayer, int ordinal)
        {
            List<Vec3d> candidates = FindGroundCandidates(machinePos);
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

            return candidates[ordinal % candidates.Count];
        }

        private Vec3d FindDropPos(BlockPos machinePos)
        {
            List<Vec3d> candidates = FindGroundCandidates(machinePos);
            return candidates.Count > 0
                ? candidates[0]
                : new Vec3d(machinePos.X + 0.5, machinePos.Y + 1.5, machinePos.Z + 0.5);
        }

        private List<Vec3d> FindGroundCandidates(BlockPos origin)
        {
            List<Vec3d> candidates = new List<Vec3d>();
            IBlockAccessor ba = sapi.World.BlockAccessor;

            for (int dx = -3; dx <= 3; dx++)
            {
                for (int dz = -3; dz <= 3; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    if (dx * dx + dz * dz > 9) continue;

                    BlockPos p = origin.AddCopy(dx, 0, dz);
                    Block here = ba.GetBlock(p);
                    if (!IsAirOrReplaceable(here)) continue;

                    Block above = ba.GetBlock(p.UpCopy());
                    if (!IsAirOrReplaceable(above)) continue;

                    Block below = ba.GetBlock(p.DownCopy());
                    if (below == null || below.Id == 0 || below.Replaceable >= 500) continue;

                    candidates.Add(new Vec3d(p.X + 0.5, p.Y + 0.02, p.Z + 0.5));
                }
            }

            return candidates;
        }

        private static bool IsAirOrReplaceable(Block block)
        {
            return block == null || block.Id == 0 || block.Replaceable >= 500;
        }
    }
}
