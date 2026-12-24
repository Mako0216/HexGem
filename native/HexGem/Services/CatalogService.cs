using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using HexGem.Models;

namespace HexGem.Services;

public sealed class ChampionCatalogEntry
{
    public int Key { get; set; }
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();
    public string Icon { get; set; } = string.Empty;
}

public sealed class ItemCatalogEntry
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Plaintext { get; set; } = string.Empty;
    public int GoldTotal { get; set; }
    public bool Purchasable { get; set; }
    public string Icon { get; set; } = string.Empty;
}

public sealed class AugmentCatalogEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public string IconFallback { get; set; } = string.Empty;
    public string? GlobalWinRate { get; set; }
    public string? GlobalPickRate { get; set; }
    public string? GlobalTier { get; set; }
}

public sealed class TierListCachePayload
{
    public DateTime FetchedAtUtc { get; set; }
    public List<AramkitTierListEntry> Entries { get; set; } = new();
}

public sealed class ClientSettings
{
    public double Opacity { get; set; } = 0.94;
    public bool CompactMode { get; set; }
    public string LolInstallDir { get; set; } = @"D:\WeGameApps\英雄联盟\LeagueClient";
    public string HotkeyToggle { get; set; } = "F9";
    public string HotkeyLock { get; set; } = "F10";
    public string HotkeyCompact { get; set; } = "F8";
    public string HotkeyScanAugments { get; set; } = "F7";
    public bool AutoScanAugments { get; set; } = true;
    public bool SaveDebugCaptures { get; set; } = true;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool InGameOverlayVisible { get; set; } = true;
    public bool InGameOverlayClickThrough { get; set; }
    public double? InGameOverlayLeft { get; set; }
    public double? InGameOverlayTop { get; set; }
    public double? InGameOverlayWidth { get; set; }
    public double? InGameOverlayHeight { get; set; }
}

