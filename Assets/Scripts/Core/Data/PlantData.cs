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

        [Tooltip("Earlier-growth models, ascending by FromGrowth. Below growth 1 the last stage whose FromGrowth " +
                 "is reached is drawn; fully grown (harvestable) always draws MeshId. Empty = MeshId all the way, " +
                 "growth shown by scale only.")]
        public GrowthStage[] Stages;

        [Tooltip("Per-axis shape on top of the uniform size: x = width (also used for depth), y = height. " +
                 "(1,1) keeps the model's own proportions.")]
        public Vector2 Proportions = Vector2.one;

        /// <summary>Scale multiplier at seedling when the plant has stage models (they carry most of the growth).</summary>
        public const float StagedMinScale = 0.8f;

        public bool HasStages => Stages != null && Stages.Length > 0;

        /// <summary>Mesh id (crop pass / material _Id) for a growth value in [0, 1].</summary>
        public int MeshIdFor(float growth)
        {
            if (!HasStages || growth >= 1f) return MeshId;
            int id = Stages[0].MeshId;
            foreach (var st in Stages)
                if (growth >= st.FromGrowth) id = st.MeshId;
            return id;
        }

        /// <summary>Size multiplier for a growth value: unstaged plants scale from minScale, staged ones barely.</summary>
        public float GrowthScale(float growth, float minScale) =>
            Mathf.Lerp(HasStages ? StagedMinScale : minScale, 1f, Mathf.Clamp01(growth));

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

    [System.Serializable]
    public struct GrowthStage
    {
        [Range(0f, 1f)] public float FromGrowth;
        public int MeshId;
    }
}
