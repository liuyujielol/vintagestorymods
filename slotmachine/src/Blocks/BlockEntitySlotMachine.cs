using System;
using System.Text;
using SlotMachine.Animation;
using SlotMachine.Interaction;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace SlotMachine.Blocks
{
    public class BlockEntitySlotMachine : BlockEntity
    {
        private const string AnimationCacheKey = "slotmachine";
        private const string LastOutcomeTreeKey = "slotmachineLastOutcome";
        private const int MaxClientRestoreAttempts = 50;

        private readonly object animationInitLock = new object();

        // Server side: a spin has been started and its reward callback has not finished yet.
        private bool spinInProgress;

        // Server side: when the current spin may be followed by another one.
        private long nextSpinAllowedMs;

        // Persisted in the block entity tree attributes and synced to clients, so the
        // held result survives world reloads and is shown to players loading the chunk later.
        private int lastOutcome = -1;

        // Client side: outcome received from block entity data before the animator was ready.
        private int pendingClientOutcome = -1;
        private bool clientRestoreQueued;
        private int clientRestoreAttempts;

        public SlotOutcome? LastOutcome
        {
            get
            {
                int value = lastOutcome;
                return IsValidOutcome(value) ? (SlotOutcome)value : (SlotOutcome?)null;
            }
        }

        public override void Initialize(ICoreAPI api)
        {
            base.Initialize(api);
            EnsureAnimator();

            if (api.Side == EnumAppSide.Client)
            {
                ScheduleClientRestore();
            }
        }

        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tessThreadTesselator)
        {
            EnsureAnimator();
            if (Api?.Side == EnumAppSide.Client)
            {
                // If the shape/animator was not ready in Initialize(), the restore task
                // deferred itself; schedule it again once the renderer exists.
                ScheduleClientRestore();
            }

            return base.OnTesselation(mesher, tessThreadTesselator);
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetInt(LastOutcomeTreeKey, lastOutcome);
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            base.FromTreeAttributes(tree, worldAccessForResolve);

            int stored = tree == null ? -1 : tree.GetInt(LastOutcomeTreeKey, -1);
            lastOutcome = IsValidOutcome(stored) ? stored : -1;

            if (worldAccessForResolve?.Side == EnumAppSide.Client && Api == null && lastOutcome >= 0)
            {
                // Initial block entity load on the client (before Initialize): restore the
                // held outcome pose once the animator is available. Live updates while the
                // block entity is already loaded are animated by the spin packet instead.
                pendingClientOutcome = lastOutcome;
                clientRestoreAttempts = 0;
            }
        }

        /// <summary>
        /// BEBehaviorAnimatable only creates an empty AnimationUtil. Vanilla animated block
        /// entities initialize the animator explicitly (see BlockEntityResonator and
        /// BlockEntityBaseReturnTeleporter). Without it StartAnimation is never rendered and
        /// BEBehaviorAnimatable.OnTesselation hides the normal chunk mesh as soon as an
        /// animation becomes active, which makes the block disappear.
        /// </summary>
        private void EnsureAnimator()
        {
            if (Api?.Side != EnumAppSide.Client) return;

            BlockEntityAnimationUtil animUtil = GetBehavior<BEBehaviorAnimatable>()?.animUtil;
            if (animUtil == null || animUtil.animator != null) return;

            lock (animationInitLock)
            {
                if (animUtil.animator != null) return;
                if (Block?.Shape == null) return;

                _ = animUtil.InitializeAnimator(
                    AnimationCacheKey,
                    (Shape)null,
                    (ITexPositionSource)null,
                    new Vec3f(0f, Block.Shape.rotateY, 0f));
            }
        }

        /// <summary>
        /// Handles a right-click interaction on the server:
        ///   - <c>game:gear-rusty</c> starts a spin (one gear is consumed, cooldown applies)
        ///   - red meat / bushmeat is exchanged for rusty gears (independent of the spin cooldown)
        ///   - every other item is rejected without consuming anything
        /// </summary>
        public void HandleInteraction(IPlayer byPlayer)
        {
            if (Api?.Side != EnumAppSide.Server || byPlayer == null) return;

            SlotMachineModSystem mod = Api.ModLoader.GetModSystem<SlotMachineModSystem>();
            if (mod == null) return;

            ItemSlot slot = byPlayer.InventoryManager?.ActiveHotbarSlot;
            ItemStack held = slot?.Itemstack;

            if (SlotMachineRules.IsAcceptedCoin(held))
            {
                StartSpin(byPlayer, slot, mod);
                return;
            }

            ExchangeKind kind = SlotMachineRules.ClassifyExchangeInput(held);
            int payout = ExchangeRules.GetPayout(kind, mod.Config);
            if (kind != ExchangeKind.None)
            {
                if (payout > 0)
                {
                    mod.ExchangeService?.TryExchange(Pos, byPlayer, slot, kind, payout);
                }
                else
                {
                    SlotMachineModSystem.NotifyPlayer(byPlayer, "msg-exchange-disabled");
                }
                return;
            }

            SlotMachineModSystem.NotifyPlayer(byPlayer, "msg-need-coin");
        }

        private void StartSpin(IPlayer byPlayer, ItemSlot slot, SlotMachineModSystem mod)
        {
            long now = Api.World.ElapsedMilliseconds;
            if (SlotMachineRules.IsBusy(spinInProgress, now, nextSpinAllowedMs))
            {
                SlotMachineModSystem.NotifyPlayer(byPlayer, "msg-busy");
                return;
            }

            if (slot == null)
            {
                SlotMachineModSystem.NotifyPlayer(byPlayer, "msg-need-coin");
                return;
            }

            // Consume one rusty gear atomically. Only a successful TakeOut starts the spin.
            ItemStack consumed = slot.TakeOut(1);
            if (consumed == null)
            {
                SlotMachineModSystem.NotifyPlayer(byPlayer, "msg-need-coin");
                return;
            }
            slot.MarkDirty();

            SlotOutcome outcome = mod.RollOutcome(Api.World.Rand);

            spinInProgress = true;
            nextSpinAllowedMs = now + SlotMachineModSystem.SpinCooldownMs;
            lastOutcome = (int)outcome;
            MarkDirty(); // persist the outcome and sync the block entity data

            // Tell every client with this chunk loaded to play the matching reel animation.
            ((ICoreServerAPI)Api).Network.BroadcastBlockEntityPacket(
                Pos, SlotMachineModSystem.SpinPacketId, new byte[] { (byte)outcome });

            // Apply the reward once the reels have stopped. The player is resolved again by
            // UID at callback time, so disconnects/reconnects during the delay are safe.
            BlockPos pos = Pos.Copy();
            string playerUid = byPlayer.PlayerUID;
            Api.World.RegisterCallback(_ => CompleteSpin(pos, playerUid, outcome), SlotMachineModSystem.RewardDelayMs);
        }

        private void CompleteSpin(BlockPos pos, string playerUid, SlotOutcome outcome)
        {
            try
            {
                SlotMachineModSystem mod = Api?.ModLoader.GetModSystem<SlotMachineModSystem>();
                mod?.ApplyOutcome(pos, playerUid, outcome);
            }
            catch (Exception e)
            {
                Api?.Logger.Error("[slotmachine] failed to apply outcome " + outcome + " for player " + playerUid + ": " + e);
            }
            finally
            {
                spinInProgress = false;
            }
        }

        public override void OnReceivedServerPacket(int packetId, byte[] packetData)
        {
            base.OnReceivedServerPacket(packetId, packetData);

            if (packetId != SlotMachineModSystem.SpinPacketId || packetData == null || packetData.Length < 1) return;
            if (Api?.Side != EnumAppSide.Client) return;

            int rawOutcome = packetData[0];
            if (!IsValidOutcome(rawOutcome)) return;
            PlaySpinAnimation((SlotOutcome)rawOutcome);
        }

        private void PlaySpinAnimation(SlotOutcome outcome)
        {
            BEBehaviorAnimatable animatable = GetBehavior<BEBehaviorAnimatable>();
            if (animatable?.animUtil == null)
            {
                // The client side block entity behavior may not be ready yet; nothing to animate.
                return;
            }

            EnsureAnimator();
            if (animatable.animUtil.animator == null)
            {
                // Never put an animation into the active dictionary when its renderer was not
                // initialized: the Animatable behavior would hide the normal chunk mesh and
                // leave the machine invisible.
                return;
            }

            // The live spin packet takes precedence over a pending restore.
            pendingClientOutcome = -1;
            clientRestoreAttempts = 0;

            // A previous spin holds its animation on the final frame. SpinAnimation.Reset()
            // removes it from the active dictionary AND resets the animator's RunningAnimation,
            // so starting the same outcome again in this tick actually replays from frame 0.
            SpinAnimation.Start(animatable.animUtil, outcome);
        }

        private void ScheduleClientRestore()
        {
            if (Api?.Side != EnumAppSide.Client || pendingClientOutcome < 0 || clientRestoreQueued) return;
            if (!(Api is ICoreClientAPI capi)) return;

            clientRestoreQueued = true;
            capi.Event.EnqueueMainThreadTask(RestoreClientAnimation, "slotmachine-restore");
        }

        private void RestoreClientAnimation()
        {
            clientRestoreQueued = false;
            if (Api?.Side != EnumAppSide.Client || pendingClientOutcome < 0) return;

            EnsureAnimator();
            BEBehaviorAnimatable animatable = GetBehavior<BEBehaviorAnimatable>();
            if (animatable?.animUtil == null || animatable.animUtil.animator == null)
            {
                if (clientRestoreAttempts++ < MaxClientRestoreAttempts && Api is ICoreClientAPI capi)
                {
                    capi.Event.RegisterCallback(_ => ScheduleClientRestore(), 100);
                }
                else
                {
                    pendingClientOutcome = -1;
                    clientRestoreAttempts = 0;
                }
                return;
            }

            int outcome = pendingClientOutcome;
            pendingClientOutcome = -1;
            clientRestoreAttempts = 0;
            if (IsValidOutcome(outcome))
            {
                SpinAnimation.Start(animatable.animUtil, (SlotOutcome)outcome);
            }
        }

        private static bool IsValidOutcome(int value)
        {
            return value >= (int)SlotOutcome.ThreeGears && value <= (int)SlotOutcome.Mixed;
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
        {
            base.GetBlockInfo(forPlayer, dsc);
            dsc.AppendLine(Lang.Get("slotmachine:blockinfo-slotmachine"));
        }
    }
}
