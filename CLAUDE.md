# CLAUDE.md

## Project Overview

Farm creative sandbox for Steam (PC). Isometric top-down perspective. Player builds a farm where the field is a creative canvas -- plant crops, trees, bushes, change their colors, place buildings. Beauty requires effort: seeds, dyes, buildings cost money earned through farming.

**Vibe:** Spilled, Stardew Valley. Meditative with optional goals.

**Design doc:** `docs/plans/2026-03-04-wheat-farm-design.md`
**Implementation plan:** `docs/plans/2026-03-04-wheat-farm-implementation.md` (11 phases, ~35 tasks)

## Tech Stack

- **Unity 6000.7.0b6** (beta), URP 17.7.0, Cinemachine 6.7.0. Pinned git packages: UniTask 2.5.11, R3.Unity 1.3.1, VContainer 1.19.0, CoplayDev unity-mcp v10.3.0
- **DI:** VContainer (hierarchical scopes: RootScope -> GameScope -> FarmScope)
- **Reactive:** R3 (ReactiveProperty, Subject). R3.Unity via git URL + R3.dll via NuGetForUnity
- **Async:** UniTask (replacing coroutines)
- **UI Pattern:** MVP (View / Presenter / Service)
- **Rendering:** GPU Instanced Indirect (DrawMeshInstancedIndirect + ComputeBuffers)
- **Other:** DOTween, LeanPool, NaughtyAttributes, Graphy

## Agent Instructions

When spawning sub-agents (Task tool) to explore or modify this codebase, **always include these instructions in the prompt:**

> **Do NOT use Glob or Grep to search C# code.** This project has a Roslyn-based `csharp-analyzer` MCP server loaded. Use its tools instead:
> - `search_symbols` — find types by name pattern (e.g. `*Service`, `Contract*`)
> - `get_class_info` — full class details: fields, properties, methods, base types, DI dependencies
> - `get_method_body` — read source of a specific method without opening the whole file
> - `find_usages` — find all references to a symbol across the project
> - `get_feature_overview` — high-level view of a feature (installer, types, views, services)
> - `get_di_registrations` — see how types are registered in VContainer
> - `get_call_graph` — what calls a method / what a method calls
> - `batch_execute` — run multiple analyzer queries in one call (max 10)
> - `find_implementations` — find all classes implementing an interface
> - `get_constructor_dependencies` — quick DI dependency check
>
> Use Glob/Grep only for non-C# files (assets, configs, shaders, markdown).
> After editing C# files, call `reload_project` to refresh the analyzer cache.

## Architecture

### Scope Hierarchy (VContainer)

```
RootScope (DontDestroyOnLoad)
├── SaveService, TimeService, ConfigDatabase
│
└── GameScope (game session)
    ├── WalletService, InventoryService, ShopService, ContractService
    ├── DayNightService, PlantDatabase
    │
    └── FarmScope (farm lifetime)
        ├── ChunkSystem, PlantSystem, BrushService, FarmRenderSystem, FarmBootstrap
        ├── ToolService, PlacementTool, WateringCanTool, SickleTool, DyeTool, FertilizerTool, UprootTool, BulldozeTool
        ├── PlacementService, ProductionService, TreePlacementService
        └── HUDPresenter, ShopPresenter, InventoryPresenter, ContractBoardPresenter, CatalogPresenter, BuildingPanelPresenter
```

### Assembly Structure (9 asmdefs)

```
WheatFarm.Core            -- interfaces, base types, MeshProperties, PlantData, PlantDatabase, PlaceableData, PlaceableDatabase
WheatFarm.Infrastructure  -- VContainer scopes (RootScope, GameScope, FarmScope), save/load
WheatFarm.Farming         -- PlantSystem, ChunkSystem, ChunkCropRenderer, FarmRenderSystem, BrushService
WheatFarm.Buildings       -- PlacementService, ProductionService, BuildingMarker
WheatFarm.Economy         -- WalletService, ShopService, ContractService
WheatFarm.Inventory       -- InventoryService
WheatFarm.DayNight        -- DayNightService
WheatFarm.UI              -- MVP Views + Presenters (HUD, Shop, Inventory, Contracts)
WheatFarm.Player          -- PlayerController, FarmInteractionController, Tools (PlacementTool, BulldozeTool, etc.), PlantAutoSelector
```

**Dependency rule:** WheatFarm.Player -> WheatFarm.Farming (OK). Farming CANNOT reference Player.

### Data Flow

