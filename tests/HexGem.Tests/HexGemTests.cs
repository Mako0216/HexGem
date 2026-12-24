using HexGem.Models;
using HexGem.Services;
using HexGem.ViewModels;
using Xunit;

namespace HexGem.Tests;

public class HexGemTests
{
    [Fact]
    public void ParseLockfile_ParsesStandardFiveFields()
    {
        LcuCredentials? creds = GameDetectorService.ParseLockfile("LeagueClient:1234:56789:token_abc:https");
        Assert.NotNull(creds);
        Assert.Equal(1234, creds.Pid);
        Assert.Equal(56789, creds.Port);
        Assert.Equal("token_abc", creds.Password);
        Assert.Equal("https", creds.Protocol);
    }

    [Fact]
    public void ParseCommandLine_ExtractsAppPortAndToken()
    {
        const string cmd = "\"D:\\WeGameApps\\英雄联盟\\LeagueClient\\LeagueClientUx.exe\" --app-port=54321 --remoting-auth-token=xyz987";
        LcuCredentials? creds = GameDetectorService.ParseCommandLine(cmd);
        Assert.NotNull(creds);
        Assert.Equal(54321, creds.Port);
        Assert.Equal("xyz987", creds.Password);
    }

    [Fact]
    public void ParseChampSelectJson_DetectsLockedAndHoveredChampions()
    {
        const string lockedJson = """
        {
          "localPlayerCellId": 1,
          "myTeam": [
            { "cellId": 0, "championId": 99, "championPickIntent": 0 },
            { "cellId": 1, "championId": 157, "championPickIntent": 0 }
          ]
        }
        """;
        var locked = GameDetectorService.ParseChampSelectJson(lockedJson);
        Assert.NotNull(locked);
        Assert.Equal(157, locked.Value.ChampionKey);
        Assert.True(locked.Value.IsLockedIn);

        const string hoverJson = """
        {
          "localPlayerCellId": 0,
          "myTeam": [
            { "cellId": 0, "championId": 0, "championPickIntent": 81 }
          ]
        }
        """;
        var hovered = GameDetectorService.ParseChampSelectJson(hoverJson);
        Assert.NotNull(hovered);
        Assert.Equal(81, hovered.Value.ChampionKey);
        Assert.False(hovered.Value.IsLockedIn);
    }

    [Fact]
    public void ParseLiveGameJson_ExtractsChampionIdAndGameMetadata()
    {
        const string liveJson = """
        {
          "activePlayer": { "riotId": "Summoner#CN1", "summonerName": "Summoner" },
          "allPlayers": [
            {
              "riotId": "Summoner#CN1",
              "championName": "探险家",
              "rawChampionName": "game_character_displayname_Ezreal",
              "items": [{ "itemID": 3004 }, { "itemID": 3078 }]
            }
          ],
          "gameData": { "gameMode": "ARAM", "gameTime": 325.4 }
        }
        """;
        LiveGameParsed? parsed = GameDetectorService.ParseLiveGameJson(liveJson);
        Assert.NotNull(parsed);
        Assert.Equal("Ezreal", parsed.RawChampionId);
        Assert.Equal("探险家", parsed.LocalizedChampionName);
        Assert.Equal("ARAM", parsed.GameMode);
        Assert.Equal(325.4, parsed.GameTime, precision: 2);
    }

    [Fact]
    public void AramkitParser_ExtractsStatsBuildsAugmentsTelemetryAndTraps()
    {
        const string sampleHtml = """
        <script type="application/ld+json">{"@context":"https://schema.org","@type":"FAQPage","mainEntity":[{"@type":"Question","name":"亚索海克斯大乱斗哪些强化符文是陷阱？","acceptedAnswer":{"@type":"Answer","text":"急速之追求；大师铸就"}}]}</script>
        <div class="splashhead">
          <h1 class="title">亚索（疾风剑豪）海克斯大乱斗出装攻略</h1>
          <div class="statline">
            <span class="stat">排行 <b>#1</b></span>
            <span class="stat">层级 <b><span class="badge b-up">S</span></b></span>
            <span class="stat">胜率 <b class="g-reen">58.5%</b><span class="srctag">主源 aramkit</span></span>
            <span class="stat">选取率 <b>13.1%</b></span>
            <span class="stat">输出伤害 <b class="g-reen">+2.5%</b></span>
          </div>
        </div>
        <div class="digest"><b>亚索</b> 排名第 1，胜率 58.5%。</div>
        <div class="panel"><h2>常规出装<span class="en">BUILD</span></h2>
          <p>技能加点：<b class="gold">主E副Q</b></p>
          <div class="buildflow">
            <a class="chip" href="/items/3430" title="毁坏仪式"><img src="/assets/items/3430.png">毁坏仪式</a>
            <a class="chip" href="/items/223031" title="无尽之刃"><img src="/assets/items/223031.png">无尽之刃</a>
          </div>
          <div class="grouplbl">备选装备</div><div class="chips"><a class="chip" href="/items/223153" title="破败王者之刃"><img src="/assets/items/223153.png">破败王者之刃</a></div>
        </div>
        <div class="panel"><h2>海克斯大乱斗平衡调整<span class="en">BALANCE</span></h2>
          <div class="faq"><h3>【W】风之障壁</h3><p>冷却时间改为 27 / 25 / 23 / 21 / 19。</p></div>
        </div>
        <div class="panel"><h2>强化符文推荐<span class="en">HEXTECH</span></h2>
          <div class="grouplbl"><span class="badge b-prismatic">棱彩海克斯</span></div>
          <div class="chips">
            <a class="chip" href="/augments/1058" title="秘术冲拳"><img src="/assets/augments/1058.png"><span class="no">#1</span><span>秘术冲拳</span><span class="star">★</span><small>看到就拿，无限击飞</small></a>
          </div>
        </div>
        <div class="panel"><h2>国服对局遥测<span class="en">TELEMETRY</span></h2>
          <div class="grouplbl">最优选择</div>
          <table><tbody><tr><td>最优核心出装</td><td>毁坏仪式、无尽之刃</td><td>65.6%</td><td>+7.1%</td></tr></tbody></table>
          <div class="grouplbl">高胜率核心三件套（对局遥测）</div>
          <div class="chips"><a class="chip" href="/items/223006" title="狂战士胫甲"><img src="/assets/items/223006.png">狂战士胫甲</a></div>
          <div class="grouplbl">起手装参考</div>
          <div class="chips">短剑 · <a class="chip" href="/items/223006">狂战士胫甲</a> · 暴风之剑</div>
          <div class="grouplbl">海克斯实测表现</div>
          <table><tbody><tr><td>1</td><td><a href="/augments/1058">秘术冲拳</a></td><td><span>T1</span></td><td>65.06%</td><td>28.66%</td></tr></tbody></table>
        </div>
        """;

        var parser = new AramkitTelemetryService();
        AramkitHeroGuide guide = parser.ParseHeroPage("yasuo", sampleHtml);

        Assert.Equal("亚索", guide.ChampionName);
        Assert.Equal("疾风剑豪", guide.ChampionTitle);
        Assert.Equal(1, guide.Header.Rank);
        Assert.Equal("S", guide.Header.Tier);
        Assert.Equal("58.5%", guide.Header.WinRate);
        Assert.Equal("主E副Q", guide.Build.SkillOrder);
        Assert.Equal(2, guide.Build.CoreItems.Count);
        Assert.Equal("https://aramkit.cdqyfdbymn.me/assets/items/3430.png", guide.Build.CoreItems[0].ImageUrl);
        Assert.Single(guide.Build.AlternativeItems);
        Assert.Single(guide.Balance);
        Assert.Single(guide.Augments);
        Assert.True(guide.Augments[0].Augments[0].IsStarred);
        Assert.Equal("看到就拿，无限击飞", guide.Augments[0].Augments[0].Note);
        Assert.Single(guide.Telemetry.HighWinrateCore);
        Assert.Equal(3, guide.Telemetry.StartingItems.Count);
        Assert.Equal("短剑", guide.Telemetry.StartingItems[0].Name);
        Assert.Equal("狂战士胫甲", guide.Telemetry.StartingItems[1].Name);
        Assert.Equal("223006", guide.Telemetry.StartingItems[1].Id);
        Assert.Equal("暴风之剑", guide.Telemetry.StartingItems[2].Name);
        Assert.Single(guide.Telemetry.AugmentPerformance);
        Assert.Equal("65.06%", guide.Telemetry.AugmentPerformance[0].WinRate);
        Assert.Equal(new[] { "急速之追求", "大师铸就" }, guide.TrapAugments);
    }

    [Fact]
    public void CatalogService_ResolvesGenuinePngIconsAndStaleness()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_test_" + Guid.NewGuid());
        var catalog = new CatalogService(tempDir);
        Assert.True(catalog.Champions.Count >= 170);
        Assert.True(catalog.Augments.Count >= 500);
        Assert.Equal("Yasuo", catalog.FindByIdentifier("快乐风男")?.Id);
        Assert.Equal("Ezreal", catalog.FindByIdentifier("ez")?.Id);
        Assert.Equal("LeeSin", catalog.FindByKey(64)?.Id);

        // Issue 1: WebP-disguised ARAMKit augment URLs resolve to genuine CDragon PNGs
        string? mysticIcon = catalog.ResolveAugmentIconUrl("1058", "秘术冲拳", "https://aramkit.cdqyfdbymn.me/assets/augments/1058.png");
        Assert.NotNull(mysticIcon);
        Assert.StartsWith("https://raw.communitydragon.org/", mysticIcon);
        Assert.EndsWith(".png", mysticIcon);

        string? highRollerIcon = catalog.ResolveAugmentIconUrl("ak-high-roller", "掷骰狂人", "https://aramkit.cdqyfdbymn.me/assets/augments/2095.png");
        Assert.NotNull(highRollerIcon);
        Assert.StartsWith("https://raw.communitydragon.org/", highRollerIcon);

        // Issue 2: Telemetry items without <img> or plain-text items resolve to genuine Data Dragon PNGs
        string? bootsIcon = catalog.ResolveItemIconUrl("223006", "狂战士胫甲", null);
        Assert.NotNull(bootsIcon);
        Assert.Contains("ddragon.leagueoflegends.com", bootsIcon);

        string? daggerIcon = catalog.ResolveItemIconUrl(null, "短剑", null);
        Assert.NotNull(daggerIcon);
        Assert.Contains("ddragon.leagueoflegends.com", daggerIcon);

        // Issue 3: Staleness check returns true when missing from disk cache
        Assert.True(catalog.IsGuideCacheStale("Yasuo", TimeSpan.FromHours(4)));

        AramkitHeroGuide? yasuoGuide = catalog.GetCachedGuide("Yasuo");
        Assert.NotNull(yasuoGuide);
        Assert.True(yasuoGuide!.Augments.Count >= 3);
        Assert.True(yasuoGuide.Build.CoreItems.Count >= 5);

