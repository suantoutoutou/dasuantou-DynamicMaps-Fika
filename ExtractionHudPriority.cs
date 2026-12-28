using BepInEx.Configuration;
using EFT.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> hideMiniUnderExtractionUi=null!;
    private static bool extractionUiOverlap;
    private static float nextExtractionUiProbe;
    private static Rect lastExtractionMiniBounds;
    private const float ExtractionUiProbeInterval=.10f;

    private static void InitExtractionHudPriority(ConfigFile cfg)
    {
        hideMiniUnderExtractionUi=cfg.Bind("HUD","HideUnderExtractionUI",true,"Temporarily hide only the minimap when the native extraction/transit list or evacuation countdown overlaps it. Restores automatically; F9 preference is unchanged.");
    }
    private static void ResetExtractionHudPriority()
    {
        extractionUiOverlap=false;nextExtractionUiProbe=0;lastExtractionMiniBounds=default;
    }
    private static bool IntersectHudRect(ref Rect a,Rect b)
    {
        float x0=Math.Max(a.xMin,b.xMin),y0=Math.Max(a.yMin,b.yMin);
        float x1=Math.Min(a.xMax,b.xMax),y1=Math.Min(a.yMax,b.yMax);
        if(!float.IsFinite(x0)||!float.IsFinite(y0)||!float.IsFinite(x1)||!float.IsFinite(y1)||x1<=x0||y1<=y0)return false;
        a=new Rect(x0,y0,x1-x0,y1-y0);return true;
    }
    private static Rect HudScreenRect(RectTransform rt,Camera? camera)
    {
        var r=rt.rect;
        Vector2 a=RectTransformUtility.WorldToScreenPoint(camera,rt.TransformPoint(r.xMin,r.yMin,0));
        Vector2 b=RectTransformUtility.WorldToScreenPoint(camera,rt.TransformPoint(r.xMin,r.yMax,0));
        Vector2 c=RectTransformUtility.WorldToScreenPoint(camera,rt.TransformPoint(r.xMax,r.yMin,0));
        Vector2 d=RectTransformUtility.WorldToScreenPoint(camera,rt.TransformPoint(r.xMax,r.yMax,0));
        float x0=Math.Min(Math.Min(a.x,b.x),Math.Min(c.x,d.x)),y0=Math.Min(Math.Min(a.y,b.y),Math.Min(c.y,d.y));
        float x1=Math.Max(Math.Max(a.x,b.x),Math.Max(c.x,d.x)),y1=Math.Max(Math.Max(a.y,b.y),Math.Max(c.y,d.y));
        return new Rect(x0,y0,x1-x0,y1-y0);
    }
    private static bool NativeExtractionRectOverlaps(RectTransform? rt,Rect mini)
    {
        if(rt==null||!rt.gameObject.activeInHierarchy||rt.rect.width<=0||rt.rect.height<=0)return false;
        var canvas=rt.GetComponentInParent<Canvas>();
        if(canvas==null||!canvas.isActiveAndEnabled)return false;
        var rootCanvas=canvas.rootCanvas;
        if(rootCanvas==null||!rootCanvas.isActiveAndEnabled)return false;
        Camera? camera=rootCanvas.renderMode==RenderMode.ScreenSpaceOverlay?null:rootCanvas.worldCamera;
        if(rootCanvas.renderMode!=RenderMode.ScreenSpaceOverlay&&camera==null)return false;
        // Use the actual animated rectangle in screen coordinates, not a fixed O
        // key timer. A collapsed/off-screen list does not obscure the minimap.
        if(!IntersectHudRect(ref mini,HudScreenRect(rt,camera)))return false;
        // Native UI can remain active while fading out or sliding behind a mask.
        // Read ancestor alpha and clipping, without touching the game's UI state.
        float opacity=1f;bool ignoreAncestorGroups=false;int depth=0;
        for(Transform? t=rt;t!=null&&depth++<24;t=t.parent)
        {
            if(!ignoreAncestorGroups)
            {
                var group=t.GetComponent<CanvasGroup>();
                if(group!=null&&group.isActiveAndEnabled)
                {
                    opacity*=group.alpha;
                    if(!float.IsFinite(opacity)||opacity<=.03f)return false;
                    ignoreAncestorGroups=group.ignoreParentGroups;
                }
            }
            var rectangularMask=t.GetComponent<RectMask2D>();
            if(rectangularMask!=null&&rectangularMask.isActiveAndEnabled&&
                !IntersectHudRect(ref mini,HudScreenRect(rectangularMask.rectTransform,camera)))return false;
            var mask=t.GetComponent<Mask>();
            if(mask!=null&&mask.isActiveAndEnabled&&
                !IntersectHudRect(ref mini,HudScreenRect(mask.rectTransform,camera)))return false;
        }
        return true;
    }
    private static bool ProbeExtractionUiOverlap(Rect mini)
    {
        // Exact native types/accessors in the supplied SPT 5.0 interop DLLs.
        // GameUI inherits MonoBehaviourSingleton<GameUI> (CoreServices.dll).
        if(!GameUI.Instantiated)return false;
        var ui=GameUI.Instance;
        if(ui==null)return false;
        var timers=ui.TimerPanel;
        if(timers!=null&&timers.gameObject.activeInHierarchy)
        {
            // The list and header animate independently of the ordinary clock.
            if(NativeExtractionRectOverlaps(timers._timersPanel,mini)||
               NativeExtractionRectOverlaps(timers._mainDescription,mini))return true;
            var final=timers._finalExitTimer;
            if(final!=null&&NativeExtractionRectOverlaps(final.RectTransform,mini))return true;
        }
        // Individual native extraction and transit countdowns can also overlap.
        var exit=ui.BattleUiPanelExitTrigger;
        if(exit!=null&&NativeExtractionRectOverlaps(exit.RectTransform,mini))return true;
        var extraction=ui.BattleUiPanelExtraction;
        if(extraction!=null&&NativeExtractionRectOverlaps(extraction.RectTransform,mini))return true;
        var transit=ui.LocationTransitTimerPanel;
        return transit!=null&&NativeExtractionRectOverlaps(transit.RectTransform,mini);
    }
    private static bool MiniObscuresExtractionUi(float pixels,bool force)
    {
        // Leave the already validated native tutorial driver alone. The original
        // HUD menu/cutscene suppression continues to apply in every mode.
        if(!hideMiniUnderExtractionUi.Value||TutorialSessionActive||panel==null||hudProbeWarnings.Contains("extraction overlay"))
        {ResetExtractionHudPriority();return false;}
        // The minimap uses a ScreenSpaceOverlay canvas with no CanvasScaler,
        // top-right anchor and pivot. Layout() just set its actual pixel bounds.
        Vector2 offset=panel.anchoredPosition;
        var mini=new Rect(Screen.width+offset.x-pixels,Screen.height+offset.y-pixels,pixels,pixels);
        float now=Time.realtimeSinceStartup;
        bool moved=mini.x!=lastExtractionMiniBounds.x||mini.y!=lastExtractionMiniBounds.y||mini.width!=lastExtractionMiniBounds.width||mini.height!=lastExtractionMiniBounds.height;
        if(!force&&!moved&&now<nextExtractionUiProbe)return extractionUiOverlap;
        lastExtractionMiniBounds=mini;nextExtractionUiProbe=now+ExtractionUiProbeInterval;
        try
        {
            bool overlap=ProbeExtractionUiOverlap(mini);
            if(overlap!=extractionUiOverlap)
                log.LogDebug(overlap?"DynamicMaps: minimap yields to native extraction UI":"DynamicMaps: native extraction UI cleared; minimap restored");
            extractionUiOverlap=overlap;return overlap;
        }
        catch(Exception ex)
        {
            // Fail open, once per raid; optional UI priority must never trigger
            // the atlas fallback, disable the map or change a native UI object.
            ResetExtractionHudPriority();WarnHudProbe("extraction overlay",ex);return false;
        }
    }
}
