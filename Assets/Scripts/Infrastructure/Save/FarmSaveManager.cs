using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using UnityEngine;
using WheatFarm.Buildings;
using WheatFarm.Core.Data;
using WheatFarm.DayNight;
using WheatFarm.Economy;
using WheatFarm.Farming;
using WheatFarm.Inventory;

namespace WheatFarm.Infrastructure.Save
{
    /// <summary>
    /// Orchestrates save/load across all game services.
    /// Lives in FarmScope — has access to all services via parent chain.
    /// </summary>
    public interface IFarmSaveManager
    {
        UniTask SaveGame();
        UniTask LoadGame();
        bool HasSave { get; }
    }

    public class FarmSaveManager : IFarmSaveManager
    {
        private readonly IFarmSaveService _saveService;
        private readonly IChunkSystem _chunkSystem;
        private readonly IWalletService _wallet;
        private readonly IInventoryService _inventory;
        private readonly IDayNightService _dayNight;
        private readonly IPlacementService _placement;
        private readonly IProductionService _production;
        private readonly ITreePlacementService _trees;
        private readonly PlantDatabase _plantDb;
        private readonly PlaceableDatabase _placeableDb;
        private readonly IPlantUnlockService _unlock;
        private readonly IDyeUnlockService _dyeUnlock;
        private readonly IBuildingUnlockService _buildingUnlock;
        private readonly IContractService _contracts;
        private readonly ContractRotationService _rotation;
        private readonly ContractDatabase _contractDb;
        private readonly WheatFarm.Player.Charges.IToolChargeService _charges;


        /// <summary>Must match PlantSystem.MinGrowthScale</summary>
        private const float MinGrowthScale = 0.3f;

        public bool HasSave => _saveService.HasSave();

        public FarmSaveManager(
            IFarmSaveService saveService,
            IChunkSystem chunkSystem,
            IWalletService wallet,
            IInventoryService inventory,
            IDayNightService dayNight,
            IPlacementService placement,
            IProductionService production,
            ITreePlacementService trees,
            PlantDatabase plantDb,
            PlaceableDatabase placeableDb = null,
            IPlantUnlockService unlock = null,
            IDyeUnlockService dyeUnlock = null,
            IContractService contracts = null,
            ContractRotationService rotation = null,
            ContractDatabase contractDb = null,
            IBuildingUnlockService buildingUnlock = null,
            WheatFarm.Player.Charges.IToolChargeService charges = null)
        {
            _charges = charges;
            _saveService = saveService;
            _chunkSystem = chunkSystem;
            _wallet = wallet;
            _inventory = inventory;
            _dayNight = dayNight;
            _placement = placement;
            _production = production;
            _trees = trees;
            _plantDb = plantDb;
            _placeableDb = placeableDb;
            _unlock = unlock;
            _dyeUnlock = dyeUnlock;
            _contracts = contracts;
            _rotation = rotation;
            _contractDb = contractDb;
            _buildingUnlock = buildingUnlock;

        }

        public async UniTask SaveGame()
        {
            var data = CollectSaveData();
            await _saveService.Save(data);
        }

        public async UniTask LoadGame()
        {
            var data = await _saveService.Load();
            RestoreFromData(data);
        }

        // ── Collect ──────────────────────────────────────────────

