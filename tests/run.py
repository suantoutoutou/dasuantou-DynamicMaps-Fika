"""Offline regression: compile methods from current source against mock state."""
from pathlib import Path
import subprocess
root = Path(__file__).resolve().parent
def read(name):
    return (root.parent/name).read_text(encoding="utf-8-sig")
def section(text,start,end):
    i=text.index(start)
    return text[i:text.index(end,i)]
def run(path,marker,code):
    template=root/path
    program=template.with_suffix(".cs")
    program.write_text(template.read_text(encoding="utf8").replace(marker,code),encoding="utf8")
    subprocess.run(["dotnet","run","-c","Release"],cwd=program.parent,check=True)
loc=read("Localization.cs")
raid=read("RaidDetails.cs")
ui=loc[loc.index("private static void LoadEnglishUi"):loc.rindex("}")]
ui+=section(raid,"private static readonly Regex UiTags","private static string TipText")
ui+=next(line for line in raid.splitlines() if "bool ContainsChinese(" in line)
run("English/Test.txt","// LOCALIZATION",ui)
m=read("MultiplayerRules.cs")
assert "if(!RuleRaidStarted(handler.LocalGameInstance))" in m
rules=section(m,"private static bool RuleRaidStarted","private static void TickMultiplayerRules")
rules+=section(m,"private static void OnRuleRequest","private static void AddDiscoveredCorpse")
rules+=section(m,"private static bool RulesAreHost","private static bool RulesAllowEnemies")
rules+=section(m,"private static bool ComputeRulesAllowEnemies","private static bool EnemyLegendKey")
run("Sync/Program.txt","// RULES",rules)
