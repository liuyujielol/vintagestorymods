using Vintagestory.API.Common;

namespace SlotMachine
{
    /// <summary>
    /// The placed slot machine. Right-clicking it (with a rusty gear in hand) starts a spin.
    /// The actual spin and reward logic lives in <see cref="BlockEntitySlotMachine"/> on the server.
    /// </summary>
    public class BlockSlotMachine : Block
    {
        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            if (!world.Claims.TryAccess(byPlayer, blockSel.Position, EnumBlockAccessFlags.Use))
            {
                return false;
            }

            if (world.Side == EnumAppSide.Server &&
                world.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntitySlotMachine be)
            {
                be.TriggerSpin(byPlayer);
            }

            // Returning true also makes the client sync this interaction to the server.
            return true;
        }
    }
}
