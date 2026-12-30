using UnityEngine;
using UnityEngine.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UObject=UnityEngine.Object;
namespace Suantou.DynamicMaps;
public sealed partial class Plugin
{
    private sealed partial class Bridge
    {
        private static Font? font;
        private static Text Caption(Transform parent,string title,int px,Vector2 pos,Vector2 size)
        {
            if(font==null)font=SharedHudFont();
            var obj=RectObject("Caption",parent);var r=Center(obj);r.anchoredPosition=pos;r.sizeDelta=size;
            var text=obj.AddComponent<Text>();text.font=font;text.fontSize=px;text.raycastTarget=false;
            text.supportRichText=false;text.alignment=TextAnchor.MiddleCenter;text.color=Color.white;
            text.text=title;return text;
        }
        private static void Drop(GameObject? go){if(go!=null){go.SetActive(false);UObject.Destroy(go);}}
        private static bool Has(MapPack p,int? floor)=>floor==null||p.Levels.Any(l=>l.Level==floor);
        private static bool ValidArea(MapPack p,AreaRequest a)
        {
            if(!showQuestAreas.Value||!Owner(a.OwnerId)||!Valid(p,a.CenterWorld)||!Has(p,a.FloorId)||
                a.RingsXZ==null||a.RingsXZ.Count>16||a.RadiusMeters is float r&&(!float.IsFinite(r)||r<=0||r>5000))return false;
            if(a.Tint is Color c&&(!float.IsFinite(c.r)||!float.IsFinite(c.g)||!float.IsFinite(c.b)))return false;
            int n=0;
            foreach(var ring in a.RingsXZ){
                if(ring==null||ring.Count<3||(n+=ring.Count)>256)return false;
                foreach(var v in ring)if(!Valid(p,new(v.x,a.CenterWorld.y,v.y)))return false;
            }
            return true;
        }
        private sealed class Mark
        {
            private GameObject? group;
            private RectTransform? pin;
            private Vector2 at;
            private RawImage? dot;
            private readonly List<(RectTransform Rect,Vector2 Mid,float Length)> lines=new();
            public int Lines=>lines.Count;
            public bool Pulse;
            public void Build(MapPack p,RectTransform parent,Vector3 world,string? label,AreaRequest? area,int? other)
            {
                group=RectObject("ApiOverlay",parent);Center(group).sizeDelta=parent.sizeDelta;
                at=ProjectOn(p,world);
                var tint=area?.Tint??new Color(.27f,1,.48f,1);
                tint=new Color(Math.Clamp(tint.r,0,1),Math.Clamp(tint.g,0,1),Math.Clamp(tint.b,0,1),1);
                Pulse=area?.Pulse==true;
                void Edge(Vector2 a,Vector2 b)
                {
                    var d=b-a;if(d.sqrMagnitude<.000001f)return;
                    Raw("Edge",group.transform,Texture2D.whiteTexture,tint,out var line);
                    line.localRotation=Quaternion.Euler(0,0,Mathf.Atan2(d.y,d.x)*Mathf.Rad2Deg);
                    lines.Add((line,(a+b)*.5f,d.magnitude));
                }
                if(area!=null&&other==null){
                    foreach(var ring in area.RingsXZ){
                        Vector2 V(Vector2 v)=>ProjectOn(p,new(v.x,world.y,v.y));
                        for(int i=0;i<ring.Count;i++)Edge(V(ring[i]),V(ring[(i+1)%ring.Count]));
                    }
                    if(area.RingsXZ.Count==0&&area.RadiusMeters is float r)
                        for(int i=0;i<40;i++)Edge(at+Rotate(new(r,0),9*i),at+Rotate(new(r,0),9*(i+1)));
                }
                dot=Raw("QuestPin",group.transform,Texture2D.whiteTexture,tint,out pin);
                pin.localRotation=Quaternion.Euler(0,0,45);
                Raw("Core",pin,Texture2D.whiteTexture,new Color(.04f,.1f,.08f,1),out var inner);
                inner.sizeDelta=new(6,6);
                string value=(label??"").Trim();if(value.Length>60)value=value[..60];
                value=value.Replace('\n',' ').Replace('\r',' ');
                if(other!=null)value=$"[{p.Levels.First(l=>l.Level==other).Label}] "+value;
                if(area?.IsExact==false)value="≈ "+value;
                if(value.Length>0){
                    Raw("Tag",pin,Texture2D.whiteTexture,new Color(.03f,.055f,.065f,.90f),out var tag);
                    tag.localRotation=Quaternion.Euler(0,0,-45);
                    tag.anchoredPosition=Rotate(new(0,25),-45);
                    tag.sizeDelta=new(Math.Clamp(value.Length*15+16,68,260),32);
                    var txt=Caption(tag,value,15,Vector2.zero,tag.sizeDelta-new Vector2(6,2));
                    txt.resizeTextForBestFit=true;txt.resizeTextMinSize=9;txt.resizeTextMaxSize=15;
                }
            }
            public void Layout(float s)
            {
                if(pin==null)return;
                pin.anchoredPosition=at*s;
                float size=15+(Pulse?3*Mathf.Sin(Time.realtimeSinceStartup*5):0);
                pin.sizeDelta=new(size,size);
                foreach(var l in lines){l.Rect.anchoredPosition=l.Mid*s;l.Rect.sizeDelta=new(l.Length*s+1,2);}
            }
            public void Destroy(){Drop(group);group=null;}
        }

