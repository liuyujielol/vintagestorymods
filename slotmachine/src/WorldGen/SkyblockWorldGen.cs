using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SlotMachine
{
    /// <summary>
    /// Implements the custom <c>skyblock</c> world type used by the Skyblock playstyle:
    /// a 3x3 chunk island with three dirt layers, a diamond ore block at the center of
    /// the middle chunk, and a slot machine on top of it. All other chunks stay void.
    /// </summary>
    public class SkyblockWorldGen : ModSystem
    {
        public const string WorldType = "skyblock";
        public const int IslandChunkRadius = 1;
        public const int DirtLayerCount = 3;
        public const int PreferredBaseY = 128;

        private const int SpawnOffsetZ = 2;

        private ICoreServerAPI sapi;
        private IWorldGenBlockAccessor blockAccessor;

        private bool initialized;
        private bool ready;
        private int chunkSize;
        private int mapSizeX;
        private int mapSizeY;
        private int mapSizeZ;
        private int centerChunkX;
        private int centerChunkZ;
        private int centerBlockX;
        private int centerBlockZ;
        private int islandBaseY;
        private int topDirtY;
        private int diamondY;
        private int machineY;
        private int spawnX;
        private int spawnY;
        private int spawnZ;

        private int dirtFillBlockId;
        private int dirtTopBlockId;
        private int diamondBlockId;
        private int slotMachineBlockId;
        private string slotMachineEntityClass;
        private int[] tallGrassBlockIds = new int[0];

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

        public override double ExecuteOrder() => 0.4;

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            sapi = api;

            api.Event.GetWorldgenBlockAccessor(OnWorldGenBlockAccessor);
            api.Event.InitWorldGenerator(InitWorldGen, WorldType);
            api.Event.MapRegionGeneration(OnMapRegionGen, WorldType);
            api.Event.ChunkColumnGeneration(OnChunkColumnGen, EnumWorldGenPass.Terrain, WorldType);
            api.Event.ChunkColumnGeneration(OnChunkColumnSunFlood, EnumWorldGenPass.Vegetation, WorldType);
            api.Event.ChunkColumnGeneration(OnChunkColumnNeighbourFlood, EnumWorldGenPass.NeighbourSunLightFlood, WorldType);
        }

        private void OnWorldGenBlockAccessor(IChunkProviderThread chunkProvider)
        {
            blockAccessor = chunkProvider.GetBlockAccessor(false);
        }

        private void InitWorldGen()
        {
            if (initialized) return;
            initialized = true;

            IWorldManagerAPI wm = sapi.WorldManager;
            chunkSize = wm.ChunkSize;
            mapSizeX = wm.MapSizeX;
            mapSizeY = wm.MapSizeY;
            mapSizeZ = wm.MapSizeZ;

            centerChunkX = (mapSizeX / chunkSize) / 2;
            centerChunkZ = (mapSizeZ / chunkSize) / 2;
            centerBlockX = centerChunkX * chunkSize + chunkSize / 2;
            centerBlockZ = centerChunkZ * chunkSize + chunkSize / 2;

            // Leave room for the dirt layers, the ore block, the slot machine and its height.
            int maxBaseY = Math.Max(DirtLayerCount - 1, mapSizeY - 8);
            islandBaseY = Math.Min(PreferredBaseY, maxBaseY);
            topDirtY = islandBaseY + DirtLayerCount - 1;
            diamondY = topDirtY + 1;
            machineY = topDirtY + 2;

            spawnX = centerBlockX;
            spawnY = topDirtY + 1;
            spawnZ = centerBlockZ + SpawnOffsetZ;
            if (spawnZ >= mapSizeZ) spawnZ = centerBlockZ - SpawnOffsetZ;

            dirtFillBlockId = ResolveBlockId("game", "soil-medium-none");
            dirtTopBlockId = ResolveBlockId("game", "soil-medium-normal");
            diamondBlockId = ResolveBlockId("game", "ore-high-diamond-kimberlite");
            slotMachineBlockId = ResolveBlockId("slotmachine", "slotmachine-south");

            tallGrassBlockIds = SkyblockGrassGrower.ResolveTallGrassBlockIds(sapi, out string tallGrassError);
            if (tallGrassBlockIds.Length == 0)
            {
                sapi.Logger.Warning("[slotmachine] skyblock tall grass unavailable: " + tallGrassError);
            }

            Block machineBlock = slotMachineBlockId != 0 ? sapi.World.GetBlock(slotMachineBlockId) : null;
            slotMachineEntityClass = machineBlock?.EntityClass;

            ready = dirtFillBlockId != 0 && dirtTopBlockId != 0 && diamondBlockId != 0 &&
                    slotMachineBlockId != 0 && !string.IsNullOrEmpty(slotMachineEntityClass);
            if (!ready)
            {
                sapi.Logger.Error("[slotmachine] skyblock world generation is disabled: one or more blocks/entities could not be resolved");
                return;
            }

            wm.SetSeaLevel(topDirtY + 1);

            ISaveGame saveGame = wm.SaveGame;
            if (saveGame != null && (saveGame.IsNew || saveGame.DefaultSpawn == null))
            {
                // Set the object directly: during InitWorldGenerator the save game's
                // DefaultSpawn is still null and WorldAPI.SetDefaultSpawnPosition
                // would dereference it.
                saveGame.DefaultSpawn = new PlayerSpawnPos
                {
                    x = spawnX,
                    y = spawnY,
                    z = spawnZ
                };
            }

            sapi.Logger.Notification(
                "[slotmachine] skyblock generator ready: island chunks ({0}..{1}, {2}..{3}), base y={4}, " +
                "diamond=({5},{6},{7}), slotmachine=({5},{8},{7}), spawn=({9},{10},{11})",
                centerChunkX - IslandChunkRadius, centerChunkX + IslandChunkRadius,
                centerChunkZ - IslandChunkRadius, centerChunkZ + IslandChunkRadius,
                islandBaseY, centerBlockX, diamondY, centerBlockZ, machineY,
                spawnX, spawnY, spawnZ);
        }

        private int ResolveBlockId(string domain, string path)
        {
            int id = sapi.WorldManager.GetBlockId(new AssetLocation(domain, path));
            if (id == 0)
            {
                sapi.Logger.Error("[slotmachine] skyblock generator: missing block " + domain + ":" + path);
            }
            return id;
        }

        private void OnMapRegionGen(IMapRegion mapRegion, int regionX, int regionZ, ITreeAttribute chunkGenParams)
        {
            if (mapRegion == null) return;

            // The custom skyblock world type has no climate/landform generator. Provide
            // empty maps so climate and map queries return valid default values instead
            // of null.
            int climate = (Climate.DescaleTemperature(15f) << 16) | (100 << 8);
            mapRegion.ClimateMap = EmptyMap(climate);
            mapRegion.ForestMap = EmptyMap();
            mapRegion.ShrubMap = EmptyMap();
            mapRegion.BeachMap = EmptyMap();
            mapRegion.OceanMap = EmptyMap();
            mapRegion.UpheavelMap = EmptyMap();
            mapRegion.LandformMap = EmptyMap();
            mapRegion.BiomeMap = EmptyMap();
            mapRegion.GeologicProvinceMap = EmptyMap();
        }

        private static IntDataMap2D EmptyMap(int value = 0)
        {
            int[] data = new int[8];
            if (value != 0)
            {
                for (int i = 0; i < data.Length; i++) data[i] = value;
            }

            return new IntDataMap2D
            {
                Data = data,
                BottomRightPadding = 1,
                TopLeftPadding = 1,
                Size = 1
            };
        }

        private void OnChunkColumnGen(IChunkColumnGenerateRequest request)
        {
            if (sapi == null) return;

            IServerChunk[] chunks = request.Chunks;
            if (chunks == null || chunks.Length == 0) return;

            foreach (IServerChunk chunk in chunks)
            {
                chunk.Data.ClearBlocksAndPrepare();
            }

            IMapChunk mapChunk = chunks[0].MapChunk;
            bool inIsland = ready &&
                            Math.Abs(request.ChunkX - centerChunkX) <= IslandChunkRadius &&
                            Math.Abs(request.ChunkZ - centerChunkZ) <= IslandChunkRadius;

            if (!inIsland || blockAccessor == null)
            {
                SetHeightMaps(mapChunk, 0);
                mapChunk.YMax = 0;
                return;
            }

            blockAccessor.BeginColumn();

            int chunkOriginX = request.ChunkX * chunkSize;
            int chunkOriginZ = request.ChunkZ * chunkSize;
            for (int lx = 0; lx < chunkSize; lx++)
            {
                int wx = chunkOriginX + lx;
                if (wx < 0 || wx >= mapSizeX) continue;

                for (int lz = 0; lz < chunkSize; lz++)
                {
                    int wz = chunkOriginZ + lz;
                    if (wz < 0 || wz >= mapSizeZ) continue;

                    for (int layer = 0; layer < DirtLayerCount; layer++)
                    {
                        int blockId = layer == DirtLayerCount - 1 ? dirtTopBlockId : dirtFillBlockId;
                        blockAccessor.SetBlock(blockId, new BlockPos(wx, islandBaseY + layer, wz));
                    }
                }
            }

            if (request.ChunkX == centerChunkX && request.ChunkZ == centerChunkZ)
            {
                blockAccessor.SetBlock(diamondBlockId, new BlockPos(centerBlockX, diamondY, centerBlockZ));
                blockAccessor.SetBlock(slotMachineBlockId, new BlockPos(centerBlockX, machineY, centerBlockZ));
                blockAccessor.SpawnBlockEntity(
                    slotMachineEntityClass,
                    new BlockPos(centerBlockX, machineY, centerBlockZ),
                    null);
            }

            SeedInitialTallGrass(request, chunkOriginX, chunkOriginZ);

            SetHeightMaps(mapChunk, topDirtY);
            mapChunk.YMax = (ushort)(machineY + 1);
        }

        /// <summary>
        /// Scatters initial tall-grass patches over the island's top soil. The vanilla
        /// block-layer worldgen does the same for standard worlds; the custom skyblock
        /// world type does not run those generators.
        /// </summary>
        private void SeedInitialTallGrass(IChunkColumnGenerateRequest request, int chunkOriginX, int chunkOriginZ)
        {
            if (tallGrassBlockIds == null || tallGrassBlockIds.Length == 0 || blockAccessor == null) return;

            for (int lx = 0; lx < chunkSize; lx++)
            {
                int wx = chunkOriginX + lx;
                if (wx < 0 || wx >= mapSizeX) continue;

                for (int lz = 0; lz < chunkSize; lz++)
                {
                    int wz = chunkOriginZ + lz;
                    if (wz < 0 || wz >= mapSizeZ) continue;

                    // Keep the machine and the player spawn area clear so tall grass does
                    // not obstruct interacting with the slot machine or block the spawn.
                    if (Math.Abs(wx - centerBlockX) <= 2 && Math.Abs(wz - centerBlockZ) <= 2) continue;
                    if (Math.Abs(wx - spawnX) <= 2 && Math.Abs(wz - spawnZ) <= 2) continue;

                    BlockPos above = new BlockPos(wx, topDirtY + 1, wz);
                    Block existing = blockAccessor.GetBlock(above);
                    if (existing != null && existing.Id != 0) continue;

                    uint hash = (uint)GameMath.MurmurHash3(wx, 0x51a7, wz);
                    if (hash % 1000u >= 100u) continue; // ~10% initial tall grass cover
                    int blockId = tallGrassBlockIds[(int)((hash >> 10) % (uint)tallGrassBlockIds.Length)];
                    blockAccessor.SetBlock(blockId, above);
                }
            }
        }

        private static void SetHeightMaps(IMapChunk mapChunk, int height)
        {
            if (mapChunk == null) return;

            ushort value = (ushort)Math.Max(0, Math.Min(ushort.MaxValue, height));
            ushort[] rain = mapChunk.RainHeightMap;
            ushort[] terrain = mapChunk.WorldGenTerrainHeightMap;

            if (rain != null)
            {
                for (int i = 0; i < rain.Length; i++) rain[i] = value;
            }
            if (terrain != null)
            {
                for (int i = 0; i < terrain.Length; i++) terrain[i] = value;
            }
        }

        private void OnChunkColumnSunFlood(IChunkColumnGenerateRequest request)
        {
            if (blockAccessor == null) return;

            blockAccessor.BeginColumn();
            sapi.WorldManager.SunFloodChunkColumnForWorldGen(request.Chunks, request.ChunkX, request.ChunkZ);
            blockAccessor.RunScheduledBlockLightUpdates(request.ChunkX, request.ChunkZ);
        }

        private void OnChunkColumnNeighbourFlood(IChunkColumnGenerateRequest request)
        {
            sapi.WorldManager.SunFloodChunkColumnNeighboursForWorldGen(
                request.Chunks,
                request.ChunkX,
                request.ChunkZ);
        }
    }
}
