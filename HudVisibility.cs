using BepInEx.Configuration;
using Comfort.Common;
using Cutscene;
using EFT;
using EFT.UI.Screens;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> hideInventoryHud=null!,hideCutsceneHud=null!;
    private static string? hudBlockReason;
    private static readonly HashSet<string> hudProbeWarnings=new(StringComparer.Ordinal);

    private static void InitHudVisibility(ConfigFile cfg)
    {
        hideInventoryHud=cfg.Bind("HUD","HideInInventory",true,"Temporarily hide the map HUD in inventory, loot/transfer screens and native cursor menus. Does not change the F9 preference.");
        hideCutsceneHud=cfg.Bind("HUD","HideDuringCutscenes",true,"Temporarily hide the map HUD during native story cutscenes and videos.");
    }
    private static void WarnHudProbe(string probe,Exception ex)
    {
        // Disable the failing probe until next raid; other probes keep running. A failure
        // must never trigger atlas rollback, break the game UI, or disable HUD.
        if(hudProbeWarnings.Add(probe))log.LogWarning("DynamicMaps: HUD visibility probe "+probe+": "+ex.Message);
    }
    private static void ResetHudVisibility(){hudBlockReason=null;hudProbeWarnings.Clear();ResetExtractionHudPriority();}

    private static string? GetHudBlockReason(Player player,bool observing)
    {
        if(hideCutsceneHud.Value)
        {
            // Both native cutscene paths exist in the supplied 5.0 IL2CPP assembly.
            // Read actual state, not input keys, global time scale, or object-name guesses.
            if(!hudProbeWarnings.Contains("timeline"))try
            {
                if(InGameCutsceneController.HasInstance)
                {
                    var controller=InGameCutsceneController.Instance;
                    if(controller!=null&&controller.IsPlaying())return "cutscene:timeline";
                }
            }
            catch(Exception ex){WarnHudProbe("timeline",ex);}
            if(!hudProbeWarnings.Contains("client cutscene"))try
            {
                var world=Singleton<GameWorld>.Instance;
                var controller=world==null?null:world.CutscenesClientController;
                if(controller!=null&&(controller._playerStateLockedByCutscene||controller._cutsceneViewsHidden||controller._skipUiActive||
                    (!TutorialSessionActive&&controller.IsClientOnlyCutscenesPlay&&!string.IsNullOrEmpty(controller._cutsceneId))))return "cutscene:client";
            }
            catch(Exception ex){WarnHudProbe("client cutscene",ex);}
        }
        if(hideInventoryHud.Value&&!observing)
        {
            // The local dead/extracted player's last inventory flag may be stale in spectator mode.
            if(!hudProbeWarnings.Contains("player inventory"))try{if(player.IsInventoryOpened)return "inventory:player";}
            catch(Exception ex){WarnHudProbe("player inventory",ex);}
        }
        if(hideInventoryHud.Value||hideCutsceneHud.Value)
        {
            if(!hudProbeWarnings.Contains("screen manager"))try
            {
                var manager=EftScreenManager.Instance;
                var screen=manager==null?null:manager.CurrentScreenController;
                if(screen!=null)
                {
                    var type=screen.ScreenType;
                    if(hideCutsceneHud.Value&&(type is EEftScreenType.CutsceneSubtitles or EEftScreenType.IntroVideo or EEftScreenType.Credits))return "cutscene:screen:"+type;
                    if(hideInventoryHud.Value&&(type is EEftScreenType.Inventory or EEftScreenType.ScavInventory or EEftScreenType.TransferItemsInRaid or EEftScreenType.TransferItems or EEftScreenType.Settings))return "inventory:screen:"+type;
                }
            }
            catch(Exception ex){WarnHudProbe("screen manager",ex);}
        }
        // Fallback for native loot/pause/menu overlays not represented by the above
        // screen types. Never interpret our own full-map cursor as a native menu,
        // nor hide an ordinary Fika free camera just because it exposes a cursor.
        if(hideInventoryHud.Value&&!observing&&!cursorChanged&&Application.isFocused&&Cursor.visible&&Cursor.lockState!=CursorLockMode.Locked)return "menu:native cursor";
        return null;
    }
    private static bool SuppressHudForNativeUi(Player player,bool observing)
    {
        string? reason=GetHudBlockReason(player,observing);
        if(!string.Equals(reason,hudBlockReason,StringComparison.Ordinal))
        {
            // The independent tutorial driver reports these states with a rate limit.
            if(!TutorialSessionActive)log.LogInfo(reason==null?"DynamicMaps: HUD context restored (F9 preference retained)":"DynamicMaps: HUD context hidden: "+reason);
            hudBlockReason=reason;
        }
        if(reason==null)return false;
        // Native UI now owns the cursor. Detach only our own input node; do not
        // restore the pre-map cursor state over a newly opened inventory/cutscene.
        Hide(restoreCursor:false);
        var held=RaidFullMapKey(observing);
        if(held!=KeyCode.None&&Input.GetKey(held)){cancelFullUntilRelease=true;suppressUntilRelease=true;}
        return true;
    }
}
