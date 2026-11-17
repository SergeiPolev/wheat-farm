#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using VContainer;
using WheatFarm.Core.Data;
using WheatFarm.Farming;

namespace WheatFarm.Infrastructure.Cheats
{
    /// <summary>
    /// Dev-only GPU benchmark: fills every unlocked cell with one crop at a time (fully grown),
    /// then averages FrameTimingManager GPU time. Add to a GameObject in Play Mode; read Report when Done.
    /// Needs "Frame Timing Stats" in Player Settings (otherwise GPU time reads 0).
    /// </summary>
    public class RenderBenchmark : MonoBehaviour
    {
        public static string Report = "";
        public static bool Done;
        public static string[] Crops = { "", "wheat", "sunflower", "corn", "tomato" };
        public static int SampleFrames = 40;
        public static int Rounds = 3;

        /// <summary>Render variants measured per crop: (label, forced LOD or -1, forced crop shadows or null).</summary>
        public static (string label, int lod, bool? shadows)[] Variants = { ("config", -1, null) };

        private void Start()
        {
            Done = false;
            Report = "running";
            Run().Forget();
        }

        private async UniTaskVoid Run()
        {
            var c = FindFirstObjectByType<FarmScope>().Container;
            var chunks = c.Resolve<IChunkSystem>();
            var plants = c.Resolve<IPlantSystem>();
            var db = c.Resolve<PlantDatabase>();
            var sb = new StringBuilder();
            await UniTask.DelayFrame(10);

            foreach (var id in Crops)
            {
                Clear(chunks, plants);
                int n = 0;
                if (id != "")
                {
                    var data = db.GetById(id);
                    foreach (var ch in chunks.GetAllUnlockedChunks())
                        for (int y = 0; y < ch.Resolution; y++)
                        for (int x = 0; x < ch.Resolution; x++)
                            if (plants.Plant(ch.ChunkCoord, x, y, data)) { plants.ForceMature(ch.ChunkCoord, x, y); n++; }
                }
                // GPU clocks drift between frames when the Editor is unfocused, so variants are interleaved
                // over several rounds and each reports the best per-round median.
                var best = new double[Variants.Length];
                for (int i = 0; i < best.Length; i++) best[i] = double.MaxValue;
                for (int round = 0; round < Rounds; round++)
                    for (int i = 0; i < Variants.Length; i++)
                    {
                        ChunkCropRenderer.ForceLod = Variants[i].lod;
                        ChunkCropRenderer.ForceCropShadows = Variants[i].shadows;
                        await UniTask.DelayFrame(5);
                        best[i] = System.Math.Min(best[i], await SampleMedianGpu());
                    }
                for (int i = 0; i < Variants.Length; i++)
                    sb.AppendLine($"{(id == "" ? "empty" : id),-10} {Variants[i].label,-14} plants={n,5}  gpu={best[i]:F2}ms");
                ChunkCropRenderer.ForceLod = -1;
                ChunkCropRenderer.ForceCropShadows = null;
            }
            Clear(chunks, plants);
            Report = sb.ToString();
            Debug.Log("[RenderBenchmark]\n" + Report);
            Done = true;
            Destroy(gameObject);
        }

        private static void Clear(IChunkSystem chunks, IPlantSystem plants)
        {
            foreach (var ch in chunks.GetAllUnlockedChunks())
                for (int y = 0; y < ch.Resolution; y++)
                for (int x = 0; x < ch.Resolution; x++)
                    if (!string.IsNullOrEmpty(ch.Cells[ch.CellIndex(x, y)].PlantId)) plants.Uproot(ch.ChunkCoord, x, y);
        }

        private static async UniTask<double> SampleMedianGpu()
        {
            var t = new FrameTiming[1];
            var v = new System.Collections.Generic.List<double>(SampleFrames);
            for (int i = 0; i < SampleFrames; i++)
            {
                await UniTask.NextFrame();
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, t) == 1 && t[0].gpuFrameTime > 0) v.Add(t[0].gpuFrameTime);
            }
            if (v.Count == 0) return 0;
            v.Sort();
            return v[v.Count / 2];
        }
    }
}
#endif
