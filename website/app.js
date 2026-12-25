(() => {
  'use strict';

  const cfg = window.HEXGEM_CONFIG || {};
  const repo = cfg.githubRepo || 'Mako0216/HexGem';
  const version = cfg.version || 'v1.1.0';
  const fileName = cfg.fileName || 'HexGem.exe';

  const repoUrl = `https://github.com/${repo}`;
  const officialUrl =
    (cfg.downloads && cfg.downloads.githubOfficial && cfg.downloads.githubOfficial.trim()) ||
    `${repoUrl}/releases/download/${encodeURIComponent(version)}/${encodeURIComponent(fileName)}`;

  const workerBase = (cfg.downloads && cfg.downloads.cfWorkerBase || '').trim().replace(/\/+$/, '');
  const cnProxyUrl = workerBase ? `${workerBase}/${officialUrl}` : '';

  const lanzou = (cfg.downloads && cfg.downloads.lanzou) || {};
  const pan123 = (cfg.downloads && cfg.downloads.pan123) || {};
  const lanzouUrl = (lanzou.url || '').trim();
  const lanzouCode = (lanzou.code || '').trim();
  const pan123Url = (pan123.url || '').trim();
  const pan123Code = (pan123.code || '').trim();

  // 1. 基础文案绑定
  document.querySelectorAll('[data-bind]').forEach((el) => {
    const key = el.getAttribute('data-bind');
    if (key && cfg[key]) el.textContent = cfg[key];
  });
  if (cfg.appName && cfg.appEnName) {
    document.title = `${cfg.appName} · ${cfg.appEnName} ${version}`;
  }

  // 更新日志
  const changelogEl = document.getElementById('changelogList');
  if (changelogEl && Array.isArray(cfg.changelog)) {
    changelogEl.innerHTML = '';
    cfg.changelog.forEach((line) => {
      const li = document.createElement('li');
      li.textContent = line;
      changelogEl.appendChild(li);
    });
  }

  // Toast
  const toastEl = document.getElementById('toast');
  let toastTimer = null;
  function showToast(msg) {
    if (!toastEl) return;
    toastEl.textContent = msg;
    toastEl.classList.add('is-visible');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('is-visible'), 2400);
  }

  async function copyText(text, okMsg) {
    try {
      if (navigator.clipboard && window.isSecureContext) {
        await navigator.clipboard.writeText(text);
      } else {
        const ta = document.createElement('textarea');
        ta.value = text;
        ta.style.position = 'fixed';
        ta.style.opacity = '0';
        document.body.appendChild(ta);
        ta.select();
        document.execCommand('copy');
        document.body.removeChild(ta);
      }
      showToast(okMsg || '已复制到剪贴板');
    } catch {
      showToast('复制失败，请手动复制');
    }
  }

  // 统一弹窗管理
  function openModalById(id) {
    const el = document.getElementById(id);
    if (el) el.hidden = false;
  }
  function closeModalById(id) {
    const el = document.getElementById(id);
    if (el) el.hidden = true;
  }
  function closeAllModals() {
    document.querySelectorAll('.modal-backdrop').forEach((m) => { m.hidden = true; });
  }

  document.querySelectorAll('[data-close-modal]').forEach((btn) => {
    btn.addEventListener('click', () => closeModalById(btn.getAttribute('data-close-modal')));
  });
  document.querySelectorAll('.modal-backdrop').forEach((bd) => {
    bd.addEventListener('click', (e) => {
      if (e.target === bd) bd.hidden = true;
    });
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeAllModals();
  });

  // 背景视频：确保静音自动循环播放（尊重系统减弱动效偏好）
  const bgVideo = document.getElementById('bgVideo');
  if (bgVideo) {
    bgVideo.muted = true;
    const reduceMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    if (reduceMotion) {
      bgVideo.pause();
    } else {
      bgVideo.play().catch(() => {});
    }
  }

  // 右下角反馈弹窗
  document.getElementById('btnOpenFeedback')?.addEventListener('click', () => openModalById('feedbackModal'));

  // 2. 下载 1（GitHub 官方）& 下载 2（国内加速 + 网盘备用）
  const btnOfficial = document.getElementById('btnDownloadGithub');
  const footerRepo = document.getElementById('footerRepoLink');
  if (btnOfficial) {
    btnOfficial.href = officialUrl;
    btnOfficial.addEventListener('click', () => showToast(`正在通过 GitHub 官方直链下载 ${fileName}`));
  }
  if (footerRepo) footerRepo.href = repoUrl;

  const cnBadge = document.getElementById('cnBadge');
  const cnDesc = document.getElementById('cnDesc');
  if (!cnProxyUrl && cnBadge && cnDesc) {
    cnBadge.textContent = '待接入 Workers';
    cnBadge.classList.remove('dl-chip-fast');
    cnBadge.classList.add('dl-chip-pending');
    cnDesc.textContent = '尚未配置加速域名，点击查看提示或改用官方直链';
  }

  const lanzouState = document.getElementById('lanzouState');
  const pan123State = document.getElementById('pan123State');
  if (lanzouUrl && lanzouState) {
    lanzouState.textContent = lanzouCode ? `码 ${lanzouCode}` : '可用';
    lanzouState.classList.add('is-ready');
  }
  if (pan123Url && pan123State) {
    pan123State.textContent = pan123Code ? `码 ${pan123Code}` : '可用';
    pan123State.classList.add('is-ready');
  }

  let activeCode = '';
  const modalTitle = document.getElementById('modalTitle');
  const modalDesc = document.getElementById('modalDesc');
  const modalCodeRow = document.getElementById('modalCodeRow');
  const modalCodeValue = document.getElementById('modalCodeValue');
  const modalPrimaryAction = document.getElementById('modalPrimaryAction');

  function openChannelModal({ title, desc, code, actionText, actionHref }) {
    modalTitle.textContent = title;
    modalDesc.textContent = desc;
    activeCode = code || '';
    if (activeCode) {
      modalCodeValue.textContent = activeCode;
      modalCodeRow.hidden = false;
    } else {
      modalCodeRow.hidden = true;
    }
    if (actionHref) {
      modalPrimaryAction.textContent = actionText || '前往下载';
      modalPrimaryAction.href = actionHref;
      modalPrimaryAction.hidden = false;
    } else {
      modalPrimaryAction.hidden = true;
    }
    openModalById('channelModal');
  }

  document.getElementById('btnCopyCode')?.addEventListener('click', () => {
    if (activeCode) copyText(activeCode, `已复制提取码：${activeCode}`);
  });

  document.getElementById('btnDownloadCn')?.addEventListener('click', () => {
    if (cnProxyUrl) {
      const a = document.createElement('a');
      a.href = cnProxyUrl;
      a.rel = 'noopener';
      document.body.appendChild(a);
      a.click();
      document.body.removeChild(a);
      showToast(`正在通过国内高速通道下载 ${fileName}`);
    } else {
      openChannelModal({
        title: '国内高速通道待接入',
        desc: '当前尚未在 config.js 填入 Cloudflare Workers 加速域名（cfWorkerBase），请先使用左侧 GitHub 官方直链下载。',
        actionText: '使用 GitHub 官方下载',
        actionHref: officialUrl
      });
    }
  });

  function bindMirror(id, name, url, code) {
    document.getElementById(id)?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!url) {
        openChannelModal({
          title: `${name}暂未配置`,
          desc: `当前版本（${version}）尚未填入${name}链接，请先通过 GitHub 官方下载或国内高速通道获取。`,
          actionText: '使用 GitHub 官方下载',
          actionHref: officialUrl
        });
        return;
      }
      if (code) {
        openChannelModal({
          title: `前往${name}`,
          desc: '复制下方提取码后点击按钮即可打开网盘下载。',
          code,
          actionText: `打开${name}`,
          actionHref: url
        });
      } else {
        window.open(url, '_blank', 'noopener,noreferrer');
      }
    });
  }
  bindMirror('btnDownloadLanzou', '蓝奏云备用', lanzouUrl, lanzouCode);
  bindMirror('btnDownloadPan123', '123云盘', pan123Url, pan123Code);

  // 3. Bug 反馈交互
  let selectedType = '海克斯识别异常';
  document.querySelectorAll('.seg-btn').forEach((btn) => {
    btn.setAttribute('role', 'radio');
    btn.setAttribute('aria-checked', btn.classList.contains('is-selected') ? 'true' : 'false');
    btn.addEventListener('click', () => {
      document.querySelectorAll('.seg-btn').forEach((b) => {
        b.classList.remove('is-selected');
        b.setAttribute('aria-checked', 'false');
      });
      btn.classList.add('is-selected');
      btn.setAttribute('aria-checked', 'true');
      selectedType = btn.getAttribute('data-type') || '问题反馈';
    });
  });

  const logPath = (cfg.feedback && cfg.feedback.logPath) || '%LocalAppData%\\HexGem\\logs';
  const logPathCode = document.getElementById('logPathCode');
  if (logPathCode) logPathCode.textContent = logPath;
  document.getElementById('btnCopyLogPath')?.addEventListener('click', () => copyText(logPath, '已复制诊断日志路径'));

  function buildPayload() {
    const res = (document.getElementById('fbResolution')?.value || '').trim() || '未填写';
    const detail = (document.getElementById('fbDetail')?.value || '').trim();
    const title = `[${selectedType}] ${detail ? detail.slice(0, 36).replace(/\s+/g, ' ') : '问题反馈'}`;
    const body = [
      `### 基本信息`,
      `- 软件版本：${version}`,
      `- 问题类型：${selectedType}`,
      `- 分辨率/窗口模式：${res}`,
      ``,
      `### 问题描述`,
      detail || '（请在此补充具体现象或复现步骤）',
      ``,
      `### 诊断日志 / 截图`,
      `（可将截图或 ${logPath} 下的最新日志拖入此处）`
    ].join('\n');
    return { title, body };
  }

  document.getElementById('feedbackForm')?.addEventListener('submit', (e) => {
    e.preventDefault();
    const { title, body } = buildPayload();
    window.open(
      `${repoUrl}/issues/new?title=${encodeURIComponent(title)}&body=${encodeURIComponent(body)}`,
      '_blank',
      'noopener,noreferrer'
    );
    showToast('已打开 GitHub 反馈页面并预填内容');
  });

  document.getElementById('btnCopyFeedback')?.addEventListener('click', () => {
    const { title, body } = buildPayload();
    copyText(`${title}\n\n${body}`, '已复制完整反馈模板');
  });

  const extraContacts = document.getElementById('extraContacts');
  if (extraContacts && cfg.feedback) {
    const items = [];
    if (cfg.feedback.qqGroup && cfg.feedback.qqGroup.trim()) {
      items.push({ label: `QQ 群：${cfg.feedback.qqGroup.trim()}`, copy: cfg.feedback.qqGroup.trim(), toast: '已复制 QQ 群号' });
    }
    if (cfg.feedback.email && cfg.feedback.email.trim()) {
      items.push({ label: `邮箱：${cfg.feedback.email.trim()}`, copy: cfg.feedback.email.trim(), toast: '已复制邮箱地址' });
    }
    if (items.length > 0) {
      extraContacts.hidden = false;
      items.forEach((it) => {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = 'mini-btn';
        b.textContent = it.label;
        b.addEventListener('click', () => copyText(it.copy, it.toast));
        extraContacts.appendChild(b);
      });
    }
  }
})();
