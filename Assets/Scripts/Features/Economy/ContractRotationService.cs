using System;
using System.Collections.Generic;
using System.Linq;
using ObservableCollections;
using R3;
using VContainer.Unity;
using WheatFarm.Core.Data;
using WheatFarm.DayNight;

namespace WheatFarm.Economy
{
    /// <summary>
    /// Rebuilds the *available* contract set each Dawn from the eligible pool:
    /// contracts whose reward isn't already unlocked, whose requirements are
    /// obtainable (no items from locked plants), and which aren't already active.
    /// The set + day index persist across save/load; loading suppresses the
    /// initial-phase rotation so a restored board isn't immediately reshuffled.
    /// </summary>
    public class ContractRotationService : IStartable, IDisposable
    {
        /// <summary>Contracts offered per day.</summary>
        public const int DailyCount = 4;

        private readonly ContractDatabase _db;
        private readonly IDayNightService _dayNight;
        private readonly IPlantUnlockService _plants;
        private readonly IDyeUnlockService _dyes;
        private readonly IContractService _contracts;
        private readonly PlantDatabase _plantDb;
        private readonly PlaceableDatabase _placeableDb;
        private readonly IBuildingUnlockService _buildings;
        private IDisposable _subscription;
        private bool _sawFirstPhase; // ReadOnlyReactiveProperty replays current value on subscribe
        private Dictionary<string, List<(PlaceableData building, RecipeData recipe)>> _producers;

        public ObservableList<ContractData> Available { get; } = new();
        public int DayIndex { get; private set; }

        public ContractRotationService(
            ContractDatabase db,
            IDayNightService dayNight,
            IPlantUnlockService plants,
            IDyeUnlockService dyes,
            IContractService contracts,
            PlantDatabase plantDb,
            PlaceableDatabase placeableDb = null,
            IBuildingUnlockService buildings = null)
        {
            _db = db;
            _dayNight = dayNight;
            _plants = plants;
            _dyes = dyes;
            _contracts = contracts;
            _plantDb = plantDb;
            _placeableDb = placeableDb;
            _buildings = buildings;
        }

        /// <summary>Lazy map: recipe output item → (building, recipe) pairs able to produce it.</summary>
        private Dictionary<string, List<(PlaceableData building, RecipeData recipe)>> Producers
        {
            get
            {
                if (_producers != null) return _producers;
                _producers = new Dictionary<string, List<(PlaceableData, RecipeData)>>();
                if (_placeableDb?.Items != null)
                    foreach (var p in _placeableDb.Items)
                        if (p?.Recipes != null)
                            foreach (var r in p.Recipes)
                                if (r != null && !string.IsNullOrEmpty(r.Output.ItemId))
                                {
                                    if (!_producers.TryGetValue(r.Output.ItemId, out var list))
                                        _producers[r.Output.ItemId] = list = new List<(PlaceableData, RecipeData)>();
                                    list.Add((p, r));
                                }
                return _producers;
            }
        }

        public void Start()
        {
            // Fresh session without a save: fill the board once
            if (Available.Count == 0)
                Rotate();

            if (_dayNight != null)
            {
                _subscription = _dayNight.CurrentPhase.Subscribe(phase =>
                {
                    // Skip the replayed current value — only genuine transitions into Dawn rotate
                    if (!_sawFirstPhase)
                    {
                        _sawFirstPhase = true;
                        return;
                    }
                    if (phase == TimeOfDay.Dawn)
                        Rotate();
                });
            }
        }

        public void Dispose()
        {
            _subscription?.Dispose();
            _subscription = null;
        }

        /// <summary>Deterministic pick of at most n eligible contracts (seeded shuffle).</summary>
        public IReadOnlyList<ContractData> SelectEligible(int n, int seed)
        {
            var eligible = new List<ContractData>();
            if (_db?.Contracts != null)
                foreach (var c in _db.Contracts)
                    if (c != null && IsEligible(c))
                        eligible.Add(c);

            var rng = new Random(seed);
            for (int i = eligible.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (eligible[i], eligible[j]) = (eligible[j], eligible[i]);
            }

            if (eligible.Count > n)
                eligible.RemoveRange(n, eligible.Count - n);
            return eligible;
        }

        public void Rotate()
        {
            DayIndex++;
            Available.Clear();
            foreach (var c in SelectEligible(DailyCount, DayIndex))
                Available.Add(c);
        }

        public (List<string> ids, int dayIndex) ToSave() =>
            (Available.Select(c => c.ContractId).ToList(), DayIndex);

        public void LoadFrom(IEnumerable<string> ids, int dayIndex)
        {
            DayIndex = dayIndex;
            Available.Clear();
            if (ids == null) return;
            foreach (var id in ids)
            {
                var contract = _db?.GetById(id);
                if (contract != null)
                    Available.Add(contract);
            }
        }

        private bool IsEligible(ContractData c)
        {
            // Reward already owned → pointless offer
            if (!string.IsNullOrEmpty(c.UnlockPlantId) && _plants.IsUnlocked(c.UnlockPlantId))
                return false;
            if (!string.IsNullOrEmpty(c.UnlockDyeId) && _dyes.UnlockedIds.Contains(c.UnlockDyeId))
                return false;
            // IsUnlocked (not UnlockedIds.Contains): default-unlocked ids never enter the granted set
            if (_buildings != null && !string.IsNullOrEmpty(c.UnlockBuildingId)
                && _buildings.IsUnlocked(_placeableDb?.GetById(c.UnlockBuildingId)))
                return false;

            // Already on the active board
            for (int i = 0; i < _contracts.ActiveContracts.Count; i++)
                if (_contracts.ActiveContracts[i].Data.ContractId == c.ContractId)
                    return false;

            // Every required item must be obtainable right now (see IsObtainable).
            if (c.Required != null)
            {
                var memo = new Dictionary<string, bool>();
                foreach (var req in c.Required)
                    if (!IsObtainable(req.ItemId, memo))
                        return false;
            }

            return true;
        }

        /// <summary>
        /// An item that IS a plant must be unlocked. A recipe-produced item needs an unlocked
        /// producer building with at least one recipe whose inputs are all obtainable themselves
        /// (so a bouquet needs the Workshop AND roses, a pie needs cherries for the jam). Items in
        /// neither set (e.g. wood from uprooting trees) are always obtainable. Recipe cycles are
        /// treated as not obtainable via the cycle (in-progress entries read as false).
        /// </summary>
        private bool IsObtainable(string itemId, Dictionary<string, bool> memo)
        {
            if (string.IsNullOrEmpty(itemId)) return true;
            if (memo.TryGetValue(itemId, out var known)) return known;

            if (_plantDb?.GetById(itemId) != null)
                return memo[itemId] = _plants.IsUnlocked(itemId);

            if (!Producers.TryGetValue(itemId, out var producers))
                return memo[itemId] = true;

            memo[itemId] = false; // cycle guard
            foreach (var (building, recipe) in producers)
            {
                if (_buildings != null && !_buildings.IsUnlocked(building)) continue;
                bool inputsOk = true;
                if (recipe.Inputs != null)
                    foreach (var input in recipe.Inputs)
                        if (!IsObtainable(input.ItemId, memo)) { inputsOk = false; break; }
                if (inputsOk) return memo[itemId] = true;
            }
            return false;
        }
    }
}
