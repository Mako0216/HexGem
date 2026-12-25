/**
 * ============================================================
 *  HexGem（海克斯宝石）官网唯一配置文件
 *  以后每次发布新版本，只需修改这里的版本号、大小与备用网盘链接即可
 * ============================================================
 */
window.HEXGEM_CONFIG = {
  // 基本信息
  appName: '海克斯宝石',
  appEnName: 'HexGem',
  tagline: '英雄联盟大乱斗 · 海克斯大乱斗桌面助手',
  version: 'v1.1.0',
  releaseDate: '2026-12-25',
  fileSize: '91.5 MB',
  fileName: 'HexGem.exe',
  systemReq: 'Windows 10 / 11 (64位)',

  // GitHub 仓库（格式：用户名/仓库名）
  githubRepo: 'Mako0216/HexGem',

  // ==========================================================
  // 多线下载配置
  // ==========================================================
  downloads: {
    // 1. GitHub 官方直链：留空时自动拼接为
    //    https://github.com/{githubRepo}/releases/download/{version}/{fileName}
    githubOfficial: '',

    // 2. 国内高速加速通道（Cloudflare Workers 自建 gh-proxy）
    //    部署 website/worker/gh-proxy-worker.js 后，将你的 Worker 域名填在这里
    //    示例：'https://hexgem-dl.你的子域.workers.dev'（末尾不带斜杠）
    //    填好后会自动拼接官方直链，后续发版只改上面的 version 即可自动生效！
    cfWorkerBase: 'https://hexgem-dl.paradiise0216.workers.dev',

    // 3. 蓝奏云备用（免登录直下，单文件约 100 MB 以内适用）
    lanzou: {
      url: '',   // 示例：'https://wwx.lanzout.com/xxxxxxxx'
      code: ''   // 提取码（若无提取码留空）
    },

    // 4. 123云盘备用（安装包超过 100 MB 时的免折腾备用）
    pan123: {
      url: '',   // 示例：'https://www.123pan.com/s/xxxxxxxx'
      code: ''   // 提取码（若无提取码留空）
    }
  },

  // 当前版本更新要点（显示在下载区可折叠的更新说明中）
  changelog: [
    '新增「大法师」刷新技能玩法提醒：覆盖 18 位英雄，仅在对应英雄选到「大法师」后自动显示，叠加「纯粹主义者」自动重算急速门槛',
    '修复金色两字海克斯（如「溢流」「易损」）漏识别与局内开商店误识别问题',
    '大幅优化局内海克斯 OCR 识别速度、程序启动速度与图标加载速度',
    '修复进入对局后部分英雄与装备图标不显示的问题',
    '精简界面与体积，移除战绩查询模块，保持单文件免安装交付'
  ],

  // ==========================================================
  // Bug 反馈配置
  // ==========================================================
  feedback: {
    // 日志目录提示（点击可一键复制）
    logPath: '%LocalAppData%\\HexGem\\logs',

    // 可选：如果你有交流/反馈 QQ 群或邮箱，填在这里会自动在反馈区显示一键复制胶囊
    qqGroup: '',   // 示例：'123456789'
    email: ''      // 示例：'support@example.com'
  }
};
