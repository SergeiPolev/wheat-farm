using NUnit.Framework;
using UnityEngine;
using WheatFarm.Core.Data;

namespace WheatFarm.Tests
{
    public class PlantColorTests
    {
        private static PlantData Plant(Color natural)
        {
            var p = ScriptableObject.CreateInstance<PlantData>();
            p.NaturalColor = natural;
            return p;
        }

        [Test]
        public void UnpaintedCell_ShowsNaturalLeafColor()
        {
            var green = new Color(0.2f, 0.35f, 0.18f);
            Assert.AreEqual(green, Plant(green).ShownColor(Color.white));
        }

        [Test]
        public void PaintedCell_ShowsThePaint()
        {
            var pink = new Color(0.85f, 0.3f, 0.75f);
            Assert.AreEqual(pink, Plant(Color.green).ShownColor(pink));
        }

        [Test]
        public void GpuColor_IsLinear_InLinearProjects()
        {
            var c = new Color(0.5f, 0.5f, 0.5f);
            var gpu = Plant(Color.white).GpuColor(c);
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
                Assert.Less(gpu.r, 0.25f, "sRGB 0.5 should upload as ~0.21 linear, otherwise crops wash out");
            else
                Assert.AreEqual(c, gpu);
        }

        private static PlantData Staged()
        {
            var p = Plant(Color.white);
            p.MeshId = 1;
            p.Stages = new[]
            {
                new GrowthStage { FromGrowth = 0f, MeshId = 11 },
                new GrowthStage { FromGrowth = 0.34f, MeshId = 12 },
                new GrowthStage { FromGrowth = 0.67f, MeshId = 13 },
            };
            return p;
        }

        [Test]
        public void Stages_PickModelByGrowth_MatureOnlyWhenFullyGrown()
        {
            var p = Staged();
            Assert.AreEqual(11, p.MeshIdFor(0.1f));
            Assert.AreEqual(12, p.MeshIdFor(0.5f));
            Assert.AreEqual(13, p.MeshIdFor(0.99f));
            Assert.AreEqual(1, p.MeshIdFor(1f), "harvestable plants must show the mature model");
        }

        [Test]
        public void NoStages_AlwaysMatureModel_AndScaleCarriesGrowth()
        {
            var p = Plant(Color.white);
            p.MeshId = 4;
            Assert.AreEqual(4, p.MeshIdFor(0.1f));
            Assert.AreEqual(0.3f, p.GrowthScale(0f, 0.3f), 1e-4f);
            Assert.AreEqual(PlantData.StagedMinScale, Staged().GrowthScale(0f, 0.3f), 1e-4f);
        }
    }
}
