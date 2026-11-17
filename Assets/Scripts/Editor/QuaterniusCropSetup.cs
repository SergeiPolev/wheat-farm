using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using WheatFarm.Core.Data;
using WheatFarm.Farming;

namespace WheatFarm.Editor
{
    /// <summary>
    /// Points the crops at the baked Quaternius meshes (see QuaterniusCropBaker): mature mesh + 3 growth-stage
    /// meshes each, sized against the farmer. Kept as code so the numbers are reviewable and re-appliable.
    /// Menu: WheatFarm/Apply Quaternius Crops.
    /// </summary>
    public static class QuaterniusCropSetup
    {
        private const string Baked = "Assets/Project/Models/Crops/Quaternius/Baked";

        /// <summary>
        /// Grass Instanced divides the summed vertex position by (2, 0.72, 2): every crop renders 2/0.72 = 2.78x
        /// taller than its matrix says (measured: a 1.1 m corn drew 2.6+ m next to a 1 m ruler). That was the
        /// "stretched crops" look. The shader is shared and left alone; PlantData.Proportions.y cancels it.
        /// </summary>
        public const float ShaderYStretch = 2f / 0.72f;

        /// <summary>BaseScale = CellWorldSize (0.25) * PlantSystem.ScaleMultiplier (72) * ScaleRange.</summary>
        private const float PlantScaleBase = 0.25f * 72f;

        /// <summary>Growth at which stages 2 and 3 replace the previous model (stage 1 from 0, mature at 1).</summary>
        private static readonly float[] StageFrom = { 0f, 0.34f, 0.67f };

        // plant asset, mature meshId (= material _Id; stage s uses meshId*10+s), crop, mature height (m),
        // natural color of the dyeable part, width factor
        public static readonly (string plant, int meshId, string crop, float height, Color natural, float width)[] Crops =
        {
            ("Wheat", 1, "Wheat", 0.55f, new Color(0.80f, 0.64f, 0.30f), 1f),
            ("Corn", 2, "Corn", 1.10f, new Color(0.38f, 0.56f, 0.27f), 1f),
            ("Sunflower", 3, "Sunflower", 1.20f, new Color(0.96f, 0.74f, 0.16f), 1f),
            ("Tomato", 4, "Tomato", 0.85f, new Color(0.30f, 0.50f, 0.24f), 1f),
            ("Rose", 5, "Rose", 0.50f, new Color(0.88f, 0.24f, 0.40f), 0.6f),
        };

        /// <summary>Multiplier on the old crops' top sway; tune by eye.</summary>
        public const float WindAmount = 1f;

        /// <summary>
        /// The shader sways vertices by lerp(pos, pos + noise * _Wind_Shift_Strenght, clamp(objectY - _WindHeight)),
        /// with the weight in OBJECT units (tuned for 0.04-unit meshes: WindHeight 0.015, strength 10). The noise UV is
        /// world XZ (graph edited; it used mesh UV0, which here points into palette cells, so each colour drifted
        /// separately and sunflower heads flew off). Bottom 35% stays still; the top sways like the old crops.
        /// </summary>
        public static void ApplyWind(Material mat, float objectHeight)
        {
            const float oldTopSway = (0.04f - 0.015f) * 10f;
            float windHeight = objectHeight * 0.35f;
            mat.SetFloat("_WindHeight", windHeight);
            mat.SetFloat("_Wind_Shift_Strenght", WindAmount * oldTopSway / Mathf.Max(0.001f, objectHeight - windHeight));
        }

        private static int LodFor(string crop, Mesh m)
        {
            // Rose flowers and sunflower petals are small separate pieces the simplifier drops: keep LOD0.
            if (crop == "Rose" || crop == "Sunflower") return 0;
            int tris = (int)(m.GetIndexCount(0) / 3);
            int lod = tris > 600 ? 2 : tris > 200 ? 1 : 0;   // LOD3 visibly breaks corn/tomato
            return Mathf.Min(lod, Mathf.Max(0, m.lodCount - 1));
        }

