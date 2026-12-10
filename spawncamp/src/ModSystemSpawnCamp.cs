using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.Datastructures;
using Vintagestory.ServerMods;

namespace SpawnCamp
{
    /// <summary>
    /// Creates a trader camp around the world default spawn:
    /// the vanilla treasure hunter camp is placed exactly at the spawn, surrounded by one
    /// building for each of the eight trader types, arranged in a 3x3 grid (20 blocks per cell).
    ///
    /// - A "veryflat" landform is forced around the town (same mechanism vanilla uses for its
    ///   spawn-area treasure hunter structure), so the town sits on flat land.
    /// - Buildings are copied from the vanilla survival schematics, including their embedded
    ///   meta-spawner block entities, so the matching traders spawn automatically.
    /// - Every building gets a land claim covering its footprint, so the claims together cover
    ///   the entire spawn area.
    /// - A structure provider blocks other worldgen structures and vegetation inside the town.
    /// </summary>
    public class ModSystemSpawnCamp : ModSystem
    {
        private class TownSlot
        {
            public string Code;            // e.g. "treasurehunter" or "trader-agriculture"
            public string Style;           // trader building style, e.g. "plains"
            public string AssetPath;       // game:worldgen/schematics/...
            public int GridX;              // -1..1
            public int GridZ;              // -1..1
            public int OffsetY;            // structure Y offset relative to terrain height
            public BlockSchematicPartial Schematic;
            public Cuboidi Location;
            public int BaseY = int.MinValue;   // world Y of the schematic origin
            public bool PlacementLogged;
            public List<BlockPos> SpawnerOffsets;   // relative positions of meta-spawner blocks
            public List<BlockPos> SpawnerWorldPositions;   // absolute positions, filled when the building is placed
        }

        private const int LandformRadius = 200;   // veryflat landform radius around the spawn

        private static readonly string[] TraderSuffixes = { "agr", "art", "bui", "clo", "com", "fur", "lux", "sur" };

        // Vanilla worldgen Y offsets for the different trader building styles
        private static readonly Dictionary<string, int> StyleOffsetY = new Dictionary<string, int>
        {
            { "forest", -3 }, { "shallow", -3 }, { "hotdry", -3 }, { "repurposed", -5 },
            { "cold", -3 }, { "plains", -3 }, { "outpost", -3 }, { "treehouse", -2 }
        };

        private class TraderBuilding
        {
            public string Style;
            public string AssetPath;
            public int OffsetY;
            public BlockSchematicPartial Schematic;
        }

        private SpawnCampConfig config;
        private int cellSize = 20;        // 3x3 grid cell size (computed from the chosen buildings)
        private int townHalfExtent = 38;  // structure/vegetation suppression radius
        private int townBaseY = int.MinValue;   // shared terrain height for all town buildings
        private int[] replaceWithBlockLayersBlockids;

        private ICoreServerAPI sapi;
        private IWorldGenBlockAccessor worldgenBlockAccessor;

        private readonly List<TownSlot> slots = new List<TownSlot>();
        private int centerX;
        private int centerZ;
        private bool built;
        private bool claimsAdded;
        private bool tradersEnsured;
        private int ensureAttempts;
        private readonly object claimLock = new object();
        private readonly object heightLock = new object();

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

        public override double ExecuteOrder() => 0.35;

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            if (!TerraGenConfig.DoDecorationPass)
            {
                api.Logger.Notification("[spawncamp] Decoration pass disabled, town generation skipped");
                return;
            }

            config = api.LoadModConfig<SpawnCampConfig>("spawncamp.json");
            if (config == null)
            {
                config = new SpawnCampConfig();
                api.StoreModConfig(config, "spawncamp.json");
                api.Logger.Notification("[spawncamp] created default config ModConfig/spawncamp.json");
            }
            else
            {
                api.Logger.Notification("[spawncamp] config: " + config);
            }