```
Input -> FarmInteractionController -> ToolService -> ITool -> BrushService (area)
  -> PlantSystem/PlacementService (state change) -> ChunkData.Dirty=true
  -> FarmRenderSystem.Tick() -> ChunkCropRenderer.SyncIfDirty() -> ComputeBuffer upload -> Draw

CatalogTabBar (UI) -> CatalogPresenter -> PlacementTool.SelectPlant/SelectPlaceable
  -> PlacementTool.UseAtPosition -> PlantSystem (crops/bushes) / TreePlacementService (trees)
     / PlacementService (buildings/decor) / BrushService+GroundState (paths)
```

### Core Systems

| System | Purpose | Status |
|--------|---------|--------|
| **ChunkSystem** | Grid of chunks, CellToWorld, GetCellsInRadius, territory expansion | Working |
| **PlantSystem** | Plant/Water/Harvest/Uproot/Dye, growth in Tick(), visual scale | Working |
| **BrushService** | Brush radius (Small=1, Medium=2, Large=3), area painting | Working |
| **FarmRenderSystem** | Manages per-chunk ChunkCropRenderers, sync + draw each frame | Working |
| **FarmBootstrap** | Unlocks 25 starter chunks (5x5 grid, radius 2) | Working |
| **ToolService** | 8 tools (Placement, WateringCan, Sickle, Dye, Fertilizer, Uproot, Bulldoze) | Working |
| **PlacementService** | Unified placement/removal for buildings, decor (prefab-based) | Working |
| **PlacementTool** | Unified tool: plants + placeables, ghost preview, rotation | Working |
| **BulldozeTool** | Remove buildings/decor/paths/crops with partial refund | Working |
| **CatalogTabBar** | Category tab UI: Crops/Trees/Buildings/Decor/Paths/Tools | Working |
| **ProductionService** | Processing queues, timers, recipes, auto-repeat, slot limits | Working |
| **BuildingPanelPresenter** | MVP UI for building interaction, recipes, upgrades | Working |
| **TreePlacementService** | Multi-cell tree placement | Working |
| **WalletService** | Coins add/spend with reactive events | Working |
| **ShopService** | Catalog, purchase, unlock | Working |
| **ContractService** | Delivery contracts: consume-on-complete, coin+plant+dye rewards, abandon | Working |
| **ContractRotationService** | 4 eligible contracts/day, rotates on Dawn, persisted | Working |
| **InventoryService** | Seeds, dyes, fertilizers, harvest | Working |
| **DayNightService** | 14-min cycle, lighting | Working |

## Crop Rendering Pipeline (CRITICAL)

### How It Works

1. Each unlocked chunk gets a `ChunkCropRenderer` with its own `ComputeBuffer` and **cloned Materials**
2. `MeshProperties` struct (160 bytes): `m` (TRS matrix), `gr` (ground matrix), `color`, `uv`, `cropState`
3. `GetStructedBuffer.hlsl` provides `StructuredBuffer<MeshProperties>` to ShaderGraph
4. ShaderGraph `Grass Instanced` with `PROCEDURAL_INSTANCING_ON` keyword
5. **Multi-pass rendering:** one `DrawMeshInstancedIndirect` per (mesh, material) pair per chunk. Each material's `_Id` filters which instances are visible via ShaderGraph (`cropState.x == _Id`).

### Key Shader Rules

- **Positions are RELATIVE to chunk bounds center.** The shader does `objectToWorld = mul(objectToWorld, data.m)` — the matrix `m` is multiplied with the bounds-based objectToWorld. Using absolute world positions causes double-offset.
- **`cropState.x` must match material's `_Id` property** (currently `_Id = 1.0` on Grass.mat). Set `cropState.x = 1`.
- **`cropState.y` controls visibility.** When `cropState.y = 0`, shader moves instance to `_HiddenHeight = -2` (invisible). When `cropState.y > 0`, it appears at `_ShowHeight = 0`. **Newly planted crops MUST have `cropState.y > 0`.**
- **`cropState.y` controls visibility.** When `cropState.y = 0`, shader moves instance to `_HiddenHeight = -2` (invisible). When `cropState.y > 0`, it appears at `_ShowHeight = 0`. **Newly planted crops MUST have `cropState.y > 0`.**
- **`_Interaction_Position` is a GLOBAL shader property.** Set via `Shader.SetGlobalVector()`, NOT `material.SetVector()`. This is because each chunk clones the material (`new Material(sharedMaterial)` in ChunkCropRenderer line 32), so per-material updates to the original have no effect.
- **`_Interaction_Power = 7.24`** and **`_Interaction_Radius = 1.2`** control the grass-trampling/bending effect around `_Interaction_Position`.

