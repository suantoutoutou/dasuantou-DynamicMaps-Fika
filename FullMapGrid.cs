using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Grid is map-relative, aligned to the displayed map, not geographic north.
    // One repeating texture; hover is text only, with no highlighted cell or per-cell objects/scans.
    private const float GridCellMeters=100f;
    private static ConfigEntry<bool> showFullGrid=null!;
    private static RectTransform? gridButton;
    private static Text? gridButtonLabel;
    private static RawImage? gridImage;
    private static bool gridFault;
    private static string gridLastText="";
    private static int gridTextureBand;
    private static void InitGridConfig(ConfigFile cfg)
    {
        showFullGrid=cfg.Bind("FullMap","ShowGrid",false,"Show a map-relative 100m grid on the full map. Coordinates count right/up from the lower-left of the map artwork (not world north/MGRS). Hover shows the cell code.");
    }
    private static void ClearGridHud()
    {
        gridButton=null;gridButtonLabel=null;gridImage=null;
        gridFault=false;gridLastText=gridCode=gridHoverCode="";gridCodeX=gridCodeY=-1;gridTextureBand=0;
    }
    private static void CreateGridHud()
    {
        if(uiFont==null||fullView==null||fullMapRect==null)return;
        try{gridButton=CreateStyleButton("Grid toggle",out gridButtonLabel);}
        catch(Exception e){gridFault=true;log.LogWarning("DynamicMaps: grid controls unavailable: "+e.Message);}
    }
    private static bool OverGrid(Vector2 mouse)=>gridButton!=null&&gridButton.gameObject.activeSelf&&Hit(mouse,gridButton.anchoredPosition,gridButton.sizeDelta);
    private static void LayoutGridHud(float factor)
    {
        if(gridFault||gridButton==null||gridButtonLabel==null||headingButton==null)return;
        var above=landmarkButton??btrStopButton??crossFloorButton??headingButton;
        gridButton.sizeDelta=above.sizeDelta;gridButton.anchoredPosition=above.anchoredPosition-new Vector2(0,above.sizeDelta.y+6*factor);
        if(cursorReady&&!cancelFullUntilRelease&&!dragFloor&&OverGrid(MouseCentered())&&Input.GetMouseButtonDown(0))showFullGrid.Value=!showFullGrid.Value;
        gridButtonLabel.fontSize=Math.Max(11,Mathf.RoundToInt(15*factor));
        gridButtonLabel.color=showFullGrid.Value?new Color(1,.82f,.26f,1):Color.white;
    }
    private static void SetGridText(string value)
    {
        if(gridButtonLabel==null||gridLastText==value)return;
        gridLastText=value;gridButtonLabel.text=Ui(value);
    }
    private static void GridActive(RawImage? image,bool on){if(image!=null&&image.gameObject.activeSelf!=on)image.gameObject.SetActive(on);}
    private static void UpdateFullGrid(float scale)
    {
        gridHoverCode="";
        if(gridFault||gridButtonLabel==null||fullMapRect==null||fullPanel==null)return;
        try
        {
            if(!showFullGrid.Value){GridActive(gridImage,false);SetGridText("网格：关");return;}
            if(gridImage==null)
            {
                gridImage=Raw("100m map grid",fullMapRect.transform,Texture2D.whiteTexture,new Color(.93f,.94f,.90f,.65f),out var r);
                r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero;
                gridImage.uvRect=new Rect(0,0,ImageSize.x/GridCellMeters,ImageSize.y/GridCellMeters);r.SetAsFirstSibling();
                fullFloorDim?.transform.SetAsFirstSibling();
            }
            // One quad throughout. Switch the repeated line texture only when crossing
            // a zoom band, to avoid sub-pixel lines at fit or thick lines when magnified.
            float cellPixels=scale*GridCellMeters;
            int band=cellPixels<48f?32:cellPixels<192f?128:512;
            if(gridTextureBand!=band){var tex=GetTexture("mapgrid"+band);tex.wrapMode=TextureWrapMode.Repeat;gridImage.texture=tex;gridTextureBand=band;}
            GridActive(gridImage,true);
            var mouse=MouseCentered();
            if(!cursorReady||cancelFullUntilRelease||dragFloor||draggingMap||!float.IsFinite(scale)||scale<=0||!Hit(mouse,Vector2.zero,fullPanel.sizeDelta)||OverFullControls(mouse))
            {SetGridText("网格：开 · 100m");return;}
            Vector2 local=(mouse-fullPan)/scale, size=ImageSize;
            if(!Hit(local,Vector2.zero,size)){SetGridText("网格：开 · 100m");return;}
            // Coordinates are stable through zoom, pan, floors and simple/HD artwork.
            Vector2 q=local+size*.5f;
            int x=Math.Clamp((int)Math.Floor(q.x/GridCellMeters),0,Math.Max(0,(int)Math.Ceiling(size.x/GridCellMeters)-1));
            int y=Math.Clamp((int)Math.Floor(q.y/GridCellMeters),0,Math.Max(0,(int)Math.Ceiling(size.y/GridCellMeters)-1));
            // Only format the cell code when entering another cell or restoring hover.
            if(gridCodeX!=x||gridCodeY!=y){gridCode=$"网格 {x:D3} {y:D3}";gridCodeX=x;gridCodeY=y;}
            gridHoverCode=gridCode;
            SetGridText("网格：开 · 100m");
        }
        catch(Exception e){gridFault=true;gridHoverCode="";GridActive(gridImage,false);SetGridText("网格：不可用");log.LogWarning("DynamicMaps: grid disabled: "+e.Message);}
    }
    private static string gridCode="",gridHoverCode="";
    private static int gridCodeX=-1,gridCodeY=-1;
}
