using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace SlotMachine.Items
{
    /// <summary>How many items of a delivery ended up in the player inventory or on the ground.</summary>
    public struct ItemDeliveryResult
    {
        public int Given;
        public int Dropped;
    }

    /// <summary>
    /// Shared item delivery helpers for the machine: giving an ItemStack to the player
    /// when possible and dropping the remainder around the machine otherwise.
    /// </summary>
    public static class ItemDelivery
    {
        /// <summary>
        /// Splits <paramref name="stack"/> by the item's max stack size, gives every part to
        /// the player (when online) and drops whatever does not fit around <paramref name="dropOrigin"/>.
        /// A stack that is partially merged into the inventory keeps its remaining size, so
        /// no item can be duplicated or lost.
        /// </summary>
        public static ItemDeliveryResult GiveOrDrop(IWorldAccessor world, BlockPos dropOrigin, IPlayer player, ItemStack stack)
        {
            ItemDeliveryResult result = new ItemDeliveryResult();
            if (world == null || stack?.Collectible == null || stack.StackSize <= 0) return result;

            int maxStack = Math.Max(1, stack.Collectible.MaxStackSize);
            int remaining = stack.StackSize;
            Vec3d dropPos = null;

            while (remaining > 0)
            {
                int partSize = Math.Min(remaining, maxStack);
                remaining -= partSize;

                ItemStack part = stack.Clone();
                part.StackSize = partSize;

                if (player?.InventoryManager != null)
                {
                    // TryGiveItemstack moves what fits out of the passed stack (or sets its
                    // stack size to 0 when everything fits). Whatever is left gets dropped.
                    player.InventoryManager.TryGiveItemstack(part, true);
                    int left = Math.Max(0, part.StackSize);
                    result.Given += partSize - left;
                    if (left == 0) continue;
                }

                dropPos ??= FindDropPos(world, dropOrigin);
                world.SpawnItemEntity(part, dropPos);
                result.Dropped += part.StackSize;
            }

            return result;
        }

        /// <summary>First free ground position around the machine, or above it when none exists.</summary>
        public static Vec3d FindDropPos(IWorldAccessor world, BlockPos machinePos)
        {
            List<Vec3d> candidates = FindGroundCandidates(world, machinePos);
            return candidates.Count > 0
                ? candidates[0]
                : new Vec3d(machinePos.X + 0.5, machinePos.Y + 1.5, machinePos.Z + 0.5);
        }

        /// <summary>All free ground positions in a 3 block radius around <paramref name="origin"/>.</summary>
        public static List<Vec3d> FindGroundCandidates(IWorldAccessor world, BlockPos origin)
        {
            List<Vec3d> candidates = new List<Vec3d>();
            if (world?.BlockAccessor == null || origin == null) return candidates;

            IBlockAccessor ba = world.BlockAccessor;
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

        public static bool IsAirOrReplaceable(Block block)
        {
            return block == null || block.Id == 0 || block.Replaceable >= 500;
        }
    }
}
