namespace SlotMachine
{
    /// <summary>
    /// The four possible results of a spin. The numeric values are sent to clients in a
    /// block entity packet, so do not reorder them.
    /// </summary>
    public enum SlotOutcome
    {
        ThreeGears = 0,
        ThreeTurnips = 1,
        ThreeLocusts = 2,
        Mixed = 3
    }
}
