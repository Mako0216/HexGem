# HexGem 官网与国内加速通道部署指南（零服务器 · 免备案）

## 一、部署官网到 Cloudflare Pages（约 2 分钟）

1. 登录 [Cloudflare Dashboard](https://dash.cloudflare.com/)。
2. 左侧菜单进入 **Workers & Pages** → 点击 **Create** → 选择 **Pages** → **Connect to Git**。
3. 授权并选择 GitHub 仓库 `Mako0216/HexGem`。
4. 填写构建配置（纯静态零构建）：
   - **Production branch**：`main`
   - **Framework preset**：`None`
   - **Build command**：留空
   - **Build output directory**：`website`
5. 点击 **Save and Deploy**，几十秒后即可获得免费 HTTPS 官网地址 `https://hexgem.pages.dev`（以后每次推送 GitHub 会自动重新部署）。
6. 如需绑定自定义域名，在 Pages 项目的 **Custom domains** 中添加并按提示解析 DNS 即可，**无需国内 ICP 备案**。

---

## 二、部署国内高速下载通道（Cloudflare Workers 自建 `gh-proxy`）

1. 在 Cloudflare Dashboard 进入 **Workers & Pages** → **Create** → **Create Worker**。
2. 命名为例如 `hexgem-dl`，点击 **Deploy**，再点 **Edit code**。
3. 将 `website/worker/gh-proxy-worker.js` 中的全部代码复制覆盖进去，点击 **Deploy**。
   - 该脚本已锁定白名单，**仅允许代理 `Mako0216/HexGem` 的 Release 下载链接**，防止被他人滥用。
4. 复制 Worker 域名（如 `https://hexgem-dl.你的子域.workers.dev`；若国内访问 `*.workers.dev` 不稳定，在 Worker 的 **Settings → Domains & Routes** 中绑定一个自己的自定义子域名，如 `dl.yourdomain.com`，速度会更稳）。
5. 打开 `website/config.js`，填入 `cfWorkerBase`：
   ```js
   cfWorkerBase: 'https://dl.yourdomain.com',
   ```
   提交到 GitHub 后，官网的 **「国内高速下载」** 按钮会自动生效。

---

## 三、接入蓝奏云 / 123云盘备用（可选）

- 将 `release/HexGem.exe`（当前约 91.5 MB，位于蓝奏云 100 MB 免费限额内）上传到蓝奏云或 123云盘。
- 打开 `website/config.js`，将分享链接与提取码填入 `lanzou` 或 `pan123` 即可自动启用对应备用按钮。

---

## 四、后续发版只需改一处

每次在 GitHub 发布新 Release 后，只需修改 `website/config.js` 顶部的：
- `version`（例如 `'v1.2.0'`）
- `releaseDate`、`fileSize`、`changelog`
- （如有更新）网盘链接

GitHub 官方直链和 Cloudflare Workers 国内高速直链都会**自动按新版本号拼接更新**。
