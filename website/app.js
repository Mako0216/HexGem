(() => {
  'use strict';

  const cfg = window.HEXGEM_CONFIG || {};
  const repo = cfg.githubRepo || 'Mako0216/HexGem';
  const version = cfg.version || 'v1.1.0';
  const fileName = cfg.fileName || 'HexGem.exe';

  const repoUrl = `https://github.com/${repo}`;
  const releasesUrl = `${repoUrl}/releases`;
  const officialUrl =
    (cfg.downloads && cfg.downloads.githubOfficial && cfg.downloads.githubOfficial.trim()) ||
    `${repoUrl}/releases/download/${encodeURIComponent(version)}/${encodeURIComponent(fileName)}`;

  const workerBase = (cfg.downloads && cfg.downloads.cfWorkerBase || '').trim().replace(/\/+$/, '');
  const cnProxyUrl = workerBase ? `${workerBase}/${officialUrl}` : '';

  const lanzou = (cfg.downloads && cfg.downloads.lanzou) || {};
  const pan123 = (cfg.downloads && cfg.downloads.pan123) || {};

  // 1. 填充基础文本绑定
  document.querySelectorAll('[data-bind]').forEach((el) => {
    const key = el.getAttribute('data-bind');
    if (key && cfg[key]) {
      el.textContent = cfg[key];
    }
  });

  if (cfg.appName && cfg.appEnName) {
    document.title = `${cfg.appName} · ${cfg.appEnName} ${version}`;
  }

  // 2. 填充更新日志
  const changelogEl = document.getElementById('changelogList');
  if (changelogEl && Array.isArray(cfg.changelog)) {
    changelogEl.innerHTML = '';
    cfg.changelog.forEach((item) => {
      const li = document.createElement('li');
      li.textContent = item;
      changelogEl.appendChild(li);
    });
  }

  // 3. 绑定链接
  const btnOfficial = document.getElementById('btnDownloadGithub');
  const btnCn = document.getElementById('btnDownloadCn');
  const cnBadge = document.getElementById('cnBadge');
  const cnDesc = document.getElementById('cnDesc');
  const linkAllReleases = document.getElementById('linkAllReleases');
  const footerRepoLink = document.getElementById('footerRepoLink');

  if (btnOfficial) btnOfficial.href = officialUrl;
  if (linkAllReleases) linkAllReleases.href = releasesUrl;
  if (footerRepoLink) footerRepoLink.href = repoUrl;

  if (!cnProxyUrl && cnBadge && cnDesc) {
    cnBadge.textContent = '待接入 Workers';
    cnBadge.classList.remove('dl-tag-fast');
    cnBadge.classList.add('dl-tag-pending');
    cnDesc.textContent = '尚未配置加速节点，可先用官方直链';
  }

  const lanzouUrl = (lanzou.url || '').trim();
  const lanzouCode = (lanzou.code || '').trim();
  const pan123Url = (pan123.url || '').trim();
  const pan123Code = (pan123.code || '').trim();

  const lanzouState = document.getElementById('lanzouState');
  const pan123State = document.getElementById('pan123State');

  if (lanzouUrl && lanzouState) {
    lanzouState.textContent = lanzouCode ? `码 ${lanzouCode}` : '免登录直下';
    lanzouState.classList.add('is-ready');
  }
  if (pan123Url && pan123State) {
    pan123State.textContent = pan123Code ? `码 ${pan123Code}` : '可用';
    pan123State.classList.add('is-ready');
  }

  // Toast 工具
  const toastEl = document.getElementById('toast');
  let toastTimer = null;
  function showToast(message) {
    if (!toastEl) return;
    toastEl.textContent = message;
    toastEl.classList.add('is-visible');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => {
      toastEl.classList.remove('is-visible');
    }, 2400);
  }

  async function copyText(text, successMsg) {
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
      showToast(successMsg || '已复制到剪贴板');
    } catch {
      showToast('复制失败，请手动选中复制');
    }
  }

  // Modal 工具
  const modal = document.getElementById('channelModal');
  const modalTitle = document.getElementById('modalTitle');
  const modalDesc = document.getElementById('modalDesc');
  const modalCodeRow = document.getElementById('modalCodeRow');
  const modalCodeValue = document.getElementById('modalCodeValue');
  const btnCopyCode = document.getElementById('btnCopyCode');
  const modalPrimaryAction = document.getElementById('modalPrimaryAction');
  const modalClose = document.getElementById('modalClose');
  const modalDismiss = document.getElementById('modalDismiss');
  let activeCode = '';

  function openModal({ title, desc, code, actionText, actionHref }) {
    if (!modal) return;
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
    modal.hidden = false;
  }

  function closeModal() {
    if (modal) modal.hidden = true;
  }

  if (modalClose) modalClose.addEventListener('click', closeModal);
  if (modalDismiss) modalDismiss.addEventListener('click', closeModal);
  if (modal) {
    modal.addEventListener('click', (e) => {
      if (e.target === modal) closeModal();
    });
  }
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && modal && !modal.hidden) closeModal();
  });
  if (btnCopyCode) {
    btnCopyCode.addEventListener('click', () => {
      if (activeCode) copyText(activeCode, `已复制提取码：${activeCode}`);
    });
  }

  // 4. 下载按钮交互
  function triggerDirectDownload(url, label) {
    const a = document.createElement('a');
    a.href = url;
    a.rel = 'noopener';
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    showToast(`正在通过「${label}」开始下载 ${fileName}`);
  }

  if (btnCn) {
    btnCn.addEventListener('click', () => {
      if (cnProxyUrl) {
        triggerDirectDownload(cnProxyUrl, '国内高速通道');
      } else {
        openModal({
          title: '国内高速通道暂未接入',
          desc: '当前尚未在 config.js 中填入 Cloudflare Workers 加速域名（cfWorkerBase），请先使用 GitHub 官方直链下载。',
          actionText: '改用 GitHub 官方下载',
          actionHref: officialUrl
        });
      }
    });
  }

  if (btnOfficial) {
    btnOfficial.addEventListener('click', () => {
      showToast(`正在通过 GitHub 官方通道下载 ${fileName}`);
    });
  }

  function bindMirrorButton(btnId, name, url, code) {
    const btn = document.getElementById(btnId);
    if (!btn) return;
    btn.addEventListener('click', () => {
      if (!url) {
        openModal({
          title: `${name}暂未上传`,
          desc: `当前版本（${version}）尚未配置${name}链接，请先使用 GitHub 官方下载或国内高速通道。`,
          actionText: '使用 GitHub 官方下载',
          actionHref: officialUrl
        });
        return;
      }
      if (code) {
        openModal({
          title: `前往${name}`,
          desc: '已为你准备好提取码，复制后点击下方按钮即可打开网盘下载。',
          code,
          actionText: `打开${name}`,
          actionHref: url
        });
      } else {
        window.open(url, '_blank', 'noopener,noreferrer');
      }
    });
  }

  bindMirrorButton('btnDownloadLanzou', '蓝奏云备用', lanzouUrl, lanzouCode);
  bindMirrorButton('btnDownloadPan123', '123云盘备用', pan123Url, pan123Code);

  // 5. Bug 反馈交互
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
  const btnCopyLogPath = document.getElementById('btnCopyLogPath');
  if (logPathCode) logPathCode.textContent = logPath;
  if (btnCopyLogPath) {
    btnCopyLogPath.addEventListener('click', () => copyText(logPath, '已复制诊断日志路径'));
  }

  function buildFeedbackPayload() {
    const resolution = (document.getElementById('fbResolution')?.value || '').trim() || '未填写';
    const contact = (document.getElementById('fbContact')?.value || '').trim() || '未填写';
    const detail = (document.getElementById('fbDetail')?.value || '').trim();
    const title = `[${selectedType}] ${detail ? detail.slice(0, 36).replace(/\s+/g, ' ') : '问题反馈'}`;
    const body = [
      `### 基本信息`,
      `- 软件版本：${version}`,
      `- 问题类型：${selectedType}`,
      `- 分辨率/窗口模式：${resolution}`,
      `- 联系方式：${contact}`,
      ``,
      `### 问题描述`,
      detail || '（请在此补充具体现象或复现步骤）',
      ``,
      `### 诊断日志 / 截图`,
      `（如有截图或 ${logPath} 下的最新日志，可直接拖入此处）`
    ].join('\n');
    return { title, body, detail };
  }

  const feedbackForm = document.getElementById('feedbackForm');
  if (feedbackForm) {
    feedbackForm.addEventListener('submit', (e) => {
      e.preventDefault();
      const { title, body } = buildFeedbackPayload();
      const issueUrl = `${repoUrl}/issues/new?title=${encodeURIComponent(title)}&body=${encodeURIComponent(body)}`;
      window.open(issueUrl, '_blank', 'noopener,noreferrer');
      showToast('已为你打开 GitHub 反馈页面并预填内容');
    });
  }

  const btnCopyFeedback = document.getElementById('btnCopyFeedback');
  if (btnCopyFeedback) {
    btnCopyFeedback.addEventListener('click', () => {
      const { title, body } = buildFeedbackPayload();
      copyText(`${title}\n\n${body}`, '已复制完整反馈模板，可直接粘贴发送');
    });
  }

  // 可选联系方式（QQ 群 / 邮箱）
  const extraContacts = document.getElementById('extraContacts');
  if (extraContacts && cfg.feedback) {
    const items = [];
    if (cfg.feedback.qqGroup && cfg.feedback.qqGroup.trim()) {
      items.push({ label: `反馈 QQ 群：${cfg.feedback.qqGroup.trim()}`, copy: cfg.feedback.qqGroup.trim(), toast: '已复制 QQ 群号' });
    }
    if (cfg.feedback.email && cfg.feedback.email.trim()) {
      items.push({ label: `反馈邮箱：${cfg.feedback.email.trim()}`, copy: cfg.feedback.email.trim(), toast: '已复制邮箱地址' });
    }
    if (items.length > 0) {
      extraContacts.hidden = false;
      items.forEach((it) => {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = 'mirror-pill glass-chip';
        b.textContent = it.label;
        b.addEventListener('click', () => copyText(it.copy, it.toast));
        extraContacts.appendChild(b);
      });
    }
  }

  // 6. 深浅 iOS 玻璃主题切换
  const htmlEl = document.documentElement;
  const savedTheme = localStorage.getItem('hexgem_theme');
  if (savedTheme === 'light' || savedTheme === 'dark') {
    htmlEl.setAttribute('data-theme', savedTheme);
  }
  const themeToggle = document.getElementById('themeToggle');
  if (themeToggle) {
    themeToggle.addEventListener('click', () => {
      const next = htmlEl.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
      htmlEl.setAttribute('data-theme', next);
      localStorage.setItem('hexgem_theme', next);
    });
  }

  // 7. 导航栏滚动高亮 + 点击即时高亮 + 元素渐显
  const navLinks = Array.from(document.querySelectorAll('.nav-link'));
  const setActiveNav = (id) => {
    navLinks.forEach((link) => {
      link.classList.toggle('is-active', link.getAttribute('data-section') === id);
    });
  };
  navLinks.forEach((link) => {
    link.addEventListener('click', () => {
      const id = link.getAttribute('data-section');
      if (id) setActiveNav(id);
    });
  });
  const sections = ['download', 'features', 'feedback']
    .map((id) => document.getElementById(id))
    .filter(Boolean);

  if ('IntersectionObserver' in window) {
    const revealObs = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          if (entry.isIntersecting) {
            entry.target.classList.add('is-in');
            revealObs.unobserve(entry.target);
          }
        });
      },
      { threshold: 0.08 }
    );
    document.querySelectorAll('.reveal').forEach((el) => revealObs.observe(el));

    const secObs = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          if (entry.isIntersecting) {
            setActiveNav(entry.target.id);
          }
        });
      },
      { rootMargin: '-30% 0px -55% 0px' }
    );
    sections.forEach((s) => secObs.observe(s));
  } else {
    document.querySelectorAll('.reveal').forEach((el) => el.classList.add('is-in'));
  }
})();
