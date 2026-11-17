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
            ["Sunflower"] = (null, new[] { "Petal" }, 0),            // procedural (the pack has no sunflower)
            ["Rose"] = ("BushBerries", new[] { "Berry" }, 0),       // berries read as roses (natural = pink)
        };

        public const int Stages = 4;

        /// <summary>Source material color overrides (pack "Red" tomatoes are brown-ish).</summary>
        public static readonly Dictionary<string, Dictionary<string, Color>> Recolor = new()
        {
            ["Tomato"] = new() { ["Red"] = new Color(0.86f, 0.17f, 0.11f) },
        };

        /// <summary>Scale each connected piece of a material around its own centre (bigger tomatoes).</summary>
        public static readonly Dictionary<string, Dictionary<string, float>> Grow = new()
        {
            ["Tomato"] = new() { ["Red"] = 2.0f },
        };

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
                    Mesh mesh;
                    if (kv.Value.src == null)
                        mesh = ProceduralSunflower(stage, slots);
                    else
                    {
                        string src = $"{SrcDir}/{kv.Value.src}_{stage}.fbx";
                        var go = AssetDatabase.LoadAssetAtPath<GameObject>(src);
                        if (go == null) { log.AppendLine("missing " + src); continue; }
                        mesh = BakeOne(kv.Key, go, new HashSet<string>(kv.Value.dyeable), slots);
                    }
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

                // Rebuild the existing asset in place (keeps its GUID for config/plant references).
                // CopySerialized left stale LOD/index data from a previous, different mesh on the GPU side
                // (the first sunflower bake rendered only fragments of its head).
                string path = $"{OutDir}/{name}.asset";
                var target = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (target == null) { target = new Mesh(); AssetDatabase.CreateAsset(target, path); }
                target.Clear();
                target.indexFormat = mesh.indexFormat;
                target.SetVertices(mesh.vertices);
                target.SetNormals(mesh.normals);
                target.SetUVs(0, mesh.uv);
                target.SetTriangles(mesh.triangles, 0);
                target.RecalculateBounds();
                target.RecalculateTangents();
                target.name = name;
                MeshLodUtility.GenerateMeshLods(target, 4);
                EditorUtility.SetDirty(target);
                Object.DestroyImmediate(mesh);
                var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                log.AppendLine($"{name}: {saved.vertexCount}v {saved.GetIndexCount(0) / 3}t lods={saved.lodCount} h={saved.bounds.size.y:F3} w={Mathf.Max(saved.bounds.size.x, saved.bounds.size.z):F3}");
            }

            foreach (var kv in Specs)
                for (int stage = 1; stage <= Stages; stage++) EnsureMaterial($"{kv.Key}_{stage}", picture, mask);
            AssetDatabase.SaveAssets();
            log.AppendLine($"palette slots={slots.Count}");
            return log.ToString();
        }

        private struct Tri { public Vector3 a, b, c; public string mat; public Color col; public bool dye; }

        private static Mesh BakeOne(string crop, GameObject root, HashSet<string> dyeable, Dictionary<(Color32, bool), int> slots)
        {
            Recolor.TryGetValue(crop, out var recolor);
            Grow.TryGetValue(crop, out var grow);
            var tris = new List<Tri>();
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
            {
                var src = mf.sharedMesh;
                var mats = mf.GetComponent<MeshRenderer>().sharedMaterials;
                // Root carries Blender's Z-up rotation and x100 scale: bake the full transform into vertices.
                var m = mf.transform.localToWorldMatrix;
                var v = src.vertices;
                for (int sub = 0; sub < src.subMeshCount; sub++)
                {
                    var mat = mats[Mathf.Min(sub, mats.Length - 1)];
                    string name = mat != null ? mat.name : "";
                    Color col = mat != null ? mat.color : Color.magenta;
                    if (recolor != null && recolor.TryGetValue(name, out var rc)) col = rc;
                    var t = src.GetTriangles(sub);
                    for (int i = 0; i < t.Length; i += 3)
                        tris.Add(new Tri
                        {
                            a = m.MultiplyPoint3x4(v[t[i]]), b = m.MultiplyPoint3x4(v[t[i + 1]]), c = m.MultiplyPoint3x4(v[t[i + 2]]),
                            mat = name, col = col, dye = dyeable.Contains(name)
                        });
                }
            }
            if (grow != null)
                foreach (var g in grow) GrowPieces(tris, g.Key, g.Value);

            var builder = new TriBuilder(slots);
            foreach (var t in tris) builder.Add(t.a, t.b, t.c, t.col, t.dye);
            return builder.Build();
        }

        /// <summary>Scale every connected piece of one material around its own centroid (pieces = shared positions).</summary>
        private static void GrowPieces(List<Tri> tris, string mat, float factor)
        {
            var ids = new List<int>();
            for (int i = 0; i < tris.Count; i++) if (tris[i].mat == mat) ids.Add(i);
            var parent = new int[ids.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            var owner = new Dictionary<Vector3Int, int>();
            Vector3Int Q(Vector3 p) => Vector3Int.RoundToInt(p * 10000f);
            for (int k = 0; k < ids.Count; k++)
            {
                var t = tris[ids[k]];
                foreach (var p in new[] { t.a, t.b, t.c })
                {
                    var q = Q(p);
                    if (owner.TryGetValue(q, out int o)) parent[Find(k)] = Find(o); else owner[q] = k;
                }
            }
            var sum = new Dictionary<int, (Vector3 s, int n)>();
            for (int k = 0; k < ids.Count; k++)
            {
                int r = Find(k); var t = tris[ids[k]];
                sum.TryGetValue(r, out var acc);
                sum[r] = (acc.s + t.a + t.b + t.c, acc.n + 3);
            }
            for (int k = 0; k < ids.Count; k++)
            {
                var (sm, n) = sum[Find(k)]; var cen = sm / n; var t = tris[ids[k]];
                t.a = cen + (t.a - cen) * factor; t.b = cen + (t.b - cen) * factor; t.c = cen + (t.c - cen) * factor;
                tris[ids[k]] = t;
            }
        }

        /// <summary>Flat-shaded triangle soup -> palette-UV mesh with the pivot at the base centre.</summary>
        private class TriBuilder
        {
            private readonly Dictionary<(Color32, bool), int> _slots;
            private readonly List<Vector3> _pos = new(), _nrm = new();
            private readonly List<Vector2> _uv = new();
            private readonly List<int> _idx = new();
            public TriBuilder(Dictionary<(Color32, bool), int> slots) => _slots = slots;

            /// <summary>Emit every triangle in both windings (the crop shader culls back faces).</summary>
            public bool TwoSided;

            public void Add(Vector3 a, Vector3 b, Vector3 c, Color col, bool dye)
            {
                AddOne(a, b, c, col, dye);
                if (TwoSided) AddOne(a, c, b, col, dye);
            }

            private void AddOne(Vector3 a, Vector3 b, Vector3 c, Color col, bool dye)
            {
                var fn = Vector3.Cross(b - a, c - a);
                if (fn.sqrMagnitude < 1e-14f) return;
                fn.Normalize();
                float lambert = Mathf.Abs(Vector3.Dot(fn, LightDir)); // double-sided leaves
                int level = lambert > 0.66f ? 2 : lambert > 0.33f ? 1 : 0;
                Color shaded = dye ? Color.white : col * ShadeLevels[level];
                shaded.a = 1f;
                var key = ((Color32)shaded, dye);
                if (!_slots.TryGetValue(key, out int slot)) { slot = _slots.Count; _slots[key] = slot; }
                foreach (var p in new[] { a, b, c })
                {
                    _idx.Add(_pos.Count); _pos.Add(p); _nrm.Add(fn); _uv.Add(new Vector2(slot, 0));
                }
            }

            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, bool dye) { Add(a, b, c, col, dye); Add(a, c, d, col, dye); }

            public Mesh Build()
            {
                // Pivot: base center (shader + PlantSystem expect the plant to stand on y = 0 at the cell center).
                var bmin = _pos[0]; var bmax = _pos[0];
                foreach (var p in _pos) { bmin = Vector3.Min(bmin, p); bmax = Vector3.Max(bmax, p); }
                var off = new Vector3((bmin.x + bmax.x) * 0.5f, bmin.y, (bmin.z + bmax.z) * 0.5f);
                for (int i = 0; i < _pos.Count; i++) _pos[i] -= off;
                var mesh = new Mesh { indexFormat = _pos.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
                mesh.SetVertices(_pos); mesh.SetNormals(_nrm); mesh.SetUVs(0, _uv); mesh.SetTriangles(_idx, 0);
                mesh.RecalculateBounds(); mesh.RecalculateTangents();
                return mesh;
            }
        }

        private static readonly Color StemGreen = new(0.33f, 0.50f, 0.22f);
        private static readonly Color LeafGreen = new(0.30f, 0.54f, 0.20f);
        private static readonly Color DiscBrown = new(0.36f, 0.22f, 0.10f);

        /// <summary>
        /// Low-poly sunflower (~1 unit tall when mature): stem, leaves, and at stage 4 a big flat head
        /// (brown disc + dyeable petal ring) tilted toward the isometric camera. PlantSystem yaws crops by
        /// ~165 deg, which maps local (0.87, 0, 0.5) onto the camera direction.
        /// Stages: 1 sprout, 2 young stem, 3 tall stem with a closed green bud, 4 open flower.
        /// </summary>
        private static Mesh ProceduralSunflower(int stage, Dictionary<(Color32, bool), int> slots)
        {
            var b = new TriBuilder(slots) { TwoSided = true };
            float[] heights = { 0.16f, 0.5f, 0.82f, 0.92f };
            float h = heights[stage - 1];
            float r = stage == 1 ? 0.012f : 0.022f;

            // stem: hexagonal prism, slight forward lean at the top
            const int seg = 6;
            var lean = new Vector3(0.87f, 0f, 0.5f) * (stage >= 3 ? 0.05f : 0f);
            for (int i = 0; i < seg; i++)
            {
                float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
                var p0 = new Vector3(Mathf.Cos(a0) * r, 0, Mathf.Sin(a0) * r);
                var p1 = new Vector3(Mathf.Cos(a1) * r, 0, Mathf.Sin(a1) * r);
                var top = Vector3.up * h + lean;
                b.Quad(p0, p1, p1 * 0.8f + top, p0 * 0.8f + top, StemGreen, false);
            }

            // leaves: diamonds sticking out and drooping, alternating sides
            int leaves = stage == 1 ? 2 : stage == 2 ? 3 : 5;
            for (int i = 0; i < leaves; i++)
            {
                float y = stage == 1 ? h * 0.85f : h * (0.18f + 0.62f * i / Mathf.Max(1, leaves - 1));
                float ang = i * 137.5f * Mathf.Deg2Rad;
                var dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                var side = Vector3.Cross(Vector3.up, dir);
                float len = (stage == 1 ? 0.08f : 0.2f) * (1f - 0.35f * i / Mathf.Max(1, leaves));
                float wid = len * 0.42f;
                var root = Vector3.up * y + dir * r;
                var mid = root + dir * len * 0.45f + Vector3.up * len * 0.12f;
                var tip = root + dir * len + Vector3.down * len * 0.25f;
                b.Quad(root, mid + side * wid, tip, mid - side * wid, LeafGreen, false);
            }

            var face = new Vector3(0.87f, 0.35f, 0.5f).normalized;   // toward the camera, a bit upward
            var u = Vector3.Cross(face, Vector3.up).normalized;
            var v = Vector3.Cross(u, face).normalized;
            var head = Vector3.up * h + lean;

            if (stage == 3)
            {
                // closed bud: green cone
                for (int i = 0; i < 6; i++)
                {
                    float a0 = i * Mathf.PI / 3f, a1 = (i + 1) * Mathf.PI / 3f;
                    var p0 = head + (u * Mathf.Cos(a0) + v * Mathf.Sin(a0)) * 0.05f;
                    var p1 = head + (u * Mathf.Cos(a1) + v * Mathf.Sin(a1)) * 0.05f;
                    b.Add(p0, p1, head + face * 0.07f, StemGreen, false);
                    b.Add(p1, p0, head - face * 0.02f, LeafGreen, false);
                }
            }
            else if (stage == 4)
            {
                const float disc = 0.075f, petalIn = 0.06f, petalOut = 0.2f;
                var c = head + face * 0.012f;
                for (int i = 0; i < 10; i++)
                {
                    float a0 = i * Mathf.PI / 5f, a1 = (i + 1) * Mathf.PI / 5f;
                    var p0 = c + (u * Mathf.Cos(a0) + v * Mathf.Sin(a0)) * disc;
                    var p1 = c + (u * Mathf.Cos(a1) + v * Mathf.Sin(a1)) * disc;
                    b.Add(p0, p1, c + face * 0.02f, DiscBrown, false);                   // domed seed disc
                    b.Add(p1, p0, head - face * 0.03f, StemGreen, false);                // green back
                }
                const int petals = 14;
                for (int i = 0; i < petals; i++)
                {
                    float a = i * Mathf.PI * 2f / petals, w = Mathf.PI / petals * 0.9f;
                    Vector3 Dir(float ang) => u * Mathf.Cos(ang) + v * Mathf.Sin(ang);
                    var inner = head + Dir(a) * petalIn;
                    var left = head + Dir(a - w) * (petalIn + 0.05f);
                    var right = head + Dir(a + w) * (petalIn + 0.05f);
                    var tip = head + Dir(a) * petalOut - face * 0.02f;
                    b.Quad(inner, right, tip, left, Color.white, true);
                }
            }
            var mesh = b.Build();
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