### Current Render Config (FarmRenderConfig.asset)

- **CropMesh:** `Plane` from `pyramid.fbx` (very small native mesh)
- **CropMaterial:** `Grass.mat` (Grass Instanced ShaderGraph)
- **ChunkWorldSize:** 4
- **SubCellResolution:** 16 (16x16 = 256 cells per chunk)
- **StarterChunkRadius:** 2 (5x5 = 25 chunks)
- **ScaleMultiplier:** 72 (in PlantSystem.cs — compensates for small mesh and 0.25 CellWorldSize)

### Visual Growth

Plants scale from 30% to 100% as they grow (0 -> 1). `RebuildMatrix()` in `PlantSystem.Tick()` reconstructs TRS matrix each frame for growing plants. Each plant gets random `BaseScale` (from PlantData.ScaleRange) and `RotationY` at planting time.

## Player & Interaction

- **PlayerController:** WASD camera-relative movement. Player at Y=1.51 (capsule center), Rigidbody + CapsuleCollider.
- **FarmInteractionController:** Left-click → raycast to Y=0 plane → UseCurrentTool. Q/E change brush size. Scroll wheel rotates placement. Escape cancels. No keyboard tool switching (CatalogTabBar UI only). Sets `Shader.SetGlobalVector("_Interaction_Position", transform.position)` each frame for grass trampling.
- **PlantAutoSelector:** Auto-selects first unlocked plant (wheat) on start.
- **Camera:** Isometric angle (35.26°, 45°), CinemachineCamera + CinemachineFollow offset (-5, 5, -5).
- **Raycast** uses mathematical `Plane(Vector3.up, Vector3.zero)`, NOT Physics.Raycast.

## Plant Data (ScriptableObjects)

| Plant | Category | Growth | Cost | Sell | Unlocked | Renewable |
|-------|----------|--------|------|------|----------|-----------|
| Wheat | Crop | 5s* | 3 | 8 | Yes | No |
| Corn | Crop | 45s | 5 | 12 | Yes | No |
| Tomato | Crop | 50s | 6 | 15 | Yes | No |
| Sunflower | Crop | 40s | 4 | 10 | Yes | No |
| Rose | Bush | 90s | 10 | 20 | No | Yes |
| Cherry | Tree | 180s | 25 | 40 | No | Yes |

*Wheat growth = 5s for testing

## Conventions

