using BepInEx.Configuration;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<float> automaticFloorDelay=null!,fullOverlayHz=null!;
    private static int stableFloor=AutoFloor,pendingFloor=AutoFloor;
    private static float pendingFloorSince,nextFullOverlay;
    private static int overlayFloor,overlayActualFloor,overlayW,overlayH;
    private static float overlayScale;
    private static Vector2 overlayPan,overlayPlayer;
    private static bool overlayHeading,overlayCrossFloor,overlayBtrStops,overlayLandmarks;
    private static void InitRenderingPerformance(ConfigFile cfg)
    {
        automaticFloorDelay=cfg.Bind("Performance","AutomaticFloorDebounceSeconds",.18f,"Delay automatic artwork changes near a floor boundary (0-0.5 seconds). Manual floor selection and real marker floor badges are not delayed.");
        fullOverlayHz=cfg.Bind("Performance","FullMapOverlayHz",30f,"Refresh full-map marker/label layout at 15-60 Hz when stationary. Input, pan, zoom, player arrow and tooltips remain per-frame.");
    }
    private static void ResetAutomaticFloor()
    {
        stableFloor=pendingFloor=AutoFloor;pendingFloorSince=nextFullOverlay=0;
    }
    private static int StableAutomaticFloor(int raw,float now)
    {
        float delay=Safe(automaticFloorDelay.Value,.18f,0,.5f);
        if(stableFloor==AutoFloor||delay==0){stableFloor=pendingFloor=raw;pendingFloorSince=now;return raw;}
        if(raw==stableFloor){pendingFloor=raw;pendingFloorSince=now;return stableFloor;}
        if(raw!=pendingFloor){pendingFloor=raw;pendingFloorSince=now;}
        if(now-pendingFloorSince>=delay)stableFloor=raw;
        return stableFloor;
    }
    private static bool FullOverlayDue(float now,bool force,int floor,int actual,float scale,Vector2 pan,Vector2 player)
    {
        // Positions of map objects are in map-local coordinates. Force a rebuild
        // whenever the screen-space layout changes; clicks see the current layout.
        // Player arrow moves per-frame, but a label avoidance refresh at the normal
        // rate is sufficient for tiny camera movements when stationary on the map.
        bool input=Input.GetMouseButtonDown(0)||Input.GetMouseButtonUp(0)||Input.GetMouseButtonDown(1)||Input.GetMouseButtonDown(2);
        bool changed=overlayFloor!=floor||overlayActualFloor!=actual||overlayScale!=scale||overlayPan!=pan||overlayW!=Screen.width||overlayH!=Screen.height||
            overlayHeading!=enemyHeading||overlayCrossFloor!=showCrossFloor.Value||overlayBtrStops!=showBtrStops.Value||overlayLandmarks!=showLandmarks.Value||((overlayPlayer-player)*scale).sqrMagnitude>64f;
        if(!force&&!input&&!changed&&now<nextFullOverlay)return false;
        overlayFloor=floor;overlayActualFloor=actual;overlayScale=scale;overlayPan=pan;overlayPlayer=player;overlayW=Screen.width;overlayH=Screen.height;
        overlayHeading=enemyHeading;overlayCrossFloor=showCrossFloor.Value;overlayBtrStops=showBtrStops.Value;overlayLandmarks=showLandmarks.Value;
        nextFullOverlay=now+1f/Safe(fullOverlayHz.Value,30f,15f,60f);return true;
    }
}
