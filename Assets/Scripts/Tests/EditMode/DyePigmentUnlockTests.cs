using NUnit.Framework;
using UnityEngine;
using WheatFarm.Core.Data;
using WheatFarm.Economy;
using WheatFarm.Inventory;

namespace WheatFarm.Tests
{
    /// <summary>Dye House pigments pay for palette colours instead of coins.</summary>
    public class DyePigmentUnlockTests
    {
        private WalletService _wallet;
        private InventoryService _inventory;

        [SetUp]
        public void SetUp() { _wallet = new WalletService(); _inventory = new InventoryService(); }

        [TearDown]
        public void TearDown() => _wallet.Dispose();

        private static DyeData Red()
        {
            var d = ScriptableObject.CreateInstance<DyeData>();
            d.DyeId = "red"; d.Cost = 20;
            d.RequiresCrafting = true;
            d.CraftIngredientIds = new[] { "pigment_red", "pigment_red", "pigment_red" };
            return d;
        }

        private void GivePigments(int n) => _inventory.TryAdd(new InventoryItem("pigment_red", ItemType.Product, n));

        [Test]
        public void EnoughPigments_UnlockWithoutCoins_AndConsumeThem()
        {
            _wallet.SetCoins(100);
            GivePigments(4);
            var svc = new DyeUnlockService(_wallet, _inventory);
            var red = Red();

            Assert.IsTrue(svc.CanPayWithPigments(red));
            Assert.IsTrue(svc.TryUnlock(red));
            Assert.IsTrue(svc.IsUnlocked(red));
            Assert.AreEqual(1, _inventory.GetAmount("pigment_red"));
            Assert.AreEqual(100, _wallet.Coins.CurrentValue, "coins must not be spent when pigments pay");
        }

        [Test]
        public void NotEnoughPigments_FallsBackToCoins_AndKeepsPigments()
        {
            _wallet.SetCoins(100);
            GivePigments(2);
            var svc = new DyeUnlockService(_wallet, _inventory);

            Assert.IsFalse(svc.CanPayWithPigments(Red()));
            Assert.IsTrue(svc.TryUnlock(Red()));
            Assert.AreEqual(2, _inventory.GetAmount("pigment_red"));
            Assert.AreEqual(80, _wallet.Coins.CurrentValue);
        }

        [Test]
        public void PigmentCost_GroupsRepeatedIds()
        {
            var cost = DyeUnlockService.PigmentCost(Red());
            Assert.AreEqual(1, cost.Count);
            Assert.AreEqual(3, cost["pigment_red"]);
        }
    }
}
