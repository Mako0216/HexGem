# HexGem · 海克斯宝石

> 英雄联盟 **大乱斗 / 海克斯大乱斗（ARAM Mayhem）** 桌面客户端与局内悬浮助手
> 纯 **.NET 8 WPF**，发布为**单个 EXE**（自包含，无需安装运行库），默认以管理员身份运行。

**当前版本：v1.1.0** · [下载 HexGem.exe](../../releases/latest)

> [!NOTE]
> HexGem 只读取信息，**不会对游戏做任何自动化操作**。它只读取本地客户端状态和屏幕画面，不注入游戏进程，也不修改游戏内存或文件。

---

## 主要功能

### 1. 英雄攻略（客户端主界面）
- **选人自动同步**：通过本地 LCU 接口读取英雄选择 / 对局状态，锁定或预选英雄后自动切换到该英雄攻略。
- **ARAMKit 数据**：胜率、梯队评级、大乱斗数值调整、技能加点顺序、起手装、核心出装、备选 / 局势装。
- **多套出装思路**：编辑推荐 + 穿甲流 / 暴击流等原型套装，可切换、调整顺序、替换装备，自定义方案会保存在本地。
- **英雄专属海克斯数据**：该英雄每个海克斯的胜率、选取率、陷阱海克斯提示。
- **已选海克斯记录**：局内选卡时自动记录，也可手动补录，用于组合提醒。

### 2. 排行榜 / 趣味榜单
- 英雄、装备、海克斯的全量胜率排行。
- 趣味榜单：黑马宝藏、海克斯灵魂伴侣（高胜组合）、最佳双人组、最强克制。

### 3. 局内出装悬浮窗
- 置顶、半透明、可拖动的推荐出装面板，开局后自动显示。
- **F8** 切换完整模式 / 精简模式；**F9** 显示 / 隐藏；**F10** 锁定鼠标穿透（不影响游戏操作）。
- **「大法师」刷新技能玩法提醒**：在以下 18 位英雄选到「大法师」海克斯后，自动显示互刷连招、技能等级要求、技能急速门槛、推荐海克斯与推荐装备；同时选了「纯粹主义者 - 术师」时，急速门槛会自动更新为降低后的数值。未选「大法师」或不是这 18 位英雄时完全不显示。
  提莫、艾希、时光、蛮王、巨魔、机器人、女警、小丑、女枪(AP)、皇子、锐雯、牛头(坦克)、杰斯(炮形态)、龙女、狮子狗、小鱼人、吸血鬼、风女。

### 4. 局内海克斯识别（OCR）
- 出现海克斯选择界面时，自动用 **Windows 内置中文 OCR（WinRT）** 识别 3 张或 4 张卡牌，并在每张卡上方标出胜率、推荐程度、陷阱提示和高胜组合提示。
- 支持 1080p / 2K / 16:10 / 带鱼屏，支持国服 WeGame 窗口化与全屏。
- 针对金色两字海克斯（如「溢流」「易损」）做了专门的识别增强；打开商店时不会误弹识别结果。
- 重随时自动重新识别，左键选卡后自动记录已选海克斯。**F7** 手动触发扫描。

### 5. 设置与诊断
- 可录入自定义快捷键、悬浮窗透明度、重置窗口位置。
- 诊断日志（可复制 / 打开目录 / 清空）与识别截图调试开关。
- 关闭窗口时最小化到系统托盘。

---

## 目录结构

```
native/HexGem/            主程序源码
  ├─ Views/               主界面各页面（英雄攻略 / 排行榜 / 趣味榜单 / 设置）
  ├─ ViewModels/          MVVM 视图模型
  ├─ Services/            核心服务
  │   ├─ GameDetectorService        LCU / Live Client 对局与选人检测
  │   ├─ AramkitTelemetryService*   ARAMKit 数据抓取与解析
  │   ├─ CatalogService*            英雄 / 装备 / 海克斯数据与本地存储
  │   ├─ AugmentScreenOcrService*   海克斯界面截图与 OCR 识别
  │   ├─ AugmentMatcher             OCR 文本 → 海克斯模糊匹配与评估
  │   ├─ ArchmageRefreshGuideService 「大法师」刷新技能玩法数据
  │   ├─ ImageCacheService          图标内存 + 磁盘缓存
  │   ├─ Win32OverlayHelper         置顶 / 鼠标穿透 / 全局快捷键
  │   └─ DiagnosticLogger           诊断日志
  ├─ Controls/            自定义控件（异步缓存图片、快捷键录入框）
  ├─ Themes/              Apple Dark 风格主题
  ├─ InGameOverlayWindow  局内出装悬浮窗
  └─ AugmentOverlayWindow 海克斯识别结果悬浮窗
tests/HexGem.Tests/       xUnit 单元测试（47 项）
data/                     内置的 GZip 压缩基础数据（英雄 / 装备 / 海克斯 / 组合 / 攻略）
scripts/                  数据同步与资源生成 PowerShell 脚本
```

---

## 构建（需要 .NET 8 SDK、Windows 10 19041+）

```powershell
# 运行单元测试
dotnet test .\tests\HexGem.Tests\HexGem.Tests.csproj -c Release

# 本地运行
dotnet run --project .\native\HexGem\HexGem.csproj -c Release

# 发布为单个 EXE
dotnet publish .\native\HexGem\HexGem.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\release
```

版本号只需在 `native/HexGem/HexGem.csproj` 的 `<Version>` 中修改，界面和文件属性会自动同步（`app.manifest` 中的版本需手动同步）。

## 版本记录

| 版本 | 内容 |
|---|---|
| v1.1.0 | 新增「大法师」刷新技能玩法提醒；移除战绩查询；修复金色两字海克斯漏识别与商店界面误识别；海克斯识别大幅提速；启动与图标加载提速；修复进入对局后图标不显示的问题；版本号改为只在一处维护 |
| v1.0.0 | 更名为 HexGem（海克斯宝石），默认以管理员运行，发布为单个 EXE |

## 免责声明
本项目为个人学习交流用途，与 Riot Games / 腾讯无关。英雄联盟及相关素材版权归其所有者所有。
