using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using WheatFarm.Core.Data;
using WheatFarm.Farming;

namespace WheatFarm.Editor
{
    /// <summary>
    /// Points wheat / corn / tomato at the baked Quaternius meshes (see QuaterniusCropBaker) and sizes them
    /// against the farmer. Kept as code so the numbers are reviewable and re-appliable after a re-bake.
    /// </summary>
    public static class QuaterniusCropSetup
    {
        private const string Baked = "Assets/Project/Models/Crops/Quaternius/Baked";

        // plant asset, meshId (material _Id), stage-4 mesh, mature height in world units, natural (dyeable) color, mesh LOD
        public static readonly (string plant, int meshId, string crop, float height, Color natural, int lod)[] Crops =
        {
            ("Wheat", 1, "Wheat", 0.55f, new Color(0.80f, 0.64f, 0.30f), 2),
            ("Corn", 2, "Corn", 1.10f, new Color(0.38f, 0.56f, 0.27f), 2),
            ("Tomato", 4, "Tomato", 0.62f, new Color(0.30f, 0.50f, 0.24f), 2),
        };

        /// <summary>BaseScale = CellWorldSize (0.25) * PlantSystem.ScaleMultiplier (72) * ScaleRange.</summary>
        private const float PlantScaleBase = 0.25f * 72f;

        [MenuItem("WheatFarm/Apply Quaternius Crops")]
        public static void ApplyMenu() => Debug.Log("[QuaterniusCropSetup]\n" + Apply());

        public static string Apply()
        {
            var log = new System.Text.StringBuilder();
            var cfg = AssetDatabase.LoadAssetAtPath<FarmRenderConfig>("Assets/Settings/FarmRenderConfig.asset");
            var entries = new List<CropMeshEntry>(cfg.CropMeshEntries);
            foreach (var c in Crops)
            {
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Baked}/Crop_{c.crop}_{(c.crop == "Wheat" ? "Tuft" : "4")}.asset");
                var mat = AssetDatabase.LoadAssetAtPath<Material>($"{Baked}/M_Crop_{c.crop}.mat");
                var plant = AssetDatabase.LoadAssetAtPath<PlantData>($"Assets/Settings/Plants/Plant_{c.plant}.asset");
                if (mesh == null || mat == null || plant == null) { log.AppendLine("missing " + c.crop); continue; }

                // Unlit shader shades the dyeable part with g = lerp(Bottom, Upper, worldY - Border):
                // 0.45 at the ground, ~1.05 at the top of THIS plant (the old constants assumed ~0.7 m tall grass).
                mat.SetFloat("_Id", c.meshId);
                mat.SetFloat("_Bottom_Shadow_Border", 0f);
                mat.SetFloat("_Bottom_Lerp", 0.45f);
                mat.SetFloat("_Upper_Lerp", 0.45f + 0.6f / c.height);
                EditorUtility.SetDirty(mat);

                float scale = c.height / mesh.bounds.size.y / PlantScaleBase;
                plant.Mesh = mesh;
                plant.MeshId = c.meshId;
                plant.ScaleRange = new Vector2(scale * 0.88f, scale * 1.12f);
                plant.Proportions = Vector2.one;
                plant.NaturalColor = c.natural;
                EditorUtility.SetDirty(plant);

                int i = entries.FindIndex(e => e.MeshId == c.meshId);
                var entry = i >= 0 ? entries[i] : new CropMeshEntry { MeshId = c.meshId, CastShadows = true };
                entry.Mesh = mesh; entry.Material = mat; entry.MeshLod = c.lod;
                if (i >= 0) entries[i] = entry; else entries.Add(entry);
                log.AppendLine($"{c.plant}: id={c.meshId} scale={scale:F4} lod={c.lod}/{mesh.lodCount}");
            }
            cfg.CropMeshEntries = entries.ToArray();
            EditorUtility.SetDirty(cfg);
            AssetDatabase.SaveAssets();
            return log.ToString();
        }
    }
}
