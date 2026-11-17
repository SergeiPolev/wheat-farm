using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using WheatFarm.Core.Data;

namespace WheatFarm.Editor
{
    /// <summary>
    /// Dye House: turns crops into pigments; pigments unlock palette colours instead of coins
    /// (DyeUnlockService.CanPayWithPigments). Builds the recipes, the dyes' pigment costs, the PlaceableData
    /// and the prefab (Workshop cabin + three dye vats + a line of drying cloth). Re-runnable.
    /// Menu: WheatFarm/Build Dye House.
    /// </summary>
    public static class DyeHouseSetup
    {
        private const string RecipeDir = "Assets/Settings/Recipes";
        private const string PrefabPath = "Assets/Project/Prefabs/Buildings/DyeHouse.prefab";
        private const string MatDir = "Assets/Project/Materials/DyeHouse";
        private const string PlaceablePath = "Assets/Settings/Placeables/Placeable_DyeHouse.asset";

        // recipeId, display, inputs, output pigment, amount, seconds
        private static readonly (string id, string name, (string item, int n)[] inputs, string output, int amount, float time)[] Recipes =
        {
            ("tomato_to_red_pigment", "Red Pigment", new[] { ("tomato", 3) }, "pigment_red", 1, 20f),
            ("sunflower_to_yellow_pigment", "Yellow Pigment", new[] { ("sunflower", 3) }, "pigment_yellow", 1, 20f),
            ("rose_to_pink_pigment", "Pink Pigment", new[] { ("rose", 2) }, "pigment_pink", 1, 25f),
            ("corn_to_green_pigment", "Green Pigment", new[] { ("corn", 3) }, "pigment_green", 1, 20f),
            ("cherry_to_purple_pigment", "Purple Pigment", new[] { ("cherry", 2) }, "pigment_purple", 1, 30f),
            ("red_yellow_to_orange_pigment", "Orange Pigment", new[] { ("pigment_red", 1), ("pigment_yellow", 1) }, "pigment_orange", 2, 15f),
        };

        // dyeId -> pigment, count (blue has no crop source: coins / contracts only)
        private static readonly Dictionary<string, (string pigment, int n)> DyePigments = new()
        {
            ["red"] = ("pigment_red", 3),
            ["yellow"] = ("pigment_yellow", 3),
            ["pink"] = ("pigment_pink", 3),
            ["green"] = ("pigment_green", 3),
            ["purple"] = ("pigment_purple", 3),
            ["orange"] = ("pigment_orange", 3),
        };

        [MenuItem("WheatFarm/Build Dye House")]
        public static void BuildMenu() => Debug.Log("[DyeHouseSetup]\n" + Build());

        public static string Build()
        {
            var log = new System.Text.StringBuilder();

            // 1) recipes
            var recipes = new List<RecipeData>();
            foreach (var r in Recipes)
            {
                string path = $"{RecipeDir}/Recipe_{ToPascal(r.id)}.asset";
                var rd = AssetDatabase.LoadAssetAtPath<RecipeData>(path);
                if (rd == null) { rd = ScriptableObject.CreateInstance<RecipeData>(); AssetDatabase.CreateAsset(rd, path); }
                rd.RecipeId = r.id;
                rd.DisplayName = r.name;
                rd.Inputs = System.Array.ConvertAll(r.inputs, i => new ItemStack(i.item, i.n));
                rd.Output = new ItemStack(r.output, r.amount);
                rd.ProcessingTime = r.time;
                EditorUtility.SetDirty(rd);
                recipes.Add(rd);
            }
            log.AppendLine($"recipes: {recipes.Count}");

            // 2) dyes: pigment cost (coins still work)
            foreach (var guid in AssetDatabase.FindAssets("t:DyeData", new[] { "Assets/Settings/Dyes" }))
            {
                var dye = AssetDatabase.LoadAssetAtPath<DyeData>(AssetDatabase.GUIDToAssetPath(guid));
                if (!DyePigments.TryGetValue(dye.DyeId, out var pc)) continue;
                dye.RequiresCrafting = true;
                var ids = new string[pc.n];
                for (int i = 0; i < pc.n; i++) ids[i] = pc.pigment;
                dye.CraftIngredientIds = ids;
                EditorUtility.SetDirty(dye);
                log.AppendLine($"dye {dye.DyeId}: {pc.n}x {pc.pigment} or {dye.Cost}c");
            }

            // 3) prefab
            var prefab = BuildPrefab();

            // 4) placeable (copy of the Workshop's placement/economy shape)
            var src = AssetDatabase.LoadAssetAtPath<PlaceableData>("Assets/Settings/Placeables/Placeable_Workshop.asset");
            var pd = AssetDatabase.LoadAssetAtPath<PlaceableData>(PlaceablePath);
            if (pd == null) { pd = Object.Instantiate(src); AssetDatabase.CreateAsset(pd, PlaceablePath); }
            pd.name = "Placeable_DyeHouse";
            pd.PlaceableId = "dyehouse";
            pd.DisplayName = "Dye House";
            pd.Category = PlaceableCategory.Building;
            pd.GridSize = src.GridSize;
            pd.BlocksPlanting = true;
            pd.Prefab = prefab;
            pd.Cost = 90;
            pd.UnlockedByDefault = false;
            pd.UnlockCost = 250;
            pd.Interactable = true;
            pd.Role = BuildingRole.Production;
            pd.Recipes = recipes.ToArray();
            pd.MaxLevel = 3;
            EditorUtility.SetDirty(pd);

            var db = AssetDatabase.LoadAssetAtPath<PlaceableDatabase>("Assets/Settings/PlaceableDatabase.asset");
            if (System.Array.IndexOf(db.Items, pd) < 0)
            {
                var items = new List<PlaceableData>(db.Items) { pd };
                db.Items = items.ToArray();
                EditorUtility.SetDirty(db);
                log.AppendLine("added to PlaceableDatabase");
            }
            AssetDatabase.SaveAssets();
            log.AppendLine($"placeable {pd.PlaceableId}: build {pd.Cost}c, unlock {pd.UnlockCost}c, {pd.Recipes.Length} recipes");
            return log.ToString();
        }