        [MenuItem("WheatFarm/Apply Quaternius Crops")]
        public static void ApplyMenu() => Debug.Log("[QuaterniusCropSetup]\n" + Apply());

        public static string Apply()
        {
            var log = new System.Text.StringBuilder();
            var cfg = AssetDatabase.LoadAssetAtPath<FarmRenderConfig>("Assets/Settings/FarmRenderConfig.asset");
            var entries = new List<CropMeshEntry>(cfg.CropMeshEntries);
            foreach (var c in Crops)
            {
                var plant = AssetDatabase.LoadAssetAtPath<PlantData>($"Assets/Settings/Plants/Plant_{c.plant}.asset");
                var mature = AssetDatabase.LoadAssetAtPath<Mesh>($"{Baked}/Crop_{c.crop}_4.asset");
                if (plant == null || mature == null) { log.AppendLine("missing " + c.crop); continue; }

                float matureH = mature.bounds.size.y;
                float scale = c.height / matureH / PlantScaleBase;
                var stages = new List<GrowthStage>();
                for (int s = 1; s <= 4; s++)
                {
                    var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Baked}/Crop_{c.crop}_{s}.asset");
                    var mat = AssetDatabase.LoadAssetAtPath<Material>($"{Baked}/M_Crop_{c.crop}_{s}.mat");
                    if (mesh == null || mat == null) { log.AppendLine($"missing {c.crop} stage {s}"); continue; }
                    int id = s == 4 ? c.meshId : c.meshId * 10 + s;

                    // Unlit shader shades the dyeable part with g = lerp(Bottom, Upper, worldY - Border):
                    // 0.45 at the ground, ~1.05 at the top of this stage's model.
                    float stageH = Mathf.Max(0.05f, c.height * mesh.bounds.size.y / matureH);
                    mat.SetFloat("_Id", id);
                    mat.SetFloat("_Bottom_Shadow_Border", 0f);
                    mat.SetFloat("_Bottom_Lerp", 0.45f);
                    mat.SetFloat("_Upper_Lerp", 0.45f + 0.6f / stageH);
                    ApplyWind(mat, mesh.bounds.size.y);
                    // The shader also "grows" plants out of the ground: offset = lerp(_HiddenHeight, _ShowHeight, growth).
                    // With -2 a half-grown 0.6 m plant sits a metre underground. Stage models carry growth now.
                    mat.SetFloat("_HiddenHeight", 0f);
                    mat.SetFloat("_ShowHeight", 0f);
                    EditorUtility.SetDirty(mat);

                    if (s < 4) stages.Add(new GrowthStage { FromGrowth = StageFrom[s - 1], MeshId = id });

                    int i = entries.FindIndex(e => e.MeshId == id);
                    var entry = i >= 0 ? entries[i] : new CropMeshEntry { MeshId = id, CastShadows = true };
                    entry.Mesh = mesh; entry.Material = mat; entry.MeshLod = LodFor(c.crop, mesh);
                    // Real crop shadows cost ~half the crop GPU time; the ground draws a fake blob shadow instead
                    // (GroundInstanced.shader, _PlantShadow*).
                    entry.CastShadows = false;
                    if (i >= 0) entries[i] = entry; else entries.Add(entry);
                    log.Append($" {id}:L{entry.MeshLod}");
                }

                plant.Mesh = mature;
                plant.MeshId = c.meshId;
                plant.Stages = stages.ToArray();
                plant.ScaleRange = new Vector2(scale * 0.88f, scale * 1.12f);
                plant.Proportions = new Vector2(c.width, 1f / ShaderYStretch);
                plant.NaturalColor = c.natural;
                EditorUtility.SetDirty(plant);
                log.AppendLine($"  <- {c.plant} scale={scale:F4}");
            }
            entries.Sort((a, b) => a.MeshId.CompareTo(b.MeshId));
            cfg.CropMeshEntries = entries.ToArray();
            EditorUtility.SetDirty(cfg);
            AssetDatabase.SaveAssets();
            return log.ToString();
        }
    }
}
