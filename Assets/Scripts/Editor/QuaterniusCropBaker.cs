using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace WheatFarm.Editor
{
    /// <summary>
    /// Turns Quaternius "Nature Crops Pack" FBX (several flat-color materials, Z-up, x100) into meshes the
    /// GPU crop pipeline can draw: one submesh, Y-up, pivot at the base center, UVs pointing into a shared
    /// palette texture. The Grass Instanced shader is unlit and does
    /// BaseColor = lerp(instanceColor * heightGradient, _Picture(uv), _Mask(uv).r), alpha from _MainTex(uv).
    /// So per (color, dyeable, shade) the baker allocates a palette cell:
    ///   _Picture = material color with the face's baked light level (flat facets survive the unlit shader),
    ///   _Mask    = black for dyeable materials (leaf color then comes from the per-cell paint / NaturalColor),
    ///   _MainTex = the palette too (opaque, so alpha clip never cuts the mesh).
    /// Re-run after changing Specs: WheatFarm/Bake Quaternius Crops.
    /// </summary>
    public static class QuaterniusCropBaker
    {
        private const string SrcDir = "Assets/Project/Models/Crops/Quaternius";
        private const string OutDir = "Assets/Project/Models/Crops/Quaternius/Baked";
        private const string TemplateMat = "Assets/Project/Materials/Crops/Corn.mat";
        private const int Cell = 8;     // px per palette cell
        private const int Grid = 16;    // cells per side (256 slots)

        /// <summary>Crop name -> (source FBX prefix, materials that take the per-cell paint, tuft size or 0).</summary>
        public static readonly Dictionary<string, (string src, string[] dyeable, int tuft)> Specs = new()
        {
            ["Wheat"] = ("Wheat", new[] { "Yellow" }, 5),          // one stalk per model -> 5-stalk tuft
            ["Corn"] = ("Corn", new[] { "Green", "DarkGreen2" }, 0),
            ["Tomato"] = ("Tomato", new[] { "Green" }, 0),
            ["Sunflower"] = ("Flower", new[] { "Cyan" }, 0),        // petals take the paint (natural = yellow)
            ["Rose"] = ("BushBerries", new[] { "Berry" }, 0),       // berries read as roses (natural = pink)
        };

        public const int Stages = 4;

        private static readonly Vector3 LightDir = new Vector3(-0.45f, 0.8f, -0.4f).normalized;
        private static readonly float[] ShadeLevels = { 0.72f, 0.86f, 1f };

        [MenuItem("WheatFarm/Bake Quaternius Crops")]
        public static void BakeMenu() => Debug.Log("[QuaterniusCropBaker]\n" + Bake());

        public static string Bake()
        {
            Directory.CreateDirectory(OutDir);
            var slots = new Dictionary<(Color32 col, bool dye), int>();
            var log = new System.Text.StringBuilder();
            var meshes = new List<(string name, Mesh mesh)>();

            foreach (var kv in Specs)
                for (int stage = 1; stage <= Stages; stage++)
                {
                    string src = $"{SrcDir}/{kv.Value.src}_{stage}.fbx";
                    var go = AssetDatabase.LoadAssetAtPath<GameObject>(src);
                    if (go == null) { log.AppendLine("missing " + src); continue; }
                    var mesh = BakeOne(go, new HashSet<string>(kv.Value.dyeable), slots);
                    // A wheat model is ONE stalk; a cell reads as a field only as a small tuft.
                    if (kv.Value.tuft > 1) mesh = Tuft(mesh, kv.Value.tuft, 0.095f * mesh.bounds.size.y, 7 + stage);
                    mesh.name = $"Crop_{kv.Key}_{stage}";
                    meshes.Add((mesh.name, mesh));
                }

            if (slots.Count > Grid * Grid) { log.AppendLine("palette overflow"); return log.ToString(); }
            var (picture, mask) = WritePalette(slots);

            foreach (var (name, mesh) in meshes)
            {
                // UVs were written as slot indices in uv.x; convert to cell centers now that the grid is fixed.
                var uv = mesh.uv;
                for (int i = 0; i < uv.Length; i++) uv[i] = SlotUv((int)uv[i].x);
                mesh.uv = uv;
                MeshLodUtility.GenerateMeshLods(mesh, 4);

                string path = $"{OutDir}/{name}.asset";
                var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (existing != null) { EditorUtility.CopySerialized(mesh, existing); EditorUtility.SetDirty(existing); }
                else AssetDatabase.CreateAsset(mesh, path);
                var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                log.AppendLine($"{name}: {saved.vertexCount}v {saved.GetIndexCount(0) / 3}t lods={saved.lodCount} h={saved.bounds.size.y:F3} w={Mathf.Max(saved.bounds.size.x, saved.bounds.size.z):F3}");
            }

            foreach (var kv in Specs)
                for (int stage = 1; stage <= Stages; stage++) EnsureMaterial($"{kv.Key}_{stage}", picture, mask);
            AssetDatabase.SaveAssets();
            log.AppendLine($"palette slots={slots.Count}");
            return log.ToString();
        }

        private static Mesh BakeOne(GameObject root, HashSet<string> dyeable, Dictionary<(Color32, bool), int> slots)
        {
            var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var uvs = new List<Vector2>(); var idx = new List<int>();
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
            {
                var src = mf.sharedMesh;
                var mats = mf.GetComponent<MeshRenderer>().sharedMaterials;
                // Root carries Blender's Z-up rotation and x100 scale: bake the full transform into vertices.
                var m = mf.transform.localToWorldMatrix;
                var v = src.vertices; var n = src.normals;
                for (int sub = 0; sub < src.subMeshCount; sub++)
                {
                    var mat = mats[Mathf.Min(sub, mats.Length - 1)];
                    bool dye = mat != null && dyeable.Contains(mat.name);
                    Color baseCol = mat != null ? mat.color : Color.magenta;
                    var tris = src.GetTriangles(sub);
                    for (int t = 0; t < tris.Length; t += 3)
                    {
                        // Flat lowpoly: one face = one shade, so split vertices per face.
                        var a = m.MultiplyPoint3x4(v[tris[t]]); var b = m.MultiplyPoint3x4(v[tris[t + 1]]); var c = m.MultiplyPoint3x4(v[tris[t + 2]]);
                        var fn = Vector3.Cross(b - a, c - a).normalized;
                        float lambert = Mathf.Abs(Vector3.Dot(fn, LightDir)); // double-sided leaves
                        int level = lambert > 0.66f ? 2 : lambert > 0.33f ? 1 : 0;
                        Color shaded = dye ? Color.white : baseCol * ShadeLevels[level];
                        shaded.a = 1f;
                        var key = ((Color32)shaded, dye);
                        if (!slots.TryGetValue(key, out int slot)) { slot = slots.Count; slots[key] = slot; }
                        for (int k = 0; k < 3; k++)
                        {
                            int vi = tris[t + k];
                            idx.Add(pos.Count);
                            pos.Add(k == 0 ? a : k == 1 ? b : c);
                            nrm.Add(n.Length > vi ? m.MultiplyVector(n[vi]).normalized : fn);
                            uvs.Add(new Vector2(slot, 0));
                        }
                    }
                }
            }

            // Pivot: base center (shader + PlantSystem expect the plant to stand on y = 0 at the cell center).
            var bmin = pos[0]; var bmax = pos[0];
            foreach (var p in pos) { bmin = Vector3.Min(bmin, p); bmax = Vector3.Max(bmax, p); }
            var off = new Vector3((bmin.x + bmax.x) * 0.5f, bmin.y, (bmin.z + bmax.z) * 0.5f);
            for (int i = 0; i < pos.Count; i++) pos[i] -= off;

            var mesh = new Mesh { indexFormat = pos.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.SetVertices(pos); mesh.SetNormals(nrm); mesh.SetUVs(0, uvs); mesh.SetTriangles(idx, 0);
            mesh.RecalculateBounds(); mesh.RecalculateTangents();
            return mesh;
        }

        /// <summary>Combine n copies of a stalk on a small ring with random yaw, lean and height (seeded, stable).</summary>
        private static Mesh Tuft(Mesh stalk, int n, float radius, int seed)
        {
            var rng = new System.Random(seed);
            float R() => (float)rng.NextDouble();
            var parts = new CombineInstance[n];
            for (int i = 0; i < n; i++)
            {
                float ang = (i + R() * 0.6f) / n * Mathf.PI * 2f;
                float r = i == 0 ? 0f : radius * (0.6f + 0.4f * R());
                var pos = new Vector3(Mathf.Cos(ang) * r, 0f, Mathf.Sin(ang) * r);
                // lean outward a little, so the tuft opens up like a sheaf
                var rot = Quaternion.AngleAxis(R() * 360f, Vector3.up) *
                          Quaternion.AngleAxis(i == 0 ? 0f : 6f + R() * 8f, Vector3.Cross(Vector3.up, pos.normalized));
                float h = i == 0 ? 1f : 0.82f + 0.16f * R();
                parts[i] = new CombineInstance { mesh = stalk, transform = Matrix4x4.TRS(pos, rot, new Vector3(1f, h, 1f)) };
            }
            var m = new Mesh();
            m.CombineMeshes(parts, true, true);
            m.RecalculateBounds();
            return m;
        }

        private static Vector2 SlotUv(int slot)
        {
            int cx = slot % Grid, cy = slot / Grid;
            float s = 1f / Grid;
            return new Vector2((cx + 0.5f) * s, (cy + 0.5f) * s);
        }

        private static (Texture2D picture, Texture2D mask) WritePalette(Dictionary<(Color32 col, bool dye), int> slots)
        {
            int size = Grid * Cell;
            var pic = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var msk = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var fillP = new Color32[size * size]; var fillM = new Color32[size * size];
            for (int i = 0; i < fillP.Length; i++) { fillP[i] = new Color32(255, 0, 255, 255); fillM[i] = new Color32(255, 255, 255, 255); }
            foreach (var kv in slots)
            {
                int cx = kv.Value % Grid, cy = kv.Value / Grid;
                for (int y = 0; y < Cell; y++)
                for (int x = 0; x < Cell; x++)
                {
                    int i = (cy * Cell + y) * size + cx * Cell + x;
                    fillP[i] = kv.Key.col;
                    fillM[i] = kv.Key.dye ? new Color32(0, 0, 0, 255) : new Color32(255, 255, 255, 255);
                }
            }
            pic.SetPixels32(fillP); msk.SetPixels32(fillM);
            string pp = $"{OutDir}/CropPalette.png", mp = $"{OutDir}/CropPalette_Mask.png";
            File.WriteAllBytes(pp, pic.EncodeToPNG()); File.WriteAllBytes(mp, msk.EncodeToPNG());
            Object.DestroyImmediate(pic); Object.DestroyImmediate(msk);
            AssetDatabase.ImportAsset(pp); AssetDatabase.ImportAsset(mp);
            Configure(pp, true); Configure(mp, false);
            return (AssetDatabase.LoadAssetAtPath<Texture2D>(pp), AssetDatabase.LoadAssetAtPath<Texture2D>(mp));
        }

        private static void Configure(string path, bool srgb)
        {
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.sRGBTexture = srgb; ti.mipmapEnabled = false; ti.filterMode = FilterMode.Point;
            ti.textureCompression = TextureImporterCompression.Uncompressed; ti.wrapMode = TextureWrapMode.Clamp;
            ti.SaveAndReimport();
        }

        private static void EnsureMaterial(string crop, Texture2D picture, Texture2D mask)
        {
            string path = $"{OutDir}/M_Crop_{crop}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(AssetDatabase.LoadAssetAtPath<Material>(TemplateMat));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetTexture("_Picture", picture);
            mat.SetTexture("_Mask", mask);
            mat.SetTexture("_MainTex", picture);
            mat.SetTexture("_BaseMap", picture);
            EditorUtility.SetDirty(mat);
        }
    }
}
