using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private sealed class FloorBadge
    {
        public RectTransform Root=null!;
        public Text Direction=null!, Level=null!;
    }
    private sealed class DoorSlot
    {
        public RectTransform Icon=null!;
        public FloorBadge? Badge;
        public bool Visible=true;
        public int Floor;
        public Vector2 Position;
    }
    private static ConfigEntry<bool> showCrossFloor=null!;
    private static RectTransform? crossFloorButton;
    private static Text? crossFloorButtonText;
    private static FloorBadge? miniSelfBadge,fullSelfBadge;
    private static bool floorBadgeFault;
    private const float OtherFloorScale=.65f;

    private static void InitFloorMarkers(ConfigFile cfg)
    {
        showCrossFloor=cfg.Bind("Markers","ShowCrossFloor",true,"Show other-floor markers on both maps. Smaller off-view icons; badges show level and direction relative to the actual player/spectator floor.");
    }
    private static bool ShowMarkerFloor(int target,int display)=>target==display||showCrossFloor.Value;
    private static bool NeedsFloorBadge(int target,int display,int actual)=>showCrossFloor.Value&&(target!=display||(actual!=AutoFloor&&target!=actual));
    private static string FloorShort(int level)
    {
        if(currentMap!.Id.Equals("icebreaker_Atlas",StringComparison.OrdinalIgnoreCase))return level>0?"+"+level:level.ToString();
        if(currentMap.Id.Equals("interchange_Atlas",StringComparison.OrdinalIgnoreCase))return level<0?"B"+(-level):level==0?"G":level+"F";
        if(currentMap.Id.Equals("the_lab_Atlas",StringComparison.OrdinalIgnoreCase)&&level==-1)return "T";
        return level<0?"B"+(-level):(level+1)+"F";
    }
    private static string RelativeFloor(int target,int actual)=>actual==AutoFloor?"?":target>actual?"↑":target<actual?"↓":"＝";
    private static string FloorContext(string detail,int target,int actual)
    {
        if(currentMap!.Levels.Length<=1)return detail;
        string relative=actual==AutoFloor?"玩家楼层未确认":target>actual?"上方":target<actual?"下方":"同层";
        return detail+"\n楼层："+FloorLabel(target)+"（"+relative+"）";
    }
    private static FloorBadge? MakeFloorBadge(Transform parent)
    {
        if(uiFont==null||floorBadgeFault)return null;
        GameObject? go=null;
        try
        {
            go=RectObject("Cross-floor badge",parent);
            var b=new FloorBadge {Root=Center(go)};
            b.Direction=Label("Vertical direction",go.transform,12,out _);
            b.Level=Label("Target floor",go.transform,10,out _);
            foreach(var t in new[]{b.Direction,b.Level})
            {
                t.supportRichText=false;
                try{var o=t.gameObject.AddComponent<Outline>();o.effectColor=new Color(0,0,0,1);o.effectDistance=new Vector2(1,-1);o.useGraphicAlpha=true;}catch{}
            }
            return b;
        }
        catch(Exception ex){floorBadgeFault=true;if(go!=null)UnityEngine.Object.Destroy(go);log.LogWarning("DynamicMaps: cross-floor badges unavailable: "+ex.Message);return null;}
    }
    private static void UpdateFloorBadge(ref FloorBadge? badge,Transform parent,int target,int display,int actual,float px,float f,float rotation)
    {
        bool show=NeedsFloorBadge(target,display,actual);
        if(!show){if(badge!=null&&badge.Root.gameObject.activeSelf)badge.Root.gameObject.SetActive(false);return;}
        badge??=MakeFloorBadge(parent);if(badge==null)return;
        if(!badge.Root.gameObject.activeSelf)badge.Root.gameObject.SetActive(true);
        badge.Root.localRotation=Quaternion.Euler(0,0,rotation);
        int dirFont=Math.Max(8,Mathf.RoundToInt(12*f)),levelFont=Math.Max(8,Mathf.RoundToInt(10*f));
        var direction=RelativeFloor(target,actual);string level=FloorShort(target);
        var dt=badge.Direction;var lt=badge.Level;
        dt.fontSize=dirFont;lt.fontSize=levelFont;
        if(dt.text!=direction)dt.text=direction;if(lt.text!=level)lt.text=level;
        dt.color=lt.color=Color.white;
        float w=Math.Max(18*f,level.Length*levelFont*.75f+2*f),h=Math.Max(13*f,levelFont*1.4f);
        dt.rectTransform.sizeDelta=new Vector2(Math.Max(13*f,dirFont*1.2f),Math.Max(15*f,dirFont*1.4f));
        dt.rectTransform.anchoredPosition=new Vector2(px*.5f+5*f,px*.5f+3*f);
        lt.rectTransform.sizeDelta=new Vector2(w,h);
        lt.rectTransform.anchoredPosition=new Vector2(px*.5f+w*.5f-2*f,-px*.5f-2*f);
    }
    private static void ReserveFloorBadge(Vector2 center,float px,float f,FloorBadge? badge)
    {
        if(badge==null||!badge.Root.gameObject.activeSelf||fullPanel==null)return;
        if(Math.Abs(center.x)>fullPanel.sizeDelta.x*.5f+px+35*f||Math.Abs(center.y)>fullPanel.sizeDelta.y*.5f+px+35*f)return;
        foreach(var t in new[]{badge.Direction,badge.Level})
        {
            var r=t.rectTransform;var p=center+r.anchoredPosition;
            labelObstacles.Add(new(p.x,p.y,r.sizeDelta.x+3*f,r.sizeDelta.y+3*f));
        }
    }
    private static string MarkerTooltip(MarkerSample sample,int actual)
    {
        string detail=sample.Kind==MarkerKind.Corpse?CorpseTooltip(sample):string.IsNullOrWhiteSpace(sample.Tooltip)?sample.Name:sample.Tooltip;
        if(string.IsNullOrWhiteSpace(detail))detail=sample.Kind switch
        {
            MarkerKind.Human=>"队友",MarkerKind.Pmc=>"PMC",MarkerKind.Scav=>"Scav",MarkerKind.Boss=>"Boss",MarkerKind.Follower=>"Boss 随从",MarkerKind.Santa=>"圣诞老人",MarkerKind.Corpse=>"尸体（最后记录位置）",MarkerKind.Exit=>"撤离点",MarkerKind.Transit=>"转移点",MarkerKind.Switch=>"交互开关",MarkerKind.Quest=>"任务目标",MarkerKind.Btr=>"BTR",_=>"AI"
        };
        if(spectatorView&&spectateDoubleClick.Value&&sample.ActorId.HasValue)detail+="\n双击人物图标：切换视角（仅限 Fika 允许的观战目标）";
        return FloorContext(detail,sample.FloorOverride??FloorAt(sample.Position),actual);
    }
    private static void ClearFloorMarkerHud()
    {
        crossFloorButton=null;crossFloorButtonText=null;miniSelfBadge=fullSelfBadge=null;floorBadgeFault=false;
    }
    private static void CreateCrossFloorHud()
    {
        if(uiFont==null||fullView==null||currentMap==null||currentMap.Levels.Length<=1)return;
        crossFloorButton=CreateStyleButton("Cross-floor markers",out crossFloorButtonText);
    }
    private static bool OverCrossFloor(Vector2 mouse)=>crossFloorButton!=null&&crossFloorButton.gameObject.activeSelf&&Hit(mouse,crossFloorButton.anchoredPosition,crossFloorButton.sizeDelta);
    private static void UpdateCrossFloorHud(float f)
    {
        if(crossFloorButton==null||crossFloorButtonText==null||headingButton==null)return;
        crossFloorButton.sizeDelta=headingButton.sizeDelta;
        crossFloorButton.anchoredPosition=headingButton.anchoredPosition-new Vector2(0,headingButton.sizeDelta.y+6*f);
        if(cursorReady&&OverCrossFloor(MouseCentered())&&Input.GetMouseButtonDown(0))
        {
            try{showCrossFloor.Value=!showCrossFloor.Value;log.LogInfo("DynamicMaps: cross-floor markers="+showCrossFloor.Value);}catch(Exception ex){log.LogWarning("DynamicMaps: cross-floor setting: "+ex.Message);}
        }
        crossFloorButtonText.fontSize=Math.Max(11,Mathf.RoundToInt(15*f));
        crossFloorButtonText.text=Ui(showCrossFloor.Value?"跨层标记：开":"跨层标记：关");
        crossFloorButtonText.color=showCrossFloor.Value?new Color(1,.82f,.26f,1):Color.white;
    }
}
