namespace SlotMachine
{
    /// <summary>
    /// Mod configuration, stored in <c>VintagestoryData/ModConfig/slotmachine.json</c>.
    /// Only the relative weights of the four outcomes live here. The actual reward
    /// entries are in the four editable text lists under <c>ModConfig/slotmachine/</c>.
    /// </summary>
    public class SlotMachineConfig
    {
        // ---- outcome weights (any non-negative numbers, normalised at runtime) ----
        public double WeightThreeGears = 15;
        public double WeightThreeTurnips = 70;
        public double WeightThreeLocusts = 14;
        public double WeightMixed = 1;

        /// <summary>Returns a usable, finite and non-negative weight.</summary>
        public static double SanitizeWeight(double value)
        {
            return double.IsFinite(value) && value > 0 ? value : 0;
        }

        public double TotalWeight =>
            SanitizeWeight(WeightThreeGears) +
            SanitizeWeight(WeightThreeTurnips) +
            SanitizeWeight(WeightThreeLocusts) +
            SanitizeWeight(WeightMixed);

        public override string ToString()
        {
            return "weights: gears=" + WeightThreeGears +
                   ", turnips=" + WeightThreeTurnips +
                   ", locusts=" + WeightThreeLocusts +
                   ", mixed=" + WeightMixed;
        }
    }
}
