using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Only the newest retained local middle-click ping is measured. Never infer
    // ownership from colour or nickname; received Fika packets are not local pins.
    private static ConfigEntry<bool> showLatestPingDistance=null!;
    private static RawImage? pingDistanceLine;
    private static RectTransform? pingDistanceLineRect,pingDistanceLabelRect;
    private static Text? pingDistanceText;
    private static bool pingDistanceFault;
    private static int pingDistanceMeters=-1;
    private static void InitPingDistanceConfig(ConfigFile cfg)
    {
        showLatestPingDistance=cfg.Bind("MapPings","ShowLatestDistance",true,"Full and minimap: dashed line from the local player to their newest retained middle-click waypoint. Horizontal distance in meters; never shared with Fika. No additional scan.");
        showMiniPingDistance=cfg.Bind("MapPings","ShowMinimapDistance",true,"Also draw the private latest waypoint distance on the minimap. Off-screen targets keep their true distance; the line is clipped to the minimap mask.");
    }
    private static void ClearPingDistanceHud()
    {
        pingDistanceLine=null;pingDistanceLineRect=pingDistanceLabelRect=null;pingDistanceText=null;
        pingDistanceFault=false;pingDistanceMeters=-1;ResetMiniPingDistance();
    }
    private static void HidePingDistance()
    {
        if(pingDistanceLineRect!=null&&pingDistanceLineRect.gameObject.activeSelf)pingDistanceLineRect.gameObject.SetActive(false);
        if(pingDistanceLabelRect!=null&&pingDistanceLabelRect.gameObject.activeSelf)pingDistanceLabelRect.gameObject.SetActive(false);
    }
    private static void CreatePingDistanceHud()
    {
        var tex=GetTexture("pingdash");tex.wrapMode=TextureWrapMode.Repeat;
        pingDistanceLine=Raw("Own waypoint distance line",fullMapRect!.transform,tex,new Color(.4f,.92f,1f,.90f),out var line);
        pingDistanceLineRect=line;line.SetAsFirstSibling();
        var go=RectObject("Own waypoint distance label",fullMapRect.transform);pingDistanceLabelRect=Center(go);
        Raw("Distance background",go.transform,Texture2D.whiteTexture,new Color(.045f,.07f,.09f,.92f),out var bg);
        bg.anchorMin=Vector2.zero;bg.anchorMax=Vector2.one;bg.offsetMin=bg.offsetMax=Vector2.zero;
        pingDistanceText=Label("Horizontal distance",go.transform,16,out var r);
        r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero;
        pingDistanceText.color=new Color(.78f,.98f,1f,1f);pingDistanceText.supportRichText=false;
    }
    // Clip the segment to the viewport before sizing the UI quad. Works even if
    // both ends are off-screen; pan and zoom do not alter the measured world distance.
    private static bool ClipPingAxis(float start,float delta,float half,ref float lo,ref float hi)
    {
        if(Math.Abs(delta)<.0001f)return Math.Abs(start)<=half;
        float a=(-half-start)/delta,b=(half-start)/delta;
        if(a>b)(a,b)=(b,a);
        lo=Math.Max(lo,a);hi=Math.Min(hi,b);return lo<=hi;
    }
    private static void UpdateLatestPinDistance(float scale,int floor,int actualFloor,Vector3 player,bool withinMap,float factor)
    {
        if(pingDistanceFault||!showMapPings.Value||!showLatestPingDistance.Value||spectatorView||!withinMap||fullMapRect==null||fullPanel==null||uiFont==null||!float.IsFinite(scale)||scale<=0||!IsFinite(player))
        {HidePingDistance();return;}
        // Deletion naturally falls back to the previous retained local pin. A newer
        // received point must never become the target, even on the same location.
        MarkerSample? pin=null;
        for(int i=mapPings.Count-1;i>=0;i--)if(mapPings[i].OwnPing){pin=mapPings[i];break;}
        if(pin==null||!ShowMarkerFloor(actualFloor,floor)||!ShowMarkerFloor(pin.FloorOverride??FloorAt(pin.Position),floor))
        {HidePingDistance();return;}
        try
        {
            Vector2 a=Project(player.x,player.z)*scale+fullPan,b=Project(pin.Position.x,pin.Position.z)*scale+fullPan;
            Vector2 delta=b-a;float length=delta.magnitude;
            if(!float.IsFinite(length)){HidePingDistance();return;}
            float lo=0f,hi=1f;Vector2 half=fullPanel.sizeDelta*.5f;
            if(!ClipPingAxis(a.x,delta.x,half.x,ref lo,ref hi)||!ClipPingAxis(a.y,delta.y,half.y,ref lo,ref hi))
            {HidePingDistance();return;}
            if(pingDistanceLine==null||pingDistanceLabelRect==null)CreatePingDistanceHud();
            float visibleLength=length*(hi-lo),period=Math.Max(1f,17f*factor);
            var mid=a+delta*((lo+hi)*.5f);
            var line=pingDistanceLineRect!;
            bool visible=visibleLength>=1f;
            if(line.gameObject.activeSelf!=visible)line.gameObject.SetActive(visible);
            if(visible)
            {
                line.sizeDelta=new Vector2(visibleLength,Math.Max(1.25f,2.2f*factor));
                line.anchoredPosition=mid-fullPan;line.localRotation=Quaternion.Euler(0,0,Mathf.Atan2(delta.y,delta.x)*Mathf.Rad2Deg);
                pingDistanceLine!.uvRect=new Rect(length*lo/period,0,visibleLength/period,1);
            }
            float dx=pin.Position.x-player.x,dz=pin.Position.z-player.z;
            float distance=Mathf.Sqrt(dx*dx+dz*dz);
            if(!float.IsFinite(distance)){HidePingDistance();return;}
            int meters=Mathf.RoundToInt(distance);
            var label=pingDistanceLabelRect!;var text=pingDistanceText!;
            int font=Math.Max(11,Mathf.RoundToInt(15*factor));
            if(text.fontSize!=font)text.fontSize=font;
            if(pingDistanceMeters!=meters){pingDistanceMeters=meters;text.text=$"{meters} m";}
            Vector2 size=new(Math.Min(100*factor,half.x*2),Math.Min(24*factor,half.y*2));label.sizeDelta=size;
            Vector2 normal=length>1f?new Vector2(-delta.y,delta.x)/length:new Vector2(0,1);
            // Keep the text upright, beside the visible segment, within the viewport.
            Vector2 at=mid+normal*(16*factor);
            float x=Math.Max(0,half.x-size.x*.5f),y=Math.Max(0,half.y-size.y*.5f);
            label.anchoredPosition=new Vector2(Math.Clamp(at.x,-x,x),Math.Clamp(at.y,-y,y))-fullPan;
            if(!label.gameObject.activeSelf)label.gameObject.SetActive(true);
        }
        catch(Exception e){pingDistanceFault=true;HidePingDistance();log.LogWarning("DynamicMaps: waypoint distance disabled: "+e.Message);}
    }
    private static void ReservePingDistanceLabel(float f)
    {
        if(pingDistanceLabelRect==null||!pingDistanceLabelRect.gameObject.activeSelf)return;
        var pos=pingDistanceLabelRect.anchoredPosition+fullPan;var size=pingDistanceLabelRect.sizeDelta;
        labelObstacles.Add(new LabelBox(pos.x,pos.y,size.x+4*f,size.y+4*f));
    }
}
