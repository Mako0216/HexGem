/**
 * HexGem 专属国内高速下载代理（Cloudflare Workers 版精简 gh-proxy）
 *
 * 安全特性：
 * - 严格白名单：仅允许加速 Mako0216/HexGem 仓库的 GitHub Release 下载链接，防止被第三方盗刷流量
 * - 流式零缓冲透传：支持 100 MB+ 大文件及断点续传（Range 请求）
 * - 自动跟随 GitHub 302 跳转并校验证书级官方资产域名
 *
 * 部署方式：
 * 1. 登录 Cloudflare Dashboard -> Workers & Pages -> Create Worker
 * 2. 将本文件全部代码粘贴进去并点击 Deploy
 * 3. 复制生成的 https://xxx.workers.dev 地址，填入 website/config.js 中的 downloads.cfWorkerBase
 */

const ALLOWED_REPO = 'Mako0216/HexGem';
const ALLOWED_RELEASE_REGEX = new RegExp(
  `^https://github\\.com/${ALLOWED_REPO}/releases/download/[^/]+/[^/]+$`,
  'i'
);
const ALLOWED_REDIRECT_HOSTS = new Set([
  'objects.githubusercontent.com',
  'release-assets.githubusercontent.com',
  'github-releases.githubusercontent.com'
]);

export default {
  async fetch(request) {
    if (request.method !== 'GET' && request.method !== 'HEAD') {
      return new Response('Method Not Allowed', { status: 405 });
    }

    const reqUrl = new URL(request.url);
    const rawTarget = decodeURIComponent(reqUrl.pathname.replace(/^\/+/, ''));

    // 根路径健康检查
    if (!rawTarget) {
      return new Response(`HexGem Release Proxy Active (${ALLOWED_REPO})`, {
        status: 200,
        headers: { 'content-type': 'text/plain; charset=utf-8' }
      });
    }

    // 严格校验只允许本仓库的 Release 下载链接
    if (!ALLOWED_RELEASE_REGEX.test(rawTarget)) {
      return new Response('Forbidden: Only HexGem official release downloads are allowed.', {
        status: 403,
        headers: { 'content-type': 'text/plain; charset=utf-8' }
      });
    }

    const forwardHeaders = new Headers();
    const range = request.headers.get('Range');
    if (range) forwardHeaders.set('Range', range);
    forwardHeaders.set('User-Agent', 'HexGem-Release-Proxy/1.0');

    // 第 1 步：请求 GitHub Release 下载入口（不自动跟随，先校验 302 跳转目标域名）
    let upstream = await fetch(rawTarget, {
      method: request.method,
      headers: forwardHeaders,
      redirect: 'manual'
    });

    if (upstream.status >= 300 && upstream.status < 400) {
      const location = upstream.headers.get('Location');
      if (!location) {
        return new Response('Upstream redirect missing Location', { status: 502 });
      }
      const redirectUrl = new URL(location);
      if (!ALLOWED_REDIRECT_HOSTS.has(redirectUrl.hostname)) {
        return new Response('Forbidden redirect target', { status: 403 });
      }

      // 第 2 步：流式透传最终二进制资产
      upstream = await fetch(redirectUrl.toString(), {
        method: request.method,
        headers: forwardHeaders,
        redirect: 'follow'
      });
    }

    const respHeaders = new Headers();
    const passthrough = [
      'content-type',
      'content-length',
      'content-range',
      'accept-ranges',
      'etag',
      'last-modified'
    ];
    for (const h of passthrough) {
      const v = upstream.headers.get(h);
      if (v) respHeaders.set(h, v);
    }

    const fileName = rawTarget.split('/').pop() || 'HexGem.exe';
    respHeaders.set('Content-Disposition', `attachment; filename="${fileName}"`);
    respHeaders.set('Cache-Control', 'public, max-age=3600');
    respHeaders.set('X-Content-Type-Options', 'nosniff');

    return new Response(upstream.body, {
      status: upstream.status,
      statusText: upstream.statusText,
      headers: respHeaders
    });
  }
};
