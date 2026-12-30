using UnityEngine;
namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // The graphical LateUpdate driver is installed only on enabled non-headless clients.
    // Never use a worker thread for Unity font creation. One asset per game process.
    private static Font? sharedHudFont;
    private static int fontWarmPhase;
    private static Font SharedHudFont()
    {
        if(sharedHudFont!=null)return sharedHudFont;
        var f=Font.CreateDynamicFontFromOSFont("Microsoft YaHei",24);
        if(f==null)throw new InvalidOperationException("Map UI font unavailable");
        f.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        sharedHudFont=f;
        return f;
    }
    internal static void WarmHudFont()
    {
        if(fontWarmPhase>=3||!active||!enabled.Value)return;
        int phase=fontWarmPhase++;
        if(phase==0)return; // let the driver complete its first frame
        long started=System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var f=SharedHudFont();
            if(phase==2)f.RequestCharactersInTexture("0123456789-+F↑↓自动楼层地图任务撤离点",15,FontStyle.Normal);
            if(logMapPerformance.Value)log.LogInfo($"DynamicMaps: preload {(phase==1?"font":"glyphs")} ms={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}");
        }
        catch(Exception ex)
        {
            fontWarmPhase=3;
            log.LogWarning("DynamicMaps: font warmup skipped; HUD will retry on demand: "+ex.Message);
        }
    }
}