- **DI:** VContainer constructor injection. No static ServiceLocator.
- **UI:** MVP pattern. View (MonoBehaviour, visuals only) + Presenter (pure C#, IInitializable) + Service.
- **Reactive:** R3 ReactiveProperty for state, Subject for events. No Update() polling for UI.
- **Features:** Each system = IFeatureInstaller + separate asmdef.
- **Data:** PlantData ScriptableObject per plant type (data-driven, not enums).
- **Naming:** `Service` suffix for services, `View`/`Presenter` suffix for UI, `Installer` suffix for DI.
- **Tools:** Implement `ITool` interface, registered in FarmScope. `PlacementTool` registered as `.As<PlacementTool, ITool>()`.

## VContainer Critical Notes

- **Parent scope references are NOT automatic.** Each LifetimeScope needs `parentReference.TypeName` set in Inspector:
  - RootScope: empty (root, found via VContainerSettings)
  - GameScope: `WheatFarm.Infrastructure.RootScope`
  - FarmScope: `WheatFarm.Infrastructure.GameScope`
- **ITickable.Tick()** takes no parameters. Use `Time.deltaTime` inside.
- **ITickable registration:** Use `.As<IMyService, ITickable>()`.
- **`RegisterInstance` registers as concrete type** — child scopes resolve via parent chain IF parentReference is set.

## Key Files

### Infrastructure
- `Assets/Scripts/Infrastructure/Scopes/RootScope.cs`
- `Assets/Scripts/Infrastructure/Scopes/GameScope.cs`
- `Assets/Scripts/Infrastructure/Scopes/FarmScope.cs` — registers ALL farming, tool, building, UI systems

### Farming (core gameplay)
- `Assets/Scripts/Features/Farming/PlantSystem.cs` — Plant/Water/Harvest/Tick, ScaleMultiplier=72, InitialGrowth=0.1
- `Assets/Scripts/Features/Farming/ChunkSystem.cs` — CellToWorld, ChunkBoundsCenter, GetCellsInRadius
- `Assets/Scripts/Features/Farming/ChunkCropRenderer.cs` — per-chunk ComputeBuffer + DrawMeshInstancedIndirect, **clones material**
- `Assets/Scripts/Features/Farming/FarmRenderSystem.cs` — manages all ChunkCropRenderers
- `Assets/Scripts/Features/Farming/FarmRenderConfig.cs` — ScriptableObject config
- `Assets/Scripts/Features/Farming/SubCellState.cs` — cell state (PlantId, Growth, Watered, BaseScale, RotationY, Color)
- `Assets/Scripts/Features/Farming/BrushService.cs` — area painting

### Player
- `Assets/Scripts/Player/PlayerController.cs` — WASD movement
- `Assets/Scripts/Player/FarmInteractionController.cs` — click→tool, brush size, grass interaction position
- `Assets/Scripts/Player/Tools/ITool.cs` — tool interface
- `Assets/Scripts/Player/Tools/ToolService.cs` — tool management

### Shader / Material
- `Assets/Project/Shaders/GetStructedBuffer.hlsl` — GPU instanced indirect HLSL (**DO NOT MODIFY**)
- `Assets/Project/Shaders/Grass Instanced.shadergraph` — ShaderGraph with PROCEDURAL_INSTANCING_ON
- `Assets/Project/Materials/Crops/Grass.mat` — main crop material (_Id=1, _Interaction_Power=7.24)

### Config Assets
- `Assets/Settings/FarmRenderConfig.asset` — SubCellResolution=16, ChunkWorldSize=4
- `Assets/Settings/PlantDatabase.asset` — references all 6 PlantData assets
- `Assets/Settings/Plants/Plant_*.asset` — individual plant data
- `Assets/Settings/PlaceableDatabase.asset` — references all 7 PlaceableData assets
- `Assets/Settings/Placeables/Placeable_*.asset` — individual placeable data (Mill, Bakery, Lamp, Fence, 3 paths)

### Scene
- `Assets/Project/Scenes/Main.unity` — Player, Cinemachine, Ground, RootScope>GameScope>FarmScope

## Current State

### What Works (Play Mode verified)
- VContainer DI: all 3 scopes configure correctly (Root → Game → Farm)
- 25 starter chunks (5x5), 256 cells each = 6,400 total plantable cells
- Click to plant crops (brush-based), visual growth from 30% to 100% scale
- WASD movement, isometric camera follow
- 8 tools switchable via CatalogTabBar UI (Placement, WateringCan, Sickle, Dye, Fertilizer, Uproot, Bulldoze)
- Q/E to change brush size
- Grass trampling effect follows player position (global shader property)
- GPU instanced indirect rendering (per-chunk ComputeBuffers)
- Auto-water on plant (crops grow immediately after planting)
- Per-cell ground state tracking (Grass/Tilled/Watered/Fertilized in cropState.z)
- Dual DrawMeshInstancedIndirect per chunk (ground tiles + crops, shared ComputeBuffer)
- Ground tiles with neighbor-aware edge softening + proximity fade on grass (2-cell radius)
- Cross-chunk neighbor flags computed in C# for seamless chunk boundaries
- **Economy loop**: harvest → inventory → sell → coins → buy seeds
- HarvestRewardHandler bridges PlantSystem.OnHarvested → InventoryService
- ShopService.TrySell: sell from inventory for coins via PlantDatabase prices
- **HUD**: programmatic Canvas with coins, 6 tool icons, day/night time display
- **Shop UI**: Tab to toggle, catalog from PlantDatabase, buy with coins
- **Inventory UI**: I to toggle, live-updating item list from ObservableList
- **Buildings**: 5 production buildings (Mill, Bakery, Kitchen, Workshop, Sawmill) with placeholder cube prefabs
- **Tree placement**: PlanterTool routes Category.Tree through TreePlacementService (multi-cell trunk)
- **Day/night lighting**: LightingController drives Directional Light sun arc, color, intensity, ambient
- **Save/load**: F5=Save, F9=Load, auto-load on start. Saves chunks, cells, inventory, buildings, trees, time
- Crop rotation restricted to camera-facing range (165° ± 25°)

### Universal Placement System (NEW)
- **PlaceableData**: ScriptableObject for buildings/decor/paths (10 assets: Mill, Bakery, Kitchen, Workshop, Sawmill, Lamp, Fence, 3 paths)
- **PlacementService**: Unified placement/removal for buildings (chunk-level) + decor (cell-level) with ghost preview
- **PlacementTool**: Single tool handles crops (brush), trees (single), buildings/decor (single+ghost), paths (brush)
- **BulldozeTool**: Brush-based removal of paths/crops, proximity removal of buildings/decor, 50% refund
- **CatalogTabBar**: 6 category tabs (Crops/Trees/Buildings/Decor/Paths/Tools) with item panel
- **Ghost preview**: Transparent prefab follows cursor, green=valid/red=invalid, scroll rotates (Step90/Free5)
- **Path system**: 3 path types (Stone/Wood/Brick) as GroundState 4-6, brush-painted, shader-rendered with tint colors
- Save/load extended with PlacedObjectSaveData (buildings+decor via PlacementService)

### Production System
- **ProductionService**: Processing queues with slot limits (1/2/3 per building level), auto-repeat recipes
- **5 buildings**: Mill (wheat→flour), Bakery (flour→bread), Kitchen (tomato→sauce, cherry→jam), Workshop (rose→bouquet), Sawmill (wood→planks)
- **BuildingPanelPresenter**: MVP UI — click building to open panel, start/stop recipes, upgrade, auto-repeat toggle
- **Wood from trees**: Uprooting fully grown trees yields wood (Cherry = 3 wood)
- **Upgrades**: Coins + Planks to upgrade buildings (more production slots)
- **Save/load**: Active production slots persist across save/load
- Legacy `BuildingService` and `BuildingData` removed — `PlacementService` + `PlacedObject` is the sole building system

### Contracts & Unlocks (Stage D)
- Completion is inventory-derived: CanComplete → consume all-or-nothing → coins + UnlockPlantId + UnlockDyeId (DyeUnlockService.Grant, free)
- ContractRotationService (GameScope): 4/day on transition into Dawn; excludes unlocked rewards, requirements from locked plants, active contracts; seed = DayIndex
- Save round-trips AvailableContractIds + ContractDayIndex + ActiveContracts
- Catalog: 13 contracts in Assets/Settings/ContractDatabase.asset (big_wheat→rose, rose_garden→cherry, 7 dye rewards)
- ContractStarter is a no-op placeholder (superseded by rotation, safe to delete)

### Git History
```
bf28b5f fix: use Shader.SetGlobalVector for _Interaction_Position (global shader property)
8edb3b9 feat: pass player position to crop shader for grass trampling effect
5d9dfd7 feat: increase crop density 4x (SubCellResolution 8->16), disable trampling effect
cd9e128 fix: crop positions relative to chunk bounds center, increase scale 20%
f19d775 feat: visual crop growth — plants scale up from 30% to 100% as they grow
ff6150d fix: GPU instanced crop rendering — proper scale, cropState, TRS matrix on plant placement
4c0105e feat: player controls, 6 plant data assets, PlantAutoSelector, clean up missing scripts
433fa6d feat: VContainer+R3+MVP architecture (phases 0-11), remove legacy AllServices/GameStateMachine
```

### Building Unlocks (Stage E)
- BuildingUnlockService (GameScope, mirrors Dye pattern): UnlockedByDefault || granted set; TryUnlock spends PlaceableData.UnlockCost (0 = contract-only); Grant free via ContractData.UnlockBuildingId
- Locked on start: Bakery 300c, Kitchen 400c, Workshop 400c (coin-only), Sawmill 500c; Mill/Market/Warehouse/Contracts unlocked
- Catalog gates ONLY Category.Building on click (PathBrick has UnlockedByDefault=0 with no unlock path — must stay selectable); lock badge is service-driven for all placeables
- Rotation: recipe-output→(building, recipe) map, checked **recursively** (`IsObtainable`): a produced item needs an unlocked producer with a recipe whose inputs are obtainable too — bouquet needs Workshop AND rose, pie needs cherry via jam, pink pigment needs rose; building-reward contracts excluded once owned (IsUnlocked, not UnlockedIds — default-unlocked ids never enter the granted set)
- Unlock contracts must carry NO other unlock reward (rotation hides on ANY owned reward): golden_harvest→bakery, tomato_crate→kitchen, timber_prep→sawmill; 15 contracts total
- Save: UnlockedBuildings list, wired next to UnlockedDyes

### Tool-Charge Loop (feature/core-loop-prototype)
- **ToolChargeService** (Player/Charges, FarmScope): water 80, paint 80, seed bag 40, basket 60. Tools draw from their container; watering/painting skip cells that need nothing (no drain while holding over a finished patch).
- **ToolStationService**: proximity refill, empty→full in 1.4s. **Well** = water + paint (falls back to Warehouse if no Well). **Warehouse** = unload basket → inventory, load seed bag with the *selected* plant's seeds (swaps type).
- Harvest goes to the basket (HarvestRewardHandler), not inventory, until unloaded. Bonus seeds are handed over when the basket empties.
- New games get a starter Well (EconomyBuildingsBootstrap). Charges persist in saves (`HasToolCharges`; old saves → full can/bucket, empty bag/basket).
- UI: ToolChargeMeterPresenter — bar above player for the active tool, pulse on refill, shake/flash/hint on empty, bobbing marker over the station.
- FeedbackService now Emit()s per cell (budget 90 particles/type/frame); dye strokes emit in the dye color.
- **Hotkeys** (FarmInteractionController): 1 = sow last crop (`PlacementTool.LastCrop` survives tool switches), 2 = water, 3 = paint, 4 = harvest; hint strip under the tool label.
- **SfxService** (Core/Feedback): all sounds synthesized at startup (no audio assets), rate-limited per id; FeedbackService plays one per action type, the meter plays refill glugs (pitch follows fill), Full/Unloaded chime, Empty bonk, tool-switch tick.
- **Player model**: Kenney Animated Characters Survivors `characterMedium.fbx` (CC0, Assets/Project/Models/Characters/Kenney) imported as Humanoid, scale 0.466 (~25% shorter than the old Char_rig), custom `farmerMale` skin (edited from the pack's SVG in Skins/Source). FarmerAnimator's Mixamo clips retarget onto it. PlayerAnimationController + controller now live in Player.prefab (were scene overrides).
- PlayerAnimationController fix: an action only completes after the Actions layer actually left "Empty" (previously reset ToolAction in the same frame, so tool animations rarely played).
- **Character animations**: Quaternius Universal Animation Library 1+2 Standard (CC0, Assets/Project/Animations/Quaternius, Humanoid, no root motion, clips imported with Body Orientation — "Original" orientation flips them 180°). Locomotion: Idle_Loop / Walk_Loop / Jog_Fwd_Loop only (Mixamo rifle strafe/backpedal clips removed). PlayerController faces the walking direction while moving and turns to the cursor only when standing with a tool, so no strafe clips are needed; tools still act at the cursor. Tool actions are upper-body gestures that work while walking and repeat while the button is held: Water=Idle_Lantern_Loop (can held out), Plant=TreeChopping_Loop (seed toss), Harvest=Sword_Regular_A (sickle sweep), Paint (7)=OverhandThrow, No (8)=Idle_No_Loop on empty container. "Actions Full" (synced, no mask) gives whole-body versions when standing still. UpperBody.mask is a humanoid body-part mask (Body/Head/Arms) — the old transform-path mask matched no bones, so upper-body layers never showed.
- **ResourceFlyFX** (Player/FX) + **ResourceFlyBridge** (Infrastructure): pooled 3D tokens (droplet / paint blob / seed / crop sheaf / coin) arc between player and buildings with trails; receiver gets a squash-and-stretch bounce. Well→player (water, paint), Warehouse→player (seeds), player→Warehouse (basket), field→player (harvest), player↔Contracts (delivery/coins), player↔Market (MarketPresenter: crops/coins on sell, coin/seed on buy). Replaced HarvestCollectFX.
- **Held tools** (Player/HeldTools): HeldToolView on a ToolSocket under the RightHand bone shows the prop for the equipped tool (WateringCan, Sickle, Dye→PaintBucket, Placement with a non-tree crop→SeedBag); HeldToolPresenter (FarmScope, only if the prefab has the view) polls ToolService + PlacementTool via HeldPropRules. Props are primitive prefabs built by the menu WheatFarm/Build Held Tool Props (Editor/HeldPropBuilder.cs, grip offsets as constants there); re-run it after changing the rig. WheatFarm/Render Held Prop Sheet renders a pose contact sheet.
- **CoreLoopAutoplay** (Infrastructure/Debug, editor/dev only): live Play Mode run of the whole loop through the real ToolService, PASS/FAIL report + Temp/Screens/live_*.png. Start: `new GameObject().AddComponent<CoreLoopAutoplay>()` in Play Mode, read `CoreLoopAutoplay.Report`. Mutes audio and shrinks container sizes for the run.

### Dye House (pigments → palette colours)
- `dyehouse` production building (unlock 250c, build 90c), prefab = Workshop cabin + three dye vats + drying line, built by **WheatFarm/Build Dye House** (Editor/DyeHouseSetup.cs, re-runnable: recipes, dye costs, PlaceableData, prefab, PlaceableDatabase entry).
- Recipes: tomato×3→pigment_red, sunflower×3→pigment_yellow, rose×2→pigment_pink, corn×3→pigment_green, cherry×2→pigment_purple, red+yellow→orange×2.
- Dyes red/yellow/pink/green/purple/orange: `RequiresCrafting` + `CraftIngredientIds` (3 pigments). `DyeUnlockService.TryUnlock` pays with pigments when the inventory has them (`CanPayWithPigments`), otherwise coins; the palette shows "3 pig" on swatches payable with pigments and refreshes on inventory changes. Blue stays coins/contracts (no blue crop).
- **Pigment contracts:** `dye_charter` (6 tomato + 6 sunflower → unlocks dyehouse, mirrors golden_harvest), then coin-only consumers `painter_order` (2 red + 2 yellow, 330c), `festival_bunting` (4 orange, 360c), `meadow_mural` (3 green + 2 pink, 450c), `royal_banner` (3 purple, 650c). 24 contracts total. Contract text shows `pigment_red` as "red pigment" (`ContractBoardPresenter.ItemLabel`).

### Rendering Performance Notes
- ChunkCropRenderer compacts per-mesh instance buffers: each crop pass draws only its visible instances (was all 256 cells × every mesh type). Ground pass keeps the full buffer. Shader untouched.
- AI models (Buildings/Decor/Characters/Plants FBX) have **Generate Mesh LODs** on — sources untouched.
- GPU frame time (editor, M-series Mac, 1280x720 game view): empty farm 8.6→4.1ms, full field (6.1k crops) 14.2→8.9ms. Remaining crop cost is mostly corn/tomato meshes (835/1732 tris) + shadows.
- **Crop Mesh LODs**: veggie FBX have Generate Mesh LODs on; `CropMeshEntry.MeshLod` picks the level by pointing the indirect args at that LOD's index range (Corn L2=255t, Tomato L2=511t, Sunflower L1=192t; no visible difference from the game camera). `CropMeshEntry.CastShadows` per mesh (all on); `FarmRenderConfig.GroundCastsShadows` off (flat tiles). Measured full field: corn 8.7→7.4ms, tomato 9.8→8.8ms. Crop shadows are now the dominant cost (tomato LOD0 7.1ms with shadows vs 3.4 without) — turning them off is the next big lever if needed.
- **Crop models = Quaternius Nature Crops Pack (CC0)** for wheat, corn, tomato (fruit recolored red and grown 2x per piece), rose (`BushBerries`, flowers dyeable). **Sunflower is procedural** (QuaterniusCropBaker.ProceduralSunflower: stem, leaves, bud, head with brown disc + dyeable petal ring facing the iso camera, two-sided — the shader culls back faces); the pack's `Flower` is a tulip. Source FBX stages 1–4 in Assets/Project/Models/Crops/Quaternius. `WheatFarm/Bake Quaternius Crops` (Editor/QuaterniusCropBaker) → Baked/: one submesh, Y-up, pivot at base, UVs into a shared palette (`CropPalette.png` = color with 3 baked facet light levels, `CropPalette_Mask.png` black = dyeable), Mesh LODs; wheat = 5-stalk tufts. `WheatFarm/Apply Quaternius Crops` (Editor/QuaterniusCropSetup) sets PlantData (mesh, Stages, ScaleRange, Proportions, NaturalColor), config entries and per-material shader params. Re-run both after changing either script.
- **Growth stages**: `PlantData.Stages` (FromGrowth 0 / 0.34 / 0.67 → meshId*10+1..3); mature MeshId only at growth 1 (harvestable). `PlantData.MeshIdFor(growth)` is applied in PlantSystem.RebuildMatrix (cropState.x) and on load; staged plants scale only 0.8→1 (`GrowthScale`).
- **Grass Instanced quirks (shader untouched, compensated in data/materials)**: (1) vertex position is divided by (2, 0.72, 2) → everything renders 2.78x taller than its matrix; `Proportions.y = 0.36` cancels it (this was the "stretched crops" look). (2) Wind: the graph's wind-noise UV was mesh UV0 (palette cells → each colour drifted separately, sunflower heads flew off); it is now world XZ (one Vector 3 node feeding Tiling And Offset). Sway weight is still clamp(objectY − _WindHeight) in OBJECT units; QuaterniusCropSetup.ApplyWind keeps the bottom 35% still and matches the old crops' top sway (`WindAmount` to tune). The graph also logs a duplicated PROCEDURAL_INSTANCING_ON keyword (harmless). (3) Growth offset = lerp(_HiddenHeight −2, 0, growth) sank young plants underground; staged materials use 0. (4) Unlit; dyeable shading = lerp(_Bottom_Lerp, _Upper_Lerp, worldY) per stage height. Heights (measured vs 1 m ruler): wheat ~0.55, tomato 0.6, rose 0.5, sunflower 1.2, corn ~1.1–1.5 m; farmer 1.45 m.
- **LODs**: wheat L1, corn/tomato L2; rose and sunflower L0 (simplifier drops small separate flowers/petals). The baker rebuilds mesh assets in place (Clear + set data + GenerateMeshLods); `EditorUtility.CopySerialized` onto an existing mesh left stale LOD/index data on the GPU — fragments of meshes rendered and wheat LODs looked "empty". Full field GPU vs empty farm (same run): wheat +1.4 ms, sunflower +1.6, corn/tomato +3.1, rose +6.2 (LOD0 892 tris); without crop shadows roughly half.
- **Crop shadows are fake**: crops don't cast real shadows (CropMeshEntry.CastShadows false — the ground shader never sampled the shadow map, so they were nearly invisible yet cost +2–5 ms on a full field). GroundInstanced.shader darkens the soil under each plant with a soft blob sized by growth and pushed away from the sun (`_PlantShadow`, `_PlantShadowSize`, `_PlantShadowOffset`; reads cropState.x/y). Full field GPU with fake ≈ empty farm.
- **No floating crop markers** (CropIndicatorSystem removed). "Needs water" = ground: Tilled (planted, not watered) is pale dry soil that pulses (`_DryPulse`/`_DryPulseSpeed` in GroundInstanced.shader, GroundTile.mat), Watered is dark wet soil. "Ready" = the mature stage model.
- **RenderBenchmark** (Infrastructure/Debug, dev-only): fills the field per crop and reports median GPU time per variant (`ChunkCropRenderer.ForceLod/ForceCropShadows`), interleaved rounds because unfocused-Editor GPU clocks drift ±1ms.
- **Crop colors are uploaded in LINEAR**: `PlantData.GpuColor()` = paint, or `PlantData.NaturalColor` when the cell is unpainted (white), converted sRGB→linear. Masked crop materials (corn/tomato) take leaf color entirely from the buffer (`BaseColor = lerp(color*heightGradient, atlas, mask.R)`), so uploading sRGB white made the field white and every dye pastel. `VividDye` (the old pastel workaround) is removed — dyes now match their swatches.

### What's Next (polish & content)
1. **Tune the tool-charge loop by feel** (and the synthesized sounds — swap in real audio later) — capacities/refill speed live in ToolChargeConfig (registered as an instance in FarmScope).
2. **New building types** — Dye House + pigment contracts done; next: another building + chain (blue still has no crop source — a blue crop or a blue recipe would close the palette).

### Known Issues
- DOTween .dll.meta files use PluginImporter v1 (warning on 6000.7; re-save to upgrade).
- Graphy FPS counter shows 1 FPS on first frame after entering Play Mode (screenshot artifact, normalizes after).

## Dev Environment Notes
- Tests asmdef has overrideReferences=true — new precompiled deps go into precompiledReferences (e.g. ObservableCollections.dll)
- git push: remote must be https://SergeiPolev@github.com/... (two GitHub accounts in Windows Credential Manager; bare github.com resolves to the wrong one → 403)
- gh CLI not installed — create PRs via GitHub API, token from `git credential fill` (works from Git Bash, not PS pipe)
- EditMode tests: Unity MCP run_tests → get_test_job; Play Mode e2e: execute_code (roslyn) can resolve services from FarmScope.Container

## Obsidian Knowledge Base

Two Obsidian vaults connected via MCP (`obsidian` server in `.opencode/opencode.json`):

### dev-knowledge (cross-project)
Path: `D:\ObsidianVaults\Vaults\dev-knowledge`
Contains: Bug postmortems, Unity guidelines, code patterns, architecture decisions, performance notes.

**When to update dev-knowledge:**
- New non-obvious bug discovered (with root cause and fix)
- Architecture decision made (why X not Y, with trade-offs)
- Reusable pattern identified (used in 2+ places)
- Code review feedback received (from lead or peers)
- Performance optimization with measurable results

**Do NOT update for:** routine code changes, adding methods, refactoring, balance tweaks.

### wheat-farm (project-specific)
Path: `D:\ObsidianVaults\Vaults\wheat-farm`
Contains: System descriptions, DI scope maps, render pipeline docs, architecture tree.

**When to update wheat-farm vault:**
- New DI scope or major system added
- Architecture changed (system replaced, new assembly)
- Render pipeline modified

**Do NOT update for:** new PlantData, new tool (follows ITool pattern), UI changes, bug fixes.
