using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private sealed record LegendItem(string Label,string Texture,Color Tint,bool Actor=false,string Filter="");
    private sealed record LegendSlot(LegendItem Item,RawImage Icon,RectTransform IconRect,Text Text)
    { public bool? LastOn,LastLocked; }
    private sealed record LegendAction(LegendPreset Preset,RectTransform Rect,Text Caption);
    private static readonly List<LegendAction> legendActions=new();
    private static RectTransform? legendRuleRect;
    private static Text? legendRuleText;
    private static ConfigEntry<bool> showLegend=null!;
    private static RectTransform? legendPanel,legendHeaderRect;
    private static Text? legendHeaderText;
    private static readonly List<LegendSlot> legendSlots=new();
    private static bool legendFault,legendLastExpanded,legendLastHeading,legendHasLayout;
    private static Vector2 legendLastViewport;
    private static float legendLastFactor;
    private static void InitLegendConfig(ConfigFile cfg)=>showLegend=cfg.Bind("FullMap","ShowLegend",true,"Expanded full-map legend at lower left. Click header to collapse/expand.");
    private static LegendItem[] LegendItems()=>[
        new("自己","arrow",Color.white),new("队友","arrow",HumanTint,Filter:"human"),
        new("BEAR","arrow",BearTint,true,"bear"),new("USEC","arrow",UsecTint,true,"usec"),
        new("Scav","arrow",ScavTint,true,"scav"),new("Raider","arrow",RaiderTint,true,"raider"),
        new("俄军 VSRF","arrow",RussianTint,true,"russian"),new("平民","arrow",CivilianTint,true,"civilian"),
        new("Rogue","arrow",RogueTint,true,"rogue"),new("黑色部门","arrow",BlackDivisionTint,true,"blackdivision"),
        new("Boss","arrow",BossTint,true,"boss"),new("Boss 随从","arrow",FollowerTint,true,"follower"),
        new("感染者","arrow",InfectedTint,true,"infected"),new("其他 AI","arrow",OtherTint,true,"other"),
        new("未知阵营 PMC","arrow",PmcTint,true,"pmc"),new("圣诞老人","dot",SantaTint,Filter:"santa"),
        new("尸体","dead",CorpseTint,Filter:"corpse"),new("钥匙门与保险箱","lock",Color.white,Filter:"doors"),
        new("任务目标","quest",QuestTint,Filter:"quest"),new("交互开关","switch",SwitchTint,Filter:"switch"),
        new("可用撤离","exit",new Color(.35f,.90f,.55f,1f),Filter:"exitavailable"),new("条件撤离","exit",new Color(1f,.78f,.28f,1f),Filter:"exitconditional"),
        new("未开放撤离","exit",new Color(.52f,.55f,.58f,1f),Filter:"exitclosed"),new("转移点","transit",TransitTint,Filter:"transit"),
        new("BTR 车辆","btr",BtrTint,Filter:"btr"),new("BTR 站点","btrstop",BtrStopTint,Filter:"btrstop"),
        new("手动标点","pin",MapPingColor,Filter:"ping"),new("单个地雷（参考）","minepoint",MinePointTint,Filter:"hazards"),
        new("迷宫陷阱","trap",LabyrinthTrapTint,Filter:"trap"),
        new("雷区（参考）","solid",new Color(.93f,.18f,.18f,1),Filter:"hazards"),new("狙击区（参考）","solid",new Color(1f,.63f,.20f,1),Filter:"hazards"),
        new("边界参考线","solid",new Color(1f,.91f,.55f,1),Filter:"hazards"),new("围栏参考线","solid",new Color(.75f,.81f,.86f,1),Filter:"hazards"),
        new("阔剑点位（红叉）","solid",new Color(1f,.32f,.22f,1),Filter:"hazards"),new("异层 ↑↓ + 层号","none",Color.white,Filter:"crossfloor"),
        new("建筑地标","none",Color.white,Filter:"landmark"),new("钥匙刷新（参考）","keyspawn",KeySpawnTint,Filter:"keyspawn"),
        new("特殊物品（参考）","specialspawn",SpecialSpawnTint,Filter:"specialspawn"),new("地图彩蛋","easteregg",EasterEggTint,Filter:"easteregg"),
        new("物资埋藏桶","buriedbarrel",BuriedBarrelTint,Filter:"buriedbarrel"),new("物资埋藏箱","buriedcrate",BuriedCrateTint,Filter:"buriedcrate"),
        new("已发现空投","airdrop",AirdropTint,Filter:"airdrop")
    ];
    private static void ClearLegendHud(){legendPanel=legendHeaderRect=legendRuleRect=null;legendHeaderText=legendRuleText=null;legendSlots.Clear();legendActions.Clear();legendFault=false;legendHasLayout=false;}
    private static RectTransform CreateLegendAction(Transform parent,string title,out Text text)
    {
        var obj=RectObject("Legend action",parent);var rect=Center(obj);
        Raw("Action background",obj.transform,Texture2D.whiteTexture,new Color(.12f,.17f,.20f,.95f),out var bg);
        bg.anchorMin=Vector2.zero;bg.anchorMax=Vector2.one;bg.offsetMin=bg.offsetMax=Vector2.zero;
        text=Label("Action caption",obj.transform,12,out var caption);caption.anchorMin=Vector2.zero;caption.anchorMax=Vector2.one;caption.offsetMin=caption.offsetMax=Vector2.zero;text.supportRichText=false;text.text=Ui(title);
        return rect;
    }
    private static IEnumerable<PerfPart> CreateLegendHud()
    {
        if(uiFont==null||fullView==null||legendFault)yield break;
        GameObject? go=null;
        using var work=Rows().GetEnumerator();
        while(true)
        {
            bool more;
            try { more=work.MoveNext(); }
            catch(Exception ex)
            {
                if(go!=null)UnityEngine.Object.Destroy(go);ClearLegendHud();legendFault=true;
                log.LogWarning("DynamicMaps: optional legend unavailable: "+ex.Message);
                break;
            }
            if(!more)break;
            yield return PerfPart.HudLegend;
        }
        IEnumerable<int> Rows()
        {
            go=RectObject("Map marker legend",fullView!.transform);legendPanel=Center(go);
            Raw("Legend background",go.transform,Texture2D.whiteTexture,new Color(.045f,.07f,.09f,.91f),out var bg);
            bg.anchorMin=Vector2.zero;bg.anchorMax=Vector2.one;bg.offsetMin=bg.offsetMax=Vector2.zero;
            legendHeaderText=Label("Legend header",go.transform,14,out var head);legendHeaderRect=head;legendHeaderText.alignment=TextAnchor.MiddleLeft;
            legendRuleRect=CreateLegendAction(go.transform,"主机规则",out legendRuleText);
            foreach(var pair in new[]{(LegendPreset.AllOn,"全部开启"),(LegendPreset.AllOff,"全部关闭"),(LegendPreset.Defaults,"恢复默认")})
            {
                var rect=CreateLegendAction(go.transform,pair.Item2,out var caption);legendActions.Add(new(pair.Item1,rect,caption));
            }
            yield return 0;
            foreach(var item in LegendItems())
            {
                if(item.Filter=="hazards" && item.Texture=="solid"){
                    string kind=item.Label switch {"边界参考线"=>"boundary","围栏参考线"=>"reference_fence","阔剑点位（红叉）"=>"claymore","雷区（参考）"=>"mine",_=>"sniper"};
                    if(!staticHazardTypes.Contains(kind))continue;
                }
                if(item.Texture=="minepoint"&&(currentMap==null||!SupportsGroundZeroPoint(currentMap)))continue;
                if(item.Texture=="trap"&&!InLabyrinth())continue;
                var tex=item.Texture is "solid" or "none"?Texture2D.whiteTexture:GetTexture(item.Texture);
                var icon=Raw("Legend symbol",go.transform,tex,item.Texture=="none"?new Color(0,0,0,0):item.Tint,out var r);
                var t=Label("Legend caption",go.transform,12,out _);t.alignment=TextAnchor.MiddleLeft;t.supportRichText=false;
                t.text=Ui(item.Label);t.horizontalOverflow=uiEnglish?HorizontalWrapMode.Wrap:HorizontalWrapMode.Overflow;
                if(uiEnglish){t.resizeTextForBestFit=true;t.resizeTextMinSize=8;t.verticalOverflow=VerticalWrapMode.Truncate;}
                legendSlots.Add(new(item,icon,r,t));
                if(legendSlots.Count%5==0)yield return legendSlots.Count;
            }
        }
    }
    private static bool OverLegend(Vector2 mouse)=>legendPanel!=null&&legendPanel.gameObject.activeSelf&&Hit(mouse,legendPanel.anchoredPosition,legendPanel.sizeDelta);
    private static void UpdateLegendHud(float f)
    {
        if(legendPanel==null||legendHeaderRect==null||legendHeaderText==null||fullPanel==null||legendFault)return;
        // Two compact columns; scale to the available viewport. Keep all symbols and
        // text in fixed screen coordinates independent of map zoom and rotation.
        try
        {
            bool expanded=showLegend.Value;
            if(legendHasLayout&&cursorReady&&Input.GetMouseButtonDown(0)&&Hit(MouseCentered(),legendPanel.anchoredPosition+legendHeaderRect.anchoredPosition,legendHeaderRect.sizeDelta))
            {
                expanded=!expanded;showLegend.Value=expanded;
            }
            else if(legendHasLayout&&expanded&&cursorReady&&Input.GetMouseButtonDown(0)&&OverLegend(MouseCentered()))
            {
                Vector2 local=MouseCentered()-legendPanel.anchoredPosition;
                bool handled=false;
                if(legendRuleRect!=null&&Hit(local,legendRuleRect.anchoredPosition,legendRuleRect.sizeDelta)){HandleRuleButton();handled=true;}
                if(!handled)foreach(var action in legendActions)
                {
                    if(!Hit(local,action.Rect.anchoredPosition,action.Rect.sizeDelta))continue;
                    ApplyLegendPreset(action.Preset);handled=true;break;
                }
                if(!handled)foreach(var slot in legendSlots)
                {
                    var r=slot.Text.rectTransform;float left=slot.IconRect.anchoredPosition.x-slot.IconRect.sizeDelta.x*.5f;
                    float right=r.anchoredPosition.x+r.sizeDelta.x*.5f;var center=new Vector2((left+right)*.5f,r.anchoredPosition.y);
                    if(slot.Item.Filter.Length==0||!Hit(local,center,new Vector2(right-left,r.sizeDelta.y)))continue;
                    ToggleLegendFilter(slot.Item.Filter);break;
                }
            }
            // State may also change through existing buttons/hotkeys; update visual state
            // without recalculating geometry when nothing about the layout changes.
            if(expanded)foreach(var slot in legendSlots)
            {
                bool on=LegendEnabled(slot.Item.Filter),locked=LegendRuleLocked(slot.Item.Filter);if(slot.LastOn==on&&slot.LastLocked==locked)continue;slot.LastOn=on;slot.LastLocked=locked;Color tint=slot.Item.Texture=="none"?Color.clear:slot.Item.Tint;
                Color c=on?tint:new Color(tint.r*.45f,tint.g*.45f,tint.b*.45f,tint.a*.55f);
                slot.Icon.color=c;
                Color tc=on?Color.white:new Color(.55f,.58f,.61f,1);slot.Text.color=tc;
                string title=locked?slot.Item.Label+" · 锁":on?slot.Item.Label:slot.Item.Label+" ×";slot.Text.text=Ui(title);
            }
            if(legendRuleText!=null&&expanded)
            {
                string status=Ui(RuleStatusText());if(legendRuleText.text!=status)legendRuleText.text=status;
                legendRuleText.color=RulesAllowEnemies?new Color(.75f,.97f,.81f,1f):new Color(1f,.82f,.42f,1f);
            }
            Vector2 viewport=fullPanel.sizeDelta;
            if(legendHasLayout&&legendLastExpanded==expanded&&legendLastHeading==enemyHeading&&legendLastViewport==viewport&&Math.Abs(legendLastFactor-f)<.001f)return;
            legendHasLayout=true;legendLastExpanded=expanded;legendLastHeading=enemyHeading;legendLastViewport=viewport;legendLastFactor=f;
            float unit=Math.Min(f,Math.Min(viewport.x/640f,viewport.y/880f));
            unit=Math.Max(.25f,unit);
            float pad=8*unit,row=19*unit,headH=26*unit;
            int rows=(legendSlots.Count+1)/2;
            float actionsH=expanded?2*row+8*unit:0;
            float w=(expanded?370:138)*unit,h=headH+pad*2+actionsH+(expanded?rows*row:0);
            legendPanel.sizeDelta=new Vector2(w,h);
            legendPanel.anchoredPosition=new Vector2(-fullPanel.sizeDelta.x*.5f+w*.5f+10*f,-fullPanel.sizeDelta.y*.5f+h*.5f+10*f);
            legendHeaderRect.sizeDelta=new Vector2(w-2*pad,headH);
            legendHeaderRect.anchoredPosition=new Vector2(0,h*.5f-pad-headH*.5f);
            legendHeaderText.fontSize=Math.Max(10,Mathf.RoundToInt(14*unit));legendHeaderText.text=Ui(expanded?"地图图例 · 点击筛选  ▾":"地图图例  ▸");
            if(legendRuleRect!=null&&legendRuleText!=null)
            {
                legendRuleRect.gameObject.SetActive(expanded);
                if(expanded){legendRuleRect.sizeDelta=new Vector2(w-2*pad,row);legendRuleRect.anchoredPosition=new Vector2(0,h*.5f-pad-headH-row*.5f);legendRuleText.fontSize=Math.Max(9,Mathf.RoundToInt(12*unit));if(uiEnglish){legendRuleText.resizeTextForBestFit=true;legendRuleText.resizeTextMinSize=Math.Max(6,Mathf.RoundToInt(8*unit));legendRuleText.resizeTextMaxSize=legendRuleText.fontSize;legendRuleText.horizontalOverflow=HorizontalWrapMode.Wrap;}}
            }
            float actionWidth=(w-2*pad-8*unit)/3;
            for(int i=0;i<legendActions.Count;i++)
            {
                var action=legendActions[i];action.Rect.gameObject.SetActive(expanded);if(!expanded)continue;
                action.Rect.sizeDelta=new Vector2(actionWidth,row);action.Rect.anchoredPosition=new Vector2(-w*.5f+pad+actionWidth*.5f+i*(actionWidth+4*unit),h*.5f-pad-headH-1.5f*row-4*unit);
                action.Caption.fontSize=Math.Max(9,Mathf.RoundToInt(12*unit));
            }
            float col=(w-2*pad)*.5f;
            for(int i=0;i<legendSlots.Count;i++)
            {
                var s=legendSlots[i];if(s.Icon.gameObject.activeSelf!=expanded)s.Icon.gameObject.SetActive(expanded);if(s.Text.gameObject.activeSelf!=expanded)s.Text.gameObject.SetActive(expanded);
                if(!expanded)continue;
                float left=-w*.5f+pad+(i%2)*col,y=h*.5f-pad-headH-actionsH-(i/2+.5f)*row;
                s.IconRect.sizeDelta=new Vector2(15*unit,15*unit);s.IconRect.anchoredPosition=new Vector2(left+8*unit,y);
                if(s.Item.Actor)s.Icon.texture=GetTexture(enemyHeading?"arrow":"dot");
                s.Text.rectTransform.sizeDelta=new Vector2(col-22*unit,row);
                s.Text.rectTransform.anchoredPosition=new Vector2(left+20*unit+(col-22*unit)*.5f,y);
                s.Text.fontSize=Math.Max(9,Mathf.RoundToInt(12*unit));
                if(uiEnglish){s.Text.resizeTextMinSize=Math.Max(6,Mathf.RoundToInt(8*unit));s.Text.resizeTextMaxSize=s.Text.fontSize;}
            }
        }
        catch(Exception ex){legendFault=true;legendPanel.gameObject.SetActive(false);log.LogWarning("DynamicMaps: legend layout unavailable: "+ex.Message);}
    }
}
