using UnityEngine;

namespace WheatFarm.Core.Data
{
    [CreateAssetMenu(fileName = "Plant_", menuName = "WheatFarm/PlantData")]
    public class PlantData : ScriptableObject
    {
        [Header("Identity")]
        public string PlantId;
        public string DisplayName;
        public PlantCategory Category;

        [Header("Visuals")]
        public Mesh Mesh;
        public Material Material;
        [Tooltip("Must match the material's _Id property. Each unique MeshId = separate draw call.")]
        public int MeshId = 1;
        public Vector2 ScaleRange = new(0.8f, 1.2f);

        [Tooltip("Per-axis shape on top of the uniform size: x = width (also used for depth), y = height. " +
                 "(1,1) keeps the model's own proportions.")]
        public Vector2 Proportions = Vector2.one;

        /// <summary>Instance scale vector for a uniform size (handles a never-set (0,0) as 1).</summary>
        public Vector3 ScaleVector(float size)
        {
            float w = Proportions.x > 0f ? Proportions.x : 1f;
            float h = Proportions.y > 0f ? Proportions.y : 1f;
            return new Vector3(size * w, size * h, size * w);
        }

        [Tooltip("Leaf color shown while the cell is unpainted (white). Crop materials with a _Mask take " +
                 "their leaf color entirely from the per-cell color, so white would render white leaves. " +
                 "Materials without a mask ignore it.")]
        public Color NaturalColor = Color.white;

        /// <summary>Color to upload for a cell: the paint, or the plant's natural color when unpainted.</summary>
        public Color ShownColor(Color cellColor) => IsUnpainted(cellColor) ? NaturalColor : cellColor;

        /// <summary>
        /// Value to upload into MeshProperties.color. Colors are authored in sRGB (swatches, atlas picks) but the
        /// project renders in Linear and the crop shader uses the buffer value as-is, so it must be converted here.
        /// Uploading sRGB values directly is what made unpainted leaves white and every dye look pastel.
        /// </summary>
        public Color GpuColor(Color cellColor) => ToGpu(ShownColor(cellColor));

        public static Color ToGpu(Color srgb) =>
            QualitySettings.activeColorSpace == ColorSpace.Linear ? srgb.linear : srgb;

        /// <summary>White (the empty-cell default and the "reset" dye) means "not painted".</summary>
        public static bool IsUnpainted(Color c) => c.r > 0.97f && c.g > 0.97f && c.b > 0.97f;

        [Header("Growth")]
        public float GrowthDuration = 60f;
        public bool NeedsWatering = true;

        [Header("Economy")]
        public int SeedCost = 5;
        public int SellPrice = 10;
        public bool RenewableHarvest;        /// <summary>Seeds returned to inventory when harvesting a (non-renewable) crop.</summary>
        public int HarvestSeedYield = 1;


        [Header("Placement")]
        public Vector2Int TrunkSize = Vector2Int.one;

        [Header("Uproot")]
        [Tooltip("Item ID yielded when uprooting a fully grown plant (e.g. 'wood'). Empty = no yield.")]
        public string UprootYieldId;
        public int UprootYieldAmount;

        [Header("Unlock")]
        public bool UnlockedByDefault;
    }
}
