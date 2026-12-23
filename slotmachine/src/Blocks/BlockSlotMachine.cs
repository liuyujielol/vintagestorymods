using Vintagestory.API.Common;

namespace SlotMachine.Blocks
{
    /// <summary>
    /// The placed slot machine. Right-clicking it with a rusty gear starts a spin;
    /// red meat and bushmeat are exchanged for rusty gears by the block entity on the server.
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
                be.HandleInteraction(byPlayer);
            }

            // Returning true also makes the client sync this interaction to the server.
            return true;
        }
    }
}
