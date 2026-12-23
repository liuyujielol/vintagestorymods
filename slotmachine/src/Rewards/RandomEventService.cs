using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SlotMachine.Rewards
{
    /// <summary>
    /// Applies the random events from <c>random.txt</c> (health and hunger
    /// changes) to a player, and exposes the pure clamping helpers used by the
    /// development validation mod and by this service.
    /// </summary>
    public sealed class RandomEventService
    {
        private readonly ICoreServerAPI sapi;

        public RandomEventService(ICoreServerAPI sapi)
        {
            this.sapi = sapi ?? throw new ArgumentNullException(nameof(sapi));
        }

        public void Apply(IPlayer player, RewardTable table)
        {
            if (table == null || table.Events.Count == 0)
            {
                sapi.Logger.Warning("[slotmachine] random event list '" + (table?.FileName ?? "?") + "' has no usable events");
                Notify(player, "msg-random-event-error");
                return;
            }

            RandomEventEntry randomEvent = WeightedPicker.Pick(table.Events, e => e.Weight, sapi.World.Rand);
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

        private static void Notify(IPlayer player, string messageKey, params object[] args)
        {
            if (string.IsNullOrEmpty(messageKey)) return;
            SlotMachineModSystem.NotifyPlayer(player, messageKey, args);
        }
    }
}
