using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<float> maxFullZoom=null!, fullZoomStep=null!;
    private static ConfigEntry<bool> fullScreenMap=null!, altWheelFloors=null!;
    private static float fullZoom=1f;
    private static Vector2 fullPan=Vector2.zero, lastDragMouse;
    private static bool draggingMap;
    private static RectTransform? resetMapButton;
    private static Text? resetMapLabel,centerMapLabel;
    private static RectTransform? centerMapButton;
    private static ConfigEntry<KeyCode> centerMapKey=null!;

    private static void InitNavigationConfig(ConfigFile cfg)
    {
        fullScreenMap=cfg.Bind("FullMap","Fullscreen",false,"Use the whole screen. False uses a fixed 94% x 90% viewport for every map, independent of artwork aspect.");
        altWheelFloors=cfg.Bind("FullMap","AltWheelFloors",true,"Alt + mouse wheel switches floors without changing map zoom.");
        maxFullZoom=cfg.Bind("FullMap","MaximumZoom",12f,"Maximum full-map magnification relative to fit (1-20).");
        var migrated=cfg.Bind("FullMap","WideZoomApplied085",false,"One-time migration of old default 400% to 1200%.");
        if(!migrated.Value){if(maxFullZoom.Value==4f)maxFullZoom.Value=12f;migrated.Value=true;}
        centerMapKey=cfg.Bind("Keys","CenterFullMap",KeyCode.None,"Optional key while full map is open: center current player/spectator camera.");
        fullZoomStep=cfg.Bind("FullMap","WheelZoomStep",1.20f,"Full map zoom factor per wheel notch (1.05-1.5).");
    }
    private static void ResetFullNavigation()
    {
        fullZoom=1f; fullPan=Vector2.zero; draggingMap=false;
    }
    private static void ClearNavigationHud()
    {
        ResetFullNavigation(); resetMapButton=centerMapButton=null; resetMapLabel=centerMapLabel=null;
    }
    private static void CreateNavigationHud()
    {
        if(uiFont==null || fullView==null) return;
        var go=RectObject("Full map reset",fullView.transform); resetMapButton=Center(go);
        Raw("Reset background",go.transform,Texture2D.whiteTexture,new Color(.08f,.11f,.13f,.95f),out var r);
        r.anchorMin=Vector2.zero; r.anchorMax=Vector2.one; r.offsetMin=r.offsetMax=Vector2.zero;
        resetMapLabel=Label("Reset label",go.transform,16,out var lr); if(uiEnglish){resetMapLabel.resizeTextForBestFit=true;resetMapLabel.resizeTextMinSize=8;resetMapLabel.resizeTextMaxSize=16;resetMapLabel.horizontalOverflow=HorizontalWrapMode.Wrap;resetMapLabel.verticalOverflow=VerticalWrapMode.Truncate;}
        lr.anchorMin=Vector2.zero;lr.anchorMax=Vector2.one;lr.offsetMin=lr.offsetMax=Vector2.zero;
        var cg=RectObject("Full map center player",fullView.transform);centerMapButton=Center(cg);
        Raw("Center background",cg.transform,Texture2D.whiteTexture,new Color(.08f,.11f,.13f,.95f),out var cb);
        cb.anchorMin=Vector2.zero;cb.anchorMax=Vector2.one;cb.offsetMin=cb.offsetMax=Vector2.zero;
        centerMapLabel=Label("Center label",cg.transform,16,out var cr); if(uiEnglish){centerMapLabel.resizeTextForBestFit=true;centerMapLabel.resizeTextMinSize=8;centerMapLabel.resizeTextMaxSize=16;centerMapLabel.horizontalOverflow=HorizontalWrapMode.Wrap;centerMapLabel.verticalOverflow=VerticalWrapMode.Truncate;}cr.anchorMin=Vector2.zero;cr.anchorMax=Vector2.one;cr.offsetMin=cr.offsetMax=Vector2.zero;
    }
    private static float LayoutFullViewport(float f)
    {
        // Reserve screen-space padding around the entire image, rather than clipping at its edges.
        float w=Screen.width*(fullScreenMap.Value?1f:.94f),h=Screen.height*(fullScreenMap.Value?1f:.90f);
        float margin=Math.Min(48*f,Math.Min(w,h)*.12f);
        float fit=Math.Min((w-2*margin)/ImageSize.x,(h-2*margin)/ImageSize.y);
        // Both legacy and Atlas artwork fit inside the same screen-relative viewport.
        // Controls, clipping and mouse coordinates stay independent of image aspect.
        fullPanel!.sizeDelta=new Vector2(w,h);
        return fit;
    }
    private static bool AltFloorModifier()=>altWheelFloors.Value&&(Input.GetKey(KeyCode.LeftAlt)||Input.GetKey(KeyCode.RightAlt));
    private static void HandleAltFloorWheel()
    {
        if(!cursorReady||cancelFullUntilRelease||draggingMap||dragFloor||!AltFloorModifier()||currentMap!.Levels.Length<2)return;
        var mouse=MouseCentered();
        if(!Hit(mouse,Vector2.zero,fullPanel!.sizeDelta)||OverFullControls(mouse))return;
        float wheel=Input.mouseScrollDelta.y;
        if(!float.IsFinite(wheel)||Math.Abs(wheel)<.001f)return;
        selectedFullFloor=StepFloor(selectedFullFloor,wheel>0?1:-1);followFullFloor=false;
    }
    private static bool OverFullControls(Vector2 mouse)
    {
        return (controls!=null && controls.gameObject.activeSelf && Hit(mouse,controls.anchoredPosition,controls.sizeDelta)) ||
               (headingButton!=null && Hit(mouse,headingButton.anchoredPosition,headingButton.sizeDelta)) ||
               (resetMapButton!=null && Hit(mouse,resetMapButton.anchoredPosition,resetMapButton.sizeDelta)) ||
               (centerMapButton!=null && Hit(mouse,centerMapButton.anchoredPosition,centerMapButton.sizeDelta)) || OverAtlasStyle(mouse) || OverCrossFloor(mouse) || OverBtrStops(mouse) || OverLandmarks(mouse) || OverGrid(mouse) || OverLegend(mouse);
    }
    private static Vector2 ClampFullPan(Vector2 offset,float fit,float factor)
    {
        Vector2 viewport=fullPanel!.sizeDelta;
        Vector2 content=ImageSize*(fit*fullZoom);
        // Extra travel allows border labels and points behind fixed UI controls to be inspected.
        float extra=Math.Min(90*factor,Math.Min(viewport.x,viewport.y)*.15f);
        // Permit any calibrated world point to be centered, even when zoom is at fit.
        float padding=Math.Max(extra,4f*fit*fullZoom);
        float x=content.x*.5f+padding;
        float y=content.y*.5f+padding;
        return new Vector2(Math.Clamp(offset.x,-x,x),Math.Clamp(offset.y,-y,y));
    }
    private static float UpdateFullNavigation(float fit,float factor,Vector2 playerPosition,int actualFloor,bool canCenter)
    {
        if(resetMapButton!=null)
        {
            resetMapButton.sizeDelta=new Vector2(Math.Min(178*factor,fullPanel!.sizeDelta.x*.42f),36*factor);
            resetMapButton.anchoredPosition=new Vector2(fullPanel.sizeDelta.x*.5f-resetMapButton.sizeDelta.x*.5f-10*factor,fullPanel.sizeDelta.y*.5f-resetMapButton.sizeDelta.y*.5f-10*factor);
        }
        if(centerMapButton!=null&&resetMapButton!=null){centerMapButton.sizeDelta=resetMapButton.sizeDelta;centerMapButton.anchoredPosition=resetMapButton.anchoredPosition-new Vector2(0,resetMapButton.sizeDelta.y+6*factor);}
        if(centerMapLabel!=null){centerMapLabel.fontSize=Math.Max(11,Mathf.RoundToInt(15*factor));centerMapLabel.text=Ui(canCenter?(spectatorView?"居中观战镜头":"居中自身位置"):"位置超出地图");centerMapLabel.color=canCenter?Color.white:new Color(.55f,.58f,.62f,1);}
        LayoutAtlasStyle(factor);
        bool centerRequested=Pressed(centerMapKey)&&!cancelFullUntilRelease;
        if(!cursorReady || cancelFullUntilRelease) draggingMap=false;
        else
        {
            Vector2 mouse=MouseCentered();
            bool inside=Hit(mouse,Vector2.zero,fullPanel!.sizeDelta), overControl=OverFullControls(mouse);
            if(Input.GetMouseButtonDown(0))
            {
                if(resetMapButton!=null && Hit(mouse,resetMapButton.anchoredPosition,resetMapButton.sizeDelta)) ResetFullNavigation();
                else if(centerMapButton!=null && Hit(mouse,centerMapButton.anchoredPosition,centerMapButton.sizeDelta)) {centerRequested=true;draggingMap=false;}
                else if(OverAtlasStyle(mouse)){ToggleAtlasStyle(OverMiniAtlasStyle(mouse));draggingMap=false;}
                else if(inside&&!overControl&&!dragFloor) { draggingMap=true;lastDragMouse=mouse; }
            }
            if(!Input.GetMouseButton(0)) draggingMap=false;
            if(draggingMap)
            {
                fullPan+=mouse-lastDragMouse;lastDragMouse=mouse;
            }
            if(inside&&!overControl&&!dragFloor&&!draggingMap)
            {
                float wheel=Input.mouseScrollDelta.y;
                if(float.IsFinite(wheel)&&Math.Abs(wheel)>.001f&&!AltFloorModifier())
                {
                    float next=Math.Clamp(fullZoom*Mathf.Pow(Safe(fullZoomStep.Value,1.20f,1.05f,1.5f),Math.Clamp(wheel,-8f,8f)),.35f,Safe(maxFullZoom.Value,12f,1f,20f));
                    // Keep the map point under the cursor stationary, except at pan limits.
                    fullPan=mouse+(fullPan-mouse)*(next/fullZoom);
                    fullZoom=next;
                }
            }
        }
        if(centerRequested&&canCenter){followFullFloor=true;selectedFullFloor=actualFloor;dragFloor=draggingMap=false;fullPan=-playerPosition*(fit*fullZoom);}
        fullPan=ClampFullPan(fullPan,fit,factor);
        if(resetMapLabel!=null)
        {
            resetMapLabel.fontSize=Math.Max(11,Mathf.RoundToInt(15*factor));
            resetMapLabel.text=Ui($"{fullZoom*100:F0}% · 复位地图");
        }
        return fit*fullZoom;
    }
}
