using System.Diagnostics;
using BTD_Mod_Helper;
using Il2CppAssets.Scripts;
using Il2CppAssets.Scripts.Models;
using Il2CppAssets.Scripts.Models.Powers;
using Il2CppAssets.Scripts.Models.Towers;
using Il2CppAssets.Scripts.Simulation.Objects;
using Il2CppAssets.Scripts.Simulation.Towers;
using Il2CppAssets.Scripts.Unity.Bridge;
using Il2CppAssets.Scripts.Unity.UI_New.InGame;
using Il2CppAssets.Scripts.Unity.UI_New.InGame.RightMenu;
using Il2CppAssets.Scripts.Unity.UI_New.InGame.StoreMenu;
using MelonLoader;
using SnapToPlaceMonkey;
using UnityEngine;
using UnityEngine.InputSystem;
using InputManager = Il2CppAssets.Scripts.Unity.UI_New.InGame.InputManager;

[assembly: MelonInfo(typeof(SnapToPlaceMonkeyMod), ModHelperData.Name, ModHelperData.Version, ModHelperData.Author)]
[assembly: MelonGame("Ninja Kiwi", "BloonsTD6")]

namespace SnapToPlaceMonkey;

public class SnapToPlaceMonkeyMod : BloonsTD6Mod
{
    private SnapRequest? _pendingSnap;
    private CopiedTowerTemplate? _copiedTemplate;
    private readonly List<PendingUpgradeJob> _pendingUpgrades = new();

    private static bool IsShiftHeld =>
        Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

