using BepInEx.Configuration;
using EFT.InputSystem;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;
using UObject = UnityEngine.Object;

namespace Suantou.DynamicMaps;

// Registered as a native input node by SPT 5's Il2CppInterop AddComponent.
// Only attached while inspecting the map. No gameplay method patches.
public sealed class MapInputNode : InputNode
{
    public MapInputNode(IntPtr pointer) : base(pointer) { }
    internal static bool SawCursor, SawAxes;
    internal bool Capturing;
    public override ETranslateResult TranslateCommand(ECommand command) => Capturing ? GetDefaultBlockResult(command) : ETranslateResult.Ignore;
    public override void TranslateAxes(ref Il2CppStructArray<float> axes) { if(Capturing) { SawAxes=true; axes=null!; } }
    public override ECursorResult ShouldLockCursor() { if(!Capturing) return default; SawCursor=true; return ECursorResult.ShowCursor; }
}

public sealed partial class Plugin
{
    private static ConfigEntry<bool> interactive = null!, showReviewedCalibrationStatus = null!;
    // User/Tom completed navigation checks on these supplied packs. Keep reference
    // metadata, projection/hash validation and the warning for other/custom packs.
    private static readonly HashSet<string> reviewedAtlasIds=new(StringComparer.OrdinalIgnoreCase)
    {
        "customs_Atlas","factory_Atlas","ground_zero_Atlas","icebreaker_Atlas","interchange_Atlas",
        "lighthouse_Atlas","reserve_Atlas","shoreline_Atlas","streets_Atlas","terminal_Atlas",
        "the_lab_Atlas","the_labyrinth_Atlas","woods_Atlas","tutorial_Atlas"
    };
    private static InputTree? inputTree;
    private static MapInputNode? inputNode;
    private static bool cursorReady, suppressUntilRelease, cancelFullUntilRelease, dragFloor, followFullFloor=true, interactionFault;
    private static int selectedFullFloor;
    private static float inputStarted;
    private static CursorLockMode oldLock;
    private static bool oldVisible, cursorChanged;
    private static RectTransform? controls, track, knob, tooltipRect, tooltipTextRect, autoRect;
    private static readonly List<Text> ticks=new();
    private static Text? floorText, referenceText, selectedFloorText, tooltipText, autoText;
    private static Font? uiFont;
    private static GameObject? tooltipView;
    private static string lastTooltipContent="";
    private static readonly List<(Vector2 Center,string Text,float Distance)> tooltipCandidates=new();
    private static int lastTooltipScreenW, lastTooltipScreenH;
    private static void InitInteractionConfig(ConfigFile cfg)
    {
        interactive=cfg.Bind("FullMap","InteractiveCursor",true,"Hold M to show the cursor using the EFT input tree. False keeps the passive full map.");
        showReviewedCalibrationStatus=cfg.Bind("FullMap","ShowReviewedCalibrationStatus",false,"Show the reference calibration notice even on the 14 user-tested supplied Atlas packs. Unreviewed reference packs always retain their notice. Does not change validation or metadata.");
    }
    private static void BeginInteraction()
    {
        if (inputNode!=null || cursorReady || suppressUntilRelease || interactionFault || !interactive.Value) return;
        // Inventory, pause and other menus own their cursor; do not take it from them.
        if (Cursor.visible && Cursor.lockState!=CursorLockMode.Locked) { suppressUntilRelease=true; cancelFullUntilRelease=true; return; }
        try
        {
            if(spectatorView)
            {
                // Fika raw input is suppressed by the managed hook; EFT may still own
                // the cursor via its native input tree. Attach the same native cursor node
                // if present, and use the owned cursor fallback even if callbacks are absent.
                if(!spectatorHookInstalled) throw new InvalidOperationException("Spectator input hook unavailable");
                oldLock=Cursor.lockState; oldVisible=Cursor.visible; cursorChanged=true;
                try {
                    var input=GameObject.Find("___Input");var treeForSpectator=input==null?null:input.GetComponent<InputTree>();
                    if(treeForSpectator!=null){MapInputNode.SawCursor=MapInputNode.SawAxes=false;inputNode=root!.AddComponent<MapInputNode>();inputTree=treeForSpectator;inputNode.Capturing=true;treeForSpectator.Add(inputNode);}
                }catch(Exception ex){
                    try{if(inputNode!=null){inputNode.Capturing=false;if(inputTree!=null)inputTree.Remove(inputNode);inputNode.enabled=false;UObject.Destroy(inputNode);}}catch{}
                    inputNode=null;inputTree=null;log.LogWarning("DynamicMaps: spectator native input node unavailable; owned cursor fallback: "+ex.Message);
                }
                cursorReady=true;ReassertSpectatorCursor();
                log.LogInfo("DynamicMaps: spectator map cursor ready; native node="+(inputNode!=null));
                return;
            }
            var go=GameObject.Find("___Input");
            var tree=go==null?null:go.GetComponent<InputTree>();
            if (tree==null) throw new InvalidOperationException("EFT ___Input/InputTree not found");
            oldLock=Cursor.lockState; oldVisible=Cursor.visible;
            MapInputNode.SawCursor=MapInputNode.SawAxes=false;
            inputNode=root!.AddComponent<MapInputNode>(); inputTree=tree;
            inputNode.Capturing=true; cursorChanged=true;
            tree.Add(inputNode);
            inputStarted=Time.realtimeSinceStartup;
            log.LogInfo("DynamicMaps: full map input node attached; waiting for native cursor/axes callbacks");
        }
        catch(Exception e) { EndInteraction(); interactionFault=true; log.LogWarning("DynamicMaps: interactive cursor unavailable; passive map retained: "+e.Message); }
    }
    private static void EndInteraction(bool restoreCursor=true)
    {
        ResetSpectatorSelection(); ResetCorpseSelection();
        bool wasActive=inputNode!=null || cursorReady;
        try { if(inputNode!=null) inputNode.Capturing=false; if (inputTree!=null && inputNode!=null) inputTree.Remove(inputNode); }
        catch(Exception e) { log.LogWarning("DynamicMaps: input tree removal: "+e.Message); }
        finally
        {
            if (inputNode!=null) { inputNode.enabled=false; UObject.Destroy(inputNode); }
            inputNode=null; inputTree=null; cursorReady=false; dragFloor=false; draggingMap=false;
            if (cursorChanged)
            {
                // If focus has left the game, let native input tree reassert cursor on return.
                if (restoreCursor && (Application.isFocused || spectatorView)) { Cursor.lockState=oldLock; Cursor.visible=oldVisible; }
                cursorChanged=false;
            }
            if (tooltipView!=null && tooltipView.activeSelf) tooltipView.SetActive(false);
            if (controls!=null && controls.gameObject.activeSelf) controls.gameObject.SetActive(false);
            if(wasActive) log.LogInfo("DynamicMaps: full map input released");
        }
    }
    private static void ClearInteractionHud()
    {
        lastTooltipContent="";lastTooltipScreenW=lastTooltipScreenH=0;
        controls=track=knob=tooltipRect=tooltipTextRect=autoRect=null;
        floorText=referenceText=selectedFloorText=tooltipText=autoText=null; tooltipView=null; ticks.Clear();
        uiFont=null; // SharedHudFont survives map changes.
        interactionFault=false; suppressUntilRelease=false; cancelFullUntilRelease=false; followFullFloor=true;
    }
    private static Text Label(string name,Transform parent,int fontSize,out RectTransform r)
    {
        var go=RectObject(name,parent); r=Center(go);
        var t=go.AddComponent<Text>(); t.font=uiFont; t.fontSize=fontSize;
        t.color=Color.white; t.alignment=TextAnchor.MiddleCenter; t.raycastTarget=false;
        if(uiEnglish)t.supportRichText=false;
        t.horizontalOverflow=HorizontalWrapMode.Overflow; t.verticalOverflow=VerticalWrapMode.Overflow;
        return t;
    }
    private static void CreateInteractionHud(int stage)
    {
        try
        {
            if(uiFont==null) throw new InvalidOperationException("Map UI font unavailable");
            if(interactionFault)return;
            if(stage==0)
            {
                var cg=RectObject("Floor controls",fullView!.transform.parent); controls=Center(cg);
                cg.SetActive(false);
                // Separate sibling canvas objects: full map's RectMask2D must not clip controls or tooltip.
                Raw("Control background",cg.transform,Texture2D.whiteTexture,new Color(.08f,.11f,.13f,.95f),out var bg);
                bg.anchorMin=Vector2.zero; bg.anchorMax=Vector2.one; bg.offsetMin=bg.offsetMax=Vector2.zero;
                Raw("Floor track",cg.transform,Texture2D.whiteTexture,new Color(.40f,.47f,.50f,1),out var tr); track=tr;
                Raw("Floor thumb",cg.transform,Texture2D.whiteTexture,new Color(1,.82f,.26f,1),out var k); knob=k;
                return;
            }
            if(stage==1)
            {
                var cg=controls!.gameObject;
                floorText=Label("Floor label",cg.transform,20,out _);
                referenceText=Label("Reference status",cg.transform,15,out _);
                selectedFloorText=Label("Selected floor name",cg.transform,15,out _);
                for(int i=0;i<currentMap!.Levels.Length;i++) ticks.Add(Label("Floor tick "+i,cg.transform,15,out _));
                autoText=Label("Auto floor",cg.transform,17,out var ar); autoRect=ar;
                return;
            }
            var tg=RectObject("Key tooltip",fullView!.transform.parent); tooltipView=tg; tooltipRect=Center(tg);
            Raw("Tooltip background",tg.transform,Texture2D.whiteTexture,new Color(.045f,.06f,.08f,.98f),out var tb);
            tb.anchorMin=Vector2.zero; tb.anchorMax=Vector2.one; tb.offsetMin=tb.offsetMax=Vector2.zero;
            tooltipText=Label("Key name",tg.transform,19,out var tx); tooltipTextRect=tx;
            tooltipText.alignment=TextAnchor.MiddleLeft;
            tg.SetActive(false);
        }
        catch(Exception ex) { interactionFault=true; if(controls!=null) controls.gameObject.SetActive(false); if(tooltipView!=null) tooltipView.SetActive(false); log.LogWarning("DynamicMaps: full-map controls unavailable: "+ex.Message); }
    }
    private static Vector2 MouseCentered() => new(Input.mousePosition.x-Screen.width*.5f,Input.mousePosition.y-Screen.height*.5f);
    private static bool Hit(Vector2 p, Vector2 center,Vector2 size) => Math.Abs(p.x-center.x)<=size.x*.5f && Math.Abs(p.y-center.y)<=size.y*.5f;
    private static void UpdateFullInteraction(float scale,int actualFloor)
    {
        if (controls==null || interactionFault) return;
        if (!controls.gameObject.activeSelf) controls.gameObject.SetActive(true);
        if (!interactive.Value) { EndInteraction(); controls.gameObject.SetActive(true); } else BeginInteraction();
        if (inputNode!=null && !cursorReady)
        {
            if(MapInputNode.SawCursor && MapInputNode.SawAxes)
            {
                cursorReady=true; cursorChanged=true; Cursor.lockState=CursorLockMode.None; Cursor.visible=true;
                log.LogInfo("DynamicMaps: full map cursor ready (native callbacks verified)");
            }
            else if(Time.realtimeSinceStartup-inputStarted>1.5f)
            {
                EndInteraction(); suppressUntilRelease=true;
                log.LogWarning("DynamicMaps: native input node callback timeout; passive map retained");
            }
        }
        if(cursorReady && (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Tab))) { EndInteraction(); suppressUntilRelease=true; cancelFullUntilRelease=true; return; }
        if(spectatorView&&cursorReady)ReassertSpectatorCursor();
        HandleAltFloorWheel();
        float f=Math.Max(.25f,Screen.height/1080f);
        int count=currentMap!.Levels.Length;
        bool dense=count>8;
        bool preview=currentMap.ReferencePreview&&(!reviewedAtlasIds.Contains(currentMap.Id)||showReviewedCalibrationStatus.Value);
        var layout=FloorPanelLayout.Calculate(count,preview,f,fullPanel!.sizeDelta.x,fullPanel.sizeDelta.y);
        float w=layout.Width,h=layout.Height,u=layout.Unit;
        controls.sizeDelta=new Vector2(w,h);
        controls.anchoredPosition=new Vector2(fullPanel.sizeDelta.x*.5f-w*.5f-10*u,-fullPanel.sizeDelta.y*.5f+h*.5f+10*u);
        // Each row has an independent reserved rectangle. Text never overflows
        // into the first/last floor tick, even with a reference status line.
        var white=Color.white;var yellow=new Color(1,.82f,.26f,1);
        referenceText!.gameObject.SetActive(preview);
        if(preview)SetFloorControlText(referenceText!,w-2*layout.Pad,layout.StatusHeight,0,layout.StatusY,u,14,
            "参考图 · 待校准",yellow);
        selectedFloorText!.gameObject.SetActive(dense);
        track!.gameObject.SetActive(count>1);knob!.gameObject.SetActive(count>1);
        track.sizeDelta=new Vector2(5*u,layout.Travel);
        track.anchoredPosition=new Vector2(layout.TrackX,layout.TrackY);
        autoRect!.sizeDelta=new Vector2(w-2*layout.Pad,layout.FooterHeight);
        autoRect.anchoredPosition=new Vector2(0,layout.FooterY);
        if(cursorReady)
        {
            var mouse=MouseCentered()-controls.anchoredPosition;
            if(Input.GetMouseButtonDown(0))
            {
                if(Hit(mouse,autoRect.anchoredPosition,autoRect.sizeDelta)) { followFullFloor=true; selectedFullFloor=actualFloor; dragFloor=false; }
                else if(count>1 && Hit(mouse,track.anchoredPosition,new Vector2(48*u,layout.Travel+12*u))) dragFloor=true;
            }
            if(!Input.GetMouseButton(0)) dragFloor=false;
            if(dragFloor&&count>1)
            {
                followFullFloor=false;
                float t=Math.Clamp((mouse.y-layout.TrackBottom)/Math.Max(.001f,layout.Travel),0f,1f);
                selectedFullFloor=currentMap.Levels[Mathf.RoundToInt(t*(count-1))].Level;
            }
        }
        // Refresh the title after input so manual/automatic state is immediate.
        SetFloorControlText(floorText!,w-2*layout.Pad,layout.TitleHeight,0,layout.TitleY,u,16,
            currentMap.Name+(followFullFloor?" · 自动":" · 手动"),white);
        int selectedIndex=FloorIndex(selectedFullFloor);
        if(dense)SetFloorControlText(selectedFloorText!,w-2*layout.Pad,layout.SelectedHeight,0,layout.SelectedY,u,15,FloorLabel(selectedFullFloor),yellow);
        knob!.sizeDelta=new Vector2(21*u,13*u);
        knob.anchoredPosition=new Vector2(layout.TrackX,layout.TickY(selectedIndex,count));
        int stride=layout.TickStride(count);
        for(int i=0;i<ticks.Count;i++)
        {
            var tick=ticks[i];bool selected=i==selectedIndex;
            bool visible=stride==1||selected||(i%stride==0&&Math.Abs(i-selectedIndex)>=stride);
            tick.gameObject.SetActive(visible);
            if(!visible)continue;
            SetFloorControlText(tick,layout.TickWidth,layout.TickHeight,layout.TickX,layout.TickY(i,count),u,15,
                dense?CompactFloorTick(currentMap.Levels[i].Level):currentMap.Levels[i].Label,selected?yellow:white);
        }
        SetFloorControlText(autoText!,w-2*layout.Pad,layout.FooterHeight,0,layout.FooterY,u,15,
            cursorReady?"点击恢复自动":"↑ ↓ 切换楼层",white);
    }
    private static string CompactFloorTick(int level)
    {
        // Satellite levels use relative storey indices; keep B1/1F/2F rather than raw -1/0/1.
        if(currentMap!.Id is "lighthouse_Atlas" or "streets_Atlas")return level<0?$"B{-level}":$"{level+1}F";
        return level.ToString();
    }
    private static void SetFloorControlText(Text t,float w,float h,float x,float y,float unit,int nominal,string value,Color color)
    {
        t.rectTransform.sizeDelta=new Vector2(w,h);t.rectTransform.anchoredPosition=new Vector2(x,y);
        int min=Math.Max(6,Mathf.RoundToInt(9*unit)),max=Math.Max(min,Mathf.RoundToInt(nominal*unit));
        t.fontSize=max;t.resizeTextMinSize=min;t.resizeTextMaxSize=max;t.resizeTextForBestFit=true;
        t.horizontalOverflow=HorizontalWrapMode.Wrap;t.verticalOverflow=VerticalWrapMode.Truncate;
        t.color=color;t.text=Ui(value);
    }
    private static void UpdateFullTooltip(float scale,int floor,int actualFloor)
    {
        if(tooltipView==null)return;
        if(!cursorReady||dragFloor||draggingMap||headingClickUsed||tooltipRect==null||tooltipTextRect==null||tooltipText==null||fullPanel==null){tooltipView.SetActive(false);return;}
        var mouse=MouseCentered();float f=Math.Max(.25f,Screen.height/1080f);
        if(!Hit(mouse,Vector2.zero,fullPanel.sizeDelta)||OverFullControls(mouse)){selectedCorpseId=null;tooltipView.SetActive(false);return;}
        if(selectedCorpseId.HasValue&&CorpseAtMapMouse(mouse,scale,floor,f)!=selectedCorpseId)selectedCorpseId=null;
        // Keep all coincident targets inspectable. A shifted text label is also a valid hover target.
        var candidates=tooltipCandidates; candidates.Clear();
        float reach=22f*f;
        Vector2 viewportSize=fullPanel.sizeDelta;
        bool Near(Vector3 p,out Vector2 center,out float distance)
        {
            center=fullPan+Project(p.x,p.z)*scale;distance=(center-mouse).sqrMagnitude;
            return distance<=reach*reach&&Hit(center,Vector2.zero,viewportSize);
        }
        if(showDoors.Value)foreach(var door in currentMap!.Doors)
        {
            if(!Near(door.Position,out var center,out float distance))continue;
            int targetFloor=door.FloorOverride??FloorAt(door.Position);
            if(ShowMarkerFloor(targetFloor,floor))candidates.Add((center,FloorContext(door.Name+"\n所需钥匙："+(uiEnglish?ItemLabel(door.KeyId,string.IsNullOrWhiteSpace(door.KeyEnglish)?door.KeyChinese:door.KeyEnglish):door.KeyChinese+"\n"+door.KeyEnglish),targetFloor,actualFloor),distance));
        }
        foreach(var sample in fullHoveredSamples)
        {
            if(!SampleVisible(sample)||!Near(sample.Position,out var center,out float distance))continue;
            if(ShowMarkerFloor(sample.FloorOverride??FloorAt(sample.Position),floor))candidates.Add((center,MarkerTooltip(sample,actualFloor),distance));
        }
        string? text=selectedCorpseId.HasValue&&TryVisibleCorpse(selectedCorpseId.Value,out var selected)?MarkerTooltip(selected,actualFloor):FullLabelHover(mouse);
        if(string.IsNullOrWhiteSpace(text)&&candidates.Count>0)
        {
            var nearest=candidates.OrderBy(x=>x.Distance).First();
            var nearby=candidates.Where(x=>(x.Center-nearest.Center).sqrMagnitude<=144f*f*f).OrderBy(x=>x.Distance).Select(x=>PlainUiText(x.Text)).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
            text=string.Join("\n────────\n",nearby.Take(5));
            if(nearby.Length>5)text+="\n另有 "+(nearby.Length-5)+" 个标记，请放大地图查看";
        }
        // Use the existing mouse-follow popup: preserve marker/corpse details and avoid competing tooltips.
        if(showFullGrid.Value&&!string.IsNullOrEmpty(gridHoverCode))
            text=string.IsNullOrWhiteSpace(text)?gridHoverCode:gridHoverCode+"\n────────\n"+text;
        if(string.IsNullOrWhiteSpace(text)){tooltipView.SetActive(false);return;}
        text=Ui(PlainUiText(text));
        if(text.Length>1000)text=text[..1000]+"…";
        if(!tooltipView.activeSelf)tooltipView.SetActive(true);
        // Unity's actual font metrics, not estimated character counts. Reflow only
        // when content or resolution changes; mouse-follow positioning stays cheap.
        if(lastTooltipContent!=text||lastTooltipScreenW!=Screen.width||lastTooltipScreenH!=Screen.height)
        {
            lastTooltipContent=text;lastTooltipScreenW=Screen.width;lastTooltipScreenH=Screen.height;
            FitTooltip(text,f);
        }
        float w=tooltipRect.sizeDelta.x,h=tooltipRect.sizeDelta.y,gap=12*f;
        float sx=Screen.width*.5f,sy=Screen.height*.5f,margin=4*f;
        float x=mouse.x+gap+w*.5f,y=mouse.y-gap-h*.5f;
        if(x+w*.5f>sx-margin)x=mouse.x-gap-w*.5f;
        if(y-h*.5f< -sy+margin)y=mouse.y+gap+h*.5f;
        float limX=Math.Max(0,sx-w*.5f-margin),limY=Math.Max(0,sy-h*.5f-margin);
        tooltipRect.anchoredPosition=new Vector2(Math.Clamp(x,-limX,limX),Math.Clamp(y,-limY,limY));
    }
    private static void FitTooltip(string text,float f)
    {
        var t=tooltipText!;var tr=tooltipTextRect!;var box=tooltipRect!;
        float paddingX=12*f,paddingY=9*f;
        float maxW=Math.Max(1,Math.Min(520*f,Screen.width*.82f)),maxH=Math.Max(1,Screen.height*.82f);
        t.supportRichText=false;t.alignment=TextAnchor.MiddleLeft;t.text=text;
        int maxFont=Math.Max(11,Mathf.RoundToInt(16*f)),minFont=Math.Min(maxFont,Math.Max(10,Mathf.RoundToInt(11*f)));
        float w=0,h=0;
        for(int font=maxFont;font>=minFont;font--)
        {
            t.fontSize=font;t.horizontalOverflow=HorizontalWrapMode.Overflow;t.verticalOverflow=VerticalWrapMode.Overflow;
            float preferred=MeasuredTextWidth(t,maxW-2*paddingX);
            if(!float.IsFinite(preferred)||preferred<=0)preferred=maxW-2*paddingX;
            w=Math.Clamp(preferred+2*paddingX+2f,Math.Min(92*f,maxW),maxW);
            tr.sizeDelta=new Vector2(Math.Max(1,w-2*paddingX),maxH);
            t.horizontalOverflow=HorizontalWrapMode.Wrap;
            float height=MeasuredTextHeight(t,tr.sizeDelta.x);
            if(!float.IsFinite(height)||height<=0)height=Math.Max(font*1.3f,text.Split('\n').Length*font*1.4f);
            h=Math.Max(font*1.4f+2*paddingY,height+2*paddingY+2f);
            if(h<=maxH)break;
        }
        if(h>maxH)
        {
            // Very large clusters: explicitly mark clipped text. Preserve normal tooltips in full.
            int lo=0,hi=text.Length;
            while(lo<hi){int mid=(lo+hi+1)/2;t.text=text[..mid]+"…";if(MeasuredTextHeight(t,tr.sizeDelta.x)+2*paddingY+2f<=maxH)lo=mid;else hi=mid-1;}
            t.text=text[..lo]+"…";h=Math.Min(maxH,MeasuredTextHeight(t,tr.sizeDelta.x)+2*paddingY+2f);
        }
        h=Math.Clamp(h,1,maxH);
        box.sizeDelta=new Vector2(w,h);tr.sizeDelta=new Vector2(Math.Max(1,w-2*paddingX),Math.Max(1,h-2*paddingY));
        t.horizontalOverflow=HorizontalWrapMode.Wrap;t.verticalOverflow=VerticalWrapMode.Truncate;
    }
}
