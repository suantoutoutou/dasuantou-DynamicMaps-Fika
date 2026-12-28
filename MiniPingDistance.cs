using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> showMiniPingDistance=null!;
    private static RawImage? miniPingLine;
    private static RectTransform? miniPingLineRect,miniPingLabelRect;
    private static Text? miniPingText;
    private static bool miniPingFault;
    private static int miniPingMeters=-1;
    private static void ResetMiniPingDistance()
    {
        miniPingLine=null;miniPingLineRect=miniPingLabelRect=null;miniPingText=null;
        miniPingFault=false;miniPingMeters=-1;
    }
    private static void HideMiniPingDistance()
    {
        if(miniPingLineRect!=null&&miniPingLineRect.gameObject.activeSelf)miniPingLineRect.gameObject.SetActive(false);
        if(miniPingLabelRect!=null&&miniPingLabelRect.gameObject.activeSelf)miniPingLabelRect.gameObject.SetActive(false);
    }
    private static void CreateMiniPingDistance()
    {
        // Siblings of the rotating map, not children. Rotation is applied to the
        // endpoints explicitly so the distance text stays horizontal. Both are
        // clipped by the same circular/rectangular minimap mask as the map.
        var tex=GetTexture("pingdash");tex.wrapMode=TextureWrapMode.Repeat;
        miniPingLine=Raw("Mini own waypoint distance line",miniView!.transform,tex,new Color(.4f,.92f,1f,.90f),out var line);
        miniPingLineRect=line;line.SetSiblingIndex(arrowRect!.GetSiblingIndex());
        var go=RectObject("Mini own waypoint distance label",miniView.transform);miniPingLabelRect=Center(go);
        miniPingLabelRect.SetSiblingIndex(arrowRect.GetSiblingIndex());
        Raw("Mini distance background",go.transform,Texture2D.whiteTexture,new Color(.045f,.07f,.09f,.92f),out var bg);
        bg.anchorMin=Vector2.zero;bg.anchorMax=Vector2.one;bg.offsetMin=bg.offsetMax=Vector2.zero;
        miniPingText=Label("Mini horizontal distance",go.transform,12,out var r);
        r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero;
        miniPingText.color=new Color(.78f,.98f,1f,1f);miniPingText.supportRichText=false;
    }
    // The player is always centered in the minimap. Retain the true distance
    // when the target is beyond the viewport, but clip the rendered segment.
    private static void UpdateMiniPinDistance(float scale,int floor,int actualFloor,Vector3 player,Vector2 mapPosition,float rotation,bool withinMap,float factor)
    {
        if(miniPingFault||!showMapPings.Value||!showLatestPingDistance.Value||!showMiniPingDistance.Value||spectatorView||!withinMap||panel==null||miniView==null||arrowRect==null||uiFont==null||!float.IsFinite(scale)||scale<=0||!IsFinite(player))
        {HideMiniPingDistance();return;}
        MarkerSample? pin=null;
        for(int i=mapPings.Count-1;i>=0;i--)if(mapPings[i].OwnPing){pin=mapPings[i];break;}
        if(pin==null||!ShowMarkerFloor(actualFloor,floor)||!ShowMarkerFloor(pin.FloorOverride??FloorAt(pin.Position),floor))
        {HideMiniPingDistance();return;}
        try
        {
            Vector2 delta=Rotate(Project(pin.Position.x,pin.Position.z)-mapPosition,rotation)*scale;
            float len=delta.magnitude;
            float dx=pin.Position.x-player.x,dz=pin.Position.z-player.z;
            float distance=Mathf.Sqrt(dx*dx+dz*dz);
            if(!float.IsFinite(len)||!float.IsFinite(distance)){HideMiniPingDistance();return;}
            float half=Math.Max(1f,Math.Min(panel.sizeDelta.x,panel.sizeDelta.y)*.5f-3*factor);
            float visibleLength=len;
            Vector2 direction=len>.001f?delta/len:new Vector2(0,1);
            if(lastCircle)visibleLength=Math.Min(len,half);
            else visibleLength=Math.Min(len,half/Math.Max(.001f,Math.Max(Math.Abs(direction.x),Math.Abs(direction.y))));
            if(miniPingLine==null||miniPingLabelRect==null)CreateMiniPingDistance();
            var line=miniPingLineRect!;
            bool draw=visibleLength>=1f;
            if(line.gameObject.activeSelf!=draw)line.gameObject.SetActive(draw);
            if(draw)
            {
                line.sizeDelta=new Vector2(visibleLength,Math.Max(1.2f,1.8f*factor));
                line.anchoredPosition=direction*(visibleLength*.5f);
                line.localRotation=Quaternion.Euler(0,0,Mathf.Atan2(direction.y,direction.x)*Mathf.Rad2Deg);
                miniPingLine!.uvRect=new Rect(0,0,visibleLength/Math.Max(1f,13*factor),1);
            }
            int meters=Mathf.RoundToInt(distance);
            var label=miniPingLabelRect!;var text=miniPingText!;
            int font=Math.Max(9,Mathf.RoundToInt(12*factor));
            if(text.fontSize!=font)text.fontSize=font;
            if(miniPingMeters!=meters){miniPingMeters=meters;text.text=$"{meters} m";}
            Vector2 size=new(Math.Min(78*factor,half*1.1f),Math.Min(20*factor,half*.5f));label.sizeDelta=size;
            Vector2 at=direction*(visibleLength*.5f)+new Vector2(-direction.y,direction.x)*(14*factor);
            if(lastCircle)
            {
                // Bounding circle for the label itself conservatively keeps every
                // corner inside the visible mask, independent of map rotation.
                float safeRadius=Math.Max(0,half-size.magnitude*.5f);
                float mag=at.magnitude;if(mag>safeRadius&&mag>0)at*=safeRadius/mag;
            }
            else at=new Vector2(Math.Clamp(at.x,-Math.Max(0,half-size.x*.5f),Math.Max(0,half-size.x*.5f)),Math.Clamp(at.y,-Math.Max(0,half-size.y*.5f),Math.Max(0,half-size.y*.5f)));
            label.anchoredPosition=at;
            if(!label.gameObject.activeSelf)label.gameObject.SetActive(true);
        }
        catch(Exception ex){miniPingFault=true;HideMiniPingDistance();log.LogWarning("DynamicMaps: minimap waypoint distance disabled: "+ex.Message);}
    }
}
