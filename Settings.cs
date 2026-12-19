using BTD_Mod_Helper.Api.Data;
using BTD_Mod_Helper.Api.ModOptions;
using UnityEngine;

namespace SnapToPlaceMonkey;

public class Settings : ModSettings
{
    public static readonly ModSettingHotkey SnapKey = new(KeyCode.Tab)
    {
        displayName = "Snap Hotkey",
        description = "Press while placing a tower to snap the cursor to the nearest valid spot. Hold Shift + Snap Hotkey to auto-place and stay in placement mode."
    };

    public static readonly ModSettingBool ExactSearch = new(true)
    {
        displayName = "Exact Pixel Search",
        description = "Refines the coarse search down to the exact closest valid pixel."
    };

    public static readonly ModSettingBool AutoPlaceWithShift = new(true)
    {
        displayName = "Shift + Tab Auto-Place & Repeat",
        description = "Holding Shift while pressing the Snap Hotkey automatically places the tower at the nearest valid spot and keeps the tower selected for rapid placement."
    };

    public static readonly ModSettingBool CopyUpgradedWithShift = new(true)
    {
        displayName = "Shift on Selected Tower to Copy with Upgrades",
        description = "Select an upgraded monkey and press Shift (if you can afford base + upgrades) to copy and place identical upgraded monkeys."
    };

    public static readonly ModSettingInt CancelMovePixels = new(6)
    {
        displayName = "Mouse Move Cancel Distance (px)",
        description = "Cancels an active snap search if you move the mouse more than this many pixels.",
        min = 2,
        max = 50
    };
}
