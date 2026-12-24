using System;
using System.Collections.Generic;
using System.Linq;

namespace HexGem.Services;

public sealed record ArchmageRefreshGuide(
    string ChampionId,
    string DisplayName,
    string? RoleTag,
    string ComboText,
    string SkillLevelReq,
    int BaseHaste,
    int? PuristHaste,
    string AugmentHint,
    string ItemHint);

public sealed record ArchmageRefreshTipView(
    ArchmageRefreshGuide Guide,
    bool HasPuristAugment,
    string BadgeTitle,
    string ThresholdSummary,
    string AugmentSummary,
    string ItemSummary,
    string CompactSummary);

/// <summary>
/// Holds the curated ARAM Mayhem "大法师" (Archmage) skill-refresh playbook for eligible champions.
/// Only activates when the active champion is in the roster AND the player has picked "大法师".
/// </summary>
public static class ArchmageRefreshGuideService
{
    private const string ArchmageNormalizedName = "大法师";
    private const string PuristKeyword = "纯粹主义者";

    private static readonly Dictionary<string, ArchmageRefreshGuide> GuidesByChampionId =
        new ArchmageRefreshGuide[]
        {
            new("Teemo", "提莫", null, "WR互刷", "5级W、3级大招", 427, 246, "海克斯CD类", "残疫、纳什之牙"),
            new("Ashe", "艾希", null, "ER互刷", "4级E、3级大招", 202, 130, "海克斯减CD", "公理圆弧、帝国指令、残疫"),
            new("Zilean", "时光", null, "QW互刷", "1级Q、5级W", 72, null, "海克斯减CD", "保证蓝量"),
            new("Tryndamere", "蛮王", null, "QE互刷", "5级Q、1级E", 193, 127, "海克斯减CD", "AP减CD"),
            new("Trundle", "巨魔", null, "WE互刷/无限柱子", "4级W、5级E", 200, 131, "海克斯减CD", "AP减CD"),
            new("Blitzcrank", "机器人", null, "W+大招互刷", "W和大招点满", 300, 186, "海克斯减CD", "AP减CD"),
            new("Caitlyn", "女警", null, "W+大招互刷", "1级W、3级大招", 271, 171, "海克斯减CD+补伤害", "穿甲（狂妄、公理圆弧、无穷饥渴）"),
            new("Shaco", "小丑", null, "QW互刷", "1级Q、5级W", 241, 155, "海克斯减CD/尤里卡", "帝国指令、火炬、视界专注"),
            new("MissFortune", "女枪", "AP", "WE互刷", "5级W、5级E", 224, 155, "海克斯减CD", "AP减CD，不要冰杖"),
            new("JarvanIV", "皇子", null, "WE互刷", "5级W、5级E", 213, 139, "海克斯减CD", "火炬、视界专注、蜕生"),
            new("Riven", "锐雯", null, "WE互刷", "5级W、4级E", 170, 113, "科学狂人、无限循环往复、命运之武器、缩小引擎", "战士向（狂妄、无穷饥渴、死亡之舞）"),
            new("Alistar", "牛头", "坦克", "QW互刷", "5级Q、5级W", 186, 123, "无限循环往复、死亡之环、终极唤醒、缩小引擎", "凛冬、时光杖、冰心"),
            new("Jayce", "杰斯", "炮形态", "QE互刷", "4级Q、6级E", 186, 123, "海克斯减CD", "魔切"),
            new("Shyvana", "龙女", null, "WE互刷", "5级W、3级E", 186, 123, "海克斯减CD", "AP减CD"),
            new("Rengar", "狮子狗", null, "WE互刷", "5级W、5级E", 186, 123, "海克斯减CD", "AP减CD"),
            new("Fizz", "小鱼人", null, "QE互刷", "5级Q、5级E", 114, 77, "海克斯减CD", "AP减CD"),
            new("Vladimir", "吸血鬼", null, "WE互刷", "5级W、1级E", 150, 100, "海克斯减CD", "星界驱驰、峡谷制造者"),
            new("Janna", "风女", null, "QE互刷/无限吹风", "5级Q、1级E", 165, 111, "海克斯减CD", "帝国指令、大天使、凛冬")
        }.ToDictionary(g => g.ChampionId, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, ArchmageRefreshGuide> AllGuides => GuidesByChampionId;

    public static bool TryGetGuide(string? championId, out ArchmageRefreshGuide guide)
    {
        if (!string.IsNullOrWhiteSpace(championId) &&
            GuidesByChampionId.TryGetValue(championId.Trim(), out ArchmageRefreshGuide? found))
        {
            guide = found;
            return true;
        }
        guide = null!;
        return false;
    }

    public static bool HasArchmagePicked(IReadOnlyCollection<string>? pickedAugments)
    {
        if (pickedAugments is null || pickedAugments.Count == 0) return false;
        foreach (string aug in pickedAugments)
        {
            if (string.Equals(AugmentMatcher.Normalize(aug), ArchmageNormalizedName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static bool HasPuristPicked(IReadOnlyCollection<string>? pickedAugments)
    {
        if (pickedAugments is null || pickedAugments.Count == 0) return false;
        foreach (string aug in pickedAugments)
        {
            if (AugmentMatcher.Normalize(aug).Contains(PuristKeyword, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns a formatted overlay tip ONLY when the champion is eligible AND "大法师" has been picked.
    /// Returns null in all other cases so the overlay stays completely unchanged normally.
    /// </summary>
    public static ArchmageRefreshTipView? ResolveActiveTip(
        string? championId,
        IReadOnlyCollection<string>? pickedAugments)
    {
        if (!HasArchmagePicked(pickedAugments))
            return null;

        if (!TryGetGuide(championId, out ArchmageRefreshGuide guide))
            return null;

        bool hasPurist = HasPuristPicked(pickedAugments);
        string roleSuffix = string.IsNullOrWhiteSpace(guide.RoleTag) ? string.Empty : $"（{guide.RoleTag}）";
        string badgeTitle = $"大法师刷新技能{roleSuffix} · {guide.ComboText}";

        string hastePart = guide.PuristHaste is int ph
            ? (hasPurist
                ? $"已选纯粹主义者 → 仅需 {ph} 急速（原 {guide.BaseHaste}）"
                : $"{guide.BaseHaste} 急速（有纯粹主义者 {ph}）")
            : $"{guide.BaseHaste} 急速";

        string thresholdSummary = $"{guide.SkillLevelReq} · {hastePart}";
        string augmentSummary = $"符文：{guide.AugmentHint}";
        string itemSummary = $"装备：{guide.ItemHint}";

        string compactHaste = guide.PuristHaste is int cph
            ? (hasPurist ? $"{cph}急速(纯粹)" : $"{guide.BaseHaste}急速(纯粹{cph})")
            : $"{guide.BaseHaste}急速";
        string compactSummary = $"大法师 {guide.ComboText} · {guide.SkillLevelReq} · {compactHaste} · {guide.ItemHint}";

        return new ArchmageRefreshTipView(
            guide,
            hasPurist,
            badgeTitle,
            thresholdSummary,
            augmentSummary,
            itemSummary,
            compactSummary);
    }
}
