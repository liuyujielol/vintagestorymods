using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SlotMachine
{
    /// <summary>
    /// Tall-grass growth helpers for the skyblock world preset.
    ///
    /// Normal worlds receive their tall grass from the vanilla block-layer worldgen
    /// (survival/worldgen/blocklayers.json + blockpatches/grass.json). The custom
    /// skyblock world type does not run those generators, and a fully grass-covered
    /// soil block (soil-medium-normal) never spawns tall grass from BlockSoil's own
    /// growth ticks. These helpers seed the island and let tall grass grow near
    /// online players over time.
    /// </summary>
    public static class SkyblockGrassGrower
    {
        public const int GrowthIntervalMs = 3000;
        public const int AttemptsPerPlayerPerTick = 2;
        public const double GrowthChance = 0.35;
        public const int GrowRadius = 9;

        public static readonly string[] TallGrassCodes =
        {
            "tallgrass-short-free",
            "tallgrass-mediumshort-free",
            "tallgrass-medium-free"
        };

        public static bool IsGrassCoveredSoil(Block block)
        {
            if (block == null || block.Code == null) return false;
            if (!(block is BlockSoil)) return false;
            if (!string.Equals(block.Code.Domain, "game", StringComparison.OrdinalIgnoreCase)) return false;
            string path = block.Code.Path;
            return path.StartsWith("soil-", StringComparison.OrdinalIgnoreCase) &&
                   !path.EndsWith("-none", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAir(Block block)
        {
            return block == null || block.Id == 0;
        }

        /// <summary>Checks whether tall grass can be placed on top of the given soil position.</summary>
        public static bool CanGrowTallGrassAt(IBlockAccessor accessor, BlockPos soilPos)
        {
            if (accessor == null || soilPos == null) return false;
            Block soil = accessor.GetBlock(soilPos);
            if (!IsGrassCoveredSoil(soil)) return false;

            BlockPos abovePos = soilPos.UpCopy();
            if (!IsAir(accessor.GetBlock(abovePos))) return false;

            // Same minimum light requirement as BlockSoil (growthLightLevel = 7).
            if (accessor.GetLightLevel(abovePos, EnumLightLevelType.MaxLight) < 7) return false;
            return true;
        }

        /// <summary>
        /// Places a random tall-grass variant above a suitable grass-covered soil block.
        /// Exposed publicly so the development tests can exercise the exact growth path
        /// without waiting for random server ticks.
        /// </summary>
        public static bool TryGrowTallGrassAt(ICoreServerAPI sapi, BlockPos soilPos, Random rand, out Block placed)
        {
            placed = null;
            if (sapi?.World == null || soilPos == null) return false;
            IBlockAccessor accessor = sapi.World.BlockAccessor;
            if (!CanGrowTallGrassAt(accessor, soilPos)) return false;

            int start = rand == null ? 0 : rand.Next(TallGrassCodes.Length);
            for (int i = 0; i < TallGrassCodes.Length; i++)
            {
                string code = TallGrassCodes[(start + i) % TallGrassCodes.Length];
                Block grass = sapi.World.GetBlock(new AssetLocation("game", code));
                if (grass == null || grass.Id == 0) continue;

                BlockPos abovePos = soilPos.UpCopy();
                accessor.SetBlock(grass.BlockId, abovePos);
                placed = grass;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Picks a random nearby column around the given position and tries to grow tall
        /// grass on grass-covered soil at the player's approximate ground level. Returns
        /// true when tall grass was actually placed.
        /// </summary>
        public static bool TryGrowNearPosition(ICoreServerAPI sapi, double px, double py, double pz, Random rand)
        {
            if (sapi?.World == null) return false;
            IBlockAccessor accessor = sapi.World.BlockAccessor;

            double angle = rand.NextDouble() * Math.PI * 2.0;
            double distance = 2.0 + rand.NextDouble() * GrowRadius;
            int x = (int)Math.Floor(px + Math.Cos(angle) * distance);
            int z = (int)Math.Floor(pz + Math.Sin(angle) * distance);
            int feetY = (int)Math.Floor(py);

            // Look for the soil column under the player's approximate height. The island
            // is flat, but scanning a few blocks down also works when the player stands
            // on a placed block.
            for (int dy = 1; dy <= 4; dy++)
            {
                BlockPos soilPos = new BlockPos(x, feetY - dy, z);
                Block soil = accessor.GetBlock(soilPos);
                if (!IsGrassCoveredSoil(soil))
                {
                    if (soil != null && soil.Id != 0) break; // hit a non-soil solid block
                    continue;
                }

                return TryGrowTallGrassAt(sapi, soilPos, rand, out _);
            }

            return false;
        }

        /// <summary>Resolves and caches the tall-grass block ids for world generation.</summary>
        public static int[] ResolveTallGrassBlockIds(ICoreServerAPI sapi, out string error)
        {
            error = null;
            if (sapi?.World == null)
            {
                error = "server API not available";
                return new int[0];
            }

            List<int> ids = new List<int>();
            foreach (string code in TallGrassCodes)
            {
                Block block = sapi.World.GetBlock(new AssetLocation("game", code));
                if (block == null || block.Id == 0)
                {
                    error = "missing block game:" + code;
                    continue;
                }
                ids.Add(block.BlockId);
            }

            if (ids.Count == 0 && error == null) error = "no tall-grass variants resolved";
            return ids.ToArray();
        }
    }

    /// <summary>
    /// Server-side tick system that lets tall grass grow on grass-covered soil in skyblock
    /// worlds near online players. Standard worlds are untouched.
    /// </summary>
    public class SkyblockGrassSystem : ModSystem
    {
        private ICoreServerAPI sapi;
        private Random rand;

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            sapi = api;
            rand = new Random();
            api.Event.RegisterGameTickListener(OnGrassTick, SkyblockGrassGrower.GrowthIntervalMs);
        }

        private void OnGrassTick(float dt)
        {
            if (sapi?.World == null) return;
            if (!SkyblockStarterKitSystem.IsSkyblockWorld(sapi)) return;

            IPlayer[] players = sapi.World.AllOnlinePlayers;
            if (players == null || players.Length == 0) return;

            foreach (IPlayer player in players)
            {
                if (player?.Entity == null) continue;
                EntityPos pos = player.Entity.Pos;

                for (int attempt = 0; attempt < SkyblockGrassGrower.AttemptsPerPlayerPerTick; attempt++)
                {
                    if (rand.NextDouble() > SkyblockGrassGrower.GrowthChance) continue;
                    SkyblockGrassGrower.TryGrowNearPosition(sapi, pos.X, pos.Y, pos.Z, rand);
                }
            }
        }
    }
}
