using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static readonly Color MinePointTint=new(1f,.33f,.30f,1f);
    // Ground Zero, user's 2026-12-25 screenshot annotation of a blast/trigger location.
    // Approximate X/Z from screenshot registration, not a native Claymore transform.
    // Only use the validated reference projection; do not guess a blast radius or create a zone.
    private static bool SupportsGroundZeroPoint(MapPack pack) =>
        !staticHazardTypes.Contains("claymore") && pack.Id.Equals("ground_zero_Atlas",StringComparison.OrdinalIgnoreCase) && pack.Rotation==180f &&
        pack.Aliases.Contains("Sandbox",StringComparer.OrdinalIgnoreCase) &&
        pack.MinX<60.4f && pack.MaxX>60.4f && pack.MinZ<170.6f && pack.MaxZ>170.6f;
    private static IEnumerable<MarkerSample> ReferenceMinePoints()
    {
        if(!showHazards.Value||currentMap==null)yield break;
        if(!SupportsGroundZeroPoint(currentMap))yield break;
        yield return new MarkerSample(new Vector3(60.4f,0f,170.6f),float.NaN,MarkerKind.MinePoint,"阔剑地雷",MinePointTint,currentMap.DefaultLevel,"阔剑地雷 · 玩家标注\n曾触发爆炸的位置（近似）\n非原生雷体位置或爆炸范围；不代表当前仍有地雷");
    }
}
