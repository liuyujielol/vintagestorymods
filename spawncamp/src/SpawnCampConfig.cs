using System;

namespace SpawnCamp
{
    /// <summary>
    /// Mod configuration, stored in <c>VintagestoryData/ModConfig/spawncamp.json</c>.
    /// It is created with defaults on first start.
    /// </summary>
    public class SpawnCampConfig
    {
        /// <summary>
        /// Building style for the eight trader buildings.
        /// Use "plains" (default) for the classic look, or "random" to pick a style for
        /// every building from <see cref="RandomStyles"/>. Any other value is treated as a
        /// specific style folder name, e.g. "forest", "cold", "repurposed".
        /// </summary>
        public string BuildingStyle = "plains";

        /// <summary>
        /// Styles to choose from when <see cref="BuildingStyle"/> is "random".
        /// The default list excludes styles that are not meant to stand on flat ground:
        /// "repurposed" (a cellar / basement ruin), "treehouse" (built on trees) and
        /// "outpost" (much larger than the other buildings). They can still be added manually.
        /// </summary>
        public string[] RandomStyles = new string[]
        {
            "forest", "shallow", "hotdry", "cold", "plains"
        };

        /// <summary>
        /// Size of one cell of the 3x3 grid. 0 means "automatic": the largest chosen
        /// building plus <see cref="Gap"/>. A configured value smaller than a chosen
        /// building is automatically raised so buildings never overlap.
        /// </summary>
        public int CellSize = 0;

        /// <summary>
        /// Minimum gap between two neighbouring buildings in blocks (at least 1).
        /// </summary>
        public int Gap = 1;

        public override string ToString()
        {
            return $"BuildingStyle={BuildingStyle}, RandomStyles=[{string.Join(",", RandomStyles ?? Array.Empty<string>())}], CellSize={CellSize}, Gap={Gap}";
        }
    }
}
