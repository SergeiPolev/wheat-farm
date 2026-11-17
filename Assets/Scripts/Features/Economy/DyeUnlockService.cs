using System;
using System.Collections.Generic;
using System.Linq;
using WheatFarm.Core.Data;
using WheatFarm.Inventory;

namespace WheatFarm.Economy
{
    /// <summary>
    /// Tracks which dyes the player has unlocked. A dye with Cost 0 is always unlocked (e.g. White
    /// = reset). Buying a locked dye spends coins once, after which it can be used freely.
    /// Mirrors the PlantUnlockService pattern but folds the coin purchase in directly.
    /// </summary>
    public interface IDyeUnlockService
    {
        IReadOnlyCollection<string> UnlockedIds { get; }
        event Action Changed;
        bool IsUnlocked(DyeData dye);
        bool TryUnlock(DyeData dye);
        /// <summary>True when the dye can be unlocked with pigments the player already holds.</summary>
        bool CanPayWithPigments(DyeData dye);
        /// <summary>Free by-id grant (contract rewards bypass the coin cost).</summary>
        void Grant(string dyeId);
        List<string> ToSaveList();
        void LoadFrom(IEnumerable<string> ids);
    }

    public class DyeUnlockService : IDyeUnlockService
    {
        private readonly IWalletService _wallet;
        private readonly IInventoryService _inventory;
        private readonly HashSet<string> _unlocked = new();

        public DyeUnlockService(IWalletService wallet, IInventoryService inventory = null)
        {
            _wallet = wallet;
            _inventory = inventory;
        }

        /// <summary>Pigment cost: CraftIngredientIds grouped (a repeated id = more of that pigment).</summary>
        public static Dictionary<string, int> PigmentCost(DyeData dye)
        {
            var cost = new Dictionary<string, int>();
            if (dye == null || !dye.RequiresCrafting || dye.CraftIngredientIds == null) return cost;
            foreach (var id in dye.CraftIngredientIds)
                if (!string.IsNullOrEmpty(id)) cost[id] = cost.TryGetValue(id, out int n) ? n + 1 : 1;
            return cost;
        }

        public bool CanPayWithPigments(DyeData dye)
        {
            if (_inventory == null || IsUnlocked(dye)) return false;
            var cost = PigmentCost(dye);
            if (cost.Count == 0) return false;
            foreach (var kv in cost)
                if (!_inventory.HasItem(kv.Key, kv.Value)) return false;
            return true;
        }

        public IReadOnlyCollection<string> UnlockedIds => _unlocked;

        public event Action Changed;

        public bool IsUnlocked(DyeData dye)
        {
            if (dye == null) return false;
            return dye.Cost <= 0 || _unlocked.Contains(dye.DyeId);
        }

        public bool TryUnlock(DyeData dye)
        {
            if (dye == null) return false;
            if (IsUnlocked(dye)) return true;

            // Pigments from the Dye House pay for the colour instead of coins (all-or-nothing).
            if (CanPayWithPigments(dye))
            {
                foreach (var kv in PigmentCost(dye)) _inventory.TryConsume(kv.Key, kv.Value);
            }
            else if (!_wallet.TrySpend(dye.Cost)) return false;

            _unlocked.Add(dye.DyeId);
            Changed?.Invoke();
            return true;
        }

        public void Grant(string dyeId)
        {
            if (!string.IsNullOrEmpty(dyeId) && _unlocked.Add(dyeId))
                Changed?.Invoke();
        }

        public List<string> ToSaveList() => _unlocked.ToList();

        public void LoadFrom(IEnumerable<string> ids)
        {
            _unlocked.Clear();
            if (ids != null)
                foreach (var id in ids)
                    if (!string.IsNullOrEmpty(id)) _unlocked.Add(id);
            Changed?.Invoke();
        }
    }
}
