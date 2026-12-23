using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SlotMachine
{
    /// <summary>
    /// Defines the starter items granted once per player in the Skyblock world preset:
    /// 500 rusty gears for the slot machine and 32 large wooden trunks for storage.
    /// </summary>
    public static class SkyblockStarterKit
    {
        public const string GearCode = "game:gear-rusty";
        public const string TrunkCode = "game:trunk-east";
        public const string TrunkTypeAttribute = "type";
        public const string TrunkType = "normal-generic";

        public const int GearCount = 500;
        public const int TrunkCount = 32;

        /// <summary>
        /// Builds the starter item stacks. Returns false (and an error message) when the
        /// base-game gear item or large trunk block cannot be resolved, so the caller can
        /// avoid marking a player as granted without actually handing out the kit.
        /// </summary>
        public static bool TryBuildStarterStacks(ICoreAPI api, out List<ItemStack> stacks, out string error)
        {
            stacks = new List<ItemStack>();
            error = null;

            if (api?.World == null)
            {
                error = "server API is not available";
                return false;
            }

            Item gear = api.World.GetItem(new AssetLocation(GearCode));
            if (gear == null || gear.Id == 0 || gear.Code == null)
            {
                error = "missing item " + GearCode;
                return false;
            }

            Block trunk = api.World.GetBlock(new AssetLocation(TrunkCode));
            if (trunk == null || trunk.Id == 0 || trunk.Code == null)
            {
                error = "missing block " + TrunkCode;
                return false;
            }

            AddSplitStacks(stacks, gear, GearCount, null);
            Dictionary<string, string> trunkAttributes = new Dictionary<string, string>
            {
                { TrunkTypeAttribute, TrunkType }
            };
            AddSplitStacks(stacks, trunk, TrunkCount, trunkAttributes);
            return true;
        }

        private static void AddSplitStacks(
            List<ItemStack> stacks,
            CollectibleObject collectible,
            int total,
            Dictionary<string, string> attributes)
        {
            int maxStack = Math.Max(1, collectible.MaxStackSize);
            int remaining = total;
            while (remaining > 0)
            {
                int count = Math.Min(remaining, maxStack);
                ItemStack stack = new ItemStack(collectible, count);
                if (attributes != null)
                {
                    foreach (KeyValuePair<string, string> pair in attributes)
                    {
                        stack.Attributes.SetString(pair.Key, pair.Value);
                    }
                }

                stacks.Add(stack);
                remaining -= count;
            }
        }

        /// <summary>
        /// Gives the stacks to the player's inventory. Any stack that does not fit is dropped
        /// at the player's feet (or at the world default spawn position if the player entity
        /// is not available). Returns the number of dropped stacks.
        /// </summary>
        public static int DeliverStacks(ICoreServerAPI api, IPlayer player, List<ItemStack> stacks, out string error)
        {
            error = null;
            int dropped = 0;
            if (api?.World == null || stacks == null) return 0;

            foreach (ItemStack stack in stacks)
            {
                if (player?.InventoryManager != null &&
                    player.InventoryManager.TryGiveItemstack(stack, true))
                {
                    continue;
                }

                try
                {
                    Vec3d pos = GetDropPosition(api, player);
                    api.World.SpawnItemEntity(stack, pos);
                    dropped++;
                }
                catch (Exception e)
                {
                    error = "could not drop " + stack?.Collectible?.Code + ": " + e.Message;
                    api.Logger.Error("[slotmachine] skyblock starter kit: " + error);
                }
            }

            return dropped;
        }

        public static Vec3d GetDropPosition(ICoreServerAPI api, IPlayer player)
        {
            if (player?.Entity != null)
            {
                return new Vec3d(player.Entity.Pos.X, player.Entity.Pos.Y + 0.25, player.Entity.Pos.Z);
            }

            EntityPos spawn = api?.World?.DefaultSpawnPosition;
            if (spawn != null)
            {
                return new Vec3d(spawn.X + 0.5, spawn.Y + 1.0, spawn.Z + 0.5);
            }

            return new Vec3d(0.5, 64, 0.5);
        }
    }

    /// <summary>
    /// Persistent per-world set of player UIDs that already received the Skyblock starter kit.
    /// Stored as UTF-8 lines in the save game, so it is shared by all players and survives restarts.
    /// </summary>
    public sealed class StarterKitClaims
    {
        public const string DefaultSaveGameKey = "slotmachine-skyblock-starter-kit-v1";

        private readonly string saveGameKey;
        private readonly HashSet<string> granted = new HashSet<string>(StringComparer.Ordinal);

        public StarterKitClaims(string saveGameKey = DefaultSaveGameKey)
        {
            if (string.IsNullOrEmpty(saveGameKey)) throw new ArgumentException("save game key must not be empty", nameof(saveGameKey));
            this.saveGameKey = saveGameKey;
        }

        public string SaveGameKey => saveGameKey;
        public int Count => granted.Count;

        public bool HasGranted(string playerUid)
        {
            return !string.IsNullOrEmpty(playerUid) && granted.Contains(playerUid);
        }

        public void Load(ISaveGame saveGame)
        {
            granted.Clear();
            if (saveGame == null) return;

            byte[] data = saveGame.GetData(saveGameKey);
            if (data == null || data.Length == 0) return;

            string text = Encoding.UTF8.GetString(data);
            foreach (string rawLine in text.Split('\n'))
            {
                string uid = rawLine.Trim();
                if (uid.Length > 0) granted.Add(uid);
            }
        }

        /// <summary>Records and persists the player UID. Returns false if it was already recorded.</summary>
        public bool MarkGranted(ISaveGame saveGame, string playerUid)
        {
            if (string.IsNullOrEmpty(playerUid)) return false;
            if (!granted.Add(playerUid)) return false;

            if (saveGame != null)
            {
                string text = string.Join("\n", granted);
                saveGame.StoreData(saveGameKey, Encoding.UTF8.GetBytes(text));
            }

            return true;
        }
    }

    /// <summary>
    /// Server-side Skyblock starter kit system. Hooks the player join event (players can
    /// join and leave in any order) and grants the starter items on the first join per player
    /// in a Skyblock world only.
    /// </summary>
    public class SkyblockStarterKitSystem : ModSystem
    {
        private ICoreServerAPI sapi;
        private StarterKitClaims claims;
        private bool claimsLoaded;

        public StarterKitClaims Claims => claims;

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            sapi = api;

            claims = new StarterKitClaims();
            api.Event.PlayerNowPlaying += OnPlayerNowPlaying;
        }

        public static bool IsSkyblockWorldType(string worldType, string playStyleCode)
        {
            return string.Equals(worldType, SkyblockWorldGen.WorldType, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(playStyleCode, SkyblockWorldGen.WorldType, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSkyblockWorld(ICoreServerAPI api)
        {
            if (api?.WorldManager == null) return false;
            ISaveGame saveGame = api.WorldManager.SaveGame;
            string worldType = saveGame?.WorldType;
            string playStyleCode = api.WorldManager.CurrentPlayStyle?.Code;
            return IsSkyblockWorldType(worldType, playStyleCode);
        }

        private void OnPlayerNowPlaying(IServerPlayer player)
        {
            if (player == null || sapi == null) return;
            if (!IsSkyblockWorld(sapi)) return;

            try
            {
                GrantStarterKit(player);
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[slotmachine] failed to grant skyblock starter kit to " + player.PlayerName + ": " + e);
            }
        }

        /// <summary>
        /// Grants the starter kit to the player once per world save. Returns true only when
        /// this call actually delivered the kit. Public so development tests can exercise the
        /// delivery/persistence path without a connected client.
        /// </summary>
        public bool GrantStarterKit(IServerPlayer player)
        {
            if (sapi == null || player == null) return false;

            ISaveGame saveGame = sapi.WorldManager?.SaveGame;
            if (saveGame == null)
            {
                sapi.Logger.Error("[slotmachine] skyblock starter kit: save game data is not available yet");
                return false;
            }
            if (claims == null) claims = new StarterKitClaims();
            if (!claimsLoaded)
            {
                // Load lazily on the first join (the save game may not have been ready during
                // StartServerSide on every server start path).
                claims.Load(saveGame);
                claimsLoaded = true;
            }

            string playerUid = player.PlayerUID;
            if (string.IsNullOrEmpty(playerUid)) return false;
            if (claims.HasGranted(playerUid)) return false;

            if (!SkyblockStarterKit.TryBuildStarterStacks(sapi, out List<ItemStack> stacks, out string buildError))
            {
                sapi.Logger.Error("[slotmachine] skyblock starter kit unavailable: " + buildError);
                return false;
            }

            int dropped = SkyblockStarterKit.DeliverStacks(sapi, player, stacks, out string deliveryError);
            if (deliveryError != null)
            {
                sapi.Logger.Error("[slotmachine] skyblock starter kit delivery issue: " + deliveryError);
            }

            claims.MarkGranted(saveGame, playerUid);
            SlotMachineModSystem.NotifyPlayer(player, "msg-skyblock-starter-kit",
                SkyblockStarterKit.GearCount, SkyblockStarterKit.TrunkCount);
            sapi.Logger.Notification(
                "[slotmachine] granted skyblock starter kit to " + player.PlayerName + " (" + playerUid +
                "): " + SkyblockStarterKit.GearCount + " rusty gears, " + SkyblockStarterKit.TrunkCount +
                " large wooden trunks" + (dropped > 0 ? ", dropped " + dropped + " stack(s) near the player" : ""));
            return true;
        }
    }
}
