using EFT.Interactive;
using Fika.Core.Main.GameMode;


namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static string ClockText(double seconds)
    {
        if(!double.IsFinite(seconds))return "未知";
        int t=(int)Math.Clamp(Math.Ceiling(seconds),0,360000);
        return $"{t/60:00}:{t%60:00}";
    }
    private static string ExitTiming(ExfiltrationPoint point,CoopGame game,string key,string status)
    {
        try {
            // Same native raid-time clock and start time as FikaExfilManager.Update.
            double elapsed=game.PastTime;
            if(!double.IsFinite(elapsed)||elapsed<0)return "";
            var s=point.Settings;var lines=new List<string>();
            if(status=="Countdown"&&point.ExfiltrationStartTime>=0&&point.ExfiltrationStartTime<=elapsed+.5f)
                lines.Add("撤离倒计时："+ClockText(point.ExfiltrationStartTime+s.ExfiltrationTime-elapsed));
            if(InLabyrinth()&&key.Equals("labir_exit",StringComparison.OrdinalIgnoreCase))
            {
                double? start=s.MinTime,end=s.MaxTime;
                bool valid=start.HasValue&&end.HasValue&&start.Value>0&&end.Value>=start.Value&&end.Value<=360000;
                double a=valid?start!.Value:900,b=valid?end!.Value:905;
                // The supplied SPT database defines a 900–905 second opening window.
                // Use live settings where available, label this as a window, not the actual roll.
                if(status is "RegularMode" or "Countdown")lines.Add("时间条件：已满足（以游戏状态为准）");
                else if(elapsed<=b)lines.Add($"预计开放剩余：{ClockText(a-elapsed)}–{ClockText(b-elapsed)}");
                else lines.Add("已超过预计开放窗口；当前可用性以游戏提示为准");
                lines.Add($"开局后开放窗口（{(valid?"配置":"数据库参考")}）：{ClockText(a)}–{ClockText(b)}");
                return string.Join("\n",lines);
            }
            bool train=key.Equals("EXFIL_Train",StringComparison.OrdinalIgnoreCase);
            if(!train&&point.Requirements!=null)foreach(var r in point.Requirements)if(r!=null&&r.Requirement.ToString()=="Train"){train=true;break;}
            if(!train)return string.Join("\n",lines);
            double? min=s.MinTime,max=s.MaxTime;
            // Arrival is randomized; these are the native setting bounds, not actual train state.
            if(min.HasValue&&max.HasValue&&min.Value>=0&&max.Value>=min.Value&&max.Value<=360000)
            {
                double a=min.Value,b=max.Value;
                if(elapsed<=b)lines.Add($"预计到站等待（配置）：{ClockText(a-elapsed)}–{ClockText(b-elapsed)}");
                else lines.Add("已超过配置到站窗口，实际到站状态以游戏为准");
                // PlayersCount is a capacity, not a platform dwell time.
                lines.Add("发车时间：尚无可靠数据");
                lines.Add("随机到站/发车，非实时列车时刻；以游戏提示为准");
            }
            else lines.Add("列车到站/发车：未取得可靠时刻参数");
            return string.Join("\n",lines);
        }catch{return "";}
    }
}