            api.Event.InitWorldGenerator(OnInitWorldGen, "standard");
            api.Event.ChunkColumnGeneration(OnChunkColumnGen, EnumWorldGenPass.TerrainFeatures, "standard");
            api.Event.GetWorldgenBlockAccessor(OnWorldGenBlockAccessor);

            // Traders are normally spawned by the meta-spawner block entities once their chunks
            // are loaded. Ensure one trader per building even if no player is around yet.
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
            {
                sapi.Event.RegisterGameTickListener(EnsureTradersTick, 5000);
            });
        }

        private void OnWorldGenBlockAccessor(IChunkProviderThread chunkProvider)
        {
            worldgenBlockAccessor = chunkProvider.GetBlockAccessor(false);
        }

        private void OnInitWorldGen()
        {
            try
            {
                var saveGame = sapi.WorldManager.SaveGame;
                var spawn = saveGame.DefaultSpawn;
                if (spawn != null)
                {
                    centerX = spawn.x;
                    centerZ = spawn.z;
                }
                else
                {
                    // Vanilla world spawn is the center of the map (see ServerMain.mapMiddleSpawnPos)
                    centerX = sapi.WorldManager.MapSizeX / 2;
                    centerZ = sapi.WorldManager.MapSizeZ / 2;
                }

                sapi.Logger.Notification($"[spawncamp] town center = {centerX}, {centerZ}");

                replaceWithBlockLayersBlockids = ResolveBlockLayerIds();

                ForceFlatLandform();
                BuildSlots();
                RegisterStructureProvider();
                built = true;
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[spawncamp] InitWorldGen failed: " + e);
            }
        }

        /// <summary>
        /// Forces the vanilla "veryflat" landform around the spawn, the same way the vanilla
        /// spawn-area treasure hunter structure creates its flat area. This must run during
        /// InitWorldGenerator, after GenMaps has cleared its force list.
        /// </summary>
        private void ForceFlatLandform()
        {
            try
            {
                var genMaps = sapi.ModLoader.GetModSystem<GenMaps>(true);
                if (genMaps == null)
                {
                    sapi.Logger.Warning("[spawncamp] GenMaps not found, cannot force flat landform");
                    return;
                }

                genMaps.ForceLandformAt(new ForceLandform
                {
                    CenterPos = new BlockPos(centerX, 0, centerZ),
                    Radius = LandformRadius,
                    LandformCode = "veryflat"
                });

                sapi.Logger.Notification($"[spawncamp] forced veryflat landform, radius {LandformRadius}");
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[spawncamp] ForceLandformAt failed: " + e);
            }
        }

        /// <summary>
        /// Block ids of the vanilla soil layers that should be replaced by the locally
        /// appropriate block layer, the same way vanilla worldgen structures do it.
        /// </summary>
        private int[] ResolveBlockLayerIds()
        {
            var ids = new List<int>();
            foreach (var code in new[] { "soil-low-normal", "soil-low-none" })
            {
                var block = sapi.World.GetBlock(new AssetLocation("game:" + code));
                if (block != null) ids.Add(block.BlockId);
            }
            return ids.Count > 0 ? ids.ToArray() : null;
        }

        private void RegisterStructureProvider()
        {
            try
            {
                var modSystem = sapi.ModLoader.GetModSystem<ModSystemWorldGenStructures>(true);
                if (modSystem == null)
                {
                    sapi.Logger.Warning("[spawncamp] ModSystemWorldGenStructures not found");
                    return;
                }
                modSystem.RegisterProvider(new TownStructureProvider(centerX, centerZ, townHalfExtent, sapi.WorldManager.MapSizeY));
                sapi.Logger.Notification("[spawncamp] registered town structure provider");
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[spawncamp] RegisterProvider failed: " + e);
            }
        }

        private void BuildSlots()
        {
            slots.Clear();

            // Center: the vanilla treasure hunter camp, containing the treasure hunter meta-spawner
            slots.Add(new TownSlot
            {
                Code = "treasurehunter",
                AssetPath = "worldgen/schematics/story/treasurehunter.json",
                GridX = 0,
                GridZ = 0,
                OffsetY = -1
            });

            // Eight traders around the center, clockwise starting north-west
            (string type, string suffix, int gx, int gz)[] traders = new[]
            {
                ("agriculture",   "agr", -1, -1),
                ("artisan",       "art",  0, -1),
                ("buildmaterials","bui",  1, -1),
                ("clothing",      "clo",  1,  0),
                ("commodities",   "com",  1,  1),
                ("furniture",     "fur",  0,  1),
                ("luxuries",      "lux", -1,  1),
                ("survivalgoods", "sur", -1,  0),
            };

            var buildingIndex = IndexTraderBuildings();
            var buildingRand = new LCGRandom((long)sapi.WorldManager.Seed + 7919);
            var usedStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in traders)
            {
                var building = PickTraderBuilding(buildingIndex, t.suffix, buildingRand, usedStyles);
                if (building == null)
                {
                    sapi.Logger.Error($"[spawncamp] no schematic found for trader type {t.type}");
                    continue;
                }

                slots.Add(new TownSlot
                {
                    Code = "trader-" + t.type,
                    Style = building.Style,
                    AssetPath = building.AssetPath,
                    GridX = t.gx,
                    GridZ = t.gz,
                    OffsetY = building.OffsetY,
                    Schematic = building.Schematic
                });
            }

            // Load the center camp schematic (the trader buildings are already loaded)
            var centerSlot = slots[0];
            if (centerSlot.Schematic == null)
            {
                centerSlot.Schematic = LoadSchematicAsset(centerSlot.AssetPath, centerSlot.OffsetY);
            }

            int maxSize = 0;
            foreach (var slot in slots)
            {
                if (slot.Schematic == null) continue;
                slot.SpawnerOffsets = FindSpawnerOffsets(slot.Schematic);
                maxSize = Math.Max(maxSize, Math.Max(slot.Schematic.SizeX, slot.Schematic.SizeZ));

                string styleInfo = slot.Style != null ? $", style={slot.Style}" : "";
                sapi.Logger.Notification(
                    $"[spawncamp] loaded {slot.Code}: {slot.Schematic.SizeX}x{slot.Schematic.SizeY}x{slot.Schematic.SizeZ}" +
                    $" offsetY={slot.OffsetY}{styleInfo}, spawners={slot.SpawnerOffsets.Count}");
            }

            if (maxSize == 0)
            {
                sapi.Logger.Error("[spawncamp] no usable schematics, town will not be generated");
                return;
            }

            int gap = Math.Max(1, config.Gap);
            cellSize = config.CellSize > 0 ? config.CellSize : maxSize + gap;
            if (cellSize < maxSize + gap)
            {
                sapi.Logger.Warning($"[spawncamp] configured CellSize {config.CellSize} is too small for a {maxSize} block building, using {maxSize + gap}");
                cellSize = maxSize + gap;
            }
            townHalfExtent = (int)Math.Ceiling(cellSize * 1.5 + maxSize / 2.0) + 4;

            sapi.Logger.Notification($"[spawncamp] layout: cellSize={cellSize}, maxBuildingSize={maxSize}, suppressionRadius={townHalfExtent}");
        }

        /// <summary>
        /// Lists all vanilla trader schematics grouped by trader type suffix (agr, art, ...).
        /// Only asset locations are collected here; the chosen schematics are loaded later.
        /// </summary>
        private Dictionary<string, List<(string style, string path)>> IndexTraderBuildings()
        {
            var result = new Dictionary<string, List<(string style, string path)>>();
            foreach (var suffix in TraderSuffixes)
            {
                result[suffix] = new List<(string style, string path)>();
            }

            try
            {
                var assets = sapi.Assets.GetManyInCategory("worldgen", "schematics/trader", "game", false);
                foreach (var asset in assets)
                {
                    if (asset?.Location == null) continue;

                    // path: worldgen/schematics/trader/<style>/<file>.json
                    var parts = asset.Location.Path.Split('/');
                    if (parts.Length < 5) continue;

                    string style = parts[3];
                    string file = parts[4];
                    if (!file.EndsWith(".json", StringComparison.Ordinal)) continue;

                    string name = file.Substring(0, file.Length - 5);
                    foreach (var suffix in TraderSuffixes)
                    {
                        if (name.EndsWith("-" + suffix, StringComparison.Ordinal))
                        {
                            result[suffix].Add((style, asset.Location.Path));
                            break;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[spawncamp] failed to index trader schematics: " + e);
            }

            return result;
        }

        /// <summary>
        /// Chooses one building for the given trader type, honouring the configured style.
        /// "random" picks a style from RandomStyles; any other value is a specific style folder.
        /// The choice is deterministic per world seed, so a world always gets the same town.
        /// </summary>
        private TraderBuilding PickTraderBuilding(
            Dictionary<string, List<(string style, string path)>> index,
            string suffix,
            LCGRandom rand,
            HashSet<string> usedStyles)
        {
            if (!index.TryGetValue(suffix, out var all) || all.Count == 0)
            {
                return null;
            }

            IEnumerable<(string style, string path)> pool;
            if (string.Equals(config.BuildingStyle, "random", StringComparison.OrdinalIgnoreCase))
            {
                var allowed = new HashSet<string>(config.RandomStyles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                pool = all.Where(x => allowed.Contains(x.style));
            }
            else
            {
                pool = all.Where(x => string.Equals(x.style, config.BuildingStyle, StringComparison.OrdinalIgnoreCase));
            }

            var candidates = pool.ToList();
            if (candidates.Count == 0)
            {
                sapi.Logger.Warning($"[spawncamp] no building for trader {suffix} with style '{config.BuildingStyle}', falling back to all styles");
                candidates = all;
            }

            // Prefer styles that are not used yet so the town shows as many different
            // styles as possible; fall back to the full candidate list when exhausted.
            var unused = candidates.Where(c => !usedStyles.Contains(c.style)).ToList();
            var pickPool = unused.Count > 0 ? unused : candidates;
            var pick = pickPool[rand.NextInt(pickPool.Count)];
            usedStyles.Add(pick.style);

            int offsetY = StyleOffsetY.TryGetValue(pick.style, out var oy) ? oy : -3;
            var sch = LoadSchematicAsset(pick.path, offsetY);
            if (sch == null)
            {
                return null;
            }

            return new TraderBuilding
            {
                Style = pick.style,
                AssetPath = pick.path,
                OffsetY = offsetY,
                Schematic = sch
            };
        }

        private BlockSchematicPartial LoadSchematicAsset(string path, int offsetY)
        {
            try
            {
                var asset = TryGetGameAsset(path);
                if (asset == null)
                {
                    sapi.Logger.Error($"[spawncamp] missing schematic asset {path}");
                    return null;
                }

                var sch = asset.ToObject<BlockSchematicPartial>();
                if (sch == null)
                {
                    sapi.Logger.Error($"[spawncamp] could not deserialize schematic {path}");
                    return null;
                }

                sch.Remap();
                sch.FromFile = asset.Location;
                sch.OffsetY = offsetY;
                sch.MaxYDiff = 3;
                sch.MaxBelowSealevel = 20;
                return sch;
            }
            catch (Exception e)
            {
                sapi.Logger.Error($"[spawncamp] failed to load {path}: {e}");
                return null;
            }
        }

        /// <summary>
        /// Returns the schematic-relative positions of all meta-spawner blocks. The camp is
        /// intended to have exactly one trader per building, so the vanilla spawner blocks are
        /// removed after placement and a single trader is spawned by EnsureTraders instead.
        /// </summary>
        private static List<BlockPos> FindSpawnerOffsets(BlockSchematicPartial sch)
        {
            var result = new List<BlockPos>();
            for (int i = 0; i < sch.Indices.Count; i++)
            {
                uint index = sch.Indices[i];
                int blockId = sch.BlockIds[i];
                if (!sch.BlockCodes.TryGetValue(blockId, out var code) || code == null) continue;
                if (code.Path != "meta-spawner") continue;

                int x = (int)(index & 0x3FF);
                int z = (int)((index >> 10) & 0x3FF);
                int y = (int)((index >> 20) & 0x3FF);
                result.Add(new BlockPos(x, y, z));
            }
            return result;
        }

        private void RemoveSpawners(IChunkColumnGenerateRequest request, TownSlot slot)
        {
            if (slot.SpawnerOffsets == null || slot.SpawnerOffsets.Count == 0) return;

            int chunkX1 = request.ChunkX * 32;
            int chunkZ1 = request.ChunkZ * 32;
            foreach (var off in slot.SpawnerOffsets)
            {
                int x = slot.Location.X1 + off.X;
                int y = slot.BaseY + off.Y;
                int z = slot.Location.Z1 + off.Z;
                if (x < chunkX1 || x >= chunkX1 + 32 || z < chunkZ1 || z >= chunkZ1 + 32) continue;
                worldgenBlockAccessor.SetBlock(0, new BlockPos(x, y, z));
            }
        }

        private IAsset TryGetGameAsset(string path)
        {
            // Built-in survival assets are exposed under the "game" domain
            foreach (var domain in new[] { "game", "survival" })
            {
                var asset = sapi.Assets.TryGet(new AssetLocation(domain, path));
                if (asset != null) return asset;
            }
            return null;
        }

        private void OnChunkColumnGen(IChunkColumnGenerateRequest request)
        {
            if (!built) return;

            try
            {
                int chunkX = request.ChunkX;
                int chunkZ = request.ChunkZ;
                int chunkX1 = chunkX * 32;
                int chunkZ1 = chunkZ * 32;
                var chunkCuboid = new Cuboidi(chunkX1, 0, chunkZ1, chunkX1 + 32, sapi.WorldManager.MapSizeY, chunkZ1 + 32);

                bool anyPlaced = false;
                bool centerPlaced = false;

                foreach (var slot in slots)
                {
                    if (slot.Schematic == null) continue;

                    if (slot.Location == null)
                    {
                        if (!ComputeSlotLocation(request, slot)) continue;
                    }

                    if (!slot.Location.Intersects(chunkCuboid)) continue;

                    worldgenBlockAccessor.BeginColumn();

                    var startPos = new BlockPos(slot.Location.X1, slot.BaseY, slot.Location.Z1);
                    int placed = slot.Schematic.PlacePartial(
                        request.Chunks,
                        worldgenBlockAccessor,
                        sapi.World,
                        chunkX,
                        chunkZ,
                        startPos,
                        EnumReplaceMode.ReplaceAll,
                        EnumStructurePlacement.Surface,
                        true,    // replace meta filler/pathway blocks so interiors become air
                        false,   // don't resolve imports
                        null,    // no rock type remaps
                        replaceWithBlockLayersBlockids,   // vanilla soil -> local block layers
                        null,    // no rock block
                        false);  // keep surface terrain blending

                    if (placed > 0)
                    {
                        anyPlaced = true;
                        if (slot.GridX == 0 && slot.GridZ == 0) centerPlaced = true;

                        if (slot.SpawnerWorldPositions == null && slot.SpawnerOffsets != null)
                        {
                            slot.SpawnerWorldPositions = new List<BlockPos>();
                            foreach (var off in slot.SpawnerOffsets)
                            {
                                slot.SpawnerWorldPositions.Add(new BlockPos(
                                    slot.Location.X1 + off.X,
                                    slot.BaseY + off.Y,
                                    slot.Location.Z1 + off.Z));
                            }
                        }

                        RemoveSpawners(request, slot);
                        AddGeneratedStructure(request, slot);

                        if (!slot.PlacementLogged)
                        {
                            slot.PlacementLogged = true;
                            sapi.Logger.Notification($"[spawncamp] placed {slot.Code}{(slot.Style != null ? " (" + slot.Style + ")" : "")} at {slot.Location}");
                        }
                    }
                }

                if (anyPlaced)
                {
                    ModStdWorldGen.UpdateHeightmap(request, worldgenBlockAccessor);
                }

                if (centerPlaced)
                {
                    AddClaimsOnce();
                }
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[spawncamp] chunk gen failed: " + e);
            }
        }

        private bool ComputeSlotLocation(IChunkColumnGenerateRequest request, TownSlot slot)
        {
            if (slot.Schematic == null) return false;

            lock (heightLock)
            {
                if (slot.Location != null) return true;

                int cellX = centerX + slot.GridX * cellSize;
                int cellZ = centerZ + slot.GridZ * cellSize;
                int startX = cellX - slot.Schematic.SizeX / 2;
                int startZ = cellZ - slot.Schematic.SizeZ / 2;

                // All buildings share one terrain height. Reading the height separately for
                // each building could put some of them several blocks into the ground when the
                // first chunk they touch is not the chunk of their own center column.
                if (townBaseY == int.MinValue)
                {
                    int lx = GameMath.Clamp(centerX - request.ChunkX * 32, 0, 31);
                    int lz = GameMath.Clamp(centerZ - request.ChunkZ * 32, 0, 31);
                    ushort[] heightMap = request.Chunks[0].MapChunk.WorldGenTerrainHeightMap;
                    int terrainY = heightMap[lz * 32 + lx];
                    townBaseY = terrainY > 0 ? terrainY : sapi.World.SeaLevel;
                    sapi.Logger.Notification($"[spawncamp] town base height = {townBaseY} (from chunk {request.ChunkX},{request.ChunkZ})");
                }

                slot.BaseY = townBaseY + slot.OffsetY;
                slot.Location = new Cuboidi(
                    startX, slot.BaseY, startZ,
                    startX + slot.Schematic.SizeX, slot.BaseY + slot.Schematic.SizeY, startZ + slot.Schematic.SizeZ);

                return true;
            }
        }

        private void AddGeneratedStructure(IChunkColumnGenerateRequest request, TownSlot slot)
        {
            var mapRegion = request.Chunks[0].MapChunk.MapRegion;
            string code = "spawncamp:" + slot.Code;
            if (mapRegion.GeneratedStructures.Any(s => s.Code == code)) return;

            mapRegion.AddGeneratedStructures(new[]
            {
                new GeneratedStructure
                {
                    Code = code,
                    Group = "spawncamp",
                    Location = slot.Location.Clone(),
                    SuppressTreesAndShrubs = true,
                    SuppressRivulets = true
                }
            });
        }

        private void AddClaimsOnce()
        {
            if (claimsAdded) return;
            lock (claimLock)
            {
                if (claimsAdded) return;
                claimsAdded = true;

                foreach (var slot in slots)
                {
                    if (slot.Location == null) continue;

                    try
                    {
                        sapi.World.Claims.Add(new LandClaim
                        {
                            Areas = new List<Cuboidi> { slot.Location.Clone() },
                            ProtectionLevel = 10,
                            LastKnownOwnerName = "Spawn Camp",
                            Description = "Spawn Camp - " + slot.Code,
                            AllowUseEveryone = false,
                            AllowTraverseEveryone = true
                        });
                    }
                    catch (Exception e)
                    {
                        sapi.Logger.Error($"[spawncamp] failed to add claim for {slot.Code}: {e}");
                    }
                }

                sapi.Logger.Notification("[spawncamp] added land claims for the town");
            }
        }

        /// <summary>
        /// Ensure that every town building has its trader. Runs a few times after the world is
        /// ready, because trader chunks may not be loaded yet on a dedicated server without players.
        /// </summary>
        private void EnsureTradersTick(float dt)
        {
            if (tradersEnsured || !built) return;

            if (EnsureTradersOnce())
            {
                tradersEnsured = true;
                int traderCount = sapi.World.LoadedEntities.Values.Count(e =>
                    e.Code != null && e.Code.Path.StartsWith("trader") &&
                    Math.Abs(e.Pos.X - centerX) <= 45 && Math.Abs(e.Pos.Z - centerZ) <= 45);
                int claimCount = sapi.World.Claims.All.Count(c => c.LastKnownOwnerName == "Spawn Camp");
                sapi.Logger.Notification($"[spawncamp] town ready: {traderCount} traders, {claimCount} claims");
                return;
            }

            if (++ensureAttempts > 12)
            {
                tradersEnsured = true;
                sapi.Logger.Warning("[spawncamp] could not ensure all town traders, leaving it to the spawner block entities");
            }
        }

        private bool EnsureTradersOnce()
        {
            try
            {
                var loaded = sapi.World.LoadedEntities.Values
                    .Where(e => e.Code != null && e.Code.Path.StartsWith("trader"))
                    .ToList();

                foreach (var slot in slots)
                {
                    int cellX = centerX + slot.GridX * cellSize;
                    int cellZ = centerZ + slot.GridZ * cellSize;

                    // The trader may not have been spawned yet if its chunk is not loaded
                    if (sapi.WorldManager.GetChunk(cellX / 32, 3, cellZ / 32) == null)
                    {
                        try { sapi.WorldManager.LoadChunkColumnPriority(cellX / 32, cellZ / 32); }
                        catch (Exception e) { sapi.Logger.Warning("[spawncamp] chunk load request failed: " + e.Message); }
                        return false;
                    }

                    string type = slot.Code == "treasurehunter" ? "treasurehunter" : slot.Code.Substring("trader-".Length);
                    bool present = loaded.Any(e =>
                        e.Code.Path.Contains("-" + type + "-") &&
                        Math.Abs(e.Pos.X - cellX) < 40 &&
                        Math.Abs(e.Pos.Z - cellZ) < 40);
                    if (present) continue;

                    if (!SpawnTrader(slot, type, cellX, cellZ)) return false;
                }

                return true;
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[spawncamp] ensure traders failed: " + e);
                return false;
            }
        }

        private bool SpawnTrader(TownSlot slot, string type, int cellX, int cellZ)
        {
            var spot = FindSpawnSpot(slot, cellX, cellZ);
            if (spot == null)
            {
                sapi.Logger.Warning($"[spawncamp] no spawn spot for {slot.Code} around {cellX},{cellZ}");
                return false;
            }

            string gender = sapi.World.Rand.Next(2) == 0 ? "male" : "female";
            var props = sapi.World.GetEntityType(new AssetLocation("game:trader-" + gender + "-" + type + "-temperate"));
            if (props == null)
            {
                sapi.Logger.Warning($"[spawncamp] no entity type for trader {type}");
                return false;
            }

            var ent = sapi.World.ClassRegistry.CreateEntity(props);
            ent.Pos.SetPos(spot[0] + 0.5, spot[1], spot[2] + 0.5);
            ent.Pos.Yaw = (float)sapi.World.Rand.NextDouble() * GameMath.TWOPI;
            sapi.World.SpawnEntity(ent);

            sapi.Logger.Notification($"[spawncamp] spawned {props.Code} at {spot[0]},{spot[1]},{spot[2]}");
            return true;
        }

        /// <summary>
        /// Finds a standing position for a trader. Vanilla spawner blocks are located inside the
        /// building, so their position is used first: this puts the trader on the interior floor
        /// instead of on the roof (or in a tree above the building).
        /// </summary>
        private int[] FindSpawnSpot(TownSlot slot, int cellX, int cellZ)
        {
            if (slot.SpawnerWorldPositions != null)
            {
                foreach (var sp in slot.SpawnerWorldPositions)
                {
                    var spot = FindStandingSpotAt(sp.X, sp.Z, sp.Y + 2);
                    if (spot != null) return spot;
                }
            }

            return FindSpawnSpotArea(slot, cellX, cellZ);
        }

        private int[] FindStandingSpotAt(int x, int z, int yHint)
        {
            var ba = sapi.World.BlockAccessor;
            for (int y = yHint; y >= yHint - 8; y--)
            {
                if (y <= 0) break;
                var block = ba.GetBlock(new BlockPos(x, y, z));
                var below = ba.GetBlock(new BlockPos(x, y - 1, z));
                if (block == null || below == null) continue;
                if (IsFree(block) && IsSolid(below)) return new[] { x, y, z };
            }

            // Try the four direct neighbours of the spawner as well
            int[][] neighbours = { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 } };
            foreach (var d in neighbours)
            {
                for (int y = yHint; y >= yHint - 8; y--)
                {
                    if (y <= 0) break;
                    var block = ba.GetBlock(new BlockPos(x + d[0], y, z + d[1]));
                    var below = ba.GetBlock(new BlockPos(x + d[0], y - 1, z + d[1]));
                    if (block == null || below == null) continue;
                    if (IsFree(block) && IsSolid(below)) return new[] { x + d[0], y, z + d[1] };
                }
            }

            return null;
        }

        private int[] FindSpawnSpotArea(TownSlot slot, int cellX, int cellZ)
        {
            var ba = sapi.World.BlockAccessor;

            int halfX = slot.Schematic != null ? Math.Max(1, slot.Schematic.SizeX / 2 - 1) : 4;
            int halfZ = slot.Schematic != null ? Math.Max(1, slot.Schematic.SizeZ / 2 - 1) : 4;
            halfX = Math.Min(halfX, 7);
            halfZ = Math.Min(halfZ, 7);

            var offsets = new List<(int dx, int dz)>();
            for (int r = 1; r <= Math.Max(halfX, halfZ); r++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    for (int dz = -r; dz <= r; dz++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r) continue;
                        if (Math.Abs(dx) > halfX || Math.Abs(dz) > halfZ) continue;
                        offsets.Add((dx, dz));
                    }
                }
            }

            // Scan from low to high. This finds the interior floor before the roof, and never
            // picks a spot in a tree canopy. Starting just below sea level avoids cave floors.
            int startY = Math.Max(1, sapi.World.SeaLevel - 5);
            int endY = sapi.World.SeaLevel + 40;

            foreach (var off in offsets)
            {
                int x = cellX + off.dx;
                int z = cellZ + off.dz;
                for (int y = startY; y <= endY; y++)
                {
                    var block = ba.GetBlock(new BlockPos(x, y, z));
                    var below = ba.GetBlock(new BlockPos(x, y - 1, z));
                    if (block == null || below == null) continue;
                    if (IsFree(block) && IsSolid(below)) return new[] { x, y, z };
                }
            }

            sapi.Logger.Warning($"[spawncamp] spot search failed for {slot.Code} around {cellX},{cellZ}");
            return null;
        }

        private static bool IsFree(Block block)
        {
            return block.CollisionBoxes == null || block.CollisionBoxes.Length == 0;
        }

        private static bool IsSolid(Block block)
        {
            return block.CollisionBoxes != null && block.CollisionBoxes.Length > 0;
        }

        /// <summary>
        /// Blocks vanilla structure and vegetation generation inside the town area.
        /// </summary>
        private class TownStructureProvider : IStructureProvider
        {
            private readonly int cx;
            private readonly int cz;
            private readonly int half;
            private readonly GeneratedStructure location;

            public TownStructureProvider(int cx, int cz, int half, int mapSizeY)
            {
                this.cx = cx;
                this.cz = cz;
                this.half = half;
                location = new GeneratedStructure
                {
                    Code = "spawncamp:town",
                    Group = "spawncamp",
                    Location = new Cuboidi(cx - half, 0, cz - half, cx + half, mapSizeY, cz + half),
                    SuppressTreesAndShrubs = true,
                    SuppressRivulets = true
                };
            }

            public IStructureLocation GetBlockingStructureAt(int x, int z, int category)
            {
                if (Math.Abs(x - cx) <= half && Math.Abs(z - cz) <= half)
                {
                    return location;
                }
                return null;
            }
        }
    }
}
