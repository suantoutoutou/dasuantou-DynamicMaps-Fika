using BepInEx.Configuration;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private sealed record Landmark(string Name,string Original,Vector3 Position,int Floor,int Importance);
    private sealed class LandmarkSlot(Text text)
    {
        public Text Text=text;
        public string Name="";
        public int Font;
    }
    private static ConfigEntry<bool> showLandmarks=null!;
    private static readonly Dictionary<string,Landmark[]> landmarksByAlias=new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<LandmarkSlot> landmarkSlots=new(),miniLandmarkSlots=new();
    private static readonly List<LabelBox> miniLandmarkObstacles=new();
    private static readonly List<Vector2> miniActorPositions=new(),miniDoorPositions=new();
    private static readonly Dictionary<(string Name,int Font),float> landmarkWidths=new();
    private static RectTransform? landmarkButton;
    private static Text? landmarkButtonText;
    private static bool landmarkFault;
    private static void InitLandmarkConfig(ConfigFile cfg)=>showLandmarks=cfg.Bind("Markers","ShowLandmarks",true,"Show reference building/landmark names on both maps; full map zoom reveals smaller names, minimap shows up to 3 nearby unobstructed labels. No scene scans.");
    private static string LandmarkDisplayName(Landmark item)=>uiEnglish?item.Original:item.Name;
    private static Landmark[]? CurrentLandmarks()=>landmarksByAlias.TryGetValue(activeAlias,out var list)?list:null;
    private static void LoadLandmarks()
    {
        landmarksByAlias.Clear();
        try
        {
            var translations=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            string path=Path.Combine(assets,"LandmarkNames.json");
            if(File.Exists(path))using(var doc=JsonDocument.Parse(File.ReadAllText(path)))foreach(var entry in doc.RootElement.EnumerateObject())if(entry.Value.ValueKind==JsonValueKind.String)translations[entry.Name]=entry.Value.GetString()??entry.Name;
            var files=new List<string>();string root=Path.Combine(assets,"Maps");
            if(Directory.Exists(root))files.AddRange(Directory.EnumerateDirectories(root).Select(d=>Path.Combine(d,"map.jsonc")));
            files.Add(Path.Combine(assets,"Upstream","Factory_TarkovDev.jsonc"));
            string scans=Path.Combine(assets,"AtlasMaps");
            if(Directory.Exists(scans))files.AddRange(Directory.EnumerateDirectories(scans).Select(dir=>Path.Combine(dir,"map.jsonc")));
            foreach(string file in files)
            {
                if(!File.Exists(file))continue;
                try
                {
                    using var doc=JsonDocument.Parse(File.ReadAllText(file),new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});var j=doc.RootElement;
                    if(!j.TryGetProperty("Labels",out var labels)||labels.ValueKind!=JsonValueKind.Array)continue;
                    var aliases=j.GetProperty("MapInternalNames").EnumerateArray().Select(a=>a.GetString()??"").ToArray();
                    if(aliases.Length==0)continue;var list=new List<Landmark>();
                    foreach(var l in labels.EnumerateArray())
                    {
                        string name=Str(l,"Text")??"";if(string.IsNullOrWhiteSpace(name)||name.Length>100||!l.TryGetProperty("Position",out var point))continue;
                        var pos=MapPoint(point);if(!IsFinite(pos))continue;
                        int importance=l.TryGetProperty("FontSize",out var font)&&font.TryGetInt32(out int value)?Math.Clamp(value,8,24):14;
                        // Most upstream label heights are placeholders (0). Never assign an
                        // underground/upper floor from those placeholders or a hillside altitude.
                        int floor=0;
                        if(aliases.Contains("Interchange",StringComparer.OrdinalIgnoreCase))floor=pos.y>=34?2:pos.y>=25?1:0;
                        else if(aliases.Contains("Sandbox",StringComparer.OrdinalIgnoreCase)&&pos.y>=28)floor=1;
                        list.Add(new(translations.TryGetValue(name,out var local)?local:name,name,pos,floor,importance));
                    }
                    if(list.Count==0)continue;
                    var sorted=list.OrderByDescending(l=>l.Importance).ToArray();foreach(var alias in aliases)if(!string.IsNullOrWhiteSpace(alias))landmarksByAlias[alias]=sorted;
                    log.LogInfo($"DynamicMaps: landmarks source={Path.GetFileName(Path.GetDirectoryName(file))}; labels={sorted.Length}; reference positions");
                }catch(Exception ex){log.LogWarning("DynamicMaps: landmark source skipped: "+file+": "+ex.Message);}
            }
        }catch(Exception ex){log.LogWarning("DynamicMaps: optional landmarks unavailable: "+ex.Message);}
    }
    private static void ClearLandmarkHud(){landmarkSlots.Clear();miniLandmarkSlots.Clear();miniLandmarkObstacles.Clear();miniActorPositions.Clear();miniDoorPositions.Clear();landmarkWidths.Clear();landmarkButton=null;landmarkButtonText=null;landmarkFault=false;}
    private static void CreateLandmarkHud()
    {
        if(uiFont==null||fullView==null||CurrentLandmarks()==null)return;
        try{landmarkButton=CreateStyleButton("Landmarks toggle",out landmarkButtonText);}catch(Exception e){landmarkFault=true;log.LogWarning("DynamicMaps: landmark button: "+e.Message);}
    }
    private static bool OverLandmarks(Vector2 p)=>landmarkButton!=null&&landmarkButton.gameObject.activeSelf&&Hit(p,landmarkButton.anchoredPosition,landmarkButton.sizeDelta);
    private static void UpdateLandmarkHud(float factor)
    {
        if(landmarkButton==null||landmarkButtonText==null||headingButton==null)return;
        var above=btrStopButton??crossFloorButton??headingButton;
        landmarkButton.sizeDelta=above.sizeDelta;landmarkButton.anchoredPosition=above.anchoredPosition-new Vector2(0,above.sizeDelta.y+6*factor);
        if(cursorReady&&OverLandmarks(MouseCentered())&&Input.GetMouseButtonDown(0))showLandmarks.Value=!showLandmarks.Value;
        landmarkButtonText.fontSize=Math.Max(11,Mathf.RoundToInt(15*factor));
        landmarkButtonText.text=Ui(showLandmarks.Value?"建筑地标：开":"建筑地标：关");landmarkButtonText.color=showLandmarks.Value?new Color(1,.82f,.26f,1):Color.white;
    }
    private static void HideLandmarkSlots(int from=0){for(int i=from;i<landmarkSlots.Count;i++)if(landmarkSlots[i].Text.gameObject.activeSelf)landmarkSlots[i].Text.gameObject.SetActive(false);}
    private static void PlaceLandmarks(int floor,float scale,float factor)
    {
        if(landmarkFault||!showLandmarks.Value||uiFont==null||fullPanel==null||fullMapRect==null||currentMap==null||CurrentLandmarks() is not Landmark[] list){HideLandmarkSlots();return;}
        try
        {
            int used=0;float hw=fullPanel.sizeDelta.x*.5f-4*factor,hh=fullPanel.sizeDelta.y*.5f-4*factor;
            foreach(var l in list)
            {
                if(used>=36||l.Floor!=floor||fullZoom < (l.Importance>=16 ? .8f : l.Importance>=14 ? 1f : l.Importance>=12 ? 1.45f : 1.9f))continue;
                var p=l.Position;if(p.x<currentMap.MinX||p.x>currentMap.MaxX||p.z<currentMap.MinZ||p.z>currentMap.MaxZ)continue;
                Vector2 local=Project(p.x,p.z)*scale,center=local+fullPan;
                if(Math.Abs(center.x)>hw||Math.Abs(center.y)>hh)continue;
                if(used==landmarkSlots.Count)
                {
                    var t=Label("Building landmark",fullMapRect.transform,13,out _);t.supportRichText=false;t.color=new Color(.90f,.87f,.76f,.94f);
                    try{var outline=t.gameObject.AddComponent<Outline>();outline.effectColor=new Color(0,0,0,.92f);outline.effectDistance=new Vector2(1,-1);}catch{}
                    t.gameObject.SetActive(false);landmarkSlots.Add(new(t));
                }
                string displayName=LandmarkDisplayName(l);
                var slot=landmarkSlots[used];int font=Math.Max(11,Mathf.RoundToInt((l.Importance>=16?15:12)*factor));
                if(!landmarkWidths.TryGetValue((displayName,font),out float width)){
                    slot.Text.text=displayName;slot.Text.fontSize=font;slot.Name=displayName;slot.Font=font;
                    width=MeasuredTextWidth(slot.Text,displayName.Length*font);landmarkWidths[(displayName,font)]=width;
                }
                var box=new LabelBox(center.x,center.y,width+6*factor,Math.Max(16*factor,font*1.45f));
                if(!box.Inside(hw,hh)||OverlapsLabelObstacle(box))continue;
                if(slot.Name!=displayName||slot.Font!=font){slot.Text.text=displayName;slot.Text.fontSize=font;slot.Name=displayName;slot.Font=font;}
                var rect=slot.Text.rectTransform;rect.sizeDelta=new(box.W,box.H);rect.anchoredPosition=local;
                if(!slot.Text.gameObject.activeSelf)slot.Text.gameObject.SetActive(true);
                labelObstacles.Add(new(box.X,box.Y,box.W+4*factor,box.H+4*factor));
                used++;
            }
            HideLandmarkSlots(used);
        }catch(Exception ex){HideLandmarkSlots();landmarkFault=true;log.LogWarning("DynamicMaps: optional landmark rendering disabled: "+ex.Message);}
    }
    private static void HideMiniLandmarks(int from=0)
    {for(int i=from;i<miniLandmarkSlots.Count;i++)if(miniLandmarkSlots[i].Text.gameObject.activeSelf)miniLandmarkSlots[i].Text.gameObject.SetActive(false);}
    private static void PlaceMiniLandmarks(int floor,float scale,float rotation,Vector2 player,float factor)
    {
        if(landmarkFault||!showLandmarks.Value||uiFont==null||panel==null||mapRect==null||currentMap==null||CurrentLandmarks() is not Landmark[] list){HideMiniLandmarks();return;}
        try
        {
            int used=0;float half=panel.sizeDelta.x*.5f-4*factor;
            miniLandmarkObstacles.Clear();miniLandmarkObstacles.Add(new(0,0,32*factor,32*factor));
            float angle=rotation*Mathf.Deg2Rad,c=MathF.Cos(angle),sn=MathF.Sin(angle);
            Vector2 ScreenAt(Vector2 local){var d=local-player*scale;return new(d.x*c-d.y*sn,d.x*sn+d.y*c);}
            void Reserve(Vector2 local){var v=ScreenAt(local);if(Math.Abs(v.x)<=half+20*factor&&Math.Abs(v.y)<=half+20*factor)miniLandmarkObstacles.Add(new(v.x,v.y,26*factor,26*factor));}
            foreach(var v in miniActorPositions)Reserve(v);
            foreach(var v in miniDoorPositions)Reserve(v);
            foreach(var l in list)
            {
                if(used>=3||l.Floor!=floor||!InMap(l.Position))continue;
                var local=Project(l.Position.x,l.Position.z)*scale;var center=ScreenAt(local);
                if(Math.Abs(center.x)>half||Math.Abs(center.y)>half)continue;
                int font=Math.Max(9,Mathf.RoundToInt(11*factor));float height=font*1.45f+2*factor;
                if(used==miniLandmarkSlots.Count)
                {
                    var t=Label("Nearby building landmark",mapRect.transform,11,out _);t.supportRichText=false;t.color=new Color(.90f,.87f,.76f,.94f);
                    try{var outline=t.gameObject.AddComponent<Outline>();outline.effectColor=new Color(0,0,0,.95f);outline.effectDistance=new Vector2(1,-1);}catch{}
                    t.gameObject.SetActive(false);miniLandmarkSlots.Add(new(t));
                }
                string displayName=LandmarkDisplayName(l);
                var slot=miniLandmarkSlots[used];
                if(!landmarkWidths.TryGetValue((displayName,font),out float width))
                {slot.Text.text=displayName;slot.Text.fontSize=font;slot.Name=displayName;slot.Font=font;width=MeasuredTextWidth(slot.Text,displayName.Length*font);landmarkWidths[(displayName,font)]=width;}
                if(width>half*1.7f)continue;
                var box=new LabelBox(center.x,center.y,width+4*factor,height);
                if(!box.Inside(half,half)||lastCircle&&new Vector2(Math.Abs(center.x)+box.W*.5f,Math.Abs(center.y)+box.H*.5f).sqrMagnitude>half*half)continue;
                bool overlap=false;foreach(var o in miniLandmarkObstacles)if(o.Overlaps(box)){overlap=true;break;}if(overlap)continue;
                if(slot.Name!=displayName||slot.Font!=font){slot.Text.text=displayName;slot.Text.fontSize=font;slot.Name=displayName;slot.Font=font;}
                var rect=slot.Text.rectTransform;rect.sizeDelta=new(box.W,box.H);rect.anchoredPosition=local;rect.localRotation=Quaternion.Euler(0,0,-rotation);
                if(!slot.Text.gameObject.activeSelf)slot.Text.gameObject.SetActive(true);miniLandmarkObstacles.Add(box);used++;
            }
            HideMiniLandmarks(used);
        }catch(Exception ex){HideMiniLandmarks();log.LogWarning("DynamicMaps: optional minimap landmarks unavailable: "+ex.Message);landmarkFault=true;}
    }

}
