using BepInEx.Configuration;
using EFT;
using EFT.CameraControl;
using Fika.Core.Main.Components;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Utils;
using HarmonyLib;
using UnityEngine;
using FikaFreeCamera = Fika.Core.Main.FreeCamera.FreeCamera;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> showSpectatorMap=null!;
    private static ConfigEntry<KeyCode> spectatorMapKey=null!;
    private static bool spectatorHookInstalled, spectatorView;
    private static void InitSpectatorConfig(ConfigFile cfg)
    {
        showSpectatorMap=cfg.Bind("Spectator","Enabled",true,"Show map after death/extraction while native Fika spectator camera is active.");
        spectatorMapKey=cfg.Bind("Spectator","HoldFullMap",KeyCode.M,"While spectating, hold to inspect map. M takes precedence over Fika culling shortcut; rebind to K to preserve it.");
    }
    private static bool IsSupportedMap(string? map) => !string.IsNullOrEmpty(map) && mapPacks.ContainsKey(map);
    private static bool SpectatorContext(CoopHandler h)
    {
        var p=h.MyPlayer;
        if(!active || !spectatorHookInstalled || !enabled.Value || !showSpectatorMap.Value || FikaBackendUtils.IsHeadless ||
            h.LocalGameInstance is not CoopGame game || game.Status!=GameStatus.Started || p==null || !p.IsYourPlayer || p.IsAI ||
            p.HealthController==null || h.ExtractedPlayers==null || !IsSupportedMap(p.Location)) return false;
        bool alive=p.HealthController.IsAlive;
        if(alive && p.Downed) return false;
        return !alive || h.ExtractedPlayers.Contains(p.NetId) || FikaBackendUtils.IsSpectator;
    }
    private static FikaFreeCamera? FindActiveSpectator(CoopHandler h)
    {
        if(!SpectatorContext(h)) return null;
        var manager=CameraManager.Instance;
        if(manager==null || manager.Camera==null) return null;
        var camera=manager.Camera.gameObject.GetComponent<FikaFreeCamera>();
        return camera!=null && camera.IsActive ? camera : null;
    }
    private static void InstallSpectatorHook(Harmony harmony)
    {
        try
        {
            var method=AccessTools.DeclaredMethod(typeof(FikaFreeCamera),"Update",Type.EmptyTypes)??throw new MissingMethodException("Fika FreeCamera.Update");
            var field=AccessTools.Field(typeof(FikaFreeCamera),"_disableInput")??throw new MissingFieldException("Fika FreeCamera._disableInput");
            if(field.FieldType!=typeof(bool)) throw new InvalidOperationException("Unexpected FreeCamera input flag type");
            if(Harmony.GetPatchInfo(method)?.Owners.Any()==true) throw new InvalidOperationException("Existing FreeCamera.Update patch; spectator map left disabled to avoid input conflicts");
            harmony.Patch(method,prefix:new HarmonyMethod(typeof(Plugin),nameof(BeforeFreeCameraUpdate)),finalizer:new HarmonyMethod(typeof(Plugin),nameof(AfterFreeCameraUpdate)));
            spectatorHookInstalled=Harmony.GetPatchInfo(method)?.Owners.Contains(Id)==true;
            if(!spectatorHookInstalled) throw new InvalidOperationException("Spectator hook verification failed");
            log.LogInfo("DynamicMaps: spectator input observer installed; hold "+spectatorMapKey.Value+" for map");
        }
        catch(Exception e) { spectatorHookInstalled=false; log.LogWarning("DynamicMaps: spectator map unavailable; normal HUD retained: "+e.Message); }
    }
    // Fika checks this flag after updating the audio listener. Temporarily suppress its
    // raw mouse/key controls for this call only, restoring even if the native update throws.
    private static bool BeforeFreeCameraUpdate(FikaFreeCamera __instance,ref bool ____disableInput,out bool? __state)
    {
        __state=null;
        try
        {
            if(hudBlockReason!=null || owner==null || !__instance.IsActive || !SpectatorContext(owner) || !Application.isFocused || !interactive.Value || cancelFullUntilRelease ||
                spectatorMapKey.Value==KeyCode.None || !Input.GetKey(spectatorMapKey.Value)) return true;
            // Never capture an existing menu cursor. The map's own cursor is allowed.
            if(!cursorChanged && Cursor.visible && Cursor.lockState!=CursorLockMode.Locked) return true;
            // Home toggles the same flag in Fika; do not run that branch while inspecting a map.
            if(Input.GetKeyDown(KeyCode.Home)) return false;
            __state=____disableInput;
            ____disableInput=true;
        }
        catch(Exception e) { log.LogWarning("DynamicMaps: spectator input guard: "+e.Message); }
        return true;
    }
    private static void ReassertSpectatorCursor()
    {
        if(hudBlockReason!=null||!spectatorView||!cursorChanged||!cursorReady||!Application.isFocused||cancelFullUntilRelease||!interactive.Value||spectatorMapKey.Value==KeyCode.None||!Input.GetKey(spectatorMapKey.Value)||Input.GetKeyDown(KeyCode.Escape)||Input.GetKeyDown(KeyCode.Tab))return;
        if(Cursor.lockState!=CursorLockMode.None)Cursor.lockState=CursorLockMode.None;
        if(!Cursor.visible)Cursor.visible=true;
    }
    private static Exception? AfterFreeCameraUpdate(Exception? __exception,ref bool ____disableInput,bool? __state)
    {
        if(__state.HasValue){____disableInput=__state.Value;try{ReassertSpectatorCursor();}catch(Exception ex){log.LogWarning("DynamicMaps: spectator cursor reassert: "+ex.Message);}}
        return __exception;
    }
}
