using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using BepInEx.Configuration;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Presentation-only localization. Never translate IDs, status comparisons,
    // map geometry, profile IDs, network payloads, or filter keys.
    private static bool uiEnglish, uiLanguageResolved, uiDictionaryAttempted;
    private static ConfigEntry<bool> followGameLanguage=null!;
    private static ConfigEntry<string> manualUiLanguage=null!;
    private static Dictionary<string,string> uiTranslations=new(StringComparer.Ordinal);
    private static readonly Dictionary<string,string> uiCache=new(StringComparer.Ordinal);
    private static Regex? uiPhrases;
    private static void InitUiLanguage(ConfigFile cfg)
    {
        // A new opt-out switch makes existing 0.9.2 Chinese/English configs
        // follow the game by default without rewriting the saved preference.
        followGameLanguage=cfg.Bind("General","FollowGameLanguage",true,"Use the EFT client language at raid entry. Chinese uses Chinese UI; other languages use English. Disable for the Language override.");
        manualUiLanguage=cfg.Bind("General","Language","Chinese","Chinese or English; used when FollowGameLanguage=false or game locale is unavailable. Applies next raid.");
    }
    private static void EnsureRaidUiLanguage()
    {
        if(uiLanguageResolved)return;
        uiLanguageResolved=true;
        bool desired=GameLanguage.UseEnglish(followGameLanguage.Value,manualUiLanguage.Value,out string source);
        uiCache.Clear();
        uiEnglish=desired;
        if(uiEnglish)LoadEnglishUi();
        log.LogInfo("DynamicMaps: UI language="+(uiEnglish?"English":"Chinese")+"; "+source);
    }
    private static void LoadEnglishUi()
    {
        if(uiDictionaryAttempted){uiEnglish=uiPhrases!=null;return;}
        uiDictionaryAttempted=true;
        try
        {
            using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Suantou.DynamicMaps.EnglishUi.json")??throw new InvalidDataException("Missing embedded English strings");
            uiTranslations=JsonSerializer.Deserialize<Dictionary<string,string>>(stream)??throw new InvalidDataException("Empty English strings");
            // Longest phrase wins. Exact translation first; only short strings
            // are eligible for partial replacement in composite tooltips.
            var keys=uiTranslations.Keys.Where(k=>k.Length>=2&&k.Length<=100&&!k.Contains('\n')&&ContainsChinese(k)).OrderByDescending(k=>k.Length).ThenBy(k=>k,StringComparer.Ordinal).Select(Regex.Escape);
            uiPhrases=new Regex(string.Join("|",keys),RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            log.LogInfo("DynamicMaps: English UI loaded; strings="+uiTranslations.Count);
        }
        catch(Exception ex){uiEnglish=false;uiTranslations.Clear();uiPhrases=null;log.LogWarning("DynamicMaps: English UI unavailable; Chinese retained: "+ex.Message);}
    }
    // Names can have identical Chinese spellings. Resolve by ID at display time only.
    private static string EnglishField(string id,string original)
        => uiEnglish && uiTranslations.TryGetValue(id,out var localized) ? PlainUiText(localized) : PlainUiText(original);
    private static string ItemLabel(string id,string original) => EnglishField("item/"+id,original);
    private static string GoalLabel(string quest,string condition,string original) => EnglishField("goal/"+quest+"/"+condition,original);
    private static string Ui(string value)
    {
        if(!uiEnglish||string.IsNullOrEmpty(value))return value;
        if(uiTranslations.TryGetValue(value,out var exact))return PlainUiText(exact);
        if(uiCache.TryGetValue(value,out var cached))return cached;
        if(!ContainsChinese(value))return value;
        string translated=value;
        try
        {
            translated=string.Join("\n",value.Split('\n').Select(line=>uiTranslations.TryGetValue(line,out var t)?t:uiPhrases?.Replace(line,m=>uiTranslations[m.Value])??line));
            translated=translated.Replace('（','(').Replace('）',')').Replace('：',':').Replace('，',',').Replace('；',';');
        }
        catch(RegexMatchTimeoutException){return value;}
        // Bound memory in long raids; cached strings include arbitrary dynamic values.
        if(uiCache.Count>=4096)uiCache.Clear();
        translated=PlainUiText(translated);uiCache[value]=translated;return translated;
    }
}