public sealed partial class CatalogService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactJsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        WriteIndented = false
    };

    private static readonly Dictionary<string, string[]> ChampionAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Aatrox"] = new[] { "剑魔", "亚托克斯" },
        ["Ahri"] = new[] { "狐狸", "九尾", "阿狸" },
        ["Akali"] = new[] { "阿卡丽", "离群之刺" },
        ["Alistar"] = new[] { "牛头", "老牛", "阿利斯塔" },
        ["Amumu"] = new[] { "木木", "阿木木" },
        ["Anivia"] = new[] { "冰鸟", "凤凰", "艾尼维亚" },
        ["Annie"] = new[] { "安妮", "火女" },
        ["Ashe"] = new[] { "寒冰", "艾希" },
        ["AurelionSol"] = new[] { "龙王", "索尔" },
        ["Azir"] = new[] { "沙皇", "阿兹尔" },
        ["Blitzcrank"] = new[] { "机器人", "布里茨" },
        ["Brand"] = new[] { "火男", "布兰德" },
        ["Braum"] = new[] { "布隆" },
        ["Caitlyn"] = new[] { "女警", "凯特琳" },
        ["Camille"] = new[] { "青钢影", "卡蜜尔" },
        ["Cassiopeia"] = new[] { "蛇女", "卡西奥佩娅" },
        ["Chogath"] = new[] { "大虫子", "科加斯" },
        ["Corki"] = new[] { "飞机", "库奇" },
        ["Darius"] = new[] { "诺手", "德莱厄斯" },
        ["Diana"] = new[] { "皎月", "黛安娜" },
        ["Draven"] = new[] { "德莱文" },
        ["DrMundo"] = new[] { "蒙多" },
        ["Ekko"] = new[] { "艾克" },
        ["Elise"] = new[] { "蜘蛛", "伊莉丝" },
        ["Evelynn"] = new[] { "寡妇", "伊芙琳" },
        ["Ezreal"] = new[] { "ez", "伊泽", "小黄毛", "伊泽瑞尔" },
        ["Fiddlesticks"] = new[] { "稻草人", "末日", "费德提克" },
        ["Fiora"] = new[] { "剑姬", "菲奥娜" },
        ["Fizz"] = new[] { "小鱼人", "菲兹" },
        ["Galio"] = new[] { "加里奥" },
        ["Gangplank"] = new[] { "船长", "普朗克" },
        ["Garen"] = new[] { "盖伦", "德玛" },
        ["Gnar"] = new[] { "纳尔" },
        ["Gragas"] = new[] { "酒桶", "古拉加斯" },
        ["Graves"] = new[] { "男枪", "格雷福斯" },
        ["Gwen"] = new[] { "格温" },
        ["Hecarim"] = new[] { "人马", "赫卡里姆" },
        ["Heimerdinger"] = new[] { "大头", "黑默丁格" },
        ["Hwei"] = new[] { "彗", "小画家" },
        ["Illaoi"] = new[] { "俄洛伊", "触手妈" },
        ["Irelia"] = new[] { "刀妹", "艾瑞莉娅" },
        ["Janna"] = new[] { "风女", "迦娜" },
        ["JarvanIV"] = new[] { "皇子", "嘉文四世" },
        ["Jax"] = new[] { "武器", "贾克斯" },
        ["Jayce"] = new[] { "杰斯" },
        ["Jhin"] = new[] { "烬" },
        ["Jinx"] = new[] { "金克丝" },
        ["Kaisa"] = new[] { "卡莎" },
        ["Kalista"] = new[] { "滑板鞋", "卡莉丝塔" },
        ["Karma"] = new[] { "扇子妈", "卡尔玛" },
        ["Karthus"] = new[] { "死歌", "卡尔萨斯" },
        ["Kassadin"] = new[] { "卡萨丁" },
        ["Katarina"] = new[] { "卡特", "卡特琳娜" },
        ["Kayle"] = new[] { "天使", "凯尔" },
        ["Kayn"] = new[] { "凯隐" },
        ["Kennen"] = new[] { "凯南", "电耗子" },
        ["Khazix"] = new[] { "螳螂", "卡兹克" },
        ["Kindred"] = new[] { "千珏" },
        ["Kled"] = new[] { "克烈" },
        ["KogMaw"] = new[] { "大嘴", "克格莫" },
        ["Leblanc"] = new[] { "妖姬", "乐芙兰" },
        ["LeeSin"] = new[] { "盲僧", "瞎子", "李青" },
        ["Leona"] = new[] { "日女", "蕾欧娜" },
        ["Lillia"] = new[] { "莉莉娅", "小鹿" },
        ["Lissandra"] = new[] { "冰女", "丽桑卓" },
        ["Lucian"] = new[] { "卢锡安", "奥巴马" },
        ["Lulu"] = new[] { "璐璐" },
        ["Lux"] = new[] { "拉克丝", "光辉" },
        ["Malphite"] = new[] { "石头人", "墨菲特" },
        ["Malzahar"] = new[] { "蚂蚱", "马尔扎哈" },
        ["Maokai"] = new[] { "大树", "茂凯" },
        ["MasterYi"] = new[] { "剑圣", "易大师" },
        ["Mel"] = new[] { "梅尔" },
        ["MissFortune"] = new[] { "女枪", "赏金", "厄运小姐", "mf" },
        ["MonkeyKing"] = new[] { "猴子", "悟空", "孙悟空" },
        ["Mordekaiser"] = new[] { "铁男", "莫德凯撒" },
        ["Morgana"] = new[] { "莫甘娜" },
        ["Nami"] = new[] { "娜美" },
        ["Nasus"] = new[] { "狗头", "内瑟斯" },
        ["Nautilus"] = new[] { "泰坦", "诺提勒斯" },
        ["Neeko"] = new[] { "妮蔻" },
        ["Nidalee"] = new[] { "豹女", "奈德丽" },
        ["Nilah"] = new[] { "尼菈" },
        ["Nocturne"] = new[] { "梦魇", "魔腾" },
        ["Nunu"] = new[] { "雪人", "努努" },
        ["Olaf"] = new[] { "奥拉夫" },
        ["Orianna"] = new[] { "发条", "奥莉安娜" },
        ["Ornn"] = new[] { "奥恩", "山羊" },
        ["Pantheon"] = new[] { "潘森" },
        ["Poppy"] = new[] { "波比" },
        ["Pyke"] = new[] { "派克" },
        ["Qiyana"] = new[] { "奇亚娜" },
        ["Quinn"] = new[] { "奎因", "鸟人" },
        ["Rakan"] = new[] { "洛" },
        ["Rammus"] = new[] { "龙龟", "拉莫斯" },
        ["RekSai"] = new[] { "挖掘机", "雷克塞" },
        ["Rell"] = new[] { "芮尔" },
        ["Renata"] = new[] { "烈娜塔" },
        ["Renekton"] = new[] { "鳄鱼", "雷克顿" },
        ["Rengar"] = new[] { "狮子狗", "雷恩加尔" },
        ["Riven"] = new[] { "瑞文", "锐雯" },
        ["Rumble"] = new[] { "兰博" },
        ["Ryze"] = new[] { "瑞兹", "光头" },
        ["Samira"] = new[] { "莎弥拉", "沙弥拉" },
        ["Sejuani"] = new[] { "猪妹", "瑟庄妮" },
        ["Senna"] = new[] { "赛娜" },
        ["Seraphine"] = new[] { "萨勒芬妮" },
        ["Sett"] = new[] { "腕豪", "瑟提" },
        ["Shaco"] = new[] { "小丑", "萨科" },
        ["Shen"] = new[] { "慎", "腰子" },
        ["Shyvana"] = new[] { "龙女", "希瓦娜" },
        ["Singed"] = new[] { "炼金", "辛吉德" },
        ["Sion"] = new[] { "塞恩", "老司机" },
        ["Sivir"] = new[] { "轮子妈", "希维尔" },
        ["Skarner"] = new[] { "蝎子", "斯卡纳" },
        ["Smolder"] = new[] { "小火龙", "斯莫德" },
        ["Sona"] = new[] { "琴女", "娑娜" },
        ["Soraka"] = new[] { "奶妈", "索拉卡" },
        ["Swain"] = new[] { "乌鸦", "斯维因" },
        ["Sylas"] = new[] { "塞拉斯" },
        ["Syndra"] = new[] { "辛德拉", "球女" },
        ["TahmKench"] = new[] { "蛤蟆", "塔姆" },
        ["Taliyah"] = new[] { "岩雀", "塔莉垭" },
        ["Talon"] = new[] { "男刀", "泰隆" },
        ["Taric"] = new[] { "宝石", "塔里克" },
        ["Teemo"] = new[] { "提莫" },
        ["Thresh"] = new[] { "锤石" },
        ["Tristana"] = new[] { "小炮", "崔丝塔娜" },
        ["Trundle"] = new[] { "巨魔", "特朗德尔" },
        ["Tryndamere"] = new[] { "蛮王", "泰达米尔" },
        ["TwistedFate"] = new[] { "卡牌", "崔斯特" },
        ["Twitch"] = new[] { "老鼠", "图奇" },
        ["Udyr"] = new[] { "乌迪尔" },
        ["Urgot"] = new[] { "厄加特" },
        ["Varus"] = new[] { "韦鲁斯", "维鲁斯" },
        ["Vayne"] = new[] { "vn", "薇恩" },
        ["Veigar"] = new[] { "小法", "维迦" },
        ["Velkoz"] = new[] { "大眼", "维克兹" },
        ["Vex"] = new[] { "薇古丝" },
        ["Vi"] = new[] { "蔚" },
        ["Viego"] = new[] { "佛耶戈", "破败王" },
        ["Viktor"] = new[] { "维克托", "三只手" },
        ["Vladimir"] = new[] { "吸血鬼", "弗拉基米尔" },
        ["Volibear"] = new[] { "狗熊", "沃利贝尔" },
        ["Warwick"] = new[] { "狼人", "沃里克" },
        ["Xayah"] = new[] { "霞" },
        ["Xerath"] = new[] { "泽拉斯" },
        ["XinZhao"] = new[] { "赵信", "菊花信" },
        ["Yasuo"] = new[] { "亚索", "压缩", "快乐风男" },
        ["Yone"] = new[] { "永恩" },
        ["Yorick"] = new[] { "掘墓", "约里克" },
        ["Yuumi"] = new[] { "猫咪", "悠米" },
        ["Zac"] = new[] { "扎克" },
        ["Zed"] = new[] { "劫" },
        ["Zeri"] = new[] { "泽丽" },
        ["Ziggs"] = new[] { "炸弹人", "吉格斯" },
        ["Zilean"] = new[] { "基兰", "时光老头" },
        ["Zoe"] = new[] { "佐伊" },
        ["Zyra"] = new[] { "婕拉" }
    };

    private sealed class ChampionCatalogWrapper
    {
        public string Version { get; set; } = string.Empty;
        public List<ChampionCatalogEntry> Champions { get; set; } = new();
    }

    private sealed class ItemCatalogWrapper
    {
        public string Version { get; set; } = string.Empty;
        public Dictionary<string, ItemCatalogEntry> Items { get; set; } = new();
    }

    private sealed class AugmentCatalogWrapper
    {
        public Dictionary<string, AugmentCatalogEntry> Augments { get; set; } = new();
    }

    public string AppDataDir { get; }
    public string CacheDir { get; }
    public string SettingsPath { get; }
    public string TierListCachePath { get; }
    public string HeroAugmentBundleCachePath { get; }
    public IReadOnlyList<ChampionCatalogEntry> Champions { get; }
    public IReadOnlyDictionary<string, ItemCatalogEntry> Items { get; }
    public IReadOnlyDictionary<string, AugmentCatalogEntry> Augments { get; }
    public IReadOnlyDictionary<string, AugmentCatalogEntry> AugmentsByName
    {
        get
        {
            EnsureHeroAugmentBundleLoaded();
            return Volatile.Read(ref _augmentsByName);
        }
    }

    public IReadOnlyList<string> AllKnownAugmentNames
    {
        get
        {
            EnsureHeroAugmentBundleLoaded();
            return Volatile.Read(ref _allKnownAugmentNames);
        }
    }

    private readonly Dictionary<string, string> _itemNameToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _augmentNameToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AramkitHeroGuide> _guides = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _guideLock = new();
    private readonly object _heroBundleLock = new();
    private volatile bool _guidesLoaded;
    private volatile bool _heroBundleLoaded;
    private int _warmupStarted;
    private string? _cachedCdnBaseUrl;

    private Dictionary<string, AugmentCatalogEntry> _augmentsByName;
    private List<string> _allKnownAugmentNames;
    private Dictionary<int, IReadOnlyDictionary<string, HeroAugmentStatEntry>> _heroAugmentStats = new();
    private Dictionary<int, HeroStatMetaEntry> _heroStatMeta = new();
    private HeroAugmentBundle? _heroAugmentBundle;

    public int CurrentHeroAugmentSeq
    {
        get
        {
            EnsureHeroAugmentBundleLoaded();
            return Volatile.Read(ref _heroAugmentBundle)?.Seq ?? 0;
        }
    }

    public string? HeroAugmentSnapshotInfo
    {
        get
        {
            EnsureHeroAugmentBundleLoaded();
            HeroAugmentBundle? b = Volatile.Read(ref _heroAugmentBundle);
            return b is null ? null : $"Patch {b.Patch} · seq {b.Seq} · {b.SnapshotAt}";
        }
    }

    public CatalogService(string? customAppDataDir = null)
    {
        AppDataDir = customAppDataDir ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HexGem");
        CacheDir = Path.Combine(AppDataDir, "cache");
        SettingsPath = Path.Combine(AppDataDir, "settings.json");
        TierListCachePath = Path.Combine(CacheDir, "tierlist.json");
        HeroAugmentBundleCachePath = Path.Combine(CacheDir, "hero_augments_bundle.json");

        IReadOnlyList<ChampionCatalogEntry> champs = Array.Empty<ChampionCatalogEntry>();
        IReadOnlyDictionary<string, ItemCatalogEntry> items = new Dictionary<string, ItemCatalogEntry>();
        IReadOnlyDictionary<string, AugmentCatalogEntry> augs = new Dictionary<string, AugmentCatalogEntry>();
        System.Threading.Tasks.Parallel.Invoke(
            () => champs = LoadChampions(),
            () => items = LoadItems(),
            () => augs = LoadAugments());

        Champions = champs;
        Items = items;
        Augments = augs;

        var augByName = new Dictionary<string, AugmentCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        // Prefer entries that carry ARAMKit global winrates and 4-digit IDs
        foreach (var kv in Augments
                     .OrderByDescending(k => !string.IsNullOrWhiteSpace(k.Value.GlobalWinRate))
                     .ThenByDescending(k => k.Key.Length))
        {
            if (string.IsNullOrWhiteSpace(kv.Value.Name)) continue;
            string trimmed = kv.Value.Name.Trim();
            _augmentNameToId.TryAdd(trimmed, kv.Key);
            augByName.TryAdd(trimmed, kv.Value);
        }
        _augmentsByName = augByName;
        _allKnownAugmentNames = augByName.Keys.ToList();

        foreach (var kv in Items)
        {
            if (!string.IsNullOrWhiteSpace(kv.Value.Name))
                _itemNameToId.TryAdd(kv.Value.Name.Trim(), kv.Key);
        }
    }

    /// <summary>
    /// Pre-warms heavy embedded bundles (hero guides, hero-augment stats, augment combos) in parallel
    /// on background threads so MainWindow renders immediately without UI-thread JSON parsing stalls.
    /// </summary>
    public void WarmupHeavyDataInBackground()
    {
        if (Interlocked.Exchange(ref _warmupStarted, 1) != 0) return;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            System.Threading.Tasks.Parallel.Invoke(
                EnsureGuidesLoaded,
                EnsureHeroAugmentBundleLoaded,
                EnsureAugmentCombosLoaded);
        });
    }

    /// <summary>
    /// Resolves a genuine PNG icon URL for an augment from the CommunityDragon catalog.
    /// Avoids ARAMKit's WebP-disguised-as-PNG assets that fail in native WPF BitmapImage.
    /// </summary>
    public string? ResolveAugmentIconUrl(string? augmentId, string? augmentName, string? rawUrl = null)
    {
        // 1. Direct ID lookup
        if (!string.IsNullOrWhiteSpace(augmentId) &&
            Augments.TryGetValue(augmentId.Trim(), out AugmentCatalogEntry? byId))
        {
            if (!string.IsNullOrWhiteSpace(byId.Icon)) return byId.Icon;
            if (!string.IsNullOrWhiteSpace(byId.IconFallback)) return byId.IconFallback;
        }

        // 2. Extract numeric ID from rawUrl (e.g. ".../assets/augments/2095.png" for ak-high-roller)
        if (!string.IsNullOrWhiteSpace(rawUrl))
        {
            Match m = Regex.Match(rawUrl, @"/augments/(?<num>\d+)\.png", RegexOptions.IgnoreCase);
            if (m.Success && Augments.TryGetValue(m.Groups["num"].Value, out AugmentCatalogEntry? byUrlId))
            {
                if (!string.IsNullOrWhiteSpace(byUrlId.Icon)) return byUrlId.Icon;
                if (!string.IsNullOrWhiteSpace(byUrlId.IconFallback)) return byUrlId.IconFallback;
            }
        }

        // 3. Chinese name lookup (e.g. "秘术冲拳", "掷骰狂人")
        if (!string.IsNullOrWhiteSpace(augmentName) &&
            _augmentNameToId.TryGetValue(augmentName.Trim(), out string? matchedId) &&
            Augments.TryGetValue(matchedId, out AugmentCatalogEntry? byName))
        {
            if (!string.IsNullOrWhiteSpace(byName.Icon)) return byName.Icon;
            if (!string.IsNullOrWhiteSpace(byName.IconFallback)) return byName.IconFallback;
        }

        // 4. Only keep rawUrl if it uses a real CDragon asset filename (not numeric WebP)
        if (!string.IsNullOrWhiteSpace(rawUrl) &&
            !Regex.IsMatch(rawUrl, @"/augments/\d+\.png$", RegexOptions.IgnoreCase))
        {
            return rawUrl;
        }

        return null;
    }

    /// <summary>
    /// Resolves a genuine Data Dragon PNG icon URL for an item by ID (including 6-digit ARAM/Arena variants)
    /// or Chinese item name (e.g. plain-text starting items like "短剑").
    /// </summary>
    public string? ResolveItemIconUrl(string? itemId, string? itemName, string? rawUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(itemId))
        {
            string digits = new string(itemId.Where(char.IsDigit).ToArray());
            if (digits.Length > 0)
            {
                if (Items.TryGetValue(digits, out ItemCatalogEntry? exact) && !string.IsNullOrWhiteSpace(exact.Icon))
                    return exact.Icon;

                if (int.TryParse(digits, out int num) && num >= 10000)
                {
                    string baseId = (num % 10000).ToString();
                    if (Items.TryGetValue(baseId, out ItemCatalogEntry? baseEntry) && !string.IsNullOrWhiteSpace(baseEntry.Icon))
                        return baseEntry.Icon;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(itemName) &&
            _itemNameToId.TryGetValue(itemName.Trim(), out string? resolvedId) &&
            Items.TryGetValue(resolvedId, out ItemCatalogEntry? byName) &&
            !string.IsNullOrWhiteSpace(byName.Icon))
        {
            return byName.Icon;
        }

        // Avoid ARAMKit WebP-disguised-as-PNG item URLs when possible
        if (!string.IsNullOrWhiteSpace(rawUrl) &&
            !rawUrl.Contains("aramkit.cdqyfdbymn.me/assets/items/", StringComparison.OrdinalIgnoreCase))
        {
            return rawUrl;
        }

        return null;
    }

    public ClientSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                ClientSettings? loaded = JsonSerializer.Deserialize<ClientSettings>(
                    File.ReadAllText(SettingsPath), JsonOpts);
                if (loaded is not null)
                {
                    loaded.Opacity = Math.Clamp(loaded.Opacity, 0.4, 1.0);
                    return loaded;
                }
            }
        }
        catch { }
        return new ClientSettings();
    }

    public void SaveSettings(ClientSettings settings)
    {
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOpts));
    }

    public AramkitHeroGuide? GetCachedGuide(string championId)
    {
        if (string.IsNullOrWhiteSpace(championId)) return null;
        EnsureGuidesLoaded();
        lock (_guideLock)
        {
            return _guides.TryGetValue(championId.Trim().ToLowerInvariant(), out AramkitHeroGuide? g) ? g : null;
        }
    }

    public bool IsGuideCacheStale(string championId, TimeSpan maxAge)
    {
        if (string.IsNullOrWhiteSpace(championId)) return true;
        try
        {
            string file = Path.Combine(CacheDir, $"{championId.Trim().ToLowerInvariant()}.json");
            if (!File.Exists(file)) return true;
            return DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > maxAge;
        }
        catch
        {
            return true;
        }
    }

    public void SaveGuideToCache(AramkitHeroGuide guide)
    {
        if (string.IsNullOrWhiteSpace(guide.ChampionId)) return;
        EnsureGuidesLoaded();
        string key = guide.ChampionId.Trim().ToLowerInvariant();
        lock (_guideLock)
        {
            _guides[key] = guide;
        }

        try
        {
            Directory.CreateDirectory(CacheDir);
            string file = Path.Combine(CacheDir, $"{key}.json");
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(guide, CompactJsonOpts));
            File.Move(tmp, file, overwrite: true);
        }
        catch { }
    }

    public void SaveTierListCache(IReadOnlyList<AramkitTierListEntry> entries)
    {
        if (entries.Count == 0) return;
        try
        {
            Directory.CreateDirectory(CacheDir);
            var payload = new TierListCachePayload
            {
                FetchedAtUtc = DateTime.UtcNow,
                Entries = entries.ToList()
            };
            string tmp = TierListCachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(payload, CompactJsonOpts));
            File.Move(tmp, TierListCachePath, overwrite: true);
        }
        catch { }
    }

    public TierListCachePayload? LoadTierListCache()
    {
        try
        {
            if (!File.Exists(TierListCachePath)) return null;
            return JsonSerializer.Deserialize<TierListCachePayload>(
                File.ReadAllText(TierListCachePath), JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    public string GetProfileIconUrl(int profileIconId)
    {
        if (profileIconId <= 0) profileIconId = 29;
        if (_cachedCdnBaseUrl is null)
        {
            string cdnBase = "https://ddragon.leagueoflegends.com/cdn/16.23.1";
            string? sample = Champions.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Icon))?.Icon;
            if (!string.IsNullOrWhiteSpace(sample))
            {
                Match m = Regex.Match(sample, @"^(https://ddragon\.leagueoflegends\.com/cdn/[^/]+)", RegexOptions.IgnoreCase);
                if (m.Success) cdnBase = m.Groups[1].Value;
            }
            _cachedCdnBaseUrl = cdnBase;
        }
        return $"{_cachedCdnBaseUrl}/img/profileicon/{profileIconId}.png";
    }

    public ChampionCatalogEntry? FindByKey(int key) =>
        Champions.FirstOrDefault(c => c.Key == key);

    public ChampionCatalogEntry? FindByIdentifier(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return null;
        string q = identifier.Trim();
        if (int.TryParse(q, out int keyNum)) return FindByKey(keyNum);

        ChampionCatalogEntry? exact = Champions.FirstOrDefault(c =>
            string.Equals(c.Id, q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Name, q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Title, q, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        foreach (var kv in ChampionAliases)
        {
            if (kv.Value.Any(a => string.Equals(a, q, StringComparison.OrdinalIgnoreCase)))
                return Champions.FirstOrDefault(c => string.Equals(c.Id, kv.Key, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    public IReadOnlyList<ChampionCatalogEntry> Search(string? query)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return Champions;

        var scored = new List<(ChampionCatalogEntry Entry, int Score)>();
        foreach (ChampionCatalogEntry c in Champions)
        {
            int score = 0;
            if (string.Equals(c.Name, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Id, q, StringComparison.OrdinalIgnoreCase))
            {
                score = 100;
            }
            else if (ChampionAliases.TryGetValue(c.Id, out string[]? aliases) &&
                     aliases.Any(a => string.Equals(a, q, StringComparison.OrdinalIgnoreCase)))
            {
                score = 95;
            }
            else if (c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     c.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                score = 75;
            }
            else if (ChampionAliases.TryGetValue(c.Id, out string[]? aliases2) &&
                     aliases2.Any(a => a.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                score = 70;
            }

            if (score > 0) scored.Add((c, score));
        }

        return scored.OrderByDescending(x => x.Score).ThenBy(x => x.Entry.Key).Select(x => x.Entry).ToList();
    }

    private static T? DeserializeEmbeddedResource<T>(string resourceName)
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        using Stream? gzStream = asm.GetManifestResourceStream(resourceName + ".gz");
        if (gzStream is not null)
        {
            using var gzip = new GZipStream(gzStream, CompressionMode.Decompress);
            return JsonSerializer.Deserialize<T>(gzip, JsonOpts);
        }

        using Stream? stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null) return default;
        return JsonSerializer.Deserialize<T>(stream, JsonOpts);
    }

    private static IReadOnlyList<ChampionCatalogEntry> LoadChampions()
    {
        return DeserializeEmbeddedResource<ChampionCatalogWrapper>("HexGem.Resources.champions.json")?.Champions
               ?? (IReadOnlyList<ChampionCatalogEntry>)Array.Empty<ChampionCatalogEntry>();
    }

    private static IReadOnlyDictionary<string, ItemCatalogEntry> LoadItems()
    {
        return DeserializeEmbeddedResource<ItemCatalogWrapper>("HexGem.Resources.items.json")?.Items
               ?? new Dictionary<string, ItemCatalogEntry>();
    }

    private static IReadOnlyDictionary<string, AugmentCatalogEntry> LoadAugments()
    {
        return DeserializeEmbeddedResource<AugmentCatalogWrapper>("HexGem.Resources.augments.json")?.Augments
               ?? new Dictionary<string, AugmentCatalogEntry>();
    }

    private void EnsureGuidesLoaded()
    {
        if (_guidesLoaded) return;
        lock (_guideLock)
        {
            if (_guidesLoaded) return;
            LoadEmbeddedGuidesUnsafe();
            LoadDiskCachedGuidesUnsafe();
            _guidesLoaded = true;
        }
    }

    private void LoadEmbeddedGuidesUnsafe()
    {
        try
        {
            var dict = DeserializeEmbeddedResource<Dictionary<string, AramkitHeroGuide>>("HexGem.Resources.aramkit_bundle.json");
            if (dict is null) return;
            foreach (var kv in dict)
                _guides[kv.Key.ToLowerInvariant()] = kv.Value;
        }
        catch { }
    }

    private static readonly IReadOnlyDictionary<string, HeroAugmentStatEntry> EmptyHeroAugmentStats =
        new Dictionary<string, HeroAugmentStatEntry>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, HeroAugmentStatEntry> GetHeroAugmentStats(int championKey)
    {
        if (championKey <= 0) return EmptyHeroAugmentStats;
        EnsureHeroAugmentBundleLoaded();
        var map = Volatile.Read(ref _heroAugmentStats);
        return map.TryGetValue(championKey, out var stats) ? stats : EmptyHeroAugmentStats;
    }

    public HeroStatMetaEntry? GetHeroStatMeta(int championKey)
    {
        if (championKey <= 0) return null;
        EnsureHeroAugmentBundleLoaded();
        var map = Volatile.Read(ref _heroStatMeta);
        return map.TryGetValue(championKey, out var meta) ? meta : null;
    }

    public void SaveHeroAugmentBundleCache(HeroAugmentBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        try
        {
            Directory.CreateDirectory(CacheDir);
            string tmp = HeroAugmentBundleCachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(bundle, CompactJsonOpts));
            File.Move(tmp, HeroAugmentBundleCachePath, overwrite: true);
        }
        catch { }
    }

    public void ApplyHeroAugmentBundle(HeroAugmentBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        lock (_heroBundleLock)
        {
            var nextAugByName = new Dictionary<string, AugmentCatalogEntry>(_augmentsByName, StringComparer.OrdinalIgnoreCase);
            var existingNormalized = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in nextAugByName)
            {
                string norm = AugmentMatcher.Normalize(kv.Key);
                if (norm.Length == 0) continue;
                if (!existingNormalized.ContainsKey(norm) || !string.IsNullOrWhiteSpace(kv.Value.GlobalWinRate))
                    existingNormalized[norm] = kv.Key;
            }

            foreach (var (id, meta) in bundle.Augments)
            {
                if (string.IsNullOrWhiteSpace(id) || meta is null || string.IsNullOrWhiteSpace(meta.Name))
                    continue;

                string trimmed = meta.Name.Trim();
                string norm = AugmentMatcher.Normalize(trimmed);
                if (norm.Length > 0 && !existingNormalized.ContainsKey(norm) && !nextAugByName.ContainsKey(trimmed))
                {
                    existingNormalized[norm] = trimmed;
                    nextAugByName[trimmed] = new AugmentCatalogEntry
                    {
                        Id = id,
                        Name = trimmed,
                        Icon = string.Empty,
                        IconFallback = string.Empty
                    };
                }
            }

            var nextHeroes = new Dictionary<int, HeroStatMetaEntry>();
            foreach (var (hk, hv) in bundle.Heroes)
            {
                if (int.TryParse(hk, out int champKey) && hv is not null)
                    nextHeroes[champKey] = hv;
            }

            var nextHeroAugs = new Dictionary<int, IReadOnlyDictionary<string, HeroAugmentStatEntry>>();
            var weightedByNorm = new Dictionary<string, (double WSum, double PSum, long GSum, string DisplayName, string Id)>(StringComparer.Ordinal);

            foreach (var (heroKeyStr, augMap) in bundle.HeroAugments)
            {
                if (!int.TryParse(heroKeyStr, out int champKey) || augMap is null)
                    continue;

                var perHero = new Dictionary<string, HeroAugmentStatEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var (augId, tuple) in augMap)
                {
                    if (tuple is null || tuple.Length < 3) continue;

                    string augName = bundle.Augments.TryGetValue(augId, out HeroAugmentMetaEntry? meta) && !string.IsNullOrWhiteSpace(meta.Name)
                        ? meta.Name.Trim()
                        : augId;
                    string? rarity = meta?.Rarity;
                    int games = (int)Math.Round(tuple[2]);

                    var entry = new HeroAugmentStatEntry(
                        AugmentId: augId,
                        AugmentName: augName,
                        Rarity: rarity,
                        WinRatePct: tuple[0],
                        PickRatePct: tuple[1],
                        Games: games,
                        IsLowSample: tuple.Length > 3 && tuple[3] != 0);

                    perHero[augId] = entry;
                    if (!string.IsNullOrWhiteSpace(augName))
                    {
                        perHero[augName] = entry;
                        string normName = AugmentMatcher.Normalize(augName);
                        if (normName.Length > 0)
                        {
                            perHero[normName] = entry;
                            if (games > 0 && tuple[0] > 0)
                            {
                                weightedByNorm.TryGetValue(normName, out var cur);
                                weightedByNorm[normName] = (
                                    cur.WSum + tuple[0] * games,
                                    cur.PSum + Math.Max(0, tuple[1]) * games,
                                    cur.GSum + games,
                                    string.IsNullOrEmpty(cur.DisplayName) ? augName : cur.DisplayName,
                                    string.IsNullOrEmpty(cur.Id) ? augId : cur.Id);
                            }
                        }
                    }
                }

                nextHeroAugs[champKey] = perHero;
            }

            // Backfill missing GlobalWinRate entries (e.g. skill-targeting augments absent on some champions)
            // using game-weighted global averages across all heroes.
            foreach (var (normName, sums) in weightedByNorm)
            {
                if (sums.GSum <= 0) continue;
                string winText = $"{(sums.WSum / sums.GSum).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}%";
                double avgPick = sums.PSum / sums.GSum;
                string? pickText = avgPick > 0 ? $"{avgPick.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}%" : null;

                if (existingNormalized.TryGetValue(normName, out string? existingKey) &&
                    nextAugByName.TryGetValue(existingKey, out AugmentCatalogEntry? existing))
                {
                    bool needWin = string.IsNullOrWhiteSpace(existing.GlobalWinRate);
                    bool needPick = string.IsNullOrWhiteSpace(existing.GlobalPickRate) && pickText is not null;
                    if (needWin || needPick)
                    {
                        nextAugByName[existingKey] = new AugmentCatalogEntry
                        {
                            Id = existing.Id,
                            Name = existing.Name,
                            Icon = existing.Icon,
                            IconFallback = existing.IconFallback,
                            GlobalWinRate = needWin ? winText : existing.GlobalWinRate,
                            GlobalPickRate = needPick ? pickText : existing.GlobalPickRate,
                            GlobalTier = existing.GlobalTier
                        };
                    }
                }
                else
                {
                    existingNormalized[normName] = sums.DisplayName;
                    nextAugByName[sums.DisplayName] = new AugmentCatalogEntry
                    {
                        Id = sums.Id,
                        Name = sums.DisplayName,
                        GlobalWinRate = winText,
                        GlobalPickRate = pickText
                    };
                }
            }

            Volatile.Write(ref _augmentsByName, nextAugByName);
            Volatile.Write(ref _allKnownAugmentNames, nextAugByName.Keys.ToList());
            Volatile.Write(ref _heroStatMeta, nextHeroes);
            Volatile.Write(ref _heroAugmentStats, nextHeroAugs);
            Volatile.Write(ref _heroAugmentBundle, bundle);
        }
    }

    /// <summary>
    /// Fills any missing global winrate/pickrate/tier entries from live ARAMKit <c>augment-rankings.json</c>.
    /// </summary>
    public void MergeGlobalAugmentRankings(IEnumerable<AramkitGlobalAugmentStat> stats)
    {
        if (stats is null) return;
        EnsureHeroAugmentBundleLoaded();
        var incoming = stats.Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrWhiteSpace(s.WinRateText)).ToList();
        if (incoming.Count == 0) return;

        lock (_heroBundleLock)
        {
            var nextAugByName = new Dictionary<string, AugmentCatalogEntry>(_augmentsByName, StringComparer.OrdinalIgnoreCase);
            var keyByNorm = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in nextAugByName)
            {
                string norm = AugmentMatcher.Normalize(kv.Key);
                if (norm.Length == 0) continue;
                if (!keyByNorm.ContainsKey(norm) || !string.IsNullOrWhiteSpace(kv.Value.GlobalWinRate))
                    keyByNorm[norm] = kv.Key;
            }

            bool changed = false;
            foreach (AramkitGlobalAugmentStat stat in incoming)
            {
                string trimmed = stat.Name.Trim();
                string norm = AugmentMatcher.Normalize(trimmed);
                if (norm.Length == 0) continue;

                if (keyByNorm.TryGetValue(norm, out string? existingKey) &&
                    nextAugByName.TryGetValue(existingKey, out AugmentCatalogEntry? existing))
                {
                    bool needWin = string.IsNullOrWhiteSpace(existing.GlobalWinRate);
                    bool needPick = string.IsNullOrWhiteSpace(existing.GlobalPickRate) && !string.IsNullOrWhiteSpace(stat.PickRateText);
                    bool needTier = string.IsNullOrWhiteSpace(existing.GlobalTier) && !string.IsNullOrWhiteSpace(stat.Tier);
                    if (needWin || needPick || needTier)
                    {
                        nextAugByName[existingKey] = new AugmentCatalogEntry
                        {
                            Id = existing.Id,
                            Name = existing.Name,
                            Icon = existing.Icon,
                            IconFallback = existing.IconFallback,
                            GlobalWinRate = needWin ? stat.WinRateText : existing.GlobalWinRate,
                            GlobalPickRate = needPick ? stat.PickRateText : existing.GlobalPickRate,
                            GlobalTier = needTier ? stat.Tier : existing.GlobalTier
                        };
                        changed = true;
                    }
                }
                else
                {
                    keyByNorm[norm] = trimmed;
                    nextAugByName[trimmed] = new AugmentCatalogEntry
                    {
                        Id = stat.AugmentId,
                        Name = trimmed,
                        GlobalWinRate = stat.WinRateText,
                        GlobalPickRate = stat.PickRateText,
                        GlobalTier = stat.Tier
                    };
                    changed = true;
                }
            }

            if (changed)
            {
                Volatile.Write(ref _augmentsByName, nextAugByName);
                Volatile.Write(ref _allKnownAugmentNames, nextAugByName.Keys.ToList());
            }
        }
    }

    /// <summary>
    /// Merges per-champion ARAMKit <c>champion-details/{championKey}.json</c> stats strictly for augments
    /// absent from the hero's existing <c>aramhex</c> map (preserving high-sample Priority 1 data).
    /// </summary>
    public void MergeHeroAugmentGapStats(int championKey, IEnumerable<HeroAugmentStatEntry> aramkitEntries)
    {
        if (championKey <= 0 || aramkitEntries is null) return;
        EnsureHeroAugmentBundleLoaded();
        var incoming = aramkitEntries.Where(e => e is not null && !string.IsNullOrWhiteSpace(e.AugmentName) && e.WinRatePct > 0).ToList();
        if (incoming.Count == 0) return;

        lock (_heroBundleLock)
        {
            var nextHeroAugs = new Dictionary<int, IReadOnlyDictionary<string, HeroAugmentStatEntry>>(_heroAugmentStats);
            var perHero = nextHeroAugs.TryGetValue(championKey, out var existingPerHero)
                ? new Dictionary<string, HeroAugmentStatEntry>(existingPerHero, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, HeroAugmentStatEntry>(StringComparer.OrdinalIgnoreCase);

            var nextAugByName = new Dictionary<string, AugmentCatalogEntry>(_augmentsByName, StringComparer.OrdinalIgnoreCase);
            bool heroChanged = false;
            bool catalogChanged = false;

            foreach (HeroAugmentStatEntry entry in incoming)
            {
                string trimmed = entry.AugmentName.Trim();
                string norm = AugmentMatcher.Normalize(trimmed);
                if (norm.Length == 0) continue;

                bool alreadyExists = (!string.IsNullOrWhiteSpace(entry.AugmentId) && perHero.ContainsKey(entry.AugmentId))
                    || perHero.ContainsKey(trimmed)
                    || perHero.ContainsKey(norm);

                if (!alreadyExists)
                {
                    if (!string.IsNullOrWhiteSpace(entry.AugmentId))
                        perHero[entry.AugmentId] = entry;
                    perHero[trimmed] = entry;
                    perHero[norm] = entry;
                    heroChanged = true;
                }

                if (!nextAugByName.ContainsKey(trimmed))
                {
                    nextAugByName[trimmed] = new AugmentCatalogEntry
                    {
                        Id = entry.AugmentId,
                        Name = trimmed
                    };
                    catalogChanged = true;
                }
            }

            if (heroChanged)
            {
                nextHeroAugs[championKey] = perHero;
                Volatile.Write(ref _heroAugmentStats, nextHeroAugs);
            }

            if (catalogChanged)
            {
                Volatile.Write(ref _augmentsByName, nextAugByName);
                Volatile.Write(ref _allKnownAugmentNames, nextAugByName.Keys.ToList());
            }
        }
    }

    private void EnsureHeroAugmentBundleLoaded()
    {
        if (_heroBundleLoaded) return;
        lock (_heroBundleLock)
        {
            if (_heroBundleLoaded) return;
            HeroAugmentBundle? embedded = TryLoadEmbeddedHeroAugmentBundle();
            HeroAugmentBundle? cached = TryLoadCachedHeroAugmentBundle();

            HeroAugmentBundle? chosen =
                cached is not null && (embedded is null || cached.Seq >= embedded.Seq)
                    ? cached
                    : embedded;

            if (chosen is not null)
                ApplyHeroAugmentBundle(chosen);
            _heroBundleLoaded = true;
        }
    }

    private static HeroAugmentBundle? TryLoadEmbeddedHeroAugmentBundle()
    {
        try
        {
            return DeserializeEmbeddedResource<HeroAugmentBundle>("HexGem.Resources.hero_augments_bundle.json");
        }
        catch { return null; }
    }

    private HeroAugmentBundle? TryLoadCachedHeroAugmentBundle()
    {
        try
        {
            if (!File.Exists(HeroAugmentBundleCachePath)) return null;
            using FileStream fs = File.OpenRead(HeroAugmentBundleCachePath);
            return JsonSerializer.Deserialize<HeroAugmentBundle>(fs, JsonOpts);
        }
        catch { return null; }
    }

    private void LoadDiskCachedGuidesUnsafe()
    {
        if (!Directory.Exists(CacheDir)) return;
        foreach (string file in Directory.EnumerateFiles(CacheDir, "*.json"))
        {
            string fileName = Path.GetFileName(file);
            if (string.Equals(fileName, "tierlist.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "hero_augments_bundle.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "augment_combos_bundle.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "leaderboards_snapshot.json", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using FileStream fs = File.OpenRead(file);
                AramkitHeroGuide? guide = JsonSerializer.Deserialize<AramkitHeroGuide>(fs, JsonOpts);
                if (guide is not null && !string.IsNullOrWhiteSpace(guide.ChampionId))
                    _guides[guide.ChampionId.ToLowerInvariant()] = guide;
            }
            catch { }
        }
    }
}
