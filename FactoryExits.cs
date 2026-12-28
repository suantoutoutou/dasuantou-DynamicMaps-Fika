using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private sealed record FactoryExit(string Chinese, int Floor, Vector3 Reference);
    // Exact keys and Chinese display names from the supplied SPT 5.0 locale audit.
    // Reference coordinates from pinned Factory_TarkovDev.jsonc: (x, y=height, z).
    // Gate 3 is assigned to the ground-floor passage for this beta; verify in raid.
    // Other actors and doors continue to use their original floor classification.
    private static readonly Dictionary<string,FactoryExit> factoryExits=new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cellars"]=new("地下室",-1,new(73.89422f,-3.2876668f,-29.0818882f)),
        ["Gate 3"]=new("3号门",0,new(58.43222f,3.17233324f,63.29811f)),
        ["Gate 0"]=new("0号门",0,new(-63.66578f,2.85233331f,55.8781128f)),
        ["Gate m"]=new("医疗帐篷大门",0,new(-17.5257778f,1.99233329f,-61.27189f)),
        ["Gate_o"]=new("庭院大门",0,new(23.7642212f,1.3623333f,68.93811f)),
        ["Camera Bunker Door"]=new("监控地堡大门",-1,new(-15.71578f,-1.64766669f,40.1081123f)),
        ["Office Window"]=new("办公室窗户",2,new(17.8332214f,8.730333f,39.8851128f))
    };
    // Pinned upstream Factory_TarkovDev StaticMarkers (Category=Transit).
    // Convert upstream (x, z-horizontal, height) to Unity (x, height, z-horizontal).
    // These are reference locations only; native transit timers and eligibility are not read.
    private static readonly Color TransitTint=new(.35f,.85f,1f,1f);
    private static readonly MarkerSample[] factoryTransitSamples =
    {
        new(new Vector3(23.7f,.84f,61.61f),float.NaN,MarkerKind.Transit,"前往森林 · 转移点",TransitTint,0),
        new(new Vector3(18.51f,-.423f,-48.33f),float.NaN,MarkerKind.Transit,"前往海关 · 转移点",TransitTint,0),
        new(new Vector3(-26.539f,-4.085f,-42.013f),float.NaN,MarkerKind.Transit,"前往实验室 · 转移点",TransitTint,-1)
    };
    private static FactoryExit? FactoryExitFor(string key)
    {
        key=key.Trim();
        // Accept known English display aliases without conflating letter o with digit zero.
        if(key.Equals("Med Tent Gate",StringComparison.OrdinalIgnoreCase)) key="Gate m";
        if(key.Equals("Courtyard Gate",StringComparison.OrdinalIgnoreCase)) key="Gate_o";
        if(factoryExits.TryGetValue(key,out var value)) return value;
        return factoryExits.Values.FirstOrDefault(e=>e.Chinese==key);
    }
}
