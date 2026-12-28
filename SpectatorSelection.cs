using BepInEx.Configuration;
using Fika.Core.Main.Components;
using UnityEngine;
using FikaFreeCamera = Fika.Core.Main.FreeCamera.FreeCamera;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> spectateDoubleClick=null!;
    private static int? pressedActorId, lastClickedActorId;
    private static Vector2 actorPressPosition;
    private static float actorPressTime, lastActorClickTime;
    private static bool actorPressDragged, loggedSpectateSelectionError;
    private const float SpectateDoubleClickSeconds=.45f;

    private static void InitSpectatorSelection(ConfigFile cfg) =>
        spectateDoubleClick=cfg.Bind("Spectator","DoubleClickActor",true,"Double-click a visible living actor on the full map to attach native Fika headcam; only actors in Fika's eligible spectator list.");

    private static void ResetSpectatorSelection()
    {
        pressedActorId=lastClickedActorId=null;
        actorPressDragged=false; actorPressTime=lastActorClickTime=0;
    }

    // Use the icon centers actually rendered by this frame, never a guessed world target.
    // The instance ID is captured in ReadActor; the native eligible list is checked again
    // on the second click. No teleport, player movement, or Fika permission changes.
    private static int? ActorAtMapMouse(Vector2 mouse,float scale,int displayFloor,float factor)
    {
        if(fullPanel==null||!Hit(mouse,Vector2.zero,fullPanel.sizeDelta)||OverFullControls(mouse))return null;
        float best=float.PositiveInfinity;int? target=null;
        foreach(var sample in fullHoveredSamples)
        {
            if(!sample.ActorId.HasValue||!SampleVisible(sample))continue;
            int floor=sample.FloorOverride??FloorAt(sample.Position);
            if(!ShowMarkerFloor(floor,displayFloor))continue;
            var center=fullPan+Project(sample.Position.x,sample.Position.z)*scale;
            if(!Hit(center,Vector2.zero,fullPanel.sizeDelta))continue;
            float radius=Math.Max(7f,11f*factor*(floor==displayFloor?1f:OtherFloorScale));
            float d=(center-mouse).sqrMagnitude;
            if(d<=radius*radius&&d<best){best=d;target=sample.ActorId;}
        }
        return target;
    }

    private static void HandleSpectatorSelection(FikaFreeCamera? camera,CoopHandler handler,float scale,int displayFloor,float factor)
    {
        if(camera==null||!spectatorView||!spectateDoubleClick.Value||!cursorReady||cancelFullUntilRelease||dragFloor||!Application.isFocused||!SpectatorContext(handler))
        {ResetSpectatorSelection();return;}
        var mouse=MouseCentered();float now=Time.realtimeSinceStartup;
        float moveTolerance=Math.Max(4f,6f*factor);
        if(lastClickedActorId.HasValue&&now-lastActorClickTime>SpectateDoubleClickSeconds)lastClickedActorId=null;
        if(Input.GetMouseButtonDown(0))
        {
            if(pressedCorpseId.HasValue){ResetSpectatorSelection();return;}
            pressedActorId=ActorAtMapMouse(mouse,scale,displayFloor,factor);
            actorPressPosition=mouse;actorPressTime=now;actorPressDragged=false;
            if(!pressedActorId.HasValue||pressedActorId!=lastClickedActorId)lastClickedActorId=null;
        }
        if(pressedActorId.HasValue&&(mouse-actorPressPosition).sqrMagnitude>moveTolerance*moveTolerance)actorPressDragged=true;
        if(!Input.GetMouseButtonUp(0))return;
        int? id=pressedActorId;pressedActorId=null;
        if(!id.HasValue||actorPressDragged||now-actorPressTime>.35f||ActorAtMapMouse(mouse,scale,displayFloor,factor)!=id)
        {lastClickedActorId=null;return;}
        if(lastClickedActorId!=id||now-lastActorClickTime>SpectateDoubleClickSeconds)
        {lastClickedActorId=id;lastActorClickTime=now;return;}
        ResetSpectatorSelection();
        try
        {
            // Native list applies AllowSpectateBots and native lifecycle filtering.
            var allowed=camera.RecalculateAndGetPlayers();
            if(allowed==null)return;
            foreach(var target in allowed)
            {
                if(target==null||target.GetInstanceID()!=id.Value||target.IsYourPlayer||target.HealthController==null||!target.HealthController.IsAlive||handler.ExtractedPlayers.Contains(target.NetId))continue;
                // Native detach resets prior following state. Jump clears _leftMode when
                // attached; AttachToPlayer sets the native headcam state and parent.
                camera.SetCurrentPlayer(target);
                camera.JumpToPlayer();
                camera.AttachToPlayer();
                log.LogInfo("DynamicMaps: spectator headcam selected native player netId="+target.NetId);
                return;
            }
            log.LogInfo("DynamicMaps: spectator target not in Fika eligible list; selection ignored");
        }
        catch(Exception ex){if(!loggedSpectateSelectionError){loggedSpectateSelectionError=true;log.LogWarning("DynamicMaps: spectator selection unavailable; native controls retained: "+ex.Message);}}
    }
}