        catalog.SaveGuideToCache(yasuoGuide);
        Assert.False(catalog.IsGuideCacheStale("Yasuo", TimeSpan.FromHours(4)));
    }

    [Fact]
    public void AugmentMatcher_EvaluatesOcrChoicesWithPickRatePriorityAndTraps()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_ocr_" + Guid.NewGuid()));
        AramkitHeroGuide? yasuo = catalog.GetCachedGuide("Yasuo");
        Assert.NotNull(yasuo);

        var matcher = new AugmentMatcher();

        // 1. Starred / #1 augment with high pick rate -> Special Recommended (slot 0)
        AugmentChoiceEvaluation mystic = matcher.EvaluateChoice(0, "秘 术 冲 拳", yasuo, catalog.AugmentsByName);
        Assert.Equal("秘术冲拳", mystic.MatchedName);
        Assert.True(mystic.IsSpecialRecommended);
        Assert.True(mystic.IsHeroSpecificWinRate);
        Assert.False(mystic.IsTrap);
        Assert.False(string.IsNullOrWhiteSpace(mystic.WinRateText));

        // 2. Augment NOT in hero's top-10 table still receives global ARAMKit winrate fallback (slot 1)
        AugmentCatalogEntry? globalCandidate = catalog.AugmentsByName.Values
            .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.GlobalWinRate) &&
                                 !(yasuo!.Telemetry.AugmentPerformance.Any(p => p.AugmentName == a.Name)));
        if (globalCandidate is not null)
        {
            AugmentChoiceEvaluation globalEval = matcher.EvaluateChoice(1, globalCandidate.Name, yasuo, catalog.AugmentsByName);
            Assert.Equal(globalCandidate.Name, globalEval.MatchedName);
            Assert.False(globalEval.IsHeroSpecificWinRate);
            Assert.Equal(globalCandidate.GlobalWinRate, globalEval.WinRateText);
        }

        // 3. Trap augment -> flagged IsTrap and NOT SpecialRecommended (slot 2)
        if (yasuo!.TrapAugments.Count > 0)
        {
            string trapName = yasuo.TrapAugments[0];
            AugmentChoiceEvaluation trapEval = matcher.EvaluateChoice(2, trapName, yasuo, catalog.AugmentsByName);
            Assert.Equal(trapName, trapEval.MatchedName);
            Assert.True(trapEval.IsTrap);
            Assert.False(trapEval.IsSpecialRecommended);
        }

        // 4. Fuzzy OCR match with punctuation variation
        AugmentChoiceEvaluation dd = matcher.EvaluateChoice(0, "升级 死亡之舞", yasuo, catalog.AugmentsByName);
        Assert.Equal("升级：死亡之舞", dd.MatchedName);

        // 5. Unrecognized OCR garbage must NEVER fall back to random top-3 augments
        AugmentChoiceEvaluation garbage = matcher.EvaluateChoice(1, "完全不存在的乱码字符串 XYZ", yasuo, catalog.AugmentsByName);
        Assert.Null(garbage.MatchedName);
        Assert.False(garbage.IsSpecialRecommended);
        Assert.False(garbage.IsTrap);
    }

    [Fact]
    public void AugmentScreenOcrService_Centers16By9OnUltrawideMonitor_AndUsesFixedCardLayout()
    {
        var ultrawide = new System.Drawing.Rectangle(0, 0, 3440, 1440);
        System.Drawing.Rectangle centered = AugmentScreenOcrService.ComputeCentered16By9Canvas(ultrawide);
        Assert.Equal(2560, centered.Width);
        Assert.Equal(1440, centered.Height);
        Assert.Equal(440, centered.Left);

        // 16:10 native display (e.g. 2560x1600 WeGame borderless) preserves full canvas without Y-clipping
        var sixteenByTen = new System.Drawing.Rectangle(0, 0, 2560, 1600);
        System.Drawing.Rectangle canvas16x10 = AugmentScreenOcrService.ComputeCentered16By9Canvas(sixteenByTen);
        Assert.Equal(sixteenByTen, canvas16x10);

        System.Drawing.Rectangle[] strips = AugmentScreenOcrService.BuildTitleStrips(canvas16x10);
        Assert.Equal(3, strips.Length);
        Assert.True(strips[0].Right <= strips[1].Left);
        Assert.True(strips[1].Right <= strips[2].Left);

        Assert.Equal(3, AugmentScreenOcrService.CardCenterRatios.Length);
    }

    [Fact]
    public void AugmentScreenOcrService_ScoresLocalizedWeGameWindows_AndSupportsScreenFallback()
    {
        // Tier scoring: exact Riot class or localized Tencent LoL title on game process > non-game windows
        Assert.Equal(100, AugmentScreenOcrService.ScoreWindowCandidate("RiotWindowClass", "英雄联盟 (TM) Client", "League of Legends"));
        Assert.Equal(100, AugmentScreenOcrService.ScoreWindowCandidate("OtherClass", "英雄联盟", "League of Legends"));
        Assert.Equal(50, AugmentScreenOcrService.ScoreWindowCandidate("OtherClass", "英雄联盟", "LeagueGame"));
        Assert.Equal(0, AugmentScreenOcrService.ScoreWindowCandidate("Chrome_WidgetWin_1", "英雄联盟", "LeagueClientUx"));
        Assert.Equal(0, AugmentScreenOcrService.ScoreWindowCandidate("Chrome_WidgetWin_1", "英雄联盟 - Chrome", "chrome"));

        var ocr = new AugmentScreenOcrService();
        bool ok = ocr.TryDetectGameCanvas(allowScreenFallback: true, out System.Drawing.Rectangle canvas, out string? source);
        Assert.True(ok);
        Assert.True(canvas.Width >= 640 && canvas.Height >= 360);
        Assert.False(string.IsNullOrWhiteSpace(source));
    }

    [Theory]
    [InlineData(1920, 1080, 0.395)]
    [InlineData(2560, 1440, 0.405)]
    [InlineData(2560, 1600, 0.515)] // Tests shifted Y triggering Stage 2 sweep + auto-calibration on 16:10 2K!
    public async Task AugmentScreenOcrService_Detects3ChineseCardsAcross1080pAnd2KLayouts(int width, int height, double titleYRatio)
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_2stage_" + Guid.NewGuid()));
        AramkitHeroGuide? yasuo = catalog.GetCachedGuide("Yasuo");
        var ocr = new AugmentScreenOcrService();

        using var bmp = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(14, 24, 38));
            double k = (16.0 / 9.0) * height / width;
            float fontPx = Math.Max(18f, height * 0.022f);
            using var font = new System.Drawing.Font("Microsoft YaHei", fontPx, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            using var textBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(242, 232, 210));
            using var cardBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(12, 26, 36));
            using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(180, 175, 160), 3f);

            string[] titles = { "狂热者", "秘术冲拳", "升级：死亡之舞" };
            for (int i = 0; i < 3; i++)
            {
                double cx = 0.5 + (AugmentScreenOcrService.CardCenterRatios[i] - 0.5) * k;
                float cardW = width * 0.16f * (float)k;
                float cardH = height * 0.52f;
                float cardLeft = (float)(cx * width - cardW / 2f);
                float cardTop = (float)((titleYRatio - 0.19) * height);
                g.FillRectangle(cardBrush, cardLeft, cardTop, cardW, cardH);
                g.DrawRectangle(borderPen, cardLeft, cardTop, cardW, cardH);

                System.Drawing.SizeF sz = g.MeasureString(titles[i], font);
                g.DrawString(titles[i], font, textBrush, (float)(cx * width - sz.Width / 2f), (float)(titleYRatio * height));
            }
        }

        AugmentScreenOcrResult res = await ocr.EvaluateBitmapAsync(bmp, yasuo, catalog.AugmentsByName, bypassBorderFilter: false);
        Assert.True(res.IsAugmentScreenDetected, $"Failed at {width}x{height} y={titleYRatio}: sample={res.RawOcrSample} err={res.Error}");
        Assert.Equal("狂热者", res.Cards[0].MatchedName);
        Assert.Equal("秘术冲拳", res.Cards[1].MatchedName);
        Assert.Equal("升级：死亡之舞", res.Cards[2].MatchedName);
        Assert.NotNull(res.Cards[0].CardCenterXRatio);
        Assert.NotNull(res.Cards[0].CardTopRatio);

        // Second pass on the shifted layout should now hit Stage 1 calibrated boxes directly without needing Stage 2!
        AugmentScreenOcrResult res2 = await ocr.EvaluateBitmapAsync(bmp, yasuo, catalog.AugmentsByName, bypassBorderFilter: false);
        Assert.True(res2.IsAugmentScreenDetected);
        Assert.Equal("秘术冲拳", res2.Cards[1].MatchedName);
    }

    [Fact]
    public void GlobalHotkeyManager_ParsesCustomRecorderTokens_AndRegistersWhKeyboardLlHook()
    {
        foreach (string spec in new[] { "F7", "F9", "F10", "Alt+Q", "Ctrl+Shift+Z", "~", "OEM_3", "Oem3", "Ctrl+Tab", "Alt+Num1" })
        {
            bool ok = GlobalHotkeyManager.TryParseHotkey(spec, out uint mods, out uint vk, out string? err);
            Assert.True(ok, $"Failed to parse '{spec}': {err}");
            Assert.True(vk > 0);
            _ = mods;
        }

        Assert.True(GlobalHotkeyManager.TryParseHotkey("Ctrl+Shift+F9", out GlobalHotkeyManager.HotkeySpec parsed, out _));
        Assert.True(parsed.Matches(0x78, ctrl: true, alt: false, shift: true, win: false));
        Assert.False(parsed.Matches(0x78, ctrl: false, alt: false, shift: true, win: false));

        using var hk = new GlobalHotkeyManager();
        bool regOk = hk.Register("F9", () => { }, out string? warn);
        Assert.True(regOk, warn);
        hk.UnregisterAll();
    }

    [Fact]
    public void AugmentScreenOcrService_InitializesWindowsChineseOcrEngine()
    {
        var ocr = new AugmentScreenOcrService();
        Assert.True(ocr.IsOcrAvailable);
    }

    [Fact]
    public void DiagnosticLogger_WritesLogs_SavesCaptures_AndFindsClosestCandidate()
    {
        DiagnosticLogger.Info("TEST", "DiagnosticLogger verification line");
        string text = DiagnosticLogger.GetRecentText(20);
        Assert.Contains("DiagnosticLogger verification line", text);
        Assert.False(string.IsNullOrWhiteSpace(DiagnosticLogger.IsCurrentProcessElevated()));

        using var bmp = new System.Drawing.Bitmap(64, 32);
        string? saved = DiagnosticLogger.SaveCapturePng("unit_test", bmp, maxFilesToKeep: 12);
        Assert.NotNull(saved);
        Assert.True(File.Exists(saved));

        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_diag_" + Guid.NewGuid()));
        var matcher = new AugmentMatcher();
        var (best, score) = matcher.FindClosestCandidate("秘术冲", catalog.GetCachedGuide("Yasuo"), catalog.AugmentsByName);
        Assert.Equal("秘术冲拳", best);
        Assert.True(score > 0.7);
    }

    [Fact]
    public void AugmentOverlayWindow_ShowAugments_RendersVisibleNonZeroBadges()
    {
        Exception? threadEx = null;
        bool rendered = false;
        bool hiddenAfter = false;

        var sta = new Thread(() =>
        {
            try
            {
                var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var win = new AugmentOverlayWindow();
                var cards = new[]
                {
                    new AugmentChoiceEvaluation(0, "夜狩", "夜狩", "55.2%", false, "11.0%", "#2", "黄金", false, false, null, 0.31, 0.38),
                    new AugmentChoiceEvaluation(1, "暴击律动", "暴击律动", "61.4%", true, "22.5%", "#1", "棱彩", true, false, "测试推荐", 0.50, 0.38),
                    new AugmentChoiceEvaluation(2, "急速之追求", "急速之追求", "53.8%", false, "9.8%", "#3", "白银", false, false, null, 0.70, 0.38)
                };

                win.ShowAugments(new System.Drawing.Rectangle(0, 0, 2560, 1440), cards);
                win.UpdateLayout();

                var pres = System.Windows.PresentationSource.FromVisual(win);
                var canvas = (System.Windows.Controls.Canvas)win.Content;
                var badge0 = (System.Windows.FrameworkElement)canvas.Children[0];
                rendered = win.IsVisible && pres is not null && badge0.ActualWidth > 0 && badge0.ActualHeight > 0;

                win.HideAugments();
                hiddenAfter = !win.IsVisible;
                win.Close();
                disp.InvokeShutdown();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(threadEx);
        Assert.True(rendered);
        Assert.True(hiddenAfter);
    }

    [Fact]
    public void AugmentMatcher_UsesHeroSpecificPerAugmentDataset_ForChosenChampion()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_heroaug_" + Guid.NewGuid()));
        Assert.True(catalog.CurrentHeroAugmentSeq >= 22);

        var matcher = new AugmentMatcher();
        IReadOnlyDictionary<string, HeroAugmentStatEntry> jhinStats = catalog.GetHeroAugmentStats(202); // Jhin / 烬
        IReadOnlyDictionary<string, HeroAugmentStatEntry> yasuoStats = catalog.GetHeroAugmentStats(157); // Yasuo / 亚索
        Assert.True(jhinStats.Count >= 100);
        Assert.True(yasuoStats.Count >= 100);

        AramkitHeroGuide? jhinGuide = catalog.GetCachedGuide("Jhin");
        AramkitHeroGuide? yasuoGuide = catalog.GetCachedGuide("Yasuo");

        // All 3 augments from real-match log (夜狩 / 暴击律动 / 急速之追求) are NOT in Jhin's ARAMKit top-10,
        // so previously all 3 fell back to global winrate; now all 3 resolve Jhin's true hero-specific winrate!
        AugmentChoiceEvaluation jhinNight = matcher.EvaluateChoice(0, "夜狩", jhinGuide, catalog.AugmentsByName, "戏命师", 50.1, jhinStats);
        AugmentChoiceEvaluation jhinCrit = matcher.EvaluateChoice(1, "暴击律动", jhinGuide, catalog.AugmentsByName, "戏命师", 50.1, jhinStats);
        AugmentChoiceEvaluation jhinRapid = matcher.EvaluateChoice(2, "急速之追求", jhinGuide, catalog.AugmentsByName, "戏命师", 50.1, jhinStats);

        Assert.True(jhinNight.IsHeroSpecificWinRate);
        Assert.True(jhinCrit.IsHeroSpecificWinRate);
        Assert.True(jhinRapid.IsHeroSpecificWinRate);
        Assert.Equal("戏命师", jhinNight.HeroName);
        Assert.NotNull(jhinNight.SampleGames);
        Assert.True(jhinNight.SampleGames >= 1000);

        // Same augment on different hero (Yasuo vs Jhin) produces distinct hero-specific winrate!
        AugmentChoiceEvaluation yasuoNight = matcher.EvaluateChoice(0, "夜狩", yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, yasuoStats);
        Assert.True(yasuoNight.IsHeroSpecificWinRate);
        Assert.Equal("亚索", yasuoNight.HeroName);
        Assert.NotEqual(jhinNight.WinRateText, yasuoNight.WinRateText);
    }

    [Fact]
    public void AugmentScreenOcrService_PrismaticCards_LockCenterXAndUnifyTopRow()
    {
        // 1. Verify Stage 2 strict column assignment + canonical CenterX locking + unified TopRatio:
        // Simulate middle Prismatic card hit drifted right (0.568) and lower (0.442), plus an extra hit inside Slot 0.
        var eval0 = new AugmentChoiceEvaluation(0, "珠光护手", "珠光护手", "56.1%", true, "12%", "#1", "棱彩", true, false, null, HeroName: "亚索");
        var eval1ExtraLeft = new AugmentChoiceEvaluation(0, "大力", "大力", "49.1%", true, "4%", null, "银色", false, false, null, HeroName: "亚索");
        var eval1Mid = new AugmentChoiceEvaluation(0, "秘术冲拳", "秘术冲拳", "65.8%", true, "18%", "#1", "棱彩", true, false, null, HeroName: "亚索");
        var eval2 = new AugmentChoiceEvaluation(0, "踢踏舞", "踢踏舞", "54.2%", true, "9%", "#2", "棱彩", true, false, null, HeroName: "亚索");

        var aligned = AugmentScreenOcrService.MapRowToSlotsForTest(new[]
        {
            (eval0, 0.305, 0.372),
            (eval1Mid, 0.568, 0.442), // drifted X and Y on shimmering Prismatic center card
            (eval2, 0.702, 0.375)
        }, 1.0);

        Assert.Equal(3, aligned.Count);
        Assert.Equal(AugmentScreenOcrService.CardCenterRatios[0], aligned[0].CardCenterXRatio!.Value, 4);
        Assert.Equal(AugmentScreenOcrService.CardCenterRatios[1], aligned[1].CardCenterXRatio!.Value, 4);
        Assert.Equal(AugmentScreenOcrService.CardCenterRatios[2], aligned[2].CardCenterXRatio!.Value, 4);
        Assert.Equal(aligned[0].CardTopRatio, aligned[1].CardTopRatio);
        Assert.Equal(aligned[1].CardTopRatio, aligned[2].CardTopRatio);

        // If middle card missed and left card yielded 2 fragments inside left column, Slot 1 must remain empty (never hijacked)!
        var missingMid = AugmentScreenOcrService.MapRowToSlotsForTest(new[]
        {
            (eval0, 0.285, 0.372),
            (eval1ExtraLeft, 0.345, 0.374),
            (eval2, 0.695, 0.375)
        }, 1.0);
        Assert.NotNull(missingMid[0].MatchedName);
        Assert.Null(missingMid[1].MatchedName);
        Assert.NotNull(missingMid[2].MatchedName);

        // 2. Verify Overlay Window places all 3 badges at the exact same bottom baseline even if CardTopRatio inputs staggered
        Exception? uiEx = null;
        double[] tops = new double[3];
        double[] heights = new double[3];
        double[] midCenters = new double[3];

        var sta = new Thread(() =>
        {
            try
            {
                var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var win = new AugmentOverlayWindow();
                var cards = new[]
                {
                    eval0 with { CardCenterXRatio = AugmentScreenOcrService.CardCenterRatios[0], CardTopRatio = 0.368, Note = "必拿核心" },
                    eval1Mid with { CardCenterXRatio = AugmentScreenOcrService.CardCenterRatios[1], CardTopRatio = 0.440, Note = null },
                    eval2 with { CardCenterXRatio = AugmentScreenOcrService.CardCenterRatios[2], CardTopRatio = 0.371, Note = null }
                };

                win.ShowAugments(new System.Drawing.Rectangle(0, 0, 1920, 1080), cards);
                win.UpdateLayout();

                var canvas = (System.Windows.Controls.Canvas)win.Content;
                for (int i = 0; i < 3; i++)
                {
                    var b = (System.Windows.FrameworkElement)canvas.Children[i];
                    tops[i] = System.Windows.Controls.Canvas.GetTop(b);
                    heights[i] = b.ActualHeight;
                    midCenters[i] = System.Windows.Controls.Canvas.GetLeft(b) + b.ActualWidth / 2.0;
                }

                double expectedMidX = win.Width * AugmentScreenOcrService.CardCenterRatios[1];
                Assert.True(Math.Abs(midCenters[1] - expectedMidX) < 1.5, $"Center drift: got {midCenters[1]}, expected {expectedMidX}");
                // Bottom edges (top + height) must match across Left, Center, Right!
                Assert.True(Math.Abs((tops[0] + heights[0]) - (tops[1] + heights[1])) < 1.5);
                Assert.True(Math.Abs((tops[1] + heights[1]) - (tops[2] + heights[2])) < 1.5);

                win.HideAugments();
                win.Close();
                disp.InvokeShutdown();
            }
            catch (Exception ex) { uiEx = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(uiEx);
    }

    [Fact]
    public void CatalogService_FindsHeroAndGlobalAugmentCombos_AndWiresMatcherComboAlerts()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_combo_" + Guid.NewGuid()));
        Assert.True(catalog.CurrentAugmentCombosBuildTimeMs > 0);

        AugmentCombosBundle? bundle = catalog.CurrentAugmentCombosBundle;
        Assert.NotNull(bundle);
        Assert.True(bundle.HeroCombos.Count >= 100);
        Assert.True(bundle.GlobalCombos.Count >= 500);
        Assert.True(bundle.Augments.Count >= 200);

        // Hero-specific combo for Yasuo (157): owned "秘术冲拳" + candidate "弹跳蜜蜂"
        MatchedAugmentCombo? heroCombo = catalog.FindBestComboWithOwned(157, "弹跳蜜蜂", new[] { "秘术冲拳" });
        Assert.NotNull(heroCombo);
        Assert.Equal("秘术冲拳", heroCombo.PartnerName);
        Assert.True(heroCombo.IsHeroSpecific);
        Assert.True(heroCombo.ComboWinRatePct > 55.0);
        Assert.True(heroCombo.DeltaPct > 0.0);
        Assert.True(heroCombo.SampleGames > 0);

        // Same augment must not match itself as a combo
        Assert.Null(catalog.FindBestComboWithOwned(157, "秘术冲拳", new[] { "秘术冲拳" }));

        // Global combo fallback (championKey = 0 skips hero-specific map)
        AugmentComboPair? globalPair = bundle.GlobalCombos.FirstOrDefault(p =>
            p.Delta >= 5.0 &&
            bundle.Augments.ContainsKey(p.A) &&
            bundle.Augments.ContainsKey(p.B));
        Assert.NotNull(globalPair);

        string globalA = bundle.Augments[globalPair.A].Name;
        string globalB = bundle.Augments[globalPair.B].Name;
        MatchedAugmentCombo? globalMatch = catalog.FindBestComboWithOwned(0, globalA, new[] { globalB });
        Assert.NotNull(globalMatch);
        Assert.False(globalMatch.IsHeroSpecific);
        Assert.Equal(globalB, globalMatch.PartnerName);

        // AugmentMatcher wiring sets ActiveCombo and upgrades strong synergy to IsSpecialRecommended
        AramkitHeroGuide? yasuoGuide = catalog.GetCachedGuide("Yasuo");
        IReadOnlyDictionary<string, HeroAugmentStatEntry> yasuoStats = catalog.GetHeroAugmentStats(157);
        var matcher = new AugmentMatcher();
        AugmentChoiceEvaluation evalCombo = matcher.EvaluateChoice(
            1,
            "弹跳蜜蜂",
            yasuoGuide,
            catalog.AugmentsByName,
            "亚索",
            58.1,
            yasuoStats,
            cand => catalog.FindBestComboWithOwned(157, cand, new[] { "秘术冲拳" }),
            catalog.GetAugmentSummary);

        Assert.NotNull(evalCombo.ActiveCombo);
        Assert.Equal("秘术冲拳", evalCombo.ActiveCombo.PartnerName);
        Assert.True(evalCombo.IsSpecialRecommended);

        AugmentChoiceEvaluation evalPlain0 = matcher.EvaluateChoice(0, "狂热者", yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, yasuoStats);
        AugmentChoiceEvaluation evalPlain2 = matcher.EvaluateChoice(2, "升级：死亡之舞", yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, yasuoStats);

        // Render combo banner inside AugmentOverlayWindow across 2 separate STA threads to verify layout & frozen brushes
        for (int pass = 0; pass < 2; pass++)
        {
            Exception? uiEx = null;
            bool slot0Collapsed = false;
            bool slot1Visible = false;
            double slot1BannerHeight = 0;
            string slot1Title = string.Empty;
            string slot1Metric = string.Empty;

            var sta = new Thread(() =>
            {
                System.Windows.Threading.Dispatcher? disp = null;
                AugmentOverlayWindow? win = null;
                try
                {
                    disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    win = new AugmentOverlayWindow();
                    var cards = new[]
                    {
                        evalPlain0 with { CardCenterXRatio = AugmentScreenOcrService.CardCenterRatios[0], CardTopRatio = 0.368 },
                        evalCombo with { CardCenterXRatio = AugmentScreenOcrService.CardCenterRatios[1], CardTopRatio = 0.368 },
                        evalPlain2 with { CardCenterXRatio = AugmentScreenOcrService.CardCenterRatios[2], CardTopRatio = 0.368 }
                    };

                    win.ShowAugments(new System.Drawing.Rectangle(0, 0, 1920, 1080), cards);
                    win.UpdateLayout();

                    var canvas = (System.Windows.Controls.Canvas)win.Content;
                    var badge0 = (System.Windows.Controls.Border)canvas.Children[0];
                    var stack0 = (System.Windows.Controls.StackPanel)badge0.Child;
                    var banner0 = (System.Windows.Controls.Border)stack0.Children[3];
                    slot0Collapsed = banner0.Visibility == System.Windows.Visibility.Collapsed;

                    var badge1 = (System.Windows.Controls.Border)canvas.Children[1];
                    var stack1 = (System.Windows.Controls.StackPanel)badge1.Child;
                    var banner1 = (System.Windows.Controls.Border)stack1.Children[3];
                    var bannerStack1 = (System.Windows.Controls.StackPanel)banner1.Child;
                    slot1Visible = banner1.Visibility == System.Windows.Visibility.Visible;
                    slot1BannerHeight = banner1.ActualHeight;
                    slot1Title = ((System.Windows.Controls.TextBlock)bannerStack1.Children[0]).Text;
                    slot1Metric = ((System.Windows.Controls.TextBlock)bannerStack1.Children[1]).Text;
                }
                catch (Exception ex) { uiEx = ex; }
                finally
                {
                    win?.HideAugments();
                    win?.Close();
                    disp?.InvokeShutdown();
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();

            Assert.Null(uiEx);
            Assert.True(slot0Collapsed);
            Assert.True(slot1Visible);
            Assert.True(slot1BannerHeight > 10);
            Assert.Contains("秘术冲拳", slot1Title);
            Assert.Contains("组合胜率", slot1Metric);
        }
    }

    [Fact]
    public async Task AugmentScreenOcrService_HitTestsCardsExcludesReroll_AndQuickVerifiesOpenOrDismissed()
    {
        // 1. Hit-test across 2560x1440 (16:9) & 2560x1600 (16:10), ensuring dice reroll zone is excluded
        var rect1440 = new System.Drawing.Rectangle(0, 0, 2560, 1440);
        for (int i = 0; i < 3; i++)
        {
            int cx = (int)Math.Round(2560 * AugmentScreenOcrService.CardCenterRatios[i]);
            int cy = (int)Math.Round(1440 * 0.45);
            Assert.Equal(i, AugmentScreenOcrService.TryHitTestAugmentCardSlot(rect1440, cx, cy));
        }

        // Reroll dice button near bottom (~78% height) must NOT hit-test as a picked card
        Assert.Null(AugmentScreenOcrService.TryHitTestAugmentCardSlot(
            rect1440,
            (int)Math.Round(2560 * AugmentScreenOcrService.CardCenterRatios[1]),
            (int)Math.Round(1440 * 0.78)));
        Assert.Null(AugmentScreenOcrService.TryHitTestAugmentCardSlot(
            rect1440,
            (int)Math.Round(2560 * AugmentScreenOcrService.CardCenterRatios[1]),
            (int)Math.Round(1440 * 0.12)));

        var rect1600 = new System.Drawing.Rectangle(0, 0, 2560, 1600);
        double k1610 = (16.0 / 9.0) * 1600.0 / 2560.0;
        for (int i = 0; i < 3; i++)
        {
            double scaledX = 0.5 + (AugmentScreenOcrService.CardCenterRatios[i] - 0.5) * k1610;
            Assert.Equal(i, AugmentScreenOcrService.TryHitTestAugmentCardSlot(
                rect1600,
                (int)Math.Round(2560 * scaledX),
                (int)Math.Round(1600 * 0.45)));
        }

        // 2. QuickVerifyBitmapAsync detects open card screen, reroll change, and immediate dismissal
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_fastv_" + Guid.NewGuid()));
        AramkitHeroGuide? yasuoGuide = catalog.GetCachedGuide("Yasuo");
        IReadOnlyDictionary<string, HeroAugmentStatEntry> yasuoStats = catalog.GetHeroAugmentStats(157);
        var ocr = new AugmentScreenOcrService();

        const int w = 1920, h = 1080;
        double titleY = AugmentScreenOcrService.TitleTopRatio + 0.015;
        using var openBmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(openBmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(14, 24, 38));
            float fontPx = h * 0.022f;
            using var font = new System.Drawing.Font("Microsoft YaHei", fontPx, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            using var textBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(242, 232, 210));
            using var cardBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(12, 26, 36));
            using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(180, 175, 160), 3f);

            string[] titles = { "狂热者", "秘术冲拳", "升级：死亡之舞" };
            for (int i = 0; i < 3; i++)
            {
                double cx = AugmentScreenOcrService.CardCenterRatios[i];
                float cardW = w * 0.16f;
                float cardH = h * 0.52f;
                g.FillRectangle(cardBrush, (float)(cx * w - cardW / 2f), (float)((titleY - 0.19) * h), cardW, cardH);
                g.DrawRectangle(borderPen, (float)(cx * w - cardW / 2f), (float)((titleY - 0.19) * h), cardW, cardH);
                System.Drawing.SizeF sz = g.MeasureString(titles[i], font);
                g.DrawString(titles[i], font, textBrush, (float)(cx * w - sz.Width / 2f), (float)(titleY * h));
            }
        }

        QuickCardCheckResult openCheck = await ocr.QuickVerifyBitmapAsync(
            openBmp, yasuoGuide, catalog.AugmentsByName, yasuoStats,
            new[] { "狂热者", "秘术冲拳", "升级：死亡之舞" }, CancellationToken.None);
        Assert.True(openCheck.IsOpen);
        Assert.True(openCheck.MatchedCount >= 1);
        Assert.False(openCheck.AnyCardChanged);

        QuickCardCheckResult rerollCheck = await ocr.QuickVerifyBitmapAsync(
            openBmp, yasuoGuide, catalog.AugmentsByName, yasuoStats,
            new[] { "狂热者", "珠光护手", "升级：死亡之舞" }, CancellationToken.None);
        Assert.True(rerollCheck.IsOpen);
        Assert.True(rerollCheck.AnyCardChanged);

        using var dismissedBmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (System.Drawing.Graphics g2 = System.Drawing.Graphics.FromImage(dismissedBmp))
        {
            g2.Clear(System.Drawing.Color.FromArgb(18, 30, 42));
        }

        QuickCardCheckResult closedCheck = await ocr.QuickVerifyBitmapAsync(
            dismissedBmp, yasuoGuide, catalog.AugmentsByName, yasuoStats,
            new[] { "狂热者", "秘术冲拳", "升级：死亡之舞" }, CancellationToken.None);
        Assert.False(closedCheck.IsOpen);
        Assert.Equal(0, closedCheck.MatchedCount);
    }

    [Fact]
    public void MainViewModel_PickedAugments_TracksAddsAndResetsOnMatchChange()
    {
        Exception? uiEx = null;
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_test_vm_" + Guid.NewGuid());

        var sta = new Thread(() =>
        {
            System.Windows.Threading.Dispatcher? disp = null;
            HexGem.ViewModels.MainViewModel? vm = null;
            try
            {
                disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var catalog = new CatalogService(tempDir);
                vm = new HexGem.ViewModels.MainViewModel(catalog);

                Assert.Empty(vm.PickedAugments);
                Assert.False(vm.HasPickedAugments);

                vm.RecordPickedAugment("秘术冲拳");
                vm.RecordPickedAugment(" 秘术冲拳 "); // normalized deduplication
                vm.RecordPickedAugment("弹跳蜜蜂");
                Assert.Equal(2, vm.PickedAugments.Count);
                Assert.True(vm.HasPickedAugments);

                // Already-picked augment must be excluded from suggestions; unpicked augment matches
                vm.ManualPickedAugmentQuery = "冲拳";
                Assert.DoesNotContain("秘术冲拳", vm.ManualPickedAugmentSuggestions);
                vm.ManualPickedAugmentQuery = "护手";
                Assert.Contains("珠光护手", vm.ManualPickedAugmentSuggestions);

                vm.RemovePickedAugmentCommand.Execute("弹跳蜜蜂");
                Assert.Single(vm.PickedAugments);
                Assert.Equal("秘术冲拳", vm.PickedAugments[0]);

                // Same match progressing forward preserves picked augments
                vm.ResetPickedAugmentsIfMatchChanged(true, "Yasuo", 120);
                Assert.Single(vm.PickedAugments);

                // Game time rewound > 25s indicates a new match or remake -> clear
                vm.ResetPickedAugmentsIfMatchChanged(true, "Yasuo", 20);
                Assert.Empty(vm.PickedAugments);

                // Re-populate and test leaving game also clears
                vm.RecordPickedAugment("狂热者");
                Assert.Single(vm.PickedAugments);
                vm.ResetPickedAugmentsIfMatchChanged(false, null, -1);
                Assert.Empty(vm.PickedAugments);
            }
            catch (Exception ex) { uiEx = ex; }
            finally
            {
                vm?.Dispose();
                disp?.InvokeShutdown();
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(uiEx);
    }

    [Fact]
    public void AugmentOverlayWindow_LocksPositionAcrossRerolls_EvenWhenBannerHeightAndTopJitter()
    {
        Exception? uiEx = null;
        double[] bottom1 = new double[3];
        double[] center1 = new double[3];
        double[] top1 = new double[3];
        double[] bottom2 = new double[3];
        double[] center2 = new double[3];
        double[] top2 = new double[3];

        var sta = new Thread(() =>
        {
            System.Windows.Threading.Dispatcher? disp = null;
            AugmentOverlayWindow? win = null;
            try
            {
                disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                win = new AugmentOverlayWindow();

                var initialCards = new[]
                {
                    new AugmentChoiceEvaluation(0, "狂热者", "狂热者", "54.2%", true, "8.1%", "#2", "黄金", false, false, null,
                        CardCenterXRatio: AugmentScreenOcrService.CardCenterRatios[0], CardTopRatio: 0.370, HeroName: "亚索"),
                    new AugmentChoiceEvaluation(1, "秘术冲拳", "秘术冲拳", "65.8%", true, "18.0%", "#1", "棱彩", true, false, null,
                        CardCenterXRatio: AugmentScreenOcrService.CardCenterRatios[1], CardTopRatio: 0.370, HeroName: "亚索"),
                    new AugmentChoiceEvaluation(2, "升级：死亡之舞", "升级：死亡之舞", "56.0%", true, "9.5%", null, "黄金", false, false, null,
                        CardCenterXRatio: AugmentScreenOcrService.CardCenterRatios[2], CardTopRatio: 0.370, HeroName: "亚索")
                };

                // Check both 1920x1080 reroll (OCR Y/X jitter + tall Special badge) and 2560x1440 reroll (tall ActiveCombo)
                win.ShowAugments(new System.Drawing.Rectangle(0, 0, 2560, 1440), initialCards);
                win.UpdateLayout();

                var canvas = (System.Windows.Controls.Canvas)win.Content;
                for (int i = 0; i < 3; i++)
                {
                    var b = (System.Windows.FrameworkElement)canvas.Children[i];
                    top1[i] = System.Windows.Controls.Canvas.GetTop(b);
                    bottom1[i] = top1[i] + b.ActualHeight;
                    center1[i] = System.Windows.Controls.Canvas.GetLeft(b) + b.ActualWidth / 2.0;
                }

                // Simulate dice reroll: card 1 grows taller with ActiveCombo banner,
                // while simulated OCR drifts TopRatio down to 0.415 and CenterX to 0.525.
                var combo = new MatchedAugmentCombo("100", "秘术冲拳", 77.5, 18.7, true, "触发双倍连携效果", 1500);
                var rerolledCards = new[]
                {
                    new AugmentChoiceEvaluation(0, "珠光护手", "珠光护手", "57.1%", true, "11.2%", "#2", "棱彩", true, false, null,
                        CardCenterXRatio: 0.295, CardTopRatio: 0.415, HeroName: "亚索"),
                    new AugmentChoiceEvaluation(1, "弹跳蜜蜂", "弹跳蜜蜂", "62.4%", true, "13.0%", "#1", "黄金", true, false, null,
                        CardCenterXRatio: 0.525, CardTopRatio: 0.418, HeroName: "亚索", ActiveCombo: combo),
                    new AugmentChoiceEvaluation(2, "踢踏舞", "踢踏舞", "55.0%", true, "7.8%", null, "黄金", false, false, null,
                        CardCenterXRatio: 0.715, CardTopRatio: 0.415, HeroName: "亚索")
                };

                win.ShowAugments(new System.Drawing.Rectangle(0, 0, 2560, 1440), rerolledCards);
                win.UpdateLayout();

                for (int i = 0; i < 3; i++)
                {
                    var b = (System.Windows.FrameworkElement)canvas.Children[i];
                    top2[i] = System.Windows.Controls.Canvas.GetTop(b);
                    bottom2[i] = top2[i] + b.ActualHeight;
                    center2[i] = System.Windows.Controls.Canvas.GetLeft(b) + b.ActualWidth / 2.0;
                }
            }
            catch (Exception ex) { uiEx = ex; }
            finally
            {
                win?.HideAugments();
                win?.PrepareExplicitClose();
                win?.Close();
                disp?.InvokeShutdown();
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(uiEx);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(Math.Abs(bottom2[i] - bottom1[i]) < 1.0, $"Bottom baseline drifted on slot {i}: {bottom1[i]} -> {bottom2[i]}");
            Assert.True(Math.Abs(center2[i] - center1[i]) < 1.0, $"Center X drifted on slot {i}: {center1[i]} -> {center2[i]}");
        }
        // Taller combo card grew cleanly upward instead of jumping downward into the card
        Assert.True(top2[1] < top1[1] - 10.0, $"Expected combo card top to grow upward: {top1[1]} -> {top2[1]}");
    }

    [Fact]
    public async Task AugmentScreenOcrService_DetectsAndAligns4CardAugmentLayout_AndSupportsHitTestingAndQuickVerify()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_4cards_" + Guid.NewGuid()));
        AramkitHeroGuide? yasuoGuide = catalog.GetCachedGuide("Yasuo");
        IReadOnlyDictionary<string, HeroAugmentStatEntry> yasuoStats = catalog.GetHeroAugmentStats(157);
        var ocr = new AugmentScreenOcrService();

        // 1. Direct template fit verification for 4 cards (including tighter spacing and 3-of-4 hit case)
        var e0 = new AugmentChoiceEvaluation(0, "狂热者", "狂热者", "54%", true, "8%", null, "黄金", false, false, null);
        var e1 = new AugmentChoiceEvaluation(0, "秘术冲拳", "秘术冲拳", "65%", true, "18%", "#1", "棱彩", true, false, null);
        var e2 = new AugmentChoiceEvaluation(0, "珠光护手", "珠光护手", "57%", true, "12%", "#2", "棱彩", true, false, null);
        var e3 = new AugmentChoiceEvaluation(0, "升级：死亡之舞", "升级：死亡之舞", "56%", true, "9%", null, "黄金", false, false, null);

        var mapped4Full = AugmentScreenOcrService.MapRowToSlotsForTest(new[]
        {
            (e0, 0.232, 0.382),
            (e1, 0.413, 0.382),
            (e2, 0.594, 0.382),
            (e3, 0.775, 0.382)
        }, 1.0);
        Assert.Equal(4, mapped4Full.Count);
        Assert.Equal("狂热者", mapped4Full[0].MatchedName);
        Assert.Equal("秘术冲拳", mapped4Full[1].MatchedName);
        Assert.Equal("珠光护手", mapped4Full[2].MatchedName);
        Assert.Equal("升级：死亡之舞", mapped4Full[3].MatchedName);

        var mapped4Partial = AugmentScreenOcrService.MapRowToSlotsForTest(new[]
        {
            (e0, 0.220, 0.382),
            (e1, 0.409, 0.382),
            (e3, 0.787, 0.382)
        }, 1.0);
        Assert.Equal(4, mapped4Partial.Count);
        Assert.Equal("狂热者", mapped4Partial[0].MatchedName);
        Assert.Equal("秘术冲拳", mapped4Partial[1].MatchedName);
        Assert.Null(mapped4Partial[2].MatchedName);
        Assert.Equal("升级：死亡之舞", mapped4Partial[3].MatchedName);

        // 2. Full OCR bitmap evaluation on 1920x1080 with 4 side-by-side cards
        const int w = 1920, h = 1080;
        const double titleY = 0.395;
        string[] titles = { "狂热者", "秘术冲拳", "珠光护手", "升级：死亡之舞" };
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(14, 24, 38));
            float fontPx = h * 0.021f;
            using var font = new System.Drawing.Font("Microsoft YaHei", fontPx, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            using var textBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(242, 232, 210));
            using var cardBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(12, 26, 36));
            using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(180, 175, 160), 3f);

            for (int i = 0; i < 4; i++)
            {
                double cx = AugmentScreenOcrService.CardCenterRatios4[i];
                float cardW = w * 0.145f;
                float cardH = h * 0.52f;
                g.FillRectangle(cardBrush, (float)(cx * w - cardW / 2f), (float)((titleY - 0.19) * h), cardW, cardH);
                g.DrawRectangle(borderPen, (float)(cx * w - cardW / 2f), (float)((titleY - 0.19) * h), cardW, cardH);
                System.Drawing.SizeF sz = g.MeasureString(titles[i], font);
                g.DrawString(titles[i], font, textBrush, (float)(cx * w - sz.Width / 2f), (float)(titleY * h));
            }
        }

        AugmentScreenOcrResult scan = await ocr.EvaluateBitmapAsync(
            bmp, yasuoGuide, catalog.AugmentsByName, bypassBorderFilter: false,
            heroName: "亚索", heroBaseWinRatePct: 58.1, heroAugmentStats: yasuoStats);
        Assert.True(scan.IsAugmentScreenDetected, $"4-card detect failed: {scan.RawOcrSample}");
        Assert.Equal(4, scan.Cards.Count);
        for (int i = 0; i < 4; i++)
            Assert.Equal(titles[i], scan.Cards[i].MatchedName);

        // 3. Hit-testing all 4 cards + excluding reroll dice zone
        var rect1080 = new System.Drawing.Rectangle(0, 0, w, h);
        double?[] centers = scan.Cards.Select(c => c.CardCenterXRatio).ToArray();
        for (int i = 0; i < 4; i++)
        {
            int px = (int)Math.Round(w * centers[i]!.Value);
            Assert.Equal(i, AugmentScreenOcrService.TryHitTestAugmentCardSlot(rect1080, px, (int)(h * 0.45), 4, centers));
        }
        int diceY = (int)(h * 0.78);
        Assert.Null(AugmentScreenOcrService.TryHitTestAugmentCardSlot(rect1080, w / 2, diceY, 4, centers));
        Assert.True(AugmentScreenOcrService.IsInRerollDiceZone(rect1080, w / 2, diceY));

        // 4. QuickVerifyBitmapAsync supports 4 cards & detects 4th-card reroll change
        QuickCardCheckResult qSame = await ocr.QuickVerifyBitmapAsync(
            bmp, yasuoGuide, catalog.AugmentsByName, yasuoStats, titles, CancellationToken.None);
        Assert.True(qSame.IsOpen);
        Assert.True(qSame.MatchedCount >= 3);
        Assert.False(qSame.AnyCardChanged);

        QuickCardCheckResult qSwap = await ocr.QuickVerifyBitmapAsync(
            bmp, yasuoGuide, catalog.AugmentsByName, yasuoStats,
            new[] { "狂热者", "秘术冲拳", "珠光护手", "大力" }, CancellationToken.None);
        Assert.True(qSwap.IsOpen);
        Assert.True(qSwap.AnyCardChanged);

        // 5. AugmentOverlayWindow renders all 4 badges visibly without horizontal overlap
        Exception? uiEx = null;
        double[] lefts = new double[4];
        double[] widths = new double[4];
        bool allVisible = false;

        var sta = new Thread(() =>
        {
            System.Windows.Threading.Dispatcher? disp = null;
            AugmentOverlayWindow? win = null;
            try
            {
                disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                win = new AugmentOverlayWindow();
                win.ShowAugments(rect1080, scan.Cards);
                win.UpdateLayout();

                var canvas = (System.Windows.Controls.Canvas)win.Content;
                allVisible = true;
                for (int i = 0; i < 4; i++)
                {
                    var b = (System.Windows.FrameworkElement)canvas.Children[i];
                    lefts[i] = System.Windows.Controls.Canvas.GetLeft(b);
                    widths[i] = b.ActualWidth;
                    if (b.Visibility != System.Windows.Visibility.Visible || b.ActualWidth <= 100 || b.ActualHeight <= 50)
                        allVisible = false;
                }
            }
            catch (Exception ex) { uiEx = ex; }
            finally
            {
                win?.HideAugments();
                win?.PrepareExplicitClose();
                win?.Close();
                disp?.InvokeShutdown();
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(uiEx);
        Assert.True(allVisible);
        for (int i = 0; i < 3; i++)
            Assert.True(lefts[i + 1] > lefts[i] + widths[i], $"Overlap between badge {i} and {i + 1}");
    }

    [Fact]
    public void AugmentMatcher_CoversSkillTargetingAndPartialHeroAugments_WithOfflineAndAramkitFallbacks()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_skillaug_" + Guid.NewGuid()));
        var matcher = new AugmentMatcher();

        AramkitHeroGuide? yasuoGuide = catalog.GetCachedGuide("Yasuo");
        IReadOnlyDictionary<string, HeroAugmentStatEntry> yasuoStats = catalog.GetHeroAugmentStats(157);
        IReadOnlyDictionary<string, HeroAugmentStatEntry> apheliosStats = catalog.GetHeroAugmentStats(523);
        IReadOnlyDictionary<string, HeroAugmentStatEntry> jayceStats = catalog.GetHeroAugmentStats(126);

        // Skill-targeting augments previously missing globalWinRate fallback on absent champions now resolve cleanly
        foreach (string name in new[] { "面包和奶酪", "保持坚定", "贪欲束缚", "惊惧", "地形专家", "单曲红人", "尊我为王", "远射天资", "术士果汁盒", "罪恶快感！", "邦！" })
        {
            AugmentChoiceEvaluation eval = matcher.EvaluateChoice(
                0, name, yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, yasuoStats);
            Assert.False(string.IsNullOrWhiteSpace(eval.MatchedName), $"Failed to match '{name}'");
            Assert.False(string.IsNullOrWhiteSpace(eval.WinRateText), $"Missing WinRateText on '{name}'");
        }

        // Aphelios (523) lacks hero entries for 3171(力量) & 3172(鞭挞); Jayce (126) lacks 3173(厄运) -> fallback shows real weighted global winrate!
        foreach (string apName in new[] { "力量", "鞭挞" })
        {
            AugmentChoiceEvaluation eval = matcher.EvaluateChoice(
                0, apName, catalog.GetCachedGuide("Aphelios"), catalog.AugmentsByName, "厄斐琉斯", 49.0, apheliosStats);
            Assert.Equal(apName, eval.MatchedName);
            Assert.False(string.IsNullOrWhiteSpace(eval.WinRateText), $"Missing WinRateText for Aphelios '{apName}'");
        }

        AugmentChoiceEvaluation jayceDoom = matcher.EvaluateChoice(
            0, "厄运", catalog.GetCachedGuide("Jayce"), catalog.AugmentsByName, "杰斯", 48.5, jayceStats);
        Assert.Equal("厄运", jayceDoom.MatchedName);
        Assert.False(string.IsNullOrWhiteSpace(jayceDoom.WinRateText));

        // Hero-specific stats still take priority when present (e.g. Yasuo 3170 重型)
        AugmentChoiceEvaluation yasuoHeavy = matcher.EvaluateChoice(
            0, "重型", yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, yasuoStats);
        Assert.Equal("重型", yasuoHeavy.MatchedName);
        Assert.True(yasuoHeavy.IsHeroSpecificWinRate);
        Assert.False(string.IsNullOrWhiteSpace(yasuoHeavy.WinRateText));

        // MergeHeroAugmentGapStats fills absent hero entries (like 1337:尊我为王) without overwriting existing aramhex entries (like 3170:重型)
        string origHeavyWr = yasuoHeavy.WinRateText!;
        catalog.MergeHeroAugmentGapStats(157, new[]
        {
            new HeroAugmentStatEntry("3170", "重型", "gold", 11.1, 0.1, 50, true),
            new HeroAugmentStatEntry("1337", "尊我为王", "prismatic", 33.9, 0.3, 7474, false)
        });

        IReadOnlyDictionary<string, HeroAugmentStatEntry> updatedYasuo = catalog.GetHeroAugmentStats(157);
        AugmentChoiceEvaluation heavyAfter = matcher.EvaluateChoice(0, "重型", yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, updatedYasuo);
        AugmentChoiceEvaluation kingAfter = matcher.EvaluateChoice(1, "尊我为王", yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, updatedYasuo);
        Assert.Equal(origHeavyWr, heavyAfter.WinRateText);
        Assert.True(kingAfter.IsHeroSpecificWinRate);
        Assert.Equal("33.9%", kingAfter.WinRateText);

        // MergeGlobalAugmentRankings fills brand new augment entries thread-safely
        catalog.MergeGlobalAugmentRankings(new[]
        {
            new AramkitGlobalAugmentStat("9999", "测试新海克斯", "53.4%", "2.1%", "A")
        });
        AugmentChoiceEvaluation synthetic = matcher.EvaluateChoice(2, "测试新海克斯", yasuoGuide, catalog.AugmentsByName, "亚索", 58.1, updatedYasuo);
        Assert.Equal("测试新海克斯", synthetic.MatchedName);
        Assert.Equal("53.4%", synthetic.WinRateText);
    }

    [Fact]
    public async Task Samira_CriticalStrikeAugment_ResolvesAliasAndGoldCardOcrRescue()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_samira_" + Guid.NewGuid()));
        var matcher = new AugmentMatcher();

        // 1. Alias "沙弥拉" and official "莎弥拉" / "Samira" both resolve key 360
        ChampionCatalogEntry? samira = catalog.FindByIdentifier("沙弥拉");
        Assert.NotNull(samira);
        Assert.Equal(360, samira.Key);
        Assert.Equal("Samira", samira.Id);

        AramkitHeroGuide? samiraGuide = catalog.GetCachedGuide("Samira");
        IReadOnlyDictionary<string, HeroAugmentStatEntry> samiraStats = catalog.GetHeroAugmentStats(360);

        // 2. Hero-specific + global fallback both resolve for 关键暴击
        AugmentChoiceEvaluation direct = matcher.EvaluateChoice(
            1, "关键暴击", samiraGuide, catalog.AugmentsByName, "莎弥拉", 48.0, samiraStats);
        Assert.Equal("关键暴击", direct.MatchedName);
        Assert.True(direct.IsHeroSpecificWinRate);
        Assert.False(string.IsNullOrWhiteSpace(direct.WinRateText));

        AugmentChoiceEvaluation globalFallback = matcher.EvaluateChoice(
            1, "关键暴击", null, catalog.AugmentsByName, "莎弥拉", 48.0, null);
        Assert.Equal("关键暴击", globalFallback.MatchedName);
        Assert.False(string.IsNullOrWhiteSpace(globalFallback.WinRateText));

        // 3. OCR typo + trailing LoL category tag ("关 健 暴 击 伤 害") still rescues "关键暴击" cleanly
        AugmentChoiceEvaluation tagFuzzy = matcher.EvaluateChoice(
            1, "关 健 暴 击\n伤 害", samiraGuide, catalog.AugmentsByName, "莎弥拉", 48.0, samiraStats);
        Assert.Equal("关键暴击", tagFuzzy.MatchedName);
        Assert.False(string.IsNullOrWhiteSpace(tagFuzzy.WinRateText));

        AugmentChoiceEvaluation oneLineTagFuzzy = matcher.EvaluateChoice(
            1, "关 健 暴 击 伤 害", samiraGuide, catalog.AugmentsByName, "莎弥拉", 48.0, samiraStats);
        Assert.Equal("关键暴击", oneLineTagFuzzy.MatchedName);

        // 4. Full bitmap test with Card 1 rendered as a bright-gold glowing "关键暴击" banner
        var ocr = new AugmentScreenOcrService();
        const int w = 1920, h = 1080;
        const double titleY = 0.390;
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(14, 24, 38));
            float fontPx = h * 0.022f;
            using var font = new System.Drawing.Font("Microsoft YaHei", fontPx, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            using var darkBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(12, 26, 36));
            using var brightGoldBg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(215, 174, 48));
            using var creamText = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(252, 248, 240));
            using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(220, 195, 110), 3f);

            string[] titles = { "全凭身法", "关键暴击", "升级：收集者" };
            for (int i = 0; i < 3; i++)
            {
                double cx = AugmentScreenOcrService.CardCenterRatios[i];
                float cardW = w * 0.16f;
                float cardH = h * 0.52f;
                float cardLeft = (float)(cx * w - cardW / 2f);
                float cardTop = (float)((titleY - 0.19) * h);
                g.FillRectangle(i == 1 ? brightGoldBg : darkBrush, cardLeft, cardTop, cardW, cardH);
                g.DrawRectangle(borderPen, cardLeft, cardTop, cardW, cardH);

                System.Drawing.SizeF sz = g.MeasureString(titles[i], font);
                g.DrawString(titles[i], font, creamText, (float)(cx * w - sz.Width / 2f), (float)(titleY * h));
            }
        }

        AugmentScreenOcrResult scan = await ocr.EvaluateBitmapAsync(
            bmp, samiraGuide, catalog.AugmentsByName, bypassBorderFilter: false,
            heroName: "莎弥拉", heroBaseWinRatePct: 48.0, heroAugmentStats: samiraStats);
        Assert.True(scan.IsAugmentScreenDetected, $"Samira scan failed: {scan.RawOcrSample}");
        Assert.Equal("全凭身法", scan.Cards[0].MatchedName);
        Assert.Equal("关键暴击", scan.Cards[1].MatchedName);
        Assert.False(string.IsNullOrWhiteSpace(scan.Cards[1].WinRateText));
        Assert.Equal("升级：收集者", scan.Cards[2].MatchedName);
    }

    [Fact]
    public void ParseHeroBuildStrategies_CombinesEditorialAndArchetypes()
    {
        const string detailJson = """
        {
          "skills": [
            { "rank": 1, "order": "Q>W>E", "pickRate": 0.8 },
            { "rank": 2, "order": "W>E>Q", "pickRate": 0.2 }
          ],
          "builds": {
            "filtered": {
              "archetypes": [
                {
                  "key": "lethality",
                  "sampleCount": 500000,
                  "pickRate": 0.30,
                  "winRate": 0.491,
                  "profiles": [
                    {
                      "routes": [
                        {
                          "purchaseOrder": [ { "id": 126697 }, { "id": 3004 }, { "id": 6694 } ],
                          "starters": [ { "items": [ { "id": 3070 }, { "id": 3134 } ] } ],
                          "boots": [
                            { "item": { "id": 0 }, "pickRate": 0.5 },
                            { "item": { "id": 3008 }, "pickRate": 0.16 }
                          ],
                          "laterItems": [
                            { "item": { "id": 6696 } },
                            { "item": { "id": 6699 } },
                            { "item": { "id": 3814 } },
                            { "item": { "id": 6676 } }
                          ]
                        }
                      ]
                    }
                  ]
                },
                {
                  "key": "crit",
                  "sampleCount": 100000,
                  "pickRate": 0.05,
                  "winRate": 0.525,
                  "profiles": [
                    {
                      "itemSet": [ { "id": 3031 }, { "id": 3094 } ]
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

        var editorialGuide = new AramkitHeroGuide
        {
            Header = new AramkitHeaderStats { WinRate = "51.2%", PickRate = "12.0%" },
            Build = new AramkitBuild
            {
                SkillOrder = "Q>E>W",
                CoreItems = new List<AramkitItem> { new() { Id = "126697", Name = "狂妄" } }
            },
            Telemetry = new AramkitTelemetry
            {
                StartingItems = new List<AramkitItem> { new() { Id = string.Empty, Name = "短剑" } }
            }
        };

        List<HeroBuildStrategy> strategies = AramkitTelemetryService.ParseHeroBuildStrategies(detailJson, editorialGuide);
        Assert.Equal(3, strategies.Count);
        Assert.Equal("aramkit-default", strategies[0].StrategyId);
        Assert.Contains("name:短剑", strategies[0].StarterItemIds);

        HeroBuildStrategy lethality = strategies.Single(s => s.StrategyId == "archetype:lethality");
        Assert.Equal("穿甲流", lethality.Name);
        Assert.Equal("Q>W>E", lethality.SkillOrder);
        Assert.Equal(49.1, lethality.WinRatePct, 2);
        Assert.Equal(new[] { "126697", "3004", "6694", "3008", "6696", "6699" }, lethality.CoreItemIds);
        Assert.Equal(new[] { "3814", "6676" }, lethality.AlternativeItemIds);
        Assert.Equal(new[] { "3070", "3134" }, lethality.StarterItemIds);

        HeroBuildStrategy crit = strategies.Single(s => s.StrategyId == "archetype:crit");
        Assert.Equal("暴击流", crit.Name);
        Assert.Equal(new[] { "3031", "3094" }, crit.CoreItemIds);
    }

    [Fact]
    public void ParseRankings_ParsesChampionItemAugmentAndFunBoards()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_boards_" + Guid.NewGuid()));
        var champByKey = catalog.Champions.ToDictionary(c => c.Key, c => c);
        var augMeta = new Dictionary<string, AugmentComboMetaEntry>
        {
            ["1095"] = new() { Name = "测试强化", Rarity = "Gold", Summary = "提升伤害" },
            ["1034"] = new() { Name = "海克斯甲", Rarity = "Prismatic" },
            ["1118"] = new() { Name = "海克斯乙", Rarity = "Gold" }
        };

        using var champDoc = System.Text.Json.JsonDocument.Parse("""
        { "rows": [ { "id": 157, "rank": 1, "tier": "S", "sampleCount": 5339076, "winRate": 0.5885, "pickRate": 0.1176, "blueWinRate": 0.6119, "redWinRate": 0.5653 } ] }
        """);
        using var itemDoc = System.Text.Json.JsonDocument.Parse("""
        { "all": [ { "id": 123430, "rank": 1, "tier": "S", "sampleCount": 7880102, "pickRate": 0.0182, "winRate": 0.5876 } ] }
        """);
        using var augDoc = System.Text.Json.JsonDocument.Parse("""
        { "all": [ { "id": 1095, "rank": 1, "tier": "S", "sampleCount": 596205, "pickRate": 0.0018, "winRate": 0.5787 } ] }
        """);
        using var funDoc = System.Text.Json.JsonDocument.Parse("""
        {
          "hiddenGems": { "rows": [ { "rank": 1, "championId": 157, "winRate": 0.55, "pickRate": 0.03, "sampleCount": 12000 } ] },
          "augmentSoulmates": { "rows": [ { "rank": 1, "augmentIds": [1034, 1118], "winRate": 0.63, "delta": 0.12, "sampleCount": 500 } ] },
          "bestDuos": { "rows": [ { "rank": 1, "championIds": [157, 54], "winRate": 0.56, "delta": 0.04, "sampleCount": 8000 } ] },
          "strongestCounters": { "rows": [ { "rank": 1, "winnerChampionId": 157, "loserChampionId": 81, "winRate": 0.59, "delta": 0.05, "sampleCount": 15000 } ] }
        }
        """);

        List<AramkitChampionRankEntry> champs = AramkitTelemetryService.ParseChampionRankings(champDoc, champByKey);
        Assert.Single(champs);
        Assert.Equal("Yasuo", champs[0].ChampionId);
        Assert.Equal(58.85, champs[0].WinRatePct, 2);

        List<AramkitItemRankEntry> items = AramkitTelemetryService.ParseItemRankings(
            itemDoc, catalog.Items, (id, name, raw) => catalog.ResolveItemIconUrl(id, name, raw));
        Assert.Single(items);
        Assert.Equal("毁坏仪式", items[0].Name);
        Assert.Equal(58.76, items[0].WinRatePct, 2);

        List<AramkitAugmentRankDetail> augs = AramkitTelemetryService.ParseAugmentRankings(
            augDoc, augMeta, (id, name, raw) => catalog.ResolveAugmentIconUrl(id, name, raw));
        Assert.Single(augs);
        Assert.Equal("测试强化", augs[0].Name);
        Assert.Equal(57.87, augs[0].WinRatePct, 2);

        List<AramkitFunBoard> boards = AramkitTelemetryService.ParseFunBoards(
            funDoc, champByKey, augMeta, (id, name, raw) => catalog.ResolveAugmentIconUrl(id, name, raw));
        Assert.Equal(4, boards.Count);
        Assert.Equal("黑马宝藏", boards[0].Title);
        Assert.Equal("Yasuo", boards[0].Rows[0].TargetChampionId);
        Assert.Equal("海克斯甲", boards[1].Rows[0].PrimaryName);
    }

    [Fact]
    public void CatalogService_CustomBuildStoreAndItemHelpers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_tests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CatalogService(tempDir);
            var customization = new HeroBuildCustomization
            {
                ChampionId = "Yasuo",
                SelectedStrategyId = "archetype:crit",
                CustomCoreItemIds = null
            };
            catalog.SaveBuildCustomization(customization);

            HeroBuildCustomization? loaded = catalog.GetBuildCustomization("Yasuo");
            Assert.NotNull(loaded);
            Assert.Equal("archetype:crit", loaded.SelectedStrategyId);
            Assert.Null(loaded.CustomCoreItemIds);

            loaded.CustomCoreItemIds = new List<string> { "3031" };
            catalog.SaveBuildCustomization(loaded);

            HeroBuildCustomization? reloaded = catalog.GetBuildCustomization("Yasuo");
            Assert.NotNull(reloaded);
            Assert.Equal(new[] { "3031" }, reloaded.CustomCoreItemIds);

            (string Id, string Name, string? IconUrl) item = catalog.ResolveItemDisplay("126697");
            Assert.Equal("狂妄", item.Name);
            Assert.False(string.IsNullOrEmpty(item.IconUrl));
            Assert.EndsWith(".png", item.IconUrl, StringComparison.OrdinalIgnoreCase);

            (string _, string namedItemName, string? _) = catalog.ResolveItemDisplay("name:短剑");
            Assert.Equal("短剑", namedItemName);

            IReadOnlyList<ItemCatalogEntry> search = catalog.SearchItems("无尽");
            Assert.Contains(search, i => i.Name == "无尽之刃");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void MainViewModel_BuildEditingAndClickThroughPersistence()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_vm_tests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CatalogService(tempDir);
            using var vm = new MainViewModel(catalog);

            vm.IsClickThroughLocked = true;
            Assert.True(catalog.LoadSettings().InGameOverlayClickThrough);

            vm.IsClickThroughLocked = false;
            Assert.False(catalog.LoadSettings().InGameOverlayClickThrough);

            Assert.True(vm.CoreBuildItems.Count > 0);
            Assert.False(vm.IsBuildCustomized);

            string firstCoreId = vm.CoreBuildItems[0].Id;
            vm.PromoteToCoreItemCommand.Execute("3089");
            Assert.True(vm.IsBuildCustomized);
            Assert.Contains(vm.CoreBuildItems, b => b.Id == "3089");

            if (vm.CoreBuildItems.Count > 1)
            {
                BuildItemDisplay first = vm.CoreBuildItems[0];
                vm.MoveCoreItemRightCommand.Execute(first);
                Assert.Equal(firstCoreId, vm.CoreBuildItems[1].Id);
            }

            vm.RemoveCoreItemCommand.Execute("3089");
            Assert.DoesNotContain(vm.CoreBuildItems, b => b.Id == "3089");

            vm.ResetBuildCustomizationCommand.Execute(null);
            Assert.False(vm.IsBuildCustomized);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static class SharedWpfAppHost
    {
        private static readonly object Gate = new();
        private static System.Windows.Threading.Dispatcher? _dispatcher;

        public static void Run(Action action)
        {
            EnsureStarted();
            _dispatcher!.Invoke(action);
        }

        private static void EnsureStarted()
        {
            if (_dispatcher is not null) return;
            lock (Gate)
            {
                if (_dispatcher is not null) return;
                using var ready = new ManualResetEventSlim(false);
                var t = new Thread(() =>
                {
                    if (System.Windows.Application.Current is null)
                    {
                        HexGem.App.DisableStartupForTests = true;
                        var app = new HexGem.App();
                        app.InitializeComponent();
                    }
                    _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    ready.Set();
                    System.Windows.Threading.Dispatcher.Run();
                })
                {
                    IsBackground = true
                };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                ready.Wait();
            }
        }
    }

    [Fact]
    public void MainWindow_CloseHidesToTrayByDefault_AndExplicitExitClosesCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_tray_tests_" + Guid.NewGuid().ToString("N"));
        bool stillAliveAfterClose = false;
        bool visibleAfterClose = true;
        bool closedAfterExplicitExit = false;

        try
        {
            SharedWpfAppHost.Run(() =>
            {
                var vm = new MainViewModel(new CatalogService(tempDir));
                var win = new MainWindow(vm);
                win.Closed += (_, _) => closedAfterExplicitExit = true;
                win.Show();
                win.UpdateLayout();

                // Default Close() hides to tray (via deferred BeginInvoke after Closing unwinds) and cancels termination
                win.Close();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    () => { },
                    System.Windows.Threading.DispatcherPriority.Background);
                stillAliveAfterClose = !closedAfterExplicitExit;
                visibleAfterClose = win.IsVisible;

                // Explicit exit closes MainWindow cleanly
                win.RequestExplicitExit();
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        Assert.True(stillAliveAfterClose);
        Assert.False(visibleAfterClose);
        Assert.True(closedAfterExplicitExit);
    }

    [Fact]
    public void MainWindow_TrayMenuExitClick_ClosesHiddenWindowAndDisposesTrayIcon()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_tray_menu_" + Guid.NewGuid().ToString("N"));
        bool closedByMenu = false;
        bool trayDisposed = false;

        try
        {
            SharedWpfAppHost.Run(() =>
            {
                var vm = new MainViewModel(new CatalogService(tempDir));
                var win = new MainWindow(vm);
                win.Closed += (_, _) => closedByMenu = true;
                win.Show();
                win.UpdateLayout();

                // Hide to tray first
                win.Close();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    () => { },
                    System.Windows.Threading.DispatcherPriority.Background);
                Assert.False(win.IsVisible);
                Assert.False(closedByMenu);

                // Invoke real ContextMenuStrip item "退出海克斯宝石"
                var trayField = typeof(MainWindow).GetField(
                    "_trayIcon",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var tray = trayField?.GetValue(win) as System.Windows.Forms.NotifyIcon;
                Assert.NotNull(tray);
                Assert.NotNull(tray!.ContextMenuStrip);

                System.Windows.Forms.ToolStripItem? exitItem = null;
                foreach (System.Windows.Forms.ToolStripItem item in tray.ContextMenuStrip!.Items)
                {
                    if (item.Text == "退出海克斯宝石")
                    {
                        exitItem = item;
                        break;
                    }
                }
                Assert.NotNull(exitItem);
                exitItem!.PerformClick();

                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    () => { },
                    System.Windows.Threading.DispatcherPriority.Background);

                trayDisposed = trayField!.GetValue(win) is null;
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        Assert.True(closedByMenu);
        Assert.True(trayDisposed);
    }

    [Fact]
    public void AugmentOverlayWindow_TracksVisibleBadgeCount_AndViewModelEnforcesMin3Cards()
    {
        Exception? uiEx = null;
        int visible3 = -1;
        int visible4 = -1;
        int visibleAfterHide = -1;

        var sta = new Thread(() =>
        {
            System.Windows.Threading.Dispatcher? disp = null;
            AugmentOverlayWindow? win = null;
            try
            {
                disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                win = new AugmentOverlayWindow();
                var cards3 = new[]
                {
                    new AugmentChoiceEvaluation(0, "狂热者", "狂热者", "54%", true, "8%", null, "黄金", false, false, null, 0.3116, 0.37),
                    new AugmentChoiceEvaluation(1, "秘术冲拳", "秘术冲拳", "65%", true, "18%", "#1", "棱彩", true, false, null, 0.5038, 0.37),
                    new AugmentChoiceEvaluation(2, "升级：死亡之舞", "升级：死亡之舞", "56%", true, "9%", null, "黄金", false, false, null, 0.6960, 0.37)
                };
                win.ShowAugments(new System.Drawing.Rectangle(0, 0, 1920, 1080), cards3);
                visible3 = win.VisibleBadgeCount;

                var cards4 = new[]
                {
                    new AugmentChoiceEvaluation(0, "狂热者", "狂热者", "54%", true, "8%", null, "黄金", false, false, null, 0.2200, 0.37),
                    new AugmentChoiceEvaluation(1, "秘术冲拳", "秘术冲拳", "65%", true, "18%", "#1", "棱彩", true, false, null, 0.4090, 0.37),
                    new AugmentChoiceEvaluation(2, "珠光护手", "珠光护手", "57%", true, "12%", "#2", "棱彩", true, false, null, 0.5980, 0.37),
                    new AugmentChoiceEvaluation(3, "升级：死亡之舞", "升级：死亡之舞", "56%", true, "9%", null, "黄金", false, false, null, 0.7870, 0.37)
                };
                win.ShowAugments(new System.Drawing.Rectangle(0, 0, 1920, 1080), cards4);
                visible4 = win.VisibleBadgeCount;

                win.HideAugments();
                visibleAfterHide = win.VisibleBadgeCount;
                win.Close();
            }
            catch (Exception ex) { uiEx = ex; }
            finally { disp?.InvokeShutdown(); }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(uiEx);
        Assert.Equal(3, visible3);
        Assert.Equal(4, visible4);
        Assert.Equal(0, visibleAfterHide);

        var partial2 = new AugmentScreenOcrResult
        {
            IsAugmentScreenDetected = true,
            Cards = new[]
            {
                new AugmentChoiceEvaluation(0, "狂热者", "狂热者", "54%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(1, "秘术冲拳", "秘术冲拳", "65%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(2, string.Empty, null, null, false, null, null, null, false, false, null)
            }
        };
        Assert.Equal(2, partial2.MatchedCardCount);
        Assert.False(MainViewModel.ShouldDisplayScanResult(partial2, isManualTrigger: false));

        var full4 = new AugmentScreenOcrResult
        {
            IsAugmentScreenDetected = true,
            Cards = new[]
            {
                new AugmentChoiceEvaluation(0, "狂热者", "狂热者", "54%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(1, "秘术冲拳", "秘术冲拳", "65%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(2, "珠光护手", "珠光护手", "57%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(3, "升级：死亡之舞", "升级：死亡之舞", "56%", true, null, null, null, false, false, null)
            }
        };
        Assert.Equal(4, full4.MatchedCardCount);
        Assert.Equal(4, full4.SlotCount);
        Assert.True(MainViewModel.ShouldDisplayScanResult(full4, isManualTrigger: false));
        Assert.Same(full4, MainViewModel.SelectPreferredScanResult(partial2, full4));
    }

    [Fact]
    public async Task AugmentScreenOcrService_TransitionsCleanlyBetween3CardsAnd4CardsWithoutConfusion()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "haidou_test_3v4_" + Guid.NewGuid().ToString("N")));
        AramkitHeroGuide? yasuo = catalog.GetCachedGuide("Yasuo");
        var ocr = new AugmentScreenOcrService();

        using var bmp3 = RenderTestCardsBitmap(1920, 1080, 0.395, new[] { "狂热者", "秘术冲拳", "升级：死亡之舞" }, useFourCards: false);
        AugmentScreenOcrResult r3 = await ocr.EvaluateBitmapAsync(bmp3, yasuo, catalog.AugmentsByName);
        Assert.True(r3.IsAugmentScreenDetected);
        Assert.Equal(3, r3.SlotCount);
        Assert.Equal(3, r3.MatchedCardCount);

        using var bmp4 = RenderTestCardsBitmap(1920, 1080, 0.395, new[] { "狂热者", "秘术冲拳", "珠光护手", "升级：死亡之舞" }, useFourCards: true);
        AugmentScreenOcrResult r4 = await ocr.EvaluateBitmapAsync(bmp4, yasuo, catalog.AugmentsByName);
        Assert.True(r4.IsAugmentScreenDetected);
        Assert.Equal(4, r4.SlotCount);
        Assert.Equal(4, r4.MatchedCardCount);

        // Switch back from 4-card state to 3-card state without leaving phantom 4th slot
        AugmentScreenOcrResult r3Again = await ocr.EvaluateBitmapAsync(bmp3, yasuo, catalog.AugmentsByName);
        Assert.True(r3Again.IsAugmentScreenDetected);
        Assert.Equal(3, r3Again.SlotCount);
        Assert.Equal(3, r3Again.MatchedCardCount);
    }

    private static System.Drawing.Bitmap RenderTestCardsBitmap(
        int width,
        int height,
        double titleYRatio,
        string[] titles,
        bool useFourCards)
    {
        var bmp = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp);
        g.Clear(System.Drawing.Color.FromArgb(14, 24, 38));
        float fontPx = height * 0.021f;
        using var font = new System.Drawing.Font("Microsoft YaHei", fontPx, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
        using var textBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(242, 232, 210));
        using var cardBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(12, 26, 36));
        using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(180, 175, 160), 3f);

        double[] centers = AugmentScreenOcrService.GetDefaultCardCenterRatios(useFourCards ? 4 : 3);
        float cardW = width * (useFourCards ? 0.145f : 0.16f);
        float cardH = height * 0.52f;
        for (int i = 0; i < titles.Length; i++)
        {
            double cx = centers[i];
            g.FillRectangle(cardBrush, (float)(cx * width - cardW / 2f), (float)((titleYRatio - 0.19) * height), cardW, cardH);
            g.DrawRectangle(borderPen, (float)(cx * width - cardW / 2f), (float)((titleYRatio - 0.19) * height), cardW, cardH);
            System.Drawing.SizeF sz = g.MeasureString(titles[i], font);
            g.DrawString(titles[i], font, textBrush, (float)(cx * width - sz.Width / 2f), (float)(titleYRatio * height));
        }
        return bmp;
    }

    [Fact]
    public void MainWindow_NavigationCoversFourTabsWithoutMatchHistory()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_nav4_" + Guid.NewGuid().ToString("N"));
        int navToSettings = -1;
        int navViaRadio = -1;

        try
        {
            SharedWpfAppHost.Run(() =>
            {
                var vm = new MainViewModel(new CatalogService(tempDir));
                var win = new MainWindow(vm);
                win.Show();
                win.UpdateLayout();

                vm.OpenSettingsCommand.Execute(null);
                navToSettings = vm.ActiveNavIndex;
                win.UpdateLayout();

                // Verify sidebar RadioButton checked state drives Settings tab 3 and no tab 4 exists
                vm.SelectNavCommand.Execute("0");
                var settingsRadio = FindLogicalChild<System.Windows.Controls.RadioButton>(
                    win,
                    rb => Equals(rb.CommandParameter?.ToString(), "3"));
                var removedTab4 = FindLogicalChild<System.Windows.Controls.RadioButton>(
                    win,
                    rb => Equals(rb.CommandParameter?.ToString(), "4"));
                Assert.NotNull(settingsRadio);
                Assert.Null(removedTab4);
                settingsRadio!.IsChecked = true;
                win.UpdateLayout();
                navViaRadio = vm.ActiveNavIndex;

                win.RequestExplicitExit();
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        Assert.Equal(3, navToSettings);
        Assert.Equal(3, navViaRadio);
    }

    private static T? FindLogicalChild<T>(System.Windows.DependencyObject root, Func<T, bool> predicate)
        where T : System.Windows.DependencyObject
    {
        foreach (object? child in System.Windows.LogicalTreeHelper.GetChildren(root))
        {
            if (child is System.Windows.DependencyObject dep)
            {
                if (dep is T typed && predicate(typed))
                    return typed;
                T? nested = FindLogicalChild(dep, predicate);
                if (nested is not null)
                    return nested;
            }
        }
        return null;
    }

    [Fact]
    public void MainViewModel_RecommendedBuildDisplay_DoesNotTrackOwnedItems()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_build_display_tests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CatalogService(tempDir);
            using var vm = new MainViewModel(catalog);
            Assert.True(vm.CoreBuildItems.Count > 0);
            Assert.All(vm.CoreBuildItems, item =>
            {
                Assert.False(string.IsNullOrWhiteSpace(item.Id));
                Assert.False(string.IsNullOrWhiteSpace(item.Name));
            });

            // Item ownership confirmation properties/methods must be completely removed
            Assert.Null(typeof(BuildItemDisplay).GetProperty("IsOwned"));
            Assert.Null(typeof(MainViewModel).GetProperty("CoreBuildOwnedSummary"));
            Assert.Null(typeof(LiveGameParsed).GetProperty("OwnedItemIds"));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void MainViewModel_SelectNavCommand_SupportsAllFourTabsIncludingSettingsTab3()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_nav_tabs_" + Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CatalogService(tempDir);
            using var vm = new MainViewModel(catalog);

            vm.SelectNavCommand.Execute("3");
            Assert.Equal(3, vm.ActiveNavIndex);

            vm.SelectNavCommand.Execute("2");
            Assert.Equal(2, vm.ActiveNavIndex);

            vm.SelectNavCommand.Execute("1");
            Assert.Equal(1, vm.ActiveNavIndex);

            vm.SelectNavCommand.Execute("0");
            Assert.Equal(0, vm.ActiveNavIndex);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void MainViewModel_MatchOverlayTransition_RespectsManualToggleState()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_overlay_toggle_" + Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CatalogService(tempDir);
            using var vm = new MainViewModel(catalog);

            Assert.False(vm.IsInGameOverlayVisible);

            // Auto-shown on match entry -> auto-hides on match exit
            vm.SetOverlayVisibleFromMatchTransition(true);
            Assert.True(vm.IsInGameOverlayVisible);
            vm.SetOverlayVisibleFromMatchTransition(false);
            Assert.False(vm.IsInGameOverlayVisible);

            // Manual toggle stays enabled even when a match ends
            vm.IsInGameOverlayVisible = true;
            Assert.True(vm.IsInGameOverlayVisible);
            vm.SetOverlayVisibleFromMatchTransition(false);
            Assert.True(vm.IsInGameOverlayVisible);

            // Entering another match while already manually open still does not steal manual ownership on exit
            vm.SetOverlayVisibleFromMatchTransition(true);
            vm.SetOverlayVisibleFromMatchTransition(false);
            Assert.True(vm.IsInGameOverlayVisible);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void OverlayWindows_NonExplicitClose_HidesInsteadOfDestroyingInstance()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "haidou_overlay_close_" + Guid.NewGuid().ToString("N"));
        bool inGameReused = false;
        bool augmentReused = false;

        try
        {
            SharedWpfAppHost.Run(() =>
            {
                using var vm = new MainViewModel(new CatalogService(tempDir));
                var inGame = new InGameOverlayWindow(vm);
                inGame.ShowOverlay();
                Assert.True(inGame.IsVisible);

                // Simulate Alt+F4 / WM_CLOSE before explicit shutdown: must cancel & hide, keeping instance reusable
                inGame.Close();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    new Action(() => { }),
                    System.Windows.Threading.DispatcherPriority.Background);
                Assert.False(inGame.IsVisible);

                inGame.ShowOverlay();
                inGameReused = inGame.IsVisible;
                Assert.True(inGameReused);

                inGame.PrepareExplicitClose();
                inGame.Close();

                var aug = new AugmentOverlayWindow();
                var cards = new[]
                {
                    new AugmentChoiceEvaluation(0, "夜狩", "夜狩", "55.2%", false, "11.0%", "#2", "黄金", false, false, null, 0.31, 0.38),
                    new AugmentChoiceEvaluation(1, "狂热者", "狂热者", "54.0%", true, "8.0%", null, "黄金", false, false, null, 0.50, 0.38),
                    new AugmentChoiceEvaluation(2, "小巨人", "小巨人", "52.1%", false, "6.5%", null, "白银", false, false, null, 0.69, 0.38),
                };
                aug.ShowAugments(new System.Drawing.Rectangle(0, 0, 1920, 1080), cards);
                Assert.True(aug.IsVisible);

                aug.Close();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    new Action(() => { }),
                    System.Windows.Threading.DispatcherPriority.Background);
                Assert.False(aug.IsVisible);

                aug.ShowAugments(new System.Drawing.Rectangle(0, 0, 1920, 1080), cards);
                augmentReused = aug.IsVisible && aug.VisibleBadgeCount == 3;
                Assert.True(augmentReused);

                aug.PrepareExplicitClose();
                aug.Close();
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        Assert.True(inGameReused);
        Assert.True(augmentReused);
    }

    [Fact]
    public void GameDetector_BuildCandidateLockfilePaths_PrioritizesProcessDirAndCoversAllDrives()
    {
        IReadOnlyList<string> paths = GameDetectorService.BuildCandidateLockfilePaths(
            customLolDir: @"E:\Games\英雄联盟\LeagueClient\LeagueClientUx.exe",
            processDirectories: new[] { @"F:\CustomLOL\LeagueClient" },
            registryDirectories: new[] { @"G:\Tencent\LOL" },
            driveRoots: new[] { @"C:\", @"E:\" });

        Assert.True(paths.Count > 5);
        // Live running process directory must come first
        Assert.Contains("F:", paths[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lockfile", paths[0], StringComparison.OrdinalIgnoreCase);
        // Custom exe path should normalize to its directory's lockfile
        Assert.Contains(paths, p => p.Contains("Games", StringComparison.OrdinalIgnoreCase) && p.EndsWith("lockfile", StringComparison.OrdinalIgnoreCase));
        // E: drive WeGame default path must be included
        Assert.Contains(paths, p => p.StartsWith(@"E:\", StringComparison.OrdinalIgnoreCase) && p.Contains("WeGameApps", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AugmentScreenOcrService_GoldTwoCharAugments_OverflowAndVulnerable_RecognizedAcrossCalibrationAndReroll()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "hexgem_gold2_" + Guid.NewGuid().ToString("N")));
        AramkitHeroGuide? yasuo = catalog.GetCachedGuide("Yasuo");
        IReadOnlyDictionary<string, HeroAugmentStatEntry> yasuoStats = catalog.GetHeroAugmentStats(157);
        var ocr = new AugmentScreenOcrService();

        const int w = 2560, h = 1440;
        // Reproduces real 2560x1440 gold card geometry: title sits around y=555 (~0.385), category sub-tag ("伤害") below
        static System.Drawing.Bitmap RenderGoldCards(string[] titles)
        {
            var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.FromArgb(14, 24, 38));
            using var titleFont = new System.Drawing.Font("Microsoft YaHei", h * 0.022f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            using var tagFont = new System.Drawing.Font("Microsoft YaHei", h * 0.013f, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Pixel);
            using var goldBg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(206, 158, 36));
            using var warmGoldText = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(252, 238, 188));
            using var tagBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(215, 200, 160));
            using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(232, 196, 84), 4f);

            for (int i = 0; i < 3; i++)
            {
                double cx = AugmentScreenOcrService.CardCenterRatios[i];
                float cardW = w * 0.16f;
                float cardH = h * 0.52f;
                g.FillRectangle(goldBg, (float)(cx * w - cardW / 2f), (float)(0.20 * h), cardW, cardH);
                g.DrawRectangle(borderPen, (float)(cx * w - cardW / 2f), (float)(0.20 * h), cardW, cardH);

                System.Drawing.SizeF tsz = g.MeasureString(titles[i], titleFont);
                g.DrawString(titles[i], titleFont, warmGoldText, (float)(cx * w - tsz.Width / 2f), (float)(0.382 * h));

                System.Drawing.SizeF ssz = g.MeasureString("伤害", tagFont);
                g.DrawString("伤害", tagFont, tagBrush, (float)(cx * w - ssz.Width / 2f), (float)(0.415 * h));
            }
            return bmp;
        }

        // Pass 1: triggers recognition & locks calibration for 2560x1440
        using (var bmp1 = RenderGoldCards(new[] { "奥术公理", "溢流", "关键暴击" }))
        {
            AugmentScreenOcrResult r1 = await ocr.EvaluateBitmapAsync(
                bmp1, yasuo, catalog.AugmentsByName, bypassBorderFilter: false,
                heroName: "亚索", heroBaseWinRatePct: 58.1, heroAugmentStats: yasuoStats);
            Assert.True(r1.IsAugmentScreenDetected, $"Pass1 failed: {r1.RawOcrSample}");
            Assert.Equal("奥术公理", r1.Cards[0].MatchedName);
            Assert.Equal("溢流", r1.Cards[1].MatchedName);
            Assert.Equal("关键暴击", r1.Cards[2].MatchedName);
        }

        // Pass 2 (post-calibration reroll): two 2-char gold cards ("易损", "溢流") must NOT be top-clipped!
        using (var bmp2 = RenderGoldCards(new[] { "易损", "溢流", "有始有终" }))
        {
            AugmentScreenOcrResult r2 = await ocr.EvaluateBitmapAsync(
                bmp2, yasuo, catalog.AugmentsByName, bypassBorderFilter: false,
                heroName: "亚索", heroBaseWinRatePct: 58.1, heroAugmentStats: yasuoStats);
            Assert.True(r2.IsAugmentScreenDetected, $"Pass2 failed: {r2.RawOcrSample}");
            Assert.Equal("易损", r2.Cards[0].MatchedName);
            Assert.Equal("溢流", r2.Cards[1].MatchedName);
            Assert.Equal("有始有终", r2.Cards[2].MatchedName);
        }
    }

    [Fact]
    public async Task AugmentScreenOcrService_InGameItemShopPrices_NotMisidentifiedAsAugmentScreen()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "hexgem_shopguard_" + Guid.NewGuid().ToString("N")));
        AramkitHeroGuide? yasuo = catalog.GetCachedGuide("Yasuo");
        var ocr = new AugmentScreenOcrService();

        const int w = 1920, h = 1080;
        using var shopBmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(shopBmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(16, 22, 28));
            using var font = new System.Drawing.Font("Microsoft YaHei", 22f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(230, 220, 195));
            g.DrawString("巨型九头蛇", font, brush, w * 0.28f, h * 0.30f);
            g.DrawString("贪欲九头蛇", font, brush, w * 0.52f, h * 0.30f);
            g.DrawString("3300", font, brush, w * 0.28f, h * 0.38f);
            g.DrawString("2850", font, brush, w * 0.52f, h * 0.38f);
            g.DrawString("售价：2100", font, brush, w * 0.72f, h * 0.38f);
        }

        AugmentScreenOcrResult res = await ocr.EvaluateBitmapAsync(shopBmp, yasuo, catalog.AugmentsByName, bypassBorderFilter: false);
        Assert.False(res.IsAugmentScreenDetected, $"Shop screen falsely matched as augment cards: {res.RawOcrSample}");
    }

    [Fact]
    public async Task ImageCacheService_DeduplicatesNetworkRequests_AndServesRepeatLoadsFromDiskAndMemory()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "hexgem_imgcache_" + Guid.NewGuid().ToString("N"));
        try
        {
            // Generate a tiny valid 16x16 PNG in memory
            byte[] pngBytes;
            using (var bmp = new System.Drawing.Bitmap(16, 16))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            using (var ms = new MemoryStream())
            {
                g.Clear(System.Drawing.Color.Cyan);
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                pngBytes = ms.ToArray();
            }

            int httpHits = 0;
            var stubHandler = new CountingImageHandler(async () =>
            {
                Interlocked.Increment(ref httpHits);
                await Task.Delay(30);
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.ByteArrayContent(pngBytes)
                };
            });

            using var http = new System.Net.Http.HttpClient(stubHandler);
            const string testUrl = "https://ddragon.leagueoflegends.com/cdn/test/img/champion/Yasuo.png";

            // 1. Concurrent cold requests deduplicate into exactly 1 HTTP request and populate L1 + L2 cache
            using (var svc1 = new ImageCacheService(tempDir, http))
            {
                Task<System.Windows.Media.Imaging.BitmapSource?> t1 = svc1.GetImageAsync(testUrl, 48);
                Task<System.Windows.Media.Imaging.BitmapSource?> t2 = svc1.GetImageAsync(testUrl, 48);
                System.Windows.Media.Imaging.BitmapSource?[] results = await Task.WhenAll(t1, t2);

                Assert.NotNull(results[0]);
                Assert.Same(results[0], results[1]);
                Assert.True(results[0]!.IsFrozen);
                Assert.Equal(1, httpHits);
                Assert.True(svc1.TryGetCachedInMemory(testUrl, 48, out var memHit));
                Assert.Same(results[0], memHit);
                Assert.True(File.Exists(svc1.GetDiskCachePath(testUrl)));
            }

            // 2. Fresh ImageCacheService (simulated app restart): serves directly from L2 disk cache with ZERO HTTP hits
            using (var svc2 = new ImageCacheService(tempDir, http))
            {
                System.Windows.Media.Imaging.BitmapSource? fromDisk = await svc2.GetImageAsync(testUrl, 48);
                Assert.NotNull(fromDisk);
                Assert.True(fromDisk!.IsFrozen);
                Assert.Equal(1, httpHits);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void MainViewModel_ConfirmedPartialResult_AcceptsStable2CardMatchAndRejectsTransientFalsePositive()
    {
        var scan2A = new AugmentScreenOcrResult
        {
            IsAugmentScreenDetected = true,
            Cards = new[]
            {
                new AugmentChoiceEvaluation(0, "罪恶快感！", "罪恶快感！", "55%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(1, string.Empty, null, null, false, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(2, "虚幻武器", "虚幻武器", "58%", true, null, null, null, false, false, null)
            }
        };
        var scan2B = new AugmentScreenOcrResult
        {
            IsAugmentScreenDetected = true,
            Cards = new[]
            {
                new AugmentChoiceEvaluation(0, "罪恶快感", "罪恶快感！", "55%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(1, string.Empty, null, null, false, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(2, "虚幻武器", "虚幻武器", "58%", true, null, null, null, false, false, null)
            }
        };
        var scanEmpty = new AugmentScreenOcrResult
        {
            IsAugmentScreenDetected = false,
            Cards = Array.Empty<AugmentChoiceEvaluation>()
        };
        var scanDifferent = new AugmentScreenOcrResult
        {
            IsAugmentScreenDetected = true,
            Cards = new[]
            {
                new AugmentChoiceEvaluation(0, "狂热者", "狂热者", "54%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(1, "秘术冲拳", "秘术冲拳", "65%", true, null, null, null, false, false, null),
                new AugmentChoiceEvaluation(2, string.Empty, null, null, false, null, null, null, false, false, null)
            }
        };

        // Stable 2-card match across 2 consecutive frames -> confirmed!
        Assert.True(MainViewModel.ShouldDisplayConfirmedPartialResult(scan2A, scan2B));
        // Transient gameplay false positive (retry drops to 0) -> rejected!
        Assert.False(MainViewModel.ShouldDisplayConfirmedPartialResult(scan2A, scanEmpty));
        // Unstable mismatched cards across frames -> rejected!
        Assert.False(MainViewModel.ShouldDisplayConfirmedPartialResult(scan2A, scanDifferent));
    }

    [Fact]
    public async Task AugmentScreenOcrService_WarmupAndDirectSoftwareBitmapPipeline_RecognizesFast()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "hexgem_fast_ocr_" + Guid.NewGuid().ToString("N")));
        AramkitHeroGuide? yasuo = catalog.GetCachedGuide("Yasuo");
        var ocr = new AugmentScreenOcrService();
        ocr.WarmupInBackground();

        // Wait briefly for background warmup to complete
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!ocr.IsOcrInitialized && DateTime.UtcNow < deadline)
            await Task.Delay(15);
        Assert.True(ocr.IsOcrInitialized);
        Assert.True(ocr.IsOcrAvailable);

        using var bmp2K = RenderTestCardsBitmap(2560, 1440, 0.395, new[] { "罪恶快感！", "秘术冲拳", "虚幻武器" }, useFourCards: false);
        // Prime once then time steady-state 2K scan
        AugmentScreenOcrResult warmRes = await ocr.EvaluateBitmapAsync(bmp2K, yasuo, catalog.AugmentsByName);
        Assert.True(warmRes.IsAugmentScreenDetected);
        Assert.Equal(3, warmRes.MatchedCardCount);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        AugmentScreenOcrResult timed = await ocr.EvaluateBitmapAsync(bmp2K, yasuo, catalog.AugmentsByName);
        sw.Stop();
        Assert.True(timed.IsAugmentScreenDetected);
        Assert.Equal(3, timed.MatchedCardCount);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"Expected fast 2K OCR scan, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void ArchmageRefreshGuideService_CoversAll18DocumentedChampionsAndGatingRules()
    {
        var catalog = new CatalogService(Path.Combine(Path.GetTempPath(), "hexgem_archmage_cat_" + Guid.NewGuid().ToString("N")));
        Assert.Equal(18, ArchmageRefreshGuideService.AllGuides.Count);

        // Every documented champion ID must exist in the catalog
        foreach (string champId in ArchmageRefreshGuideService.AllGuides.Keys)
        {
            Assert.NotNull(catalog.FindByIdentifier(champId));
        }

        // Normally (no augments picked or without "大法师") -> never shown
        Assert.Null(ArchmageRefreshGuideService.ResolveActiveTip("Teemo", Array.Empty<string>()));
        Assert.Null(ArchmageRefreshGuideService.ResolveActiveTip("Teemo", new[] { "秘术冲拳", "纯粹主义者 - 术师" }));

        // Non-documented champion even WITH "大法师" -> never shown
        Assert.Null(ArchmageRefreshGuideService.ResolveActiveTip("Yasuo", new[] { "大法师" }));

        // Documented champion WITH "大法师" -> shown with exact thresholds & build hints
        ArchmageRefreshTipView? teemoTip = ArchmageRefreshGuideService.ResolveActiveTip("Teemo", new[] { "大法师" });
        Assert.NotNull(teemoTip);
        Assert.False(teemoTip!.HasPuristAugment);
        Assert.Contains("WR互刷", teemoTip.BadgeTitle);
        Assert.Contains("5级W、3级大招", teemoTip.ThresholdSummary);
        Assert.Contains("427 急速", teemoTip.ThresholdSummary);
        Assert.Contains("246", teemoTip.ThresholdSummary);
        Assert.Contains("残疫、纳什之牙", teemoTip.ItemSummary);

        // Adding "纯粹主义者 - 术师" lowers required haste readout
        ArchmageRefreshTipView? teemoPurist = ArchmageRefreshGuideService.ResolveActiveTip("Teemo", new[] { "大法师", "纯粹主义者 - 术师" });
        Assert.NotNull(teemoPurist);
        Assert.True(teemoPurist!.HasPuristAugment);
        Assert.Contains("仅需 246 急速", teemoPurist.ThresholdSummary);

        // Spot-check special entries (Zilean has no purist haste; Jayce/Alistar/MissFortune include role tags)
        ArchmageRefreshTipView? zilean = ArchmageRefreshGuideService.ResolveActiveTip("Zilean", new[] { "大法师" });
        Assert.NotNull(zilean);
        Assert.Contains("72 急速", zilean!.ThresholdSummary);
        Assert.DoesNotContain("纯粹主义者", zilean.ThresholdSummary);
        Assert.Contains("保证蓝量", zilean.ItemSummary);

        ArchmageRefreshTipView? jayce = ArchmageRefreshGuideService.ResolveActiveTip("Jayce", new[] { "大法师" });
        Assert.NotNull(jayce);
        Assert.Contains("炮形态", jayce!.BadgeTitle);
        Assert.Contains("魔切", jayce.ItemSummary);

        ArchmageRefreshTipView? mf = ArchmageRefreshGuideService.ResolveActiveTip("MissFortune", new[] { "大法师" });
        Assert.NotNull(mf);
        Assert.Contains("AP", mf!.BadgeTitle);
        Assert.Contains("不要冰杖", mf.ItemSummary);
    }

    [Fact]
    public void InGameOverlayWindow_ArchmageRefreshTip_ShowsOnlyForEligibleChampionWithArchmage()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "hexgem_archmage_ui_" + Guid.NewGuid().ToString("N"));
        try
        {
            SharedWpfAppHost.Run(() =>
            {
                using var vm = new MainViewModel(new CatalogService(tempDir));
                var overlay = new InGameOverlayWindow(vm);
                try
                {
                    overlay.Show();
                    overlay.UpdateLayout();

                    var fullBanner = (System.Windows.Controls.Border)overlay.FindName("ArchmageRefreshBanner");
                    var compactBanner = (System.Windows.Controls.Border)overlay.FindName("ArchmageRefreshCompactBanner");
                    Assert.NotNull(fullBanner);
                    Assert.NotNull(compactBanner);

                    // 1. Default (Yasuo, no augments) -> hidden
                    Assert.False(vm.HasArchmageRefreshTip);
                    Assert.Equal(System.Windows.Visibility.Collapsed, fullBanner.Visibility);
                    Assert.Equal(System.Windows.Visibility.Collapsed, compactBanner.Visibility);

                    // 2. Yasuo picks "大法师" -> still hidden (not in documented 18-hero roster)
                    vm.AddPickedAugmentCommand.Execute("大法师");
                    overlay.UpdateLayout();
                    Assert.False(vm.HasArchmageRefreshTip);
                    Assert.Equal(System.Windows.Visibility.Collapsed, fullBanner.Visibility);

                    // 3. Switch to Teemo while "大法师" is picked -> visible!
                    vm.SelectChampionAsync("Teemo").GetAwaiter().GetResult();
                    overlay.UpdateLayout();
                    Assert.True(vm.HasArchmageRefreshTip);
                    Assert.Equal(System.Windows.Visibility.Visible, fullBanner.Visibility);
                    Assert.Equal(System.Windows.Visibility.Visible, compactBanner.Visibility);
                    Assert.Contains("WR互刷", vm.ArchmageRefreshBadgeTitle);
                    Assert.Contains("427 急速", vm.ArchmageRefreshThresholdText);

                    // 4. Add "纯粹主义者 - 术师" -> threshold updates dynamically
                    vm.AddPickedAugmentCommand.Execute("纯粹主义者 - 术师");
                    overlay.UpdateLayout();
                    Assert.Contains("仅需 246 急速", vm.ArchmageRefreshThresholdText);

                    // 5. Remove "大法师" -> hidden again immediately
                    vm.RemovePickedAugmentCommand.Execute("大法师");
                    overlay.UpdateLayout();
                    Assert.False(vm.HasArchmageRefreshTip);
                    Assert.Equal(System.Windows.Visibility.Collapsed, fullBanner.Visibility);
                    Assert.Equal(System.Windows.Visibility.Collapsed, compactBanner.Visibility);
                }
                finally
                {
                    overlay.PrepareExplicitClose();
                    overlay.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void AppInfo_VersionComesFromProjectAndMatchesFileVersion()
    {
        Assert.Equal("1.1.0", HexGem.AppInfo.Version);
        Assert.Equal("海克斯宝石 · HexGem v1.1.0", HexGem.AppInfo.WindowTitle);
        Assert.Equal(new Version(1, 1, 0, 0), typeof(HexGem.AppInfo).Assembly.GetName().Version);
    }

    private sealed class CountingImageHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly Func<Task<System.Net.Http.HttpResponseMessage>> _factory;
        public CountingImageHandler(Func<Task<System.Net.Http.HttpResponseMessage>> factory) => _factory = factory;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request,
            CancellationToken cancellationToken) => _factory();
    }
}
