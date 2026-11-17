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
    }
}
