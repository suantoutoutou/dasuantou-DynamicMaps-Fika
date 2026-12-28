namespace Suantou.DynamicMaps;

// Layout math deliberately independent of Unity so the reserved rows can be
// regression-tested without entering a raid. All dimensions are screen pixels.
internal readonly record struct FloorPanelLayout(
    float Width,float Height,float Unit,float Pad,float TitleHeight,float TitleY,
    float StatusHeight,float StatusY,float SelectedHeight,float SelectedY,
    float FooterHeight,float FooterY,float TrackX,float TrackBottom,float TrackTop,
    float TickHeight,float TickX,float TickWidth)
{
    internal float Travel=>Math.Max(0,TrackTop-TrackBottom);
    internal float TrackY=>(TrackTop+TrackBottom)*.5f;
    internal float TickY(int index,int count)=>count<=1?TrackY:TrackBottom+Travel*index/(count-1);
    internal int TickStride(int count)=>count<=1?1:Math.Max(1,(int)Math.Ceiling((count-1)*(TickHeight+2*Unit)/Math.Max(.001f,Travel)));
    internal static FloorPanelLayout Calculate(int count,bool preview,float factor,float panelWidth,float panelHeight)
    {
        float w=Math.Min(232*factor,panelWidth*.42f),maxH=panelHeight*.60f;
        // Shrink the entire layout on unusually narrow/short legacy viewports.
        float u=Math.Min(factor,Math.Min(w/170f,maxH/180f));
        float pad=8*u,gap=5*u,titleH=24*u,statusH=preview?20*u:0,
              selectedH=count>8?24*u:0,footerH=30*u,tickH=24*u;
        float reserved=2*pad+2*gap+titleH+statusH+selectedH+footerH+tickH;
        float h=Math.Min(maxH,Math.Max(180*u,reserved+Math.Max(0,count-1)*32*u));
        float top=h*.5f-pad;
        float titleY=top-titleH*.5f;top-=titleH;
        float statusY=top-statusH*.5f;top-=statusH;
        float selectedY=top-selectedH*.5f;top-=selectedH;
        float footerY=-h*.5f+pad+footerH*.5f;
        float bottom=footerY+footerH*.5f+gap+tickH*.5f;
        float trackTop=top-gap-tickH*.5f;
        float trackX=-w*.33f;
        float labelLeft=trackX+16*u,labelRight=w*.5f-pad;
        return new(w,h,u,pad,titleH,titleY,statusH,statusY,selectedH,selectedY,
            footerH,footerY,trackX,bottom,trackTop,tickH,(labelLeft+labelRight)*.5f,labelRight-labelLeft);
    }
}