        private FarmSaveData CollectSaveData()
        {
            var data = new FarmSaveData
            {
                Coins = _wallet.Coins.CurrentValue,
                DayNightTime = _dayNight.TimeNormalized.CurrentValue
            };

            // Chunks + sub-cells
            foreach (var chunk in _chunkSystem.GetAllUnlockedChunks())
            {
                var chunkSave = new ChunkSaveData
                {
                    CoordX = chunk.ChunkCoord.x,
                    CoordY = chunk.ChunkCoord.y,
                    Unlocked = chunk.Unlocked,
                    SubCells = new SubCellSaveData[chunk.CellCount]
                };

                for (int i = 0; i < chunk.CellCount; i++)
                {
                    var cell = chunk.Cells[i];
                    chunkSave.SubCells[i] = new SubCellSaveData
                    {
                        PlantId = cell.PlantId ?? "",
                        Growth = cell.Growth,
                        Watered = cell.Watered,
                        FertilizerMultiplier = cell.FertilizerMultiplier,
                        Color = (Color32)cell.Color, // explicit Color→Color32 (0..1 → 0..255)
                        Occupied = cell.Occupied,
                        BaseScale = cell.BaseScale,
                        RotationY = cell.RotationY,
                        GroundState = (int)cell.GroundState
                    };
                }

                data.Chunks.Add(chunkSave);
            }

            // Placed objects (buildings/decor via PlacementService)
            foreach (var obj in _placement.PlacedObjects)
            {
                data.PlacedObjects.Add(new PlacedObjectSaveData
                {
                    PlaceableId = obj.Data.PlaceableId,
                    ChunkCoordX = obj.ChunkCoord.x,
                    ChunkCoordY = obj.ChunkCoord.y,
                    CellX = obj.CellX,
                    CellY = obj.CellY,
                    RotationY = obj.RotationY,
                    Level = obj.Level,
                    RotationSteps = obj.RotationSteps
                });
            }

            // Trees
            foreach (var t in _trees.PlacedTrees)
            {
                // Tree growth lives in the center cell tracked by PlantSystem.
                float growth = 0f;
                var centerChunk = _chunkSystem.GetChunk(t.CenterChunk);
                if (centerChunk != null)
                {
                    int idx = centerChunk.CellIndex(t.CenterCellX, t.CenterCellY);
                    if (idx >= 0 && idx < centerChunk.CellCount)
                        growth = centerChunk.Cells[idx].Growth;
                }

                data.Trees.Add(new TreeSaveData
                {
                    PlantId = t.Data.PlantId,
                    PosX = t.WorldPosition.x,
                    PosY = t.WorldPosition.y,
                    PosZ = t.WorldPosition.z,
                    Growth = growth,
                    Scale = t.Scale,
                    RotationY = t.RotationY,
                    Color = Color.white
                });
            }

            // Inventory
            foreach (var item in _inventory.Items)
            {
                data.Inventory.Add(new InventoryItemSaveData
                {
                    ItemId = item.ItemId,
                    Type = (int)item.Type,
                    Amount = item.Amount
                });
            }

            // Production slots
            data.ProductionSlots = _production.GetSaveData();
            data.UnlockedPlants = _unlock?.ToSaveList() ?? new List<string>();
            data.UnlockedDyes = _dyeUnlock?.ToSaveList() ?? new List<string>();
            data.UnlockedBuildings = _buildingUnlock?.ToSaveList() ?? new List<string>();

            // Tool containers (water / paint / seed bag / basket)
            if (_charges != null)
            {
                data.ToolCharges = _charges.Snapshot();
                data.HasToolCharges = true;
            }

            // Contracts: active board + daily rotation state
            if (_contracts != null)
            {
                foreach (var active in _contracts.ActiveContracts)
                {
                    data.ActiveContracts.Add(new ContractSaveData
                    {
                        ContractId = active.Data.ContractId,
                        Progress = active.Progress
                    });
                }
            }
            if (_rotation != null)
            {
                var (availableIds, dayIndex) = _rotation.ToSave();
                data.AvailableContractIds = availableIds;
                data.ContractDayIndex = dayIndex;
            }


            Debug.Log($"[FarmSaveManager] Collected: {data.Chunks.Count} chunks, " +
                      $"{data.PlacedObjects.Count} placed objects, {data.Trees.Count} trees, " +
                      $"{data.Inventory.Count} items, {data.Coins} coins");
            return data;
        }

        // ── Restore ─────────────────────────────────────────────