    private static bool IsShiftPressedDown =>
        Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift);

    public override void OnApplicationStart()
    {
        MelonLogger.Msg($"{ModHelperData.Name} v{ModHelperData.Version} by {ModHelperData.Author} loaded!");
    }

    public override void OnUpdate()
    {
        var game = InGame.instance;
        if (game == null || !game.initialised || game.bridge == null)
        {
            _pendingSnap = null;
            _copiedTemplate = null;
            _pendingUpgrades.Clear();
            return;
        }

        ProcessPendingUpgrades(game);
    }

    public override void OnLateUpdate()
    {
        var game = InGame.instance;
        if (game == null || !Application.isFocused)
        {
            _pendingSnap = null;
            return;
        }

        var input = GetActiveInputManager(game);
        if (input == null)
        {
            _pendingSnap = null;
            return;
        }

        // Cancel copied template if player presses Escape or right-click or leaves placement mode
        if (_copiedTemplate != null)
        {
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                _copiedTemplate = null;
            }
            else if (!input.IsInPlacementMode && _pendingUpgrades.Count == 0 && !IsShiftHeld)
            {
                _copiedTemplate = null;
            }
            else if (input.IsInPlacementMode && input.placementModel != null &&
                     input.placementModel.baseId != _copiedTemplate.BaseId)
            {
                // Player switched to a different tower from the shop
                _copiedTemplate = null;
            }
        }

        // 1. Copy upgraded selected monkey when pressing Shift (while NOT in placement mode)
        if (Settings.CopyUpgradedWithShift && !input.IsInPlacementMode && IsShiftPressedDown)
        {
            TryCopySelectedTower(game, input);
        }

        // 2. Check if we are in valid placement mode for Snap / Shift+Tab Auto-Place
        bool canSnap = IsPlacementSnapReady(game, input);
        if (!canSnap)
        {
            _pendingSnap = null;
            return;
        }

        Vector2 cursor = input.GetCursorPosition();

        // 3. Cancel active search on mouse click or Escape or mouse movement
        if (_pendingSnap != null)
        {
            if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape))
            {
                _pendingSnap = null;
            }
            else if (!_pendingSnap.Matches(game, input, cursor, Settings.CancelMovePixels))
            {
                input.SetHelperMessage("Snap search cancelled", 1.2f);
                _pendingSnap = null;
            }
        }

        // 4. Start a new snap search when SnapKey (default Tab) is pressed
        if (Settings.SnapKey.JustPressed())
        {
            bool autoPlace = Settings.AutoPlaceWithShift && IsShiftHeld;
            _pendingSnap = new SnapRequest(game, input, cursor, Settings.ExactSearch, autoPlace);
        }

        // 5. Advance active search within per-frame budget
        if (_pendingSnap != null)
        {
            try
            {
                bool finished = _pendingSnap.Advance(OnSnapComplete);
                if (finished)
                {
                    _pendingSnap = null;
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"Placement search cancelled: {ex.Message}");
                _pendingSnap = null;
            }
        }
    }

    public override void OnTowerCreated(Tower tower, Entity target, Model modelToUse)
    {
        if (_copiedTemplate == null || tower == null || tower.towerModel == null)
            return;

        var game = InGame.instance;
        var input = game != null ? GetActiveInputManager(game) : null;
        if (game == null || input == null || game.bridge == null)
            return;

        // Only apply upgrades to towers created by the local player matching our copied template
        if (tower.owner != input.InputId)
            return;

        if (!string.Equals(tower.towerModel.baseId, _copiedTemplate.BaseId, StringComparison.Ordinal))
            return;

        // Queue upgrades for this newly placed tower
        _pendingUpgrades.Add(new PendingUpgradeJob(
            tower.Id,
            input.InputId,
            (int[])_copiedTemplate.Tiers.Clone()
        ));

        // If Shift is NOT held (normal click placement), clear template after placing one
        // If Shift IS held, keep template active so the player can keep placing upgraded copies!
        if (!IsShiftHeld)
        {
            _copiedTemplate = null;
        }
        else
        {
            // Re-prime the tower if the player can still afford another upgraded copy
            TryReprimeCopiedTower(game, input);
        }
    }

    private void OnSnapComplete(SnapRequest request, Vector2 targetScreenPos, Vector2 targetWorldPos)
    {
        // Always warp cursor to the snapped position
        Mouse.current?.WarpCursorPosition(targetScreenPos);

        if (!request.AutoPlace)
            return;

        var game = request.Game;
        var input = request.Input;
        var bridge = game.bridge;
        if (bridge == null) return;

        // Handle normal towers via CreateTowerAt so placement is deterministic and keeps placement mode clean
        if (!request.IsPower && request.TowerModel != null && !input.inInstaMode)
        {
            var model = request.TowerModel;
            int inputId = input.InputId;

            // Verify cash before placing (if copying upgraded tower, require full upgraded cost)
            double cash = bridge.GetCash(inputId);
            float requiredCost = _copiedTemplate != null && _copiedTemplate.BaseId == model.baseId
                ? _copiedTemplate.EstimatedTotalCost
                : GetBaseTowerCost(bridge, model, inputId);

            if (cash < requiredCost)
            {
                input.SetHelperMessage($"Not enough cash (${requiredCost:N0} needed)", 1.5f);
                input.ExitPlacementMode();
                _copiedTemplate = null;
                return;
            }

            if (bridge.GetTowerInventoryRemaining(model, inputId) == 0)
            {
                input.SetHelperMessage("Tower limit reached", 1.5f);
                input.ExitPlacementMode();
                _copiedTemplate = null;
                return;
            }

            bridge.CreateTowerAt(
                inputId,
                targetWorldPos,
                model,
                input.placementEntityId,
                false,
                null,
                false,
                false,
                false,
                -1,
                true,
                -1
            );

            // Keep the tower selected in placement mode if the player can afford another one!
            double remainingCash = cash - requiredCost;
            float nextCost = _copiedTemplate != null && _copiedTemplate.BaseId == model.baseId
                ? _copiedTemplate.EstimatedTotalCost
                : bridge.GetTowerCost(model, inputId);

            if (remainingCash < nextCost || bridge.GetTowerInventoryRemaining(model, inputId) == 1)
            {
                input.ExitPlacementMode();
                _copiedTemplate = null;
            }
            // Otherwise stay right in placement mode so the next Shift+Tab places immediately!
        }
        else
        {
            // Fallback for powers / insta-monkeys
            input.cursorPositionWorld = targetWorldPos;
            input.TryPlace();
        }
    }

    private void TryCopySelectedTower(InGame game, InputManager input)
    {
        var selected = input.SelectedTower;
        if (selected == null || selected.Def == null || game.bridge == null)
            return;

        var def = selected.Def;
        if (selected.hero != null || selected.IsParagon || def.isParagon || def.isSubTower || def.isPowerTower)
            return;

        var gameModel = game.bridge.Model;
        if (gameModel == null) return;

        var baseModel = gameModel.GetTower(def.baseId, 0, 0, 0);
        if (baseModel == null) return;

        int inputId = input.InputId;
        var bridge = game.bridge;

        if (bridge.GetTowerInventoryRemaining(baseModel, inputId) == 0)
        {
            input.SetHelperMessage("Tower limit reached", 1.5f);
            return;
        }

        int[] tiers = new int[3];
        if (def.tiers != null)
        {
            for (int i = 0; i < Math.Min(3, def.tiers.Length); i++)
                tiers[i] = def.tiers[i];
        }

        float totalCost = EstimateTotalTowerCost(gameModel, bridge, baseModel, tiers, inputId);
        double cash = bridge.GetCash(inputId);

        if (cash < totalCost)
        {
            input.SetHelperMessage($"Need ${totalCost:N0} to copy {tiers[0]}-{tiers[1]}-{tiers[2]} {def.baseId}", 1.8f);
            return;
        }

        _copiedTemplate = new CopiedTowerTemplate(def.baseId, baseModel, tiers, totalCost);

        // Deselect current tower and enter placement mode for the copied tower
        input.CancelSelection();
        EnterPlacementForTower(input, baseModel);

        string tierLabel = (tiers[0] + tiers[1] + tiers[2]) > 0
            ? $"{tiers[0]}-{tiers[1]}-{tiers[2]} "
            : "";
        input.SetHelperMessage($"Copied {tierLabel}{def.baseId} (${totalCost:N0}) — click or Shift+Tab to place", 2.5f);
    }

    private void TryReprimeCopiedTower(InGame game, InputManager input)
    {
        if (_copiedTemplate == null || game.bridge == null)
            return;

        int inputId = input.InputId;
        double cash = game.bridge.GetCash(inputId);
        // Subtract pending upgrade costs for the tower that was just placed
        float pendingCost = _copiedTemplate.EstimatedTotalCost - GetBaseTowerCost(game.bridge, _copiedTemplate.BaseModel, inputId);

        if (cash - pendingCost >= _copiedTemplate.EstimatedTotalCost &&
            game.bridge.GetTowerInventoryRemaining(_copiedTemplate.BaseModel, inputId) != 0)
        {
            if (!input.IsInPlacementMode)
            {
                EnterPlacementForTower(input, _copiedTemplate.BaseModel);
            }
        }
        else
        {
            _copiedTemplate = null;
        }
    }

    private void ProcessPendingUpgrades(InGame game)
    {
        if (_pendingUpgrades.Count == 0 || game.bridge == null)
            return;

        var bridge = game.bridge;
        for (int i = _pendingUpgrades.Count - 1; i >= 0; i--)
        {
            var job = _pendingUpgrades[i];
            job.FramesAlive++;

            // Give up after 60 frames if something went wrong
            if (job.FramesAlive > 60)
            {
                _pendingUpgrades.RemoveAt(i);
                continue;
            }

            var tts = bridge.GetTower(job.TowerId, true, false);
            if (tts == null || tts.Def == null)
                continue; // Wait a frame for simulation to finish registering the tower

            bool upgradedAnyThisFrame = false;
            bool allDone = true;

            for (int path = 0; path < 3; path++)
            {
                int currentTier = tts.Def.tiers != null && path < tts.Def.tiers.Length ? tts.Def.tiers[path] : 0;
                int targetTier = job.TargetTiers[path];

                if (currentTier < targetTier)
                {
                    allDone = false;
                    float upgradeCost = bridge.GetUpgradeCost(job.TowerId, path, currentTier + 1, -1f, false);
                    if (bridge.GetCash(job.InputId) >= upgradeCost)
                    {
                        bridge.UpgradeTower(job.InputId, job.TowerId, path, 0, null);
                        upgradedAnyThisFrame = true;
                        break; // Apply one upgrade per frame for smooth Co-op sync
                    }
                    else
                    {
                        // Can't afford remaining upgrades, stop job cleanly
                        allDone = true;
                        break;
                    }
                }
            }

            if (allDone && !upgradedAnyThisFrame)
            {
                _pendingUpgrades.RemoveAt(i);
            }
        }
    }

    private static void EnterPlacementForTower(InputManager input, TowerModel baseModel)
    {
        // Prefer priming via the real ShopMenu button so UI highlights and multi-placement behave natively
        try
        {
            var shop = UnityEngine.Object.FindObjectOfType<ShopMenu>();
            if (shop != null && shop.ActiveTowerButtons != null)
            {
                for (int i = 0; i < shop.ActiveTowerButtons.Count; i++)
                {
                    var btn = shop.ActiveTowerButtons[i];
                    if (btn != null && btn.TowerModel != null &&
                        string.Equals(btn.TowerModel.baseId, baseModel.baseId, StringComparison.Ordinal))
                    {
                        input.PrimeTower(btn, baseModel);
                        return;
                    }
                }
            }
        }
        catch
        {
            // Fall through to direct EnterPlacementMode
        }

        input.EnterPlacementMode(baseModel, null, ObjectId.Invalid, true, -1);
    }

    private static float GetBaseTowerCost(UnityToSimulation bridge, TowerModel baseModel, int inputId)
    {
        if (bridge.GetFreeTowerCount(baseModel, inputId) > 0)
            return 0f;

        return bridge.GetTowerCost(baseModel, inputId);
    }

    private static float EstimateTotalTowerCost(
        GameModel gameModel,
        UnityToSimulation bridge,
        TowerModel baseModel,
        int[] tiers,
        int inputId)
    {
        float baseCost = GetBaseTowerCost(bridge, baseModel, inputId);
        float difficultyScale = baseModel.cost > 0f
            ? bridge.GetTowerCost(baseModel, inputId) / baseModel.cost
            : 1f;

        float upgradeTotal = 0f;
        int[] simTiers = new int[3];

        for (int path = 0; path < 3; path++)
        {
            for (int t = 1; t <= tiers[path]; t++)
            {
                var prevModel = gameModel.GetTower(baseModel.baseId, simTiers[0], simTiers[1], simTiers[2]);
                simTiers[path] = t;
                var nextModel = gameModel.GetTower(baseModel.baseId, simTiers[0], simTiers[1], simTiers[2]);

                if (prevModel?.upgrades != null && nextModel != null)
                {
                    foreach (var upgPath in prevModel.upgrades)
                    {
                        if (upgPath != null && string.Equals(upgPath.tower, nextModel.name, StringComparison.Ordinal))
                        {
                            var upgModel = gameModel.GetUpgrade(upgPath.upgrade);
                            if (upgModel != null)
                            {
                                // Round to nearest 5 like BTD6 difficulty pricing
                                float scaled = (float)(Math.Round((upgModel.cost * difficultyScale) / 5.0) * 5.0);
                                upgradeTotal += scaled;
                            }
                            break;
                        }
                    }
                }
            }
        }

        return baseCost + upgradeTotal;
    }

    private static InputManager? GetActiveInputManager(InGame game)
    {
        if (game == null || !game.initialised || game.mapRect == null || game.PlayerOne == null)
            return null;

        if (game.stoppedClockForMenuOpen || game.popupShowing || game.matchLost || game.ReviewMapMode)
            return null;

        if (game.matchWon && !game.IsFreePlay)
            return null;

        if (game.bridge == null || game.bridge.IsSpectatorMode || game.bridge.Simulation == null)
            return null;

        return game.PlayerOne.inputManager;
    }

    private static bool IsPlacementSnapReady(InGame game, InputManager input)
    {
        if (input.IsEditorPlacementMode)
            return false;

        if (input.inPowerMode)
        {
            var pm = input.powerModel;
            if (pm == null || pm.alwaysPlaceAtScreenCentre)
                return false;
            return input.IsInPlacementMode || pm.tower != null;
        }

        if ((input.inTowerMode || input.inInstaMode) && input.IsInPlacementMode && input.placementModel != null)
            return true;

        return false;
    }

    private sealed class CopiedTowerTemplate
    {
        public string BaseId { get; }
        public TowerModel BaseModel { get; }
        public int[] Tiers { get; }
        public float EstimatedTotalCost { get; }

        public CopiedTowerTemplate(string baseId, TowerModel baseModel, int[] tiers, float estimatedTotalCost)
        {
            BaseId = baseId;
            BaseModel = baseModel;
            Tiers = tiers;
            EstimatedTotalCost = estimatedTotalCost;
        }
    }

    private sealed class PendingUpgradeJob
    {
        public ObjectId TowerId { get; }
        public int InputId { get; }
        public int[] TargetTiers { get; }
        public int FramesAlive { get; set; }

        public PendingUpgradeJob(ObjectId towerId, int inputId, int[] targetTiers)
        {
            TowerId = towerId;
            InputId = inputId;
            TargetTiers = targetTiers;
        }
    }

    private sealed class SnapRequest
    {
        private const double FrameBudgetMs = 2.5;

        public InGame Game { get; }
        public InputManager Input { get; }
        public bool AutoPlace { get; }
        public bool IsPower { get; }
        public PowerModel? PowerModel { get; }
        public TowerModel? TowerModel { get; }

        private readonly UnityToSimulation _bridge;
        private readonly ObjectId _entityId;
        private readonly int _inputId;
        private readonly int _screenW;
        private readonly int _screenH;
        private readonly Vector2 _origin;
        private readonly PlacementSearch _search;
        private readonly IEnumerator<int> _iterator;

        public SnapRequest(InGame game, InputManager input, Vector2 origin, bool exact, bool autoPlace)
        {
            Game = game;
            Input = input;
            AutoPlace = autoPlace;
            _bridge = game.bridge;
            IsPower = input.inPowerMode;
            PowerModel = input.powerModel;
            TowerModel = input.placementModel;
            _entityId = input.placementEntityId;
            _inputId = input.InputId;
            _screenW = Screen.width;
            _screenH = Screen.height;
            _origin = origin;

            var rect = game.mapRect.rect;
            Vector3 minPt = game.mapRect.TransformPoint(new Vector3(rect.xMin, rect.yMin, 0f));
            Vector3 maxPt = game.mapRect.TransformPoint(new Vector3(rect.xMax, rect.yMax, 0f));

            int left = Math.Max(0, Mathf.CeilToInt(minPt.x));
            int right = Math.Min(_screenW - 1, Mathf.FloorToInt(maxPt.x));
            int bottom = Math.Max(0, Mathf.CeilToInt(minPt.y));
            int top = Math.Min(_screenH - 1, Mathf.FloorToInt(maxPt.y));

            _search = new PlacementSearch(
                Mathf.RoundToInt(origin.x),
                Mathf.RoundToInt(origin.y),
                left, right, bottom, top,
                IsValidScreenPoint
            );
            _iterator = _search.Run(exact).GetEnumerator();
        }

        public bool Matches(InGame current, InputManager active, Vector2 cursor, int cancelPixels)
        {
            if (current.Pointer != Game.Pointer || active.Pointer != Input.Pointer)
                return false;
            if (current.bridge == null || current.bridge.Pointer != _bridge.Pointer)
                return false;
            if (active.InputId != _inputId || Screen.width != _screenW || Screen.height != _screenH)
                return false;

            if (IsPower)
            {
                if (!active.inPowerMode || active.powerModel == null || PowerModel == null ||
                    active.powerModel.Pointer != PowerModel.Pointer)
                    return false;
            }
            else
            {
                if (!active.IsInPlacementMode || active.placementModel == null || TowerModel == null ||
                    active.placementModel.Pointer != TowerModel.Pointer)
                    return false;
            }

            float maxDistSq = cancelPixels * cancelPixels;
            return (cursor - _origin).sqrMagnitude <= maxDistSq;
        }

        private bool IsValidScreenPoint(int x, int y)
        {
            Vector2 world = Game.GetWorldFromPointer(new Vector2(x, y));
            if (world == Vector2.zero)
                return false;

            if (IsPower && PowerModel != null)
                return _bridge.CheckPowerLocation(world, PowerModel);

            if (TowerModel == null)
                return false;

            if (!_bridge.CanPlaceTowerAt(world, TowerModel, _inputId, _entityId))
                return false;

            var restrictions = Input.placementRestrictions;
            if (restrictions != null)
            {
                for (int i = 0; i < restrictions.Count; i++)
                {
                    var r = restrictions[i];
                    if (r != null && !r.CanPlace(world, TowerModel))
                        return false;
                }
            }

            return true;
        }

        public bool Advance(Action<SnapRequest, Vector2, Vector2> onComplete)
        {
            long startTicks = Stopwatch.GetTimestamp();
            long budgetTicks = (long)(FrameBudgetMs * Stopwatch.Frequency / 1000.0);

            while (_iterator.MoveNext())
            {
                if (Stopwatch.GetTimestamp() - startTicks >= budgetTicks)
                    return false; // Continue next frame
            }

            if (!_search.Target.HasValue)
            {
                Input.SetHelperMessage("No valid placement spot found", 1.5f);
                return true;
            }

            var (tx, ty) = _search.Target.Value;
            if (!Application.isFocused || !IsValidScreenPoint(tx, ty))
                return true;

            Vector2 targetScreen = new Vector2(tx, ty);
            Vector2 targetWorld = Game.GetWorldFromPointer(targetScreen);
            onComplete(this, targetScreen, targetWorld);
            return true;
        }
    }
}
