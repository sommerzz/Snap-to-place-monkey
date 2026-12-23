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
    private bool _wasInPlacementWithCopy;
    private float _copyGraceUntil;

    private readonly List<AwaitingSpawnEntry> _awaitingSpawns = new();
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
            _wasInPlacementWithCopy = false;
            _awaitingSpawns.Clear();
            _pendingUpgrades.Clear();
            return;
        }

        // Expire old awaiting-spawn entries
        float now = Time.unscaledTime;
        for (int i = _awaitingSpawns.Count - 1; i >= 0; i--)
        {
            if (now > _awaitingSpawns[i].ExpiresAt)
                _awaitingSpawns.RemoveAt(i);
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

        // Manage copied-tower lifecycle cleanly without wiping before Co-op/Sim spawns the tower
        if (_copiedTemplate != null)
        {
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                _copiedTemplate = null;
                _wasInPlacementWithCopy = false;
            }
            else if (input.IsInPlacementMode)
            {
                if (input.placementModel != null &&
                    !string.Equals(input.placementModel.baseId, _copiedTemplate.BaseId, StringComparison.Ordinal))
                {
                    // Player picked a different tower from the shop
                    _copiedTemplate = null;
                    _wasInPlacementWithCopy = false;
                }
                else
                {
                    _wasInPlacementWithCopy = true;
                    _copyGraceUntil = Time.unscaledTime + 3.0f;
                }
            }
            else
            {
                // Just exited placement mode (likely clicked to place!) -> push an awaiting spawn entry
                // so OnTowerCreated applies the upgrades even if Co-op lockstep delays the spawn!
                if (_wasInPlacementWithCopy)
                {
                    _wasInPlacementWithCopy = false;
                    _awaitingSpawns.Add(new AwaitingSpawnEntry(
                        _copiedTemplate.BaseId,
                        (int[])_copiedTemplate.Tiers.Clone(),
                        Time.unscaledTime + 4.0f
                    ));

                    // If Shift is NOT held, clear active template after this placement;
                    // the awaiting-spawn entry will still upgrade the tower we just placed!
                    if (!IsShiftHeld)
                    {
                        _copiedTemplate = null;
                    }
                    else
                    {
                        TryReprimeCopiedTower(game, input);
                    }
                }
                else if (Time.unscaledTime > _copyGraceUntil)
                {
                    _copiedTemplate = null;
                }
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

        // 3. Cancel active search on mouse click, Escape, or mouse movement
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
        if (tower == null || tower.towerModel == null)
            return;

        var game = InGame.instance;
        var input = game != null ? GetActiveInputManager(game) : null;
        if (game == null || input == null || game.bridge == null)
            return;

        int localInputId = input.InputId;
        // Handle both 0-based and 1-based tower.owner conventions across Singleplayer and Co-op
        if (localInputId > 0 && tower.owner != localInputId && tower.owner != localInputId - 1)
            return;

        string baseId = tower.towerModel.baseId;
        int[]? targetTiers = null;

        // 1. First match against explicitly queued awaiting spawns (from click or Shift+Tab)
        for (int i = 0; i < _awaitingSpawns.Count; i++)
        {
            if (string.Equals(_awaitingSpawns[i].BaseId, baseId, StringComparison.Ordinal))
            {
                targetTiers = _awaitingSpawns[i].Tiers;
                _awaitingSpawns.RemoveAt(i);
                break;
            }
        }

        // 2. Fallback: match active copied template directly if still in placement mode
        if (targetTiers == null && _copiedTemplate != null &&
            string.Equals(_copiedTemplate.BaseId, baseId, StringComparison.Ordinal))
        {
            targetTiers = (int[])_copiedTemplate.Tiers.Clone();
        }

        if (targetTiers == null)
            return;

        if (targetTiers[0] + targetTiers[1] + targetTiers[2] > 0)
        {
            MelonLogger.Msg($"[SnapToPlace] Auto-upgrading newly placed {baseId} (Id={tower.Id}) to {targetTiers[0]}-{targetTiers[1]}-{targetTiers[2]}");
            _pendingUpgrades.Add(new PendingUpgradeJob(
                tower.Id,
                localInputId,
                targetTiers
            ));
        }
    }

    private void OnSnapComplete(SnapRequest request, Vector2 targetScreenPos, Vector2 targetWorldPos)
    {
        Mouse.current?.WarpCursorPosition(targetScreenPos);

        if (!request.AutoPlace)
            return;

        var game = request.Game;
        var input = request.Input;
        var bridge = game.bridge;
        if (bridge == null) return;

        if (!request.IsPower && request.TowerModel != null && !input.inInstaMode)
        {
            var model = request.TowerModel;
            int inputId = input.InputId;

            bool isCopied = _copiedTemplate != null &&
                            string.Equals(_copiedTemplate.BaseId, model.baseId, StringComparison.Ordinal);

            double cash = bridge.GetCash(inputId);
            float requiredCost = isCopied
                ? _copiedTemplate!.EstimatedTotalCost
                : GetBaseTowerCost(bridge, model, inputId);

            if (cash < requiredCost)
            {
                input.SetHelperMessage($"Not enough cash (${requiredCost:N0} needed)", 1.5f);
                input.ExitPlacementMode();
                _copiedTemplate = null;
                _wasInPlacementWithCopy = false;
                return;
            }

            if (bridge.GetTowerInventoryRemaining(model, inputId) == 0)
            {
                input.SetHelperMessage("Tower limit reached", 1.5f);
                input.ExitPlacementMode();
                _copiedTemplate = null;
                _wasInPlacementWithCopy = false;
                return;
            }

            // Queue upgrade job BEFORE CreateTowerAt so OnTowerCreated is guaranteed to match it!
            if (isCopied)
            {
                _awaitingSpawns.Add(new AwaitingSpawnEntry(
                    _copiedTemplate!.BaseId,
                    (int[])_copiedTemplate.Tiers.Clone(),
                    Time.unscaledTime + 4.0f
                ));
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

            // Keep the tower selected in placement mode if the player can afford another one
            double remainingCash = cash - requiredCost;
            float nextCost = isCopied
                ? _copiedTemplate!.EstimatedTotalCost
                : bridge.GetTowerCost(model, inputId);

            if (remainingCash < nextCost || bridge.GetTowerInventoryRemaining(model, inputId) == 1)
            {
                input.ExitPlacementMode();
                _copiedTemplate = null;
                _wasInPlacementWithCopy = false;
            }
        }
        else
        {
            input.cursorPositionWorld = targetWorldPos;
            input.TryPlace();
        }
    }

    private void TryCopySelectedTower(InGame game, InputManager input)
    {
        var selected = input.SelectedTower;
        if (selected == null)
        {
            try
            {
                var menu = UnityEngine.Object.FindObjectOfType<Il2CppAssets.Scripts.Unity.UI_New.InGame.TowerSelectionMenu.TowerSelectionMenu>();
                selected = menu?.GetSelectedTower();
            }
            catch { }
        }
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
        _wasInPlacementWithCopy = false;
        _copyGraceUntil = Time.unscaledTime + 3.0f;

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
        float pendingUpgradeCost = _copiedTemplate.EstimatedTotalCost - GetBaseTowerCost(game.bridge, _copiedTemplate.BaseModel, inputId);

        if (cash - pendingUpgradeCost >= _copiedTemplate.EstimatedTotalCost &&
            game.bridge.GetTowerInventoryRemaining(_copiedTemplate.BaseModel, inputId) != 0)
        {
            if (!input.IsInPlacementMode)
            {
                EnterPlacementForTower(input, _copiedTemplate.BaseModel);
            }
            _copyGraceUntil = Time.unscaledTime + 3.0f;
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

            if (job.FramesAlive > 180)
            {
                _pendingUpgrades.RemoveAt(i);
                continue;
            }

            // IMPORTANT: dontCreateNewTTS MUST be false so a freshly created tower returns its TTS wrapper!
            var tts = bridge.GetTower(job.TowerId, false, false);
            if (tts == null || tts.Def == null)
                continue;

            int[] currentTiers = new int[3];
            if (tts.Def.tiers != null)
            {
                for (int p = 0; p < Math.Min(3, tts.Def.tiers.Length); p++)
                    currentTiers[p] = tts.Def.tiers[p];
            }

            // Check if all desired tiers are reached
            bool allDone =
                currentTiers[0] >= job.TargetTiers[0] &&
                currentTiers[1] >= job.TargetTiers[1] &&
                currentTiers[2] >= job.TargetTiers[2];

            if (allDone)
            {
                _pendingUpgrades.RemoveAt(i);
                continue;
            }

            // Wait for our previous UpgradeTower command to take effect (up to 45 frames for Co-op lockstep)
            if (job.WaitingForPath >= 0)
            {
                if (currentTiers[job.WaitingForPath] > job.WaitingFromTier)
                {
                    job.WaitingForPath = -1;
                    job.WaitFrames = 0;
                }
                else
                {
                    job.WaitFrames++;
                    if (job.WaitFrames < 45)
                        continue;

                    // Upgrade didn't apply (out of cash or locked path) -> stop cleanly
                    _pendingUpgrades.RemoveAt(i);
                    continue;
                }
            }

            // Send the next single upgrade step via bridge.UpgradeTower (handles cash & Co-op sync natively)
            for (int path = 0; path < 3; path++)
            {
                if (currentTiers[path] < job.TargetTiers[path])
                {
                    job.WaitingForPath = path;
                    job.WaitingFromTier = currentTiers[path];
                    job.WaitFrames = 0;
                    bridge.UpgradeTower(job.InputId, job.TowerId, path, 0, null);
                    break;
                }
            }
        }
    }

    private static void EnterPlacementForTower(InputManager input, TowerModel baseModel)
    {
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

    private sealed class AwaitingSpawnEntry
    {
        public string BaseId { get; }
        public int[] Tiers { get; }
        public float ExpiresAt { get; }

        public AwaitingSpawnEntry(string baseId, int[] tiers, float expiresAt)
        {
            BaseId = baseId;
            Tiers = tiers;
            ExpiresAt = expiresAt;
        }
    }

    private sealed class PendingUpgradeJob
    {
        public ObjectId TowerId { get; }
        public int InputId { get; }
        public int[] TargetTiers { get; }
        public int FramesAlive { get; set; }
        public int WaitingForPath { get; set; } = -1;
        public int WaitingFromTier { get; set; }
        public int WaitFrames { get; set; }

        public PendingUpgradeJob(ObjectId towerId, int inputId, int[] targetTiers)
        {
            TowerId = towerId;
            InputId = inputId;
            TargetTiers = targetTiers;
        }
    }

    private sealed class SnapRequest
    {
        private const double FrameBudgetMs = 4.0;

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
                origin.x,
                origin.y,
                left, right, bottom, top,
                IsValidScreenPoint,
                allowSubPixel: autoPlace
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

        private bool IsValidScreenPoint(float x, float y)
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
                    return false;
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
