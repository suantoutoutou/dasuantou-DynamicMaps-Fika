using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private readonly record struct LabelBox(float X,float Y,float W,float H)
    {
        public bool Overlaps(LabelBox b)=>Math.Abs(X-b.X)*2<W+b.W&&Math.Abs(Y-b.Y)*2<H+b.H;
        public bool Contains(Vector2 p)=>Math.Abs(p.x-X)*2<=W&&Math.Abs(p.y-Y)*2<=H;
        public bool Inside(float halfW,float halfH)=>Math.Abs(X)+W*.5f<=halfW&&Math.Abs(Y)+H*.5f<=halfH;
    }
    private readonly record struct LabelCandidate(MarkerSlot Slot,MarkerSample Sample,Vector2 Center,float Icon,float Width,float Height,int Order,int ActualFloor);
    private static readonly List<LabelBox> labelObstacles=new();
    private static readonly List<LabelCandidate> fullLabelCandidates=new();
    private static readonly List<(LabelBox Box,string Tooltip,MarkerSample Sample)> fullLabelHits=new();
    private static void ClearFullLabelLayout(){labelObstacles.Clear();fullLabelCandidates.Clear();fullLabelHits.Clear();}
    private static void ReserveMarkerIcon(Vector2 center,float px,float f)
    {
        if(fullPanel!=null&&Math.Abs(center.x)<=fullPanel.sizeDelta.x*.5f+px&&Math.Abs(center.y)<=fullPanel.sizeDelta.y*.5f+px)
            labelObstacles.Add(new(center.x,center.y,px+3*f,px+3*f));
    }
    private static int LabelPriority(MarkerKind kind)=>kind switch {MarkerKind.Ping=>-1,MarkerKind.Exit=>0,MarkerKind.Quest=>2,MarkerKind.Transit=>1,MarkerKind.Switch=>3,MarkerKind.Btr or MarkerKind.BtrStop or MarkerKind.MinePoint=>4,MarkerKind.Human=>5,MarkerKind.Boss=>6,_=>7};
    private static float MeasuredTextWidth(Text t,float fallback)
    {
        try{float w=t.preferredWidth;if(float.IsFinite(w)&&w>0)return w;}catch{}
        return fallback;
    }
    private static float MeasuredTextHeight(Text t,float width)
    {
        try{float h=t.preferredHeight;if(float.IsFinite(h)&&h>0)return h;}catch{}
        // Conservative fallback only if Unity font measurement fails.
        return t.text.Split('\n').Sum(line=>Math.Max(1,(int)Math.Ceiling(line.Length*t.fontSize/Math.Max(1,width))))*t.fontSize*1.5f;
    }
    private static void QueueFullLabel(MarkerSlot slot,MarkerSample sample,Vector2 center,float px,int order,float factor,int actualFloor)
    {
        var t=slot.Label!;
        // Cache width by slot/name/resolution. Real glyph metrics accommodate Chinese and English.
        int font=Math.Max(11,Mathf.RoundToInt(13*factor));float limit=Math.Max(1,Math.Min(330*factor,fullPanel!.sizeDelta.x*.72f));
        if(slot.MeasuredName!=sample.Name||slot.MeasuredFont!=font||Math.Abs(slot.MeasuredLimit-limit)>.1f)
        {
            t.fontSize=font;t.horizontalOverflow=HorizontalWrapMode.Overflow;t.verticalOverflow=VerticalWrapMode.Overflow;string display=(sample.Kind==MarkerKind.Human?sample.Name:Ui(sample.Name)).Replace('\n',' ').Replace('\r',' ');t.text=display;
            float width=MeasuredTextWidth(t,display.Length*font);
            if(!float.IsFinite(width)||width<=0)width=Math.Min(limit,sample.Name.Length*font);
            if(width>limit)
            {
                int lo=0,hi=display.Length;
                while(lo<hi){int mid=(lo+hi+1)/2;t.text=display[..mid]+"…";if(MeasuredTextWidth(t,(mid+1)*font)<=limit)lo=mid;else hi=mid-1;}
                t.text=display[..lo]+"…";width=Math.Min(limit,MeasuredTextWidth(t,(lo+1)*font));
            }
            slot.MeasuredName=sample.Name;slot.MeasuredFont=font;slot.MeasuredLimit=limit;slot.MeasuredWidth=Math.Clamp(float.IsFinite(width)?width:limit,1,limit)+4*factor;
        }
        t.color=sample.Tint;t.horizontalOverflow=HorizontalWrapMode.Wrap;t.verticalOverflow=VerticalWrapMode.Truncate;
        fullLabelCandidates.Add(new(slot,sample,center,px,slot.MeasuredWidth,Math.Max(17*factor,font*1.45f),order,actualFloor));
    }
    private static void PlaceFullLabels(float f)
    {
        if(fullPanel==null)return;
        // Icons stay at their true map positions; only labels move. Respect lock icons,
        // local player arrow and fixed buttons. Draw higher-value labels first.
        foreach(var door in fullDoors)if(door.Icon.gameObject.activeSelf){var center=fullPan+door.Icon.anchoredPosition;ReserveMarkerIcon(center,door.Icon.sizeDelta.x,f);ReserveFloorBadge(center,door.Icon.sizeDelta.x,f,door.Badge);}
        if(fullArrowRect!=null&&fullArrowRect.gameObject.activeSelf){var center=fullPan+fullArrowRect.anchoredPosition;ReserveMarkerIcon(center,fullArrowRect.sizeDelta.x,f);ReserveFloorBadge(center,fullArrowRect.sizeDelta.x,f,fullSelfBadge);}
        foreach(var control in new[]{controls,headingButton,resetMapButton,centerMapButton,atlasStyleButton,atlasMiniStyleButton,crossFloorButton,btrStopButton,landmarkButton,gridButton,legendPanel})
            if(control!=null&&control.gameObject.activeSelf)labelObstacles.Add(new(control.anchoredPosition.x,control.anchoredPosition.y,control.sizeDelta.x+4*f,control.sizeDelta.y+4*f));
        ReservePingDistanceLabel(f);
        float halfW=Math.Max(0,fullPanel.sizeDelta.x*.5f-4*f),halfH=Math.Max(0,fullPanel.sizeDelta.y*.5f-4*f);
        fullLabelCandidates.Sort((a,b)=>{int p=LabelPriority(a.Sample.Kind).CompareTo(LabelPriority(b.Sample.Kind));return p!=0?p:a.Order.CompareTo(b.Order);});
        foreach(var c in fullLabelCandidates)
        {
            var t=c.Slot.Label!;bool placed=false;float dx=c.Icon*.5f+c.Width*.5f+4*f,dy=c.Icon*.5f+c.Height*.5f+4*f;
            // Nearest unobstructed placement, no clamping that can pile labels up at edges.
            for(int i=0;i<8;i++)
            {
                Vector2 offset=i switch {0=>new(0,-dy),1=>new(0,dy),2=>new(dx,0),3=>new(-dx,0),4=>new(dx,-dy),5=>new(-dx,-dy),6=>new(dx,dy),_=>new(-dx,dy)};
                var p=c.Center+offset;var b=new LabelBox(p.x,p.y,c.Width,c.Height);
                if(!b.Inside(halfW,halfH)||OverlapsLabelObstacle(b))continue;
                t.rectTransform.sizeDelta=new(c.Width,c.Height);t.rectTransform.anchoredPosition=offset;t.rectTransform.localRotation=Quaternion.identity;
                labelObstacles.Add(new(b.X,b.Y,b.W+3*f,b.H+3*f));
                fullLabelHits.Add((b,MarkerTooltip(c.Sample,c.ActualFloor),c.Sample));placed=true;break;
            }
            if(t.gameObject.activeSelf!=placed)t.gameObject.SetActive(placed);
        }
    }
    private static bool OverlapsLabelObstacle(LabelBox box){foreach(var o in labelObstacles)if(o.Overlaps(box))return true;return false;}
    private static string? FullLabelHover(Vector2 mouse)
    {
        foreach(var hit in fullLabelHits)if(hit.Box.Contains(mouse)&&SampleVisible(hit.Sample))return hit.Tooltip;
        return null;
    }
}
