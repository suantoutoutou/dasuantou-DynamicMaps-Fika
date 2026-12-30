from pathlib import Path
import tempfile,subprocess,shutil
base=Path(__file__).resolve().parent
with tempfile.TemporaryDirectory() as tmp:
 t=Path(tmp)
 for n in ['NuGet.Config','test.csproj']:shutil.copy(base/'Sync'/n,t/n)
 for n in ['ExitTiming.cs','HudFont.cs']:shutil.copy(base.parent/n,t/n)
 (t/'Program.cs').write_text(r'''
using EFT.Interactive;
using Fika.Core.Main.GameMode;
using UnityEngine;
namespace EFT.Interactive {
 public class ExitTriggerSettings {public int MinTime,MaxTime,ExfiltrationTime=5;}
 public class Req {public string Requirement="Train";}
 public class ExfiltrationPoint {public ExitTriggerSettings Settings=new();public double ExfiltrationStartTime=-1;public Req[]? Requirements;}
}
namespace Fika.Core.Main.GameMode { public class CoopGame{public double PastTime;} }
namespace UnityEngine {
 public enum HideFlags{DontUnloadUnusedAsset=32}
 public enum FontStyle{Normal}
 public class Font {
 public static int creates,requests;
 public HideFlags hideFlags;
 public static Font CreateDynamicFontFromOSFont(string name,int size){creates++;return new();}
 public void RequestCharactersInTexture(string s,int size,FontStyle style){requests++;}
 }
}
namespace Suantou.DynamicMaps {
 public sealed partial class Plugin {
 class Config{ public bool Value=true; }
 class Logger{ public void LogInfo(string s){}public void LogWarning(string s)=>throw new Exception(s);}
 static bool active=true,lab;
 static Config enabled=new(),logMapPerformance=new();
 static Logger log=new();
 static bool InLabyrinth()=>lab;
 static void Check(bool valid){if(!valid)throw new Exception();}
 static void Main(){
 var p=new ExfiltrationPoint();var g=new CoopGame{PastTime=100};
 foreach(var (min,max,expected) in new[]{(1300,1420,"20:00–22:00"),(1450,1700,"22:30–26:40")}){
  p.Settings.MinTime=min;p.Settings.MaxTime=max;
  for(int i=0;i<1000;i++){
   var result=ExitTiming(p,g,"EXFIL_Train","Pending");
   Check(result.Contains(expected)&&result.Contains("尚无可靠数据")&&!result.Contains("预计发车等待"));
  }
  g.PastTime=max+1;Check(ExitTiming(p,g,"EXFIL_Train","Pending").Contains("已超过配置到站窗口"));g.PastTime=100;
 }
 p.ExfiltrationStartTime=98;Check(ExitTiming(p,g,"EXFIL_Train","Countdown").Contains("00:03"));
 Check(ExitTiming(p,g,"road","Pending")=="");
 p.Requirements=[new()];Check(ExitTiming(p,g,"alias","Pending").Contains("到站"));
 p.Settings.MaxTime=-1;Check(ExitTiming(p,g,"alias","Pending").Contains("未取得可靠"));
 lab=true;Check(ExitTiming(p,g,"labir_exit","Pending").Contains("13:20"));
 enabled.Value=false;WarmHudFont();Check(Font.creates==0);enabled.Value=true;
 for(int i=0;i<10000;i++)WarmHudFont();
 Check(Font.creates==1&&Font.requests==1);
 for(int i=0;i<100;i++)Check(SharedHudFont()==sharedHudFont);
 Check(Font.creates==1);
 Console.WriteLine("PASS 2000 train refreshes, fallback, countdown, maze and startup font reuse (mock Unity)");
 }
 }
}
''',encoding='utf8')
 subprocess.run(['dotnet','run','-c','Release'],cwd=t,check=True)