        private static GameObject BuildPrefab()
        {
            Directory.CreateDirectory(MatDir);
            var srcPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Project/Prefabs/Buildings/Workshop.prefab");
            var root = (GameObject)PrefabUtility.InstantiatePrefab(srcPrefab);
            PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            root.name = "DyeHouse";

            // The root is scaled (2,3,2) and lifted 1.5: decorations live under a child that cancels that,
            // so they can be placed in plain world metres around the building centre (y = 0 is the ground).
            var visual = root.transform.Find("Visual");
            visual.localScale *= 0.8f;
            visual.localPosition += new Vector3(0.12f, 0f, 0.12f);

            var deco = new GameObject("DyeHouseDecor").transform;
            deco.SetParent(root.transform, false);
            deco.localScale = new Vector3(1f / root.transform.localScale.x, 1f / root.transform.localScale.y, 1f / root.transform.localScale.z);
            deco.localPosition = new Vector3(0f, -root.transform.localPosition.y / root.transform.localScale.y, 0f);

            // Three vats of dye in front (the iso camera sees the -x/-z corner).
            var barrel = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Project/Prefabs/Decor/Barrel.prefab");
            var vats = new[] { (new Vector3(-0.9f, 0f, -0.9f), new Color(0.86f, 0.18f, 0.14f)),
                               (new Vector3(-0.2f, 0f, -1.12f), new Color(0.97f, 0.78f, 0.15f)),
                               (new Vector3(-1.12f, 0f, -0.2f), new Color(0.2f, 0.42f, 0.9f)) };
            int k = 0;
            foreach (var (pos, col) in vats)
            {
                var b = (GameObject)PrefabUtility.InstantiatePrefab(barrel, deco);
                PrefabUtility.UnpackPrefabInstance(b, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                b.name = "Vat" + k;
                Object.DestroyImmediate(b.GetComponent<Collider>());
                b.transform.localPosition = pos;
                b.transform.localScale = Vector3.one * 0.8f;
                var liquid = Primitive(PrimitiveType.Cylinder, b.transform, "Dye", Mat($"M_Dye_{k}", col, 0.75f));
                liquid.localPosition = new Vector3(0f, 0.805f, 0f);   // on the lid: the barrel model is closed
                liquid.localScale = new Vector3(0.6f, 0.012f, 0.6f);
                k++;
            }

            // Drying line with coloured cloth along the front-right edge.
            var wood = Mat("M_DyeHouse_Pole", new Color(0.42f, 0.28f, 0.16f), 0.2f);
            var a = new Vector3(0.25f, 0f, -1.15f); var c = new Vector3(1.15f, 0f, -1.1f);
            foreach (var p in new[] { a, c })
            {
                var pole = Primitive(PrimitiveType.Cylinder, deco, "Pole", wood);
                pole.localPosition = p + Vector3.up * 0.65f; pole.localScale = new Vector3(0.06f, 0.65f, 0.06f);
            }
            var rope = Primitive(PrimitiveType.Cube, deco, "Rope", wood);
            rope.localPosition = (a + c) * 0.5f + Vector3.up * 1.26f;
            rope.localScale = new Vector3(Vector3.Distance(a, c), 0.012f, 0.012f);
            rope.localRotation = Quaternion.LookRotation(Vector3.Cross(c - a, Vector3.up), Vector3.up);
            var cloths = new[] { new Color(0.93f, 0.4f, 0.65f), new Color(0.35f, 0.7f, 0.3f), new Color(0.98f, 0.55f, 0.15f) };
            for (int i = 0; i < cloths.Length; i++)
            {
                var t = (i + 0.5f) / cloths.Length;
                var cloth = Primitive(PrimitiveType.Quad, deco, "Cloth" + i, Mat($"M_Cloth_{i}", cloths[i], 0.1f, twoSided: true));
                cloth.localPosition = Vector3.Lerp(a, c, t) + Vector3.up * 0.98f;
                cloth.localScale = new Vector3(0.26f, 0.52f, 1f);
                cloth.localRotation = rope.localRotation * Quaternion.Euler(0f, 90f, 0f);
            }

            var saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            Object.DestroyImmediate(root);
            return saved;
        }

        private static Transform Primitive(PrimitiveType type, Transform parent, string name, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go.transform;
        }

        private static Material Mat(string name, Color col, float smooth, bool twoSided = false)
        {
            string path = $"{MatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(Shader.Find("Universal Render Pipeline/Lit")); AssetDatabase.CreateAsset(m, path); }
            m.SetColor("_BaseColor", col);
            m.SetFloat("_Smoothness", smooth);
            if (twoSided) { m.SetFloat("_Cull", 0f); m.doubleSidedGI = true; }
            EditorUtility.SetDirty(m);
            return m;
        }

        private static string ToPascal(string id)
        {
            var parts = id.Split('_');
            for (int i = 0; i < parts.Length; i++) parts[i] = char.ToUpper(parts[i][0]) + parts[i].Substring(1);
            return string.Join("", parts);
        }
    }
}