        private void RestoreFromData(FarmSaveData data)
        {
            if (data == null) return;

            // Wallet
            _wallet.SetCoins(data.Coins);

            // Unlocked plants
            if (_unlock != null)
                _unlock.LoadFrom(data.UnlockedPlants);

            // Unlocked dyes
            if (_dyeUnlock != null && data.UnlockedDyes != null)
                _dyeUnlock.LoadFrom(data.UnlockedDyes);

            // Unlocked buildings
            if (_buildingUnlock != null && data.UnlockedBuildings != null)
                _buildingUnlock.LoadFrom(data.UnlockedBuildings);

            // Tool containers: older saves have none -> new-game defaults (full can/bucket, empty bag/basket)
            if (_charges != null)
            {
                if (data.HasToolCharges) _charges.Restore(data.ToolCharges);
                else _charges.ResetToNewGame();
            }

            // Contracts: active board + daily rotation state (after unlocks so
            // rotation eligibility on the next Dawn sees the restored sets)
            if (_contracts != null && _contractDb != null && data.ActiveContracts != null)
            {
                while (_contracts.ActiveContracts.Count > 0)
                    _contracts.AbandonContract(0);
                foreach (var saved in data.ActiveContracts)
                {
                    var contract = _contractDb.GetById(saved.ContractId);
                    if (contract != null)
                        _contracts.AcceptContract(contract);
                }
            }
            _rotation?.LoadFrom(data.AvailableContractIds, data.ContractDayIndex);


            // Day/Night time
            _dayNight.SetTime(data.DayNightTime);

            // Inventory
            _inventory.Clear();
            foreach (var item in data.Inventory)
            {
                _inventory.TryAdd(new InventoryItem(item.ItemId, (ItemType)item.Type, item.Amount));
            }

            // Chunks + sub-cells
            foreach (var chunkSave in data.Chunks)
            {
                var coord = new Vector2Int(chunkSave.CoordX, chunkSave.CoordY);
                _chunkSystem.TryUnlockChunk(coord);
                var chunk = _chunkSystem.GetChunk(coord);
                if (chunk == null) continue;

                int count = Mathf.Min(chunkSave.SubCells?.Length ?? 0, chunk.CellCount);
                int res = _chunkSystem.SubCellResolution;
                for (int i = 0; i < count; i++)
                {
                    var saved = chunkSave.SubCells[i];
                    // Color32→Color implicit conversion (0..255 → 0..1) — no manual /255 needed
                    Color restoredColor = saved.Color;
                    chunk.Cells[i] = new SubCellState
                    {
                        PlantId = string.IsNullOrEmpty(saved.PlantId) ? null : saved.PlantId,
                        Growth = saved.Growth,
                        Watered = saved.Watered,
                        FertilizerMultiplier = saved.FertilizerMultiplier,
                        Color = restoredColor,
                        Occupied = saved.Occupied,
                        BaseScale = saved.BaseScale,
                        RotationY = saved.RotationY,
                        GroundState = (GroundState)saved.GroundState
                    };

                    // Sync GPU data
                    if (!string.IsNullOrEmpty(saved.PlantId))
                    {
                        ref var props = ref chunk.MeshProps[i];

                        // Rebuild TRS matrix: position relative to chunk bounds center (shader requirement)
                        int cellX = i % res;
                        int cellY = i / res;
                        Vector3 worldPos = _chunkSystem.CellToWorld(coord, cellX, cellY);
                        Vector3 relPos = worldPos - _chunkSystem.ChunkBoundsCenter(coord);

                        var plantData = _plantDb?.GetById(saved.PlantId);
                        float visualScale = saved.BaseScale * (plantData != null
                            ? plantData.GrowthScale(saved.Growth, MinGrowthScale)
                            : Mathf.Lerp(MinGrowthScale, 1f, Mathf.Clamp01(saved.Growth)));
                        props.m = Matrix4x4.TRS(
                            relPos,
                            Quaternion.Euler(0, saved.RotationY, 0),
                            plantData != null ? plantData.ScaleVector(visualScale) : Vector3.one * visualScale);

                        int meshId = plantData?.MeshIdFor(saved.Growth) ?? 1;
                        props.cropState = new Vector4(meshId, saved.Growth, saved.GroundState, 0f);
                        var shown = plantData != null ? plantData.GpuColor(restoredColor) : PlantData.ToGpu(restoredColor);
                        props.color = new Vector4(shown.r, shown.g, shown.b, shown.a);
                    }
                }
                chunk.Dirty = true;
            }

            // Trees (restore via PlantDatabase lookup)
            foreach (var treeSave in data.Trees)
            {
                var plantData = _plantDb?.GetById(treeSave.PlantId);
                if (plantData == null) continue;

                var worldPos = new Vector3(treeSave.PosX, treeSave.PosY, treeSave.PosZ);
                _trees.RestoreTree(plantData, worldPos, treeSave.Scale, treeSave.RotationY);
            }

            // Placed objects (restore via PlaceableDatabase lookup)
            if (_placeableDb != null)
            {
                foreach (var poSave in data.PlacedObjects)
                {
                    var placeableData = _placeableDb.GetById(poSave.PlaceableId);
                    if (placeableData == null) continue;

                    var coord = new Vector2Int(poSave.ChunkCoordX, poSave.ChunkCoordY);
                    _placement.RestorePlace(
                        placeableData, coord, poSave.CellX, poSave.CellY,
                        poSave.RotationSteps, poSave.RotationY, poSave.Level);
                }
            }

            // Production slots (restore after placed objects exist)
            if (data.ProductionSlots != null)
            {
                foreach (var slotData in data.ProductionSlots)
                {
                    var building = _placement.PlacedObjects
                        .FirstOrDefault(po => po.Data.PlaceableId == slotData.PlaceableId
                            && po.ChunkCoord == slotData.ChunkCoord
                            && po.CellX == slotData.CellX
                            && po.CellY == slotData.CellY);
                    if (building == null) continue;

                    var recipe = building.Data.Recipes?
                        .FirstOrDefault(r => r != null && r.RecipeId == slotData.RecipeId);
                    if (recipe == null) continue;

                    _production.RestoreSlot(
                        building, recipe, slotData.TimeRemaining, slotData.AutoRepeat);
                }
            }

            Debug.Log($"[FarmSaveManager] Restored: {data.Chunks.Count} chunks, " +
                      $"{data.PlacedObjects.Count} placed objects, {data.Trees.Count} trees, " +
                      $"{data.Inventory.Count} items, {data.Coins} coins");
        }
    }
}