        // Separate ownership from the raid HUD cache. Shared preview textures are reference counted.
        private static readonly Dictionary<string,(Texture2D Image,int Users)> pool=new();
        private static Texture2D Acquire(string name)
        {
            if(pool.TryGetValue(name,out var cached)){pool[name]=(cached.Image,cached.Users+1);return cached.Image;}
            if(pool.Count>=5)throw new InvalidOperationException("Preview texture budget");
            var image=new Texture2D(2,2,TextureFormat.RGBA32,false);
            try{
                if(!ImageConversion.LoadImage(image,new Il2CppStructArray<byte>(File.ReadAllBytes(TexturePath(name))),true))
                    throw new InvalidDataException("Map decode failed");
                image.filterMode=FilterMode.Bilinear;image.wrapMode=TextureWrapMode.Clamp;
                pool[name]=(image,1);return image;
            }catch{UObject.Destroy(image);throw;}
        }
        private static void Release(string? name)
        {
            if(name==null||!pool.TryGetValue(name,out var entry))return;
            if(entry.Users>1)pool[name]=(entry.Image,entry.Users-1);
            else{pool.Remove(name);UObject.Destroy(entry.Image);}
        }
        private sealed class Panel
        {
            public GameObject? Root;
            public RectTransform Canvas=null!,Clip=null!;
            public MapPack Map=null!;
            public string Location="";
            public int Floor;
            public float Scale,Zoom;
            public Vector2 Pan;
            private string? texture;
            private Mark? mark;
            private Text? title;
            public Vector2 CloseAt=>new(size.x*.5f-44,size.y*.5f+28);
            private Vector2 size;
            public void Build(MapPack p,string id,int level,Vector3? v,float zoom,PreviewRequest? preview)
            {
                Map=p;Location=id;Floor=level;Zoom=zoom;
                bool main=preview==null;
                Root=RectObject(main?"Suantou.MapBrowser":"Suantou.Preview",preview?.Parent);
                Center(Root);Root.SetActive(false);
                if(main){
                    var c=Root.AddComponent<UnityEngine.Canvas>();c.renderMode=RenderMode.ScreenSpaceOverlay;c.sortingOrder=31000;
                    Root.AddComponent<GraphicRaycaster>();
                    Raw("Backdrop",Root.transform,Texture2D.whiteTexture,new Color(.012f,.022f,.03f,.98f),out var bg).raycastTarget=true;
                    bg.anchorMin=Vector2.zero;bg.anchorMax=Vector2.one;bg.sizeDelta=Vector2.zero;
                }
                size=main?new(Math.Max(80,Screen.width-60),Math.Max(80,Screen.height-120)):new(preview!.WidthPx,preview.HeightPx);
                var crop=RectObject("Viewport",Root.transform);Clip=Center(crop);Clip.sizeDelta=size;crop.AddComponent<RectMask2D>();
                string key=p.Levels.First(f=>f.Level==level).Texture;
                var img=Acquire(key);texture=key;
                Raw("Map",crop.transform,img,new Color(1,1,1,preview?.GroundOpacity??1),out Canvas);
                if(main){
                    Raw("Close",Root.transform,Texture2D.whiteTexture,new Color(.26f,.12f,.09f,1),out var close);
                    close.sizeDelta=new(88,34);close.anchoredPosition=CloseAt;
                    Caption(close,"X  Esc",18,Vector2.zero,close.sizeDelta);
                    title=Caption(Root.transform,p.Name+"   /   "+p.Levels.First(l=>l.Level==level).Label,20,new(0,size.y/2+28),new(size.x,42));
                    Caption(Root.transform,(InSession?"":"← →  Map    ·    ")+"↑ ↓  Floor    ·    Drag / Scroll    ·    Esc  Close",16,new(0,-size.y/2-27),new(size.x,36));
                }
                Arrange(v,zoom);
                if(!main&&v is {} point){
                    mark=new();int fl=preview!.Area?.FloorId??p.Floor(point);
                    mark.Build(p,Canvas,point,preview.Area?.Label??preview.Label,preview.Area,fl==level?null:fl);
                    mark.Layout(Scale);
                }
                Root.SetActive(true);
            }
            public void Arrange(Vector3? v,float zoom)
            {
                Zoom=zoom;Scale=Math.Min(size.x/Map.Size.x,size.y/Map.Size.y)*zoom;
                Pan=v is {} pt?-ProjectOn(Map,pt)*Scale:Vector2.zero;Apply();
            }
            public void Apply()
            {
                var extent=Map.Size*(Scale*.5f);
                Pan=new(Math.Clamp(Pan.x,-extent.x,extent.x),Math.Clamp(Pan.y,-extent.y,extent.y));
                Canvas.sizeDelta=Map.Size*Scale;Canvas.anchoredPosition=Pan;
            }
            public void Animate(){if(mark?.Pulse==true)mark.Layout(Scale);}
            public void Destroy(){Drop(Root);Root=null;Release(texture);texture=null;}
        }
    }
}
