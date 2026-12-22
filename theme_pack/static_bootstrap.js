// @smh-meta ver=1.0.0 rev=2026122203
// Runs in Steam's SharedJSContext. One selection drives all desktop popups.
(function () {
  if (window.__steamMhStaticBooted) return;
  window.__steamMhStaticBooted = true;

  const trackedWins = new Map();
  const applied = new WeakMap();
  const staticRoot = 'https://steamloopback.host/steam_mh_static/';
  const MAX_LOGS = 300;
  const logEntries = Array.isArray(window.__steamMhLogs) ? window.__steamMhLogs : (window.__steamMhLogs = []);
  let lastPollErrKey = '';
  let lastRevLogKey = '';
  let lastMismatchLogKey = '';
  let fetchSeq = 0;
  let popupManager;
  let catalog = null;
  let menuKey = '';
  let selected = null;
  let currentBundle = null;
  let lastActivateNonce = '';
  const TWEAKS_KEY = 'steam-mh-tweaks-v1';
  let tweakRev = 0;
  let storeTweakTimer = null;

  function log(level, scope, msg) {
    try {
      const d = new Date();
      const pad = (n, w = 2) => String(n).padStart(w, '0');
      const ts = `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.${pad(d.getMilliseconds(), 3)}`;
      let text = String(msg ?? '').replace(/[\r\n]+/g, ' ').trim();
      if (text.length > 400) text = text.slice(0, 400) + '…';
      logEntries.push(`[${ts}] [${level}] [${scope}] ${text}`);
      if (logEntries.length > MAX_LOGS) logEntries.splice(0, logEntries.length - MAX_LOGS);
    } catch (_) {}
  }
  window.__steamMhLog = log;
  window.__steamMhGetLogs = () => logEntries.slice();
  window.__steamMhClearLogs = () => { logEntries.length = 0; };
  log('INFO', 'boot', `bootstrap initialized (hasPicker=${!!window.__steamMhPicker})`);

  function track(w, name) {
    if (!w) return;
    const previous = trackedWins.get(w);
    trackedWins.set(w, typeof name === 'string' && name ? name : previous || '');
    if (previous === undefined) {
      if (w.document?.body) applyToWindow(w);
      setTimeout(() => applyToWindow(w), 35);
      setTimeout(() => applyToWindow(w), 150);
      setTimeout(() => applyToWindow(w), 650);
    }
  }

  // Login can appear before Steam registers the popup manager.
  if (typeof window.open === 'function') {
    const origOpen = window.open;
    window.open = function () {
      const w = origOpen.apply(this, arguments);
      track(w, arguments[1]);
      return w;
    };
  }

  function classifyWindow(title, popupName, doc) {
    const label = title + ' ' + popupName;
    if (/overlay/i.test(label)) return 'smh-overlay';
    if (/sign in|login|登录|登入|谁要玩|選擇帳戶|选择帐户|选择账户|切换帐户|切换账户|who's playing|choose account|switch account/i.test(label)) return 'smh-login';
    if (/settings|properties|设置|属性/i.test(label)) return 'smh-settings';
    const trimmedTitle = String(title || '').trim();
    if (/friends[ _-]*list|friends\s*&\s*chat|好友列表|好友名單|好友与聊天|好友與聊天/i.test(label) ||
        /^(friends|好友)$/i.test(trimmedTitle)) return 'smh-friends';
    if (/chat|聊天/i.test(label) && !/root menu/i.test(label)) return 'smh-chat';
    if (doc && !/root menu|supernav|account menu|notifications menu|contextmenu/i.test(label) &&
        trimmedTitle !== 'Steam' && !/^(SP Desktop|MainWindow)(?:_uid\d+)?$/i.test(popupName || '')) {
      try {
        if (doc.querySelector('.chatWindow, .ChatTabs, .chatHistoryScroll, .chatDialogs, .chatEntry') &&
            !doc.querySelector('.friendlist, .friendListHeaderContainer')) {
          return 'smh-chat';
        }
      } catch (_) {}
    }
    return 'smh-main';
  }

  function readAllTweaks() {
    try {
      const raw = JSON.parse(localStorage.getItem(TWEAKS_KEY) || '{}');
      return raw && typeof raw === 'object' && !Array.isArray(raw) ? raw : {};
    } catch (_) {
      return {};
    }
  }
  function saveAllTweaks(map) {
    try {
      if (map && Object.keys(map).length) localStorage.setItem(TWEAKS_KEY, JSON.stringify(map));
      else localStorage.removeItem(TWEAKS_KEY);
    } catch (_) {}
  }
  function getPackTweaks(packName) {
    if (!packName) return {};
    const entry = readAllTweaks()[packName];
    return entry && typeof entry === 'object' && !Array.isArray(entry) ? { ...entry } : {};
  }
  function setPackTweaks(packName, nextTweaks) {
    if (!packName) return;
    const all = readAllTweaks();
    if (nextTweaks && Object.keys(nextTweaks).length) all[packName] = { ...nextTweaks };
    else delete all[packName];
    saveAllTweaks(all);
  }
  function clampInt(value, min, max, fallback) {
    const n = Number(value);
    if (!Number.isFinite(n)) return fallback;
    return Math.min(max, Math.max(min, Math.round(n)));
  }
  function fmtAlpha(pct) {
    return (clampInt(pct, 0, 100, 0) / 100).toFixed(2);
  }
  function parsePackDefaults(varsCss) {
    const defaults = {
      pageScrim: 16,
      bgBlur: 0,
      mainAlpha: 38,
      mainBlur: 12,
      sidebarAlpha: 20,
      storeAlpha: 72,
      chatMsgAlpha: 42,
      textShadow: false
    };
    const rootMatch = String(varsCss || '').match(/:root\s*\{([^}]*)\}/);
    const block = rootMatch ? rootMatch[1] : '';
    const readNum = (name, scale, min, max, fallback) => {
      const m = block.match(new RegExp(name + '\\s*:\\s*([0-9.]+)'));
      return m ? clampInt(parseFloat(m[1]) * scale, min, max, fallback) : fallback;
    };
    defaults.pageScrim = readNum('--smh-page-scrim', 100, 0, 85,
      readNum('--smh-global-alpha', 100, 0, 85, defaults.pageScrim));
    defaults.bgBlur = readNum('--smh-page-bg-blur', 1, 0, 20, defaults.bgBlur);
    defaults.mainAlpha = readNum('--smh-maincontent-alpha', 100, 0, 95, defaults.mainAlpha);
    defaults.mainBlur = readNum('--smh-maincontent-blur', 1, 0, 30, defaults.mainBlur);
    defaults.sidebarAlpha = readNum('--smh-sidebar-alpha', 100, 0, 95, defaults.sidebarAlpha);
    defaults.storeAlpha = readNum('--smh-store-alpha', 100, 0, 95, defaults.storeAlpha);
    defaults.chatMsgAlpha = readNum('--smh-chat-msg-alpha', 100, 0, 95, defaults.chatMsgAlpha);
    return defaults;
  }
  function buildTweakCss(tweaks, themeCss) {
    if (!tweaks || typeof tweaks !== 'object') return '';
    const decls = [];
    if (tweaks.pageScrim !== undefined) {
      const a = fmtAlpha(clampInt(tweaks.pageScrim, 0, 85, 16));
      decls.push(`--smh-page-scrim: ${a} !important;`, `--smh-global-alpha: ${a} !important;`);
    }
    if (tweaks.bgBlur !== undefined) {
      const b = clampInt(tweaks.bgBlur, 0, 20, 0);
      decls.push(
        `--smh-page-bg-blur: ${b}px !important;`,
        `--smh-page-bg-scale: ${b > 0 ? '1.04' : '1'} !important;`,
        `--smh-page-bg-filter: ${b > 0 ? `blur(${b}px)` : 'none'} !important;`,
        `--smh-page-bg-transform: ${b > 0 ? 'scale(1.04)' : 'none'} !important;`
      );
    }
    if (tweaks.mainAlpha !== undefined) {
      decls.push(`--smh-maincontent-alpha: ${fmtAlpha(clampInt(tweaks.mainAlpha, 0, 95, 38))} !important;`);
    }
    if (tweaks.mainBlur !== undefined) {
      const b = clampInt(tweaks.mainBlur, 0, 30, 12);
      decls.push(
        `--smh-maincontent-blur: ${b}px !important;`,
        `--smh-maincontent-backdrop: ${b > 0 ? `blur(${b}px) saturate(120%)` : 'none'} !important;`
      );
    }
    if (tweaks.sidebarAlpha !== undefined) {
      decls.push(`--smh-sidebar-alpha: ${fmtAlpha(clampInt(tweaks.sidebarAlpha, 0, 95, 20))} !important;`);
    }
    if (tweaks.storeAlpha !== undefined) {
      const pct = clampInt(tweaks.storeAlpha, 0, 95, 72);
      const a = fmtAlpha(pct);
      const hdr = fmtAlpha(Math.max(pct, Math.min(95, pct + 6)));
      decls.push(`--smh-store-alpha: ${a} !important;`, `--smh-store-header-alpha: ${hdr} !important;`);
    }
    if (tweaks.chatMsgAlpha !== undefined) {
      decls.push(`--smh-chat-msg-alpha: ${fmtAlpha(clampInt(tweaks.chatMsgAlpha, 0, 95, 42))} !important;`);
    }
    const rules = [];
    if (decls.length) {
      rules.push(
        ':root, html.smh-enabled, html.smh-enabled.smh-main, html.smh-enabled.smh-store, ' +
        'html.smh-enabled.smh-friends, html.smh-enabled.smh-chat, html.smh-enabled.smh-login, ' +
        'html.smh-enabled.smh-loading-active, html.smh-enabled.smh-settings, html.smh-enabled.smh-overlay {\n  ' +
        decls.join('\n  ') + '\n}'
      );
    }
    if (tweaks.textShadow === true) {
      const isLight = /color-scheme:\s*light/i.test(themeCss || '');
      const shadow = isLight
        ? '0 1px 2px rgba(255,255,255,0.92), 0 0 6px rgba(255,255,255,0.65)'
        : '0 1px 2px rgba(0,0,0,0.88), 0 0 6px rgba(0,0,0,0.52)';
      rules.push(`html.smh-enabled body { text-shadow: ${shadow} !important; }`);
      rules.push('#steam-mh-switcher, #steam-mh-tweaker, #steam-mh-log-viewer { text-shadow: none !important; }');
    }
    return rules.join('\n');
  }
  function syncStorePayload() {
    if (!currentBundle) return;
    const storeVideoUrl = selected && !selected.overridesOnly
      ? (currentBundle.videos?.store || currentBundle.videos?.main || '')
      : '';
    const tweakCss = selected ? buildTweakCss(getPackTweaks(selected.name), currentBundle.themeCss) : '';
    const baseCustom = currentBundle.customCss || '';
    const mergedCustom = tweakCss ? (baseCustom ? baseCustom + '\n' + tweakCss : tweakCss) : baseCustom;
    const rev = currentBundle.rev + (tweakRev ? ':tw' + tweakRev : '');
    window.__steamMhStorePayload = selected && selected.themeStore === true
      ? {
          rev,
          enabled: true,
          varsCss: currentBundle.varsCss || '',
          themeCss: currentBundle.themeCss || '',
          customCss: mergedCustom,
          videoUrl: storeVideoUrl,
          bgPosition: currentBundle.bgPosition || 'center center',
          storeScrims: JSON.stringify(currentBundle.scrims?.store || [])
        }
      : { rev, enabled: false };
  }
  function applyTweaksToDoc(doc, enabled) {
    if (!doc?.head) return;
    if (!enabled || !selected) {
      doc.getElementById('steam-mh-tweaks')?.remove();
      return;
    }
    const tweakCss = buildTweakCss(getPackTweaks(selected.name), currentBundle?.themeCss);
    let el = doc.getElementById('steam-mh-tweaks');
    if (!tweakCss) {
      el?.remove();
      return;
    }
    if (!el) {
      el = doc.createElement('style');
      el.id = 'steam-mh-tweaks';
      doc.head.appendChild(el);
    }
    if (el.textContent !== tweakCss) el.textContent = tweakCss;
  }
  function applyLiveTweaks(immediateStore = false) {
    tweakRev++;
    trackedWins.forEach((_, w) => {
      try {
        if (w.closed) return;
        const doc = w.document;
        if (doc?.documentElement?.classList?.contains('smh-enabled')) {
          applyTweaksToDoc(doc, true);
        }
      } catch (_) {}
    });
    if (storeTweakTimer != null) {
      clearTimeout(storeTweakTimer);
      storeTweakTimer = null;
    }
    if (immediateStore) {
      syncStorePayload();
    } else {
      storeTweakTimer = setTimeout(() => {
        storeTweakTimer = null;
        syncStorePayload();
      }, 120);
    }
  }
  function syncOpenTweakers() {
    trackedWins.forEach((_, w) => {
      try {
        const host = w.document?.getElementById('steam-mh-tweaker');
        host?.syncPack?.();
      } catch (_) {}
    });
  }
  function closeAllTweakers() {
    trackedWins.forEach((_, w) => {
      try {
        const host = w.document?.getElementById('steam-mh-tweaker');
        if (host) (host.closePanel || (() => host.remove()))();
      } catch (_) {}
    });
  }

  function selectPack(name, remember, reason = 'manual') {
    if (storeTweakTimer != null) {
      clearTimeout(storeTweakTimer);
      storeTweakTimer = null;
    }
    const index = catalog.packs.findIndex(pack => pack.name === name);
    selected = catalog.packs[index] || null;
    currentBundle = { ...selected, enabled: !!selected, rev: catalog.rev + ':' + index };
    if (selected?.loadingAnim?.type === 'custom' && !selected.loadingAnim.isVideo && selected.loadingAnim.url) {
      try { const pre = new Image(); pre.src = selected.loadingAnim.url; } catch (_) {}
    }
    syncStorePayload();
    log('INFO', 'pack', selected
      ? `selected="${selected.name}" reason=${reason} rev=${currentBundle.rev} themeStore=${selected.themeStore !== false} themeFriends=${selected.themeFriends !== false} overridesOnly=${!!selected.overridesOnly} cssLen=${(currentBundle.themeCss || '').length}/${(currentBundle.customCss || '').length}`
      : `selected="原版 Steam" reason=${reason} rev=${currentBundle.rev}`);
    if (remember) {
      try {
        localStorage.setItem('steam-mh-selection', JSON.stringify({
          rev: catalog.rev,
          name,
          defaultPack: catalog.defaultPack,
          activateNonce: lastActivateNonce
        }));
      } catch (_) { /* Selection still works when storage is disabled. */ }
    }
    scanPopupManager();
    if (!selected) closeAllTweakers();
    else syncOpenTweakers();
  }

  function loadCatalog(data) {
    const previous = catalog;
    catalog = data;
    menuKey = JSON.stringify(data.packs.map(pack => pack.name));
    const names = data.packs.map(pack => pack.name);
    let saved = null;
    try { saved = JSON.parse(localStorage.getItem('steam-mh-selection')); } catch (_) {}
    if (!previous && saved?.activateNonce) lastActivateNonce = saved.activateNonce;

    let name = data.enabled === false ? '' : data.defaultPack || data.packs[0].name;
    let reason = 'default';
    const forceActivate = typeof data.activateNonce === 'string' &&
      data.activateNonce.length > 0 &&
      data.activateNonce !== lastActivateNonce;
    if (forceActivate) {
      lastActivateNonce = data.activateNonce;
      reason = 'forceActivate';
    } else if (previous) {
      // Keep the pick made in Steam unless the editor published a different default pack.
      const current = selected ? selected.name : '';
      if (data.defaultPack === previous.defaultPack && (current === '' || names.includes(current))) {
        name = current;
        reason = 'previous';
      }
    } else if (saved && typeof saved.name === 'string' && (saved.name === '' || names.includes(saved.name)) &&
               (saved.rev === data.rev || (saved.defaultPack !== undefined && saved.defaultPack === data.defaultPack))) {
      name = saved.name;
      reason = 'saved';
    }
    if (name && !names.includes(name)) name = data.packs[0].name;
    selectPack(name, !!previous || forceActivate, reason);
  }

  // Steam's about:blank popups share this context's origin. Load the adapter
  // once here, then apply it synchronously even to a newly opened popup.
  function loadSharedRuntime(rev) {
    return new Promise(resolve => {
      const script = document.createElement('script');
      script.id = 'steam-mh-shared-runtime';
      script.src = staticRoot + 'theme_runtime.js?v=' + encodeURIComponent(rev);
      script.onload = () => { log('INFO', 'boot', `shared runtime loaded rev=${rev}`); resolve(); };
      script.onerror = () => { log('WARN', 'boot', `shared runtime load failed rev=${rev}`); resolve(); };
      document.head.appendChild(script);
    });
  }

  function openLogViewer(doc) {
    const existing = doc.getElementById('steam-mh-log-viewer');
    if (existing) {
      existing.refreshLogs?.();
      existing.shadowRoot?.getElementById('log-text')?.focus();
      return;
    }
    const win = doc.defaultView || window;
    const host = doc.createElement('steam-mh-log-viewer');
    host.id = 'steam-mh-log-viewer';
    host.style.cssText = 'position:fixed!important;inset:0!important;z-index:2147483646!important;pointer-events:none!important';
    const root = host.attachShadow({ mode: 'open' });
    root.innerHTML = `
      <style>
        :host { font:13px/1.45 "Microsoft YaHei UI","Segoe UI",sans-serif; color:#e6edf5; color-scheme:dark }
        * { box-sizing:border-box }
        #panel {
          position:absolute; top:76px; left:50%; transform:translateX(-50%);
          width:min(760px, calc(100vw - 24px)); max-height:calc(100vh - 96px);
          display:flex; flex-direction:column; gap:8px; padding:12px 14px;
          background:#182029; border:1px solid #44566a; border-radius:6px;
          box-shadow:0 10px 34px #000a; pointer-events:auto; -webkit-app-region:no-drag;
        }
        header { display:flex; align-items:center; gap:6px; flex-wrap:wrap }
        strong { font-size:14.5px; margin-right:auto; color:#f2f7fc }
        button {
          border:0; border-radius:4px; padding:4px 10px; font:inherit; font-size:12px;
          color:#e6eef7; background:#2f4052; cursor:pointer; white-space:nowrap;
        }
        button:hover, button:focus-visible { background:#3d5770; color:#fff }
        #log-meta { font-size:12px; color:#9eb2c7; background:#11171f; border:1px solid #2b3847; border-radius:4px; padding:6px 9px; word-break:break-all }
        #log-text {
          width:100%; height:min(360px, 52vh); resize:vertical;
          background:#0e141b; color:#d8e6f4; border:1px solid #2e3d4f; border-radius:4px;
          padding:8px 10px; font:12px/1.5 Consolas,"Cascadia Mono",monospace;
          user-select:text; -webkit-user-select:text;
        }
        #log-status { font-size:12px; color:#94c8e6; min-height:17px }
      </style>
      <section id="panel" role="dialog" aria-label="美化包运行日志">
        <header>
          <strong>美化包运行日志</strong>
          <button id="refresh-logs">刷新</button>
          <button id="copy-logs">复制日志</button>
          <button id="clear-logs">清空</button>
          <button id="close-logs" title="Esc">关闭</button>
        </header>
        <div id="log-meta"></div>
        <textarea id="log-text" readonly spellcheck="false"></textarea>
        <div id="log-status"></div>
      </section>
    `;
    const get = id => root.getElementById(id);
    const textEl = get('log-text');
    const metaEl = get('log-meta');
    const statusEl = get('log-status');
    let lastSig = '';

    function refreshLogs(force) {
      const packName = selected?.name || '原版 Steam';
      const rev = currentBundle?.rev || catalog?.rev || 'unknown';
      const storeFlag = selected ? (selected.themeStore !== false ? '开启' : '关闭') : '关闭';
      const dllStatus = window.__steamMhDllStatus || '方案 B（零 DLL）';
      metaEl.textContent = `当前美化包：${packName}  ·  rev：${rev}  ·  商店/社区注入：${storeFlag}  ·  跟踪窗口：${trackedWins.size}  ·  ${dllStatus}`;
      const content = logEntries.join('\n');
      const sig = `${logEntries.length}:${content.length}:${logEntries[logEntries.length - 1] || ''}`;
      if (!force && sig === lastSig) return;
      const nearBottom = textEl.scrollHeight - textEl.scrollTop - textEl.clientHeight < 36;
      lastSig = sig;
      textEl.value = content || '（暂无日志记录）';
      if (force || nearBottom) textEl.scrollTop = textEl.scrollHeight;
    }

    function onKey(event) {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      close();
    }
    const timer = win.setInterval(() => refreshLogs(false), 1000);
    function close() {
      win.clearInterval(timer);
      doc.removeEventListener('keydown', onKey, true);
      win.removeEventListener('pagehide', close);
      host.remove();
    }
    get('refresh-logs').onclick = () => { refreshLogs(true); statusEl.textContent = `已刷新，共 ${logEntries.length} 条记录。`; };
    get('clear-logs').onclick = () => { logEntries.length = 0; refreshLogs(true); statusEl.textContent = '已清空运行日志。'; };
    get('close-logs').onclick = close;
    get('copy-logs').onclick = async () => {
      const payload = metaEl.textContent + '\n' + (logEntries.join('\n') || '（暂无日志记录）');
      try {
        await win.navigator.clipboard.writeText(payload);
        statusEl.textContent = '已复制日志到剪贴板。';
      } catch (_) {
        textEl.focus();
        textEl.select();
        statusEl.textContent = '无法自动复制，已选中文本，请按 Ctrl+C。';
      }
    };
    doc.addEventListener('keydown', onKey, true);
    win.addEventListener('pagehide', close, { once: true });
    host.refreshLogs = () => refreshLogs(true);
    doc.body.appendChild(host);
    refreshLogs(true);
    textEl.focus();
  }

  function openQuickTweaker(doc) {
    const existing = doc.getElementById('steam-mh-tweaker');
    if (existing) {
      existing.syncPack?.();
      existing.shadowRoot?.getElementById('close-tweaks')?.focus();
      return;
    }
    const win = doc.defaultView || window;
    const host = doc.createElement('steam-mh-tweaker');
    host.id = 'steam-mh-tweaker';
    host.style.cssText = 'position:fixed!important;inset:0!important;z-index:2147483646!important;pointer-events:none!important';
    const root = host.attachShadow({ mode: 'open' });
    root.innerHTML = `
      <style>
        :host { font:12px/1.45 "Microsoft YaHei UI","Segoe UI",sans-serif; color:#e6edf5; color-scheme:dark }
        * { box-sizing:border-box }
        #panel {
          position:absolute; top:44px; right:16px;
          width:min(312px, calc(100vw - 24px)); max-height:calc(100vh - 64px);
          overflow-y:auto; display:flex; flex-direction:column; gap:10px; padding:11px 13px;
          background:rgba(24,32,41,.97); border:1px solid #44566a; border-radius:8px;
          box-shadow:0 12px 32px rgba(0,0,0,.55); pointer-events:auto; -webkit-app-region:no-drag;
        }
        #tweak-head {
          display:flex; align-items:center; gap:6px; cursor:move; user-select:none;
          padding-bottom:6px; border-bottom:1px solid rgba(90,112,138,.32);
        }
        #tweak-title-wrap { display:flex; flex-direction:column; min-width:0; margin-right:auto }
        #tweak-title-wrap strong { font-size:13.5px; color:#f2f7fc; line-height:1.25 }
        #tweak-pack-name {
          font-size:11px; color:#92e4d5; white-space:nowrap; overflow:hidden; text-overflow:ellipsis;
        }
        button {
          border:0; border-radius:4px; padding:3px 8px; font:inherit; font-size:11.5px;
          color:#e6eef7; background:#2f4052; cursor:pointer; white-space:nowrap;
        }
        button:hover:not(:disabled), button:focus-visible:not(:disabled) { background:#3d5770; color:#fff }
        button:disabled { opacity:.45; cursor:default }
        #tweak-empty {
          font-size:12px; color:#a8bacd; background:#121922; border:1px solid #2b3847;
          border-radius:6px; padding:10px; line-height:1.5;
        }
        #tweak-controls { display:flex; flex-direction:column; gap:9px }
        .row { display:flex; flex-direction:column; gap:3px }
        .row-head { display:flex; align-items:center; justify-content:space-between; font-size:12px; color:#d2deeb }
        .val { font-variant-numeric:tabular-nums; color:#92e4d5; font-size:11.5px }
        input[type=range] {
          width:100%; margin:0; height:16px; accent-color:#5ec4d4; cursor:pointer;
        }
        .check-row {
          display:flex; align-items:center; gap:7px; font-size:12px; color:#d8e4f0;
          padding-top:6px; border-top:1px solid rgba(90,112,138,.26); cursor:pointer;
        }
        .check-row input { margin:0; accent-color:#5ec4d4; cursor:pointer }
        #tweak-hint { font-size:11px; color:#8fa4ba; line-height:1.4 }
      </style>
      <section id="panel" role="dialog" aria-label="快速微调">
        <header id="tweak-head">
          <div id="tweak-title-wrap">
            <strong>快速微调</strong>
            <span id="tweak-pack-name"></span>
          </div>
          <button id="reset-tweaks" type="button">重置默认</button>
          <button id="close-tweaks" type="button" title="Esc">关闭</button>
        </header>
        <div id="tweak-empty" hidden>当前为原版 Steam，请先在顶部「美化包」中选择一个美化包后再微调。</div>
        <div id="tweak-controls">
          <label class="row"><span class="row-head"><span>壁纸暗度</span><span class="val" id="val-pageScrim"></span></span><input id="tw-pageScrim" type="range" min="0" max="85" step="1"></label>
          <label class="row"><span class="row-head"><span>壁纸模糊</span><span class="val" id="val-bgBlur"></span></span><input id="tw-bgBlur" type="range" min="0" max="20" step="1"></label>
          <label class="row"><span class="row-head"><span>内容区遮罩</span><span class="val" id="val-mainAlpha"></span></span><input id="tw-mainAlpha" type="range" min="0" max="95" step="1"></label>
          <label class="row"><span class="row-head"><span>内容区模糊</span><span class="val" id="val-mainBlur"></span></span><input id="tw-mainBlur" type="range" min="0" max="30" step="1"></label>
          <label class="row"><span class="row-head"><span>左侧栏遮罩</span><span class="val" id="val-sidebarAlpha"></span></span><input id="tw-sidebarAlpha" type="range" min="0" max="95" step="1"></label>
          <label class="row"><span class="row-head"><span>商店/社区遮罩</span><span class="val" id="val-storeAlpha"></span></span><input id="tw-storeAlpha" type="range" min="0" max="95" step="1"></label>
          <label class="row"><span class="row-head"><span>聊天消息卡片</span><span class="val" id="val-chatMsgAlpha"></span></span><input id="tw-chatMsgAlpha" type="range" min="0" max="95" step="1"></label>
          <label class="check-row"><input id="tw-textShadow" type="checkbox"><span>文字增强阴影（提高明亮壁纸下的可读性）</span></label>
          <div id="tweak-hint">自动按当前美化包保存，实时同步所有 Steam 窗口与商店/社区。</div>
        </div>
      </section>
    `;

    const get = id => root.getElementById(id);
    const panel = get('panel');
    const head = get('tweak-head');
    const packNameEl = get('tweak-pack-name');
    const emptyEl = get('tweak-empty');
    const controlsEl = get('tweak-controls');
    const resetBtn = get('reset-tweaks');
    const shadowChk = get('tw-textShadow');
    const sliders = [
      { key: 'pageScrim', unit: '%', min: 0, max: 85 },
      { key: 'bgBlur', unit: 'px', min: 0, max: 20 },
      { key: 'mainAlpha', unit: '%', min: 0, max: 95 },
      { key: 'mainBlur', unit: 'px', min: 0, max: 30 },
      { key: 'sidebarAlpha', unit: '%', min: 0, max: 95 },
      { key: 'storeAlpha', unit: '%', min: 0, max: 95 },
      { key: 'chatMsgAlpha', unit: '%', min: 0, max: 95 }
    ];

    function syncPack() {
      const hasPack = !!selected;
      packNameEl.textContent = hasPack ? selected.name : '未启用美化包';
      emptyEl.hidden = hasPack;
      controlsEl.hidden = !hasPack;
      if (!hasPack) {
        resetBtn.disabled = true;
        return;
      }
      const defaults = parsePackDefaults(selected.varsCss);
      const tweaks = getPackTweaks(selected.name);
      for (const s of sliders) {
        const val = tweaks[s.key] !== undefined ? clampInt(tweaks[s.key], s.min, s.max, defaults[s.key]) : defaults[s.key];
        const input = get('tw-' + s.key);
        const label = get('val-' + s.key);
        input.value = String(val);
        label.textContent = val + s.unit;
      }
      shadowChk.checked = tweaks.textShadow === true;
      resetBtn.disabled = Object.keys(tweaks).length === 0;
    }

    for (const s of sliders) {
      const input = get('tw-' + s.key);
      const label = get('val-' + s.key);
      const commit = immediate => {
        if (!selected) return;
        const val = clampInt(input.value, s.min, s.max, 0);
        label.textContent = val + s.unit;
        const next = getPackTweaks(selected.name);
        next[s.key] = val;
        setPackTweaks(selected.name, next);
        resetBtn.disabled = false;
        applyLiveTweaks(immediate);
      };
      input.addEventListener('input', () => commit(false));
      input.addEventListener('change', () => commit(true));
    }

    shadowChk.addEventListener('change', () => {
      if (!selected) return;
      const next = getPackTweaks(selected.name);
      if (shadowChk.checked) next.textShadow = true;
      else delete next.textShadow;
      setPackTweaks(selected.name, next);
      resetBtn.disabled = Object.keys(next).length === 0;
      applyLiveTweaks(true);
    });

    resetBtn.onclick = () => {
      if (!selected) return;
      setPackTweaks(selected.name, {});
      syncPack();
      applyLiveTweaks(true);
      log('INFO', 'tweak', `reset quick tweaks pack="${selected.name}"`);
    };

    let dragState = null;
    function onPointerMove(e) {
      if (!dragState) return;
      const maxLeft = Math.max(4, win.innerWidth - panel.offsetWidth - 4);
      const maxTop = Math.max(4, win.innerHeight - 40);
      const left = Math.min(maxLeft, Math.max(4, dragState.left + (e.clientX - dragState.x)));
      const top = Math.min(maxTop, Math.max(4, dragState.top + (e.clientY - dragState.y)));
      panel.style.right = 'auto';
      panel.style.left = left + 'px';
      panel.style.top = top + 'px';
    }
    function onPointerUp() {
      dragState = null;
      win.removeEventListener('pointermove', onPointerMove, true);
      win.removeEventListener('pointerup', onPointerUp, true);
    }
    head.addEventListener('pointerdown', e => {
      if (e.button !== 0 || e.target?.closest?.('button')) return;
      const rect = panel.getBoundingClientRect();
      dragState = { x: e.clientX, y: e.clientY, left: rect.left, top: rect.top };
      win.addEventListener('pointermove', onPointerMove, true);
      win.addEventListener('pointerup', onPointerUp, true);
    });

    function onKey(event) {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      close();
    }
    function close() {
      onPointerUp();
      doc.removeEventListener('keydown', onKey, true);
      win.removeEventListener('pagehide', close);
      host.remove();
    }
    get('close-tweaks').onclick = close;
    doc.addEventListener('keydown', onKey, true);
    win.addEventListener('pagehide', close, { once: true });
    host.syncPack = syncPack;
    host.closePanel = close;
    doc.body.appendChild(host);
    syncPack();
    get('close-tweaks').focus();
  }

  function readPinnedPref() {
    try { return localStorage.getItem('steam-mh-switcher-pinned') !== '0'; }
    catch (_) { return true; }
  }
  function savePinnedPref(pinned) {
    try { localStorage.setItem('steam-mh-switcher-pinned', pinned ? '1' : '0'); }
    catch (_) {}
  }

  function updateSwitcherMode(host) {
    const badge = host?.shadowRoot?.getElementById('mode-badge');
    if (!badge) return;
    const isDll = !!window.__steamMhDllStatus;
    badge.dataset.mode = isDll ? 'dll' : 'static';
    badge.textContent = isDll ? 'DLL' : '零 DLL';
    badge.title = isDll
      ? String(window.__steamMhDllStatus)
      : '方案 B（零 DLL 补丁模式）：仅美化客户端界面与下拉菜单';
  }
  window.__steamMhRefreshMode = () => {
    trackedWins.forEach((_, w) => {
      try {
        const h = w.document?.getElementById('steam-mh-switcher');
        if (h) updateSwitcherMode(h);
      } catch (_) {}
    });
  };

  // Keep the picker outside Steam's React tree and isolate its styles from themes.
  function buildSwitcher(doc) {
    const win = doc.defaultView || window;
    const host = doc.createElement('steam-mh-switcher');
    host.id = 'steam-mh-switcher';
    host.menuKey = menuKey;
    host.style.cssText = 'position:fixed!important;top:0!important;left:50%!important;transform:translateX(-50%)!important;z-index:2147483647!important;-webkit-app-region:no-drag;pointer-events:none';
    const root = host.attachShadow({ mode: 'open' });
    const style = doc.createElement('style');
    style.textContent = `
      :host { font: 12px/18px "Microsoft YaHei UI", "Segoe UI", sans-serif; color:#dce5f0 }
      * { box-sizing:border-box }
      #dock { position:relative; display:flex; flex-direction:column; align-items:center; pointer-events:none }
      #hover-zone {
        position:absolute; top:0; left:50%; transform:translateX(-50%);
        width:max(100%, 208px); height:12px; pointer-events:auto; -webkit-app-region:no-drag;
      }
      #hover-zone::after {
        content:''; position:absolute; top:2px; left:50%; transform:translateX(-50%);
        width:44px; height:3px; border-radius:999px; background:rgba(148,198,230,.42);
        opacity:0; transition:opacity .18s ease;
      }
      :host([data-pinned="false"][data-revealed="false"]) #hover-zone::after { opacity:1 }
      #bar {
        margin-top:4px; display:inline-flex; align-items:center; gap:2px; padding:1px 3px;
        background:rgba(25,33,44,.90); border:1px solid rgba(110,136,166,.38); border-radius:4px;
        box-shadow:0 3px 10px rgba(0,0,0,.35); pointer-events:auto; -webkit-app-region:no-drag;
        transform:translateY(0); opacity:1;
        transition:transform .2s cubic-bezier(.22,1,.36,1), opacity .18s ease;
      }
      :host([data-pinned="false"][data-revealed="false"]) #bar {
        transform:translateY(calc(-100% - 8px)); opacity:0; pointer-events:none;
      }
      button {
        font: 12px/20px "Microsoft YaHei UI", "Segoe UI", sans-serif;
        color:#dce5f0; background:transparent; border:0; border-radius:3px;
        cursor:pointer; -webkit-app-region:no-drag;
      }
      button:hover,button:focus-visible,#toggle[aria-expanded=true] { background:#394857; color:white }
      #toggle { display:inline-flex; align-items:center; font-size:12px; padding:1px 8px; height:22px; background:transparent }
      #toggle::after { content:''; display:inline-block; margin:0 1px 2px 6px; width:5px; height:5px;
        border:solid currentColor; border-width:0 1px 1px 0; transform:rotate(45deg) }
      #mode-badge {
        display:inline-flex; align-items:center; height:18px; padding:0 6px; border-radius:3px;
        font-size:11px; line-height:18px; white-space:nowrap; user-select:none;
        background:#263240; color:#a8bacd; border:1px solid rgba(130,155,185,.25);
      }
      #mode-badge[data-mode="dll"] {
        background:#183a3d; color:#8ae8dc; border-color:rgba(93,226,216,.38);
      }
      #pin-switcher {
        display:inline-flex; align-items:center; justify-content:center;
        width:22px; height:22px; padding:0; color:#9eb2c7;
      }
      #pin-switcher[aria-pressed="true"] { color:#8ae8dc }
      #pin-switcher[aria-pressed="false"] svg { transform:rotate(45deg); opacity:.78 }
      #pin-switcher svg { width:12px; height:12px; transition:transform .16s ease }
      #packs {
        position:absolute; top:30px; left:50%; transform:translateX(-50%);
        background:rgba(26,35,46,.96); border:1px solid #415165; border-radius:6px;
        display:flex; align-items:center; gap:4px; width:max-content; max-width:min(94vw, 520px);
        padding:3px 5px; box-shadow:0 6px 18px rgba(0,0,0,.48);
        pointer-events:auto; -webkit-app-region:no-drag;
      }
      #packs[hidden] { display:none }
      #pack-select {
        height:24px; min-width:112px; max-width:168px; padding:0 6px;
        font:12px/22px "Microsoft YaHei UI","Segoe UI",sans-serif;
        color:#eef5fc; background:#273444; border:1px solid #4a5e75; border-radius:4px;
        cursor:pointer; outline:none; text-overflow:ellipsis; -webkit-app-region:no-drag;
        color-scheme:dark;
      }
      #pack-select:hover, #pack-select:focus-visible { border-color:#6ca7c9; background:#2f3f52 }
      #pack-select option { background:#1c2530; color:#e6eef7 }
      #pack-divider { width:1px; height:16px; background:#3c4d61; flex:0 0 auto; margin:0 1px }
      #packs button {
        flex:0 0 auto; height:24px; padding:0 7px; font-size:11.5px; line-height:24px;
        white-space:nowrap; border-radius:4px; display:inline-flex; align-items:center;
      }
      #uninstall-pack { color:#f2a8a8 }
      #uninstall-pack:hover,#uninstall-pack:focus-visible { background:#4b2b30; color:#ffd6d6 }
    `;
    const dock = doc.createElement('div');
    dock.id = 'dock';
    const hoverZone = doc.createElement('div');
    hoverZone.id = 'hover-zone';
    const bar = doc.createElement('div');
    bar.id = 'bar';
    const toggle = doc.createElement('button');
    toggle.id = 'toggle';
    toggle.textContent = '美化包';
    toggle.setAttribute('aria-controls', 'packs');
    toggle.setAttribute('aria-expanded', 'false');
    const modeBadge = doc.createElement('span');
    modeBadge.id = 'mode-badge';
    const pinButton = doc.createElement('button');
    pinButton.id = 'pin-switcher';
    pinButton.type = 'button';
    pinButton.innerHTML = '<svg viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="M9.8 1.4 8.4 2.8l1.1 1.1-2.8 2.8-2.2-.6-1.2 1.2 3.2 3.2-4.1 4.1 1.1 1.1 4.1-4.1 3.2 3.2 1.2-1.2-.6-2.2 2.8-2.8 1.1 1.1 1.4-1.4-6.9-6.9z"/></svg>';
    const menu = doc.createElement('div');
    menu.id = 'packs';
    menu.hidden = true;
    bar.append(toggle, modeBadge, pinButton);
    dock.append(hoverZone, bar, menu);
    root.append(style, dock);

    let pinned = readPinnedPref();
    let hoverInside = false;
    let hideTimer = null;

    function clearHideTimer() {
      if (hideTimer != null) { win.clearTimeout(hideTimer); hideTimer = null; }
    }
    function syncPinState(revealed) {
      host.dataset.pinned = String(pinned);
      host.dataset.revealed = String(pinned || revealed);
      pinButton.setAttribute('aria-pressed', String(pinned));
      pinButton.title = pinned
        ? '已固定：点击取消固定，自动向上隐藏'
        : '已取消固定：鼠标移到顶部居中处显示，点击重新固定';
    }
    function scheduleHide() {
      clearHideTimer();
      if (pinned || !menu.hidden || hoverInside) return;
      hideTimer = win.setTimeout(() => {
        hideTimer = null;
        if (!pinned && menu.hidden && !hoverInside) syncPinState(false);
      }, 200);
    }
    function reveal() {
      clearHideTimer();
      syncPinState(true);
    }

    syncPinState(pinned);
    hoverZone.addEventListener('mouseenter', () => { hoverInside = true; reveal(); });
    bar.addEventListener('mouseenter', () => { hoverInside = true; reveal(); });
    menu.addEventListener('mouseenter', () => { hoverInside = true; reveal(); });
    dock.addEventListener('mouseleave', () => { hoverInside = false; scheduleHide(); });
    bar.addEventListener('focusin', reveal);
    bar.addEventListener('focusout', () => {
      win.setTimeout(() => {
        if (!root.activeElement && menu.hidden && !hoverInside) scheduleHide();
      }, 0);
    });
    host.syncExternalPin = nextPinned => {
      pinned = nextPinned;
      if (!pinned && !menu.hidden) close();
      syncPinState(pinned || hoverInside);
      if (!pinned && !hoverInside) scheduleHide();
    };
    pinButton.onclick = () => {
      pinned = !pinned;
      savePinnedPref(pinned);
      if (!pinned && !menu.hidden) close();
      syncPinState(pinned || hoverInside);
      if (!pinned && !hoverInside) scheduleHide();
      trackedWins.forEach((_, w) => {
        try {
          const other = w.document?.getElementById('steam-mh-switcher');
          if (other && other !== host) other.syncExternalPin?.(pinned);
        } catch (_) {}
      });
    };

    function close() {
      menu.hidden = true;
      toggle.setAttribute('aria-expanded', 'false');
      doc.removeEventListener('pointerdown', outside, true);
      doc.removeEventListener('keydown', escape, true);
      if (!pinned && !hoverInside) scheduleHide();
    }
    function outside(event) {
      if (!event.composedPath().includes(host)) close();
    }
    function escape(event) {
      if (event.key === 'Escape') {
        event.stopPropagation();
        close();
        toggle.focus();
      }
    }
    toggle.onclick = () => {
      if (!menu.hidden) return close();
      reveal();
      menu.hidden = false;
      toggle.setAttribute('aria-expanded', 'true');
      doc.addEventListener('pointerdown', outside, true);
      doc.addEventListener('keydown', escape, true);
      packSelect.focus();
    };
    const packSelect = doc.createElement('select');
    packSelect.id = 'pack-select';
    packSelect.setAttribute('aria-label', '选择美化包');
    for (const name of catalog.packs.map(pack => pack.name)) {
      const opt = doc.createElement('option');
      opt.value = name;
      opt.textContent = name;
      opt.title = name;
      packSelect.appendChild(opt);
    }
    const stockOpt = doc.createElement('option');
    stockOpt.value = '';
    stockOpt.textContent = '恢复原版';
    packSelect.appendChild(stockOpt);
    packSelect.onchange = () => {
      const nextName = packSelect.value;
      close();
      window.__steamMhPicker?.stop();
      toggle.focus();
      selectPack(nextName, true);
    };
    menu.appendChild(packSelect);

    const divider = doc.createElement('span');
    divider.id = 'pack-divider';
    divider.setAttribute('aria-hidden', 'true');
    menu.appendChild(divider);

    const tweakButton = doc.createElement('button');
    tweakButton.id = 'quick-tweak';
    tweakButton.textContent = '微调';
    tweakButton.title = '快速微调壁纸暗度、模糊、遮罩与文字阴影';
    tweakButton.onclick = () => {
      close();
      openQuickTweaker(doc);
    };
    menu.appendChild(tweakButton);

    if (window.__steamMhPicker) {
      const button = doc.createElement('button');
      button.id = 'pick-style';
      button.textContent = '选取';
      button.title = '选取页面样式';
      button.onclick = () => {
        close();
        scanPopupManager();
        window.__steamMhPicker.start([...trackedWins.keys()]);
      };
      menu.appendChild(button);
    }
    const logButton = doc.createElement('button');
    logButton.id = 'show-logs';
    logButton.textContent = '日志';
    logButton.title = '查看美化包运行日志';
    logButton.onclick = () => {
      close();
      openLogViewer(doc);
    };
    menu.appendChild(logButton);

    const uninstallButton = doc.createElement('button');
    uninstallButton.id = 'uninstall-pack';
    uninstallButton.textContent = '卸载';
    uninstallButton.title = '打开卸载窗口，移除当前或全部美化包';
    uninstallButton.onclick = () => {
      close();
      const packName = selected?.name || '';
      const isDll = !!window.__steamMhDllStatus;
      const req = { id: String(Date.now()), pack: packName };
      window.__steamMhUninstallReq = req;
      log('INFO', 'uninstall', `requested uninstall pack="${packName || '<ALL>'}" mode=${isDll ? 'dll' : 'static'}`);
      if (!isDll) {
        const uri = 'steambackdrop://uninstall?pack=' + encodeURIComponent(packName);
        if (typeof window.__steamMhUninstallHook === 'function') {
          window.__steamMhUninstallHook(uri, req);
        } else {
          try {
            const a = doc.createElement('a');
            a.href = uri;
            a.style.display = 'none';
            doc.body.appendChild(a);
            a.click();
            a.remove();
          } catch (err) {
            log('WARN', 'uninstall', `failed to open uninstall protocol: ${err?.message || err}`);
          }
        }
      }
    };
    menu.appendChild(uninstallButton);

    host.dismiss = () => {
      clearHideTimer();
      close();
    };
    doc.body.appendChild(host);
    updateSwitcherMode(host);
    return host;
  }

  function syncSwitcher(doc, show) {
    let host = doc.getElementById('steam-mh-switcher');
    if (host && (!show || host.menuKey !== menuKey)) {
      host.dismiss();
      host.remove();
      host = null;
    }
    if (!show) return;
    if (!host) host = buildSwitcher(doc);
    updateSwitcherMode(host);
    const name = selected?.name || '';
    if (host.dataset.selected === name) return;
    host.dataset.selected = name;
    host.shadowRoot.getElementById('toggle').title = '当前 · ' + (name || '原版 Steam');
    const packSelect = host.shadowRoot.getElementById('pack-select');
    if (packSelect) {
      packSelect.value = name;
      packSelect.title = name || '恢复原版';
    }
  }

  function applyToWindow(w) {
    if (!currentBundle || !trackedWins.has(w)) return;
    try {
      if (w.closed) {
        trackedWins.delete(w);
        return;
      }
      const doc = w.document;
      if (!doc || !doc.documentElement || !doc.head || !doc.body) return;

      const popupName = trackedWins.get(w);
      const kind = classifyWindow(doc.title, popupName, doc);
      const main = kind === 'smh-main' && (doc.title === 'Steam' || /^(SP Desktop|MainWindow)(?:_uid\d+)?$/i.test(popupName));
      const showSwitcher = main || kind === 'smh-login';
      if (catalog) syncSwitcher(doc, showSwitcher);

      // Never spawn background video decoders inside Steam's tiny transient menu popups.
      const isMenuPopup = /(Supernav|Root Menu|Account Menu|Notifications Menu|ContextMenu|contextmenu_\d+)/i.test(doc.title + ' ' + popupName);
      const revKey = currentBundle.rev + ':' + kind + (isMenuPopup ? ':menu' : '');
      if (applied.get(doc.body) === revKey) return;
      const root = doc.documentElement;
      const excluded = (kind === 'smh-friends' || kind === 'smh-chat') && currentBundle.themeFriends === false;
      const enabled = currentBundle.enabled && !excluded;
      // Each slot is resolved at export. An empty video URL means an image.
      const videoUrl = isMenuPopup ? '' : (currentBundle.videos?.[kind.slice(4)] || '');
      const effectsHtml = typeof currentBundle.effectsHtml === 'string' ? currentBundle.effectsHtml : '';
      const loadingVideoUrl = isMenuPopup ? '' : (currentBundle.videos?.loading || '');
      const loadingAnim = currentBundle.loadingAnim || null;
      if (!enabled || catalog) {
        // Keep unchanged animations running while editing colors, opacity or blur.
        w.__steamMhCleanup?.(enabled ? { videoUrl, loadingVideoUrl, loadingAnim, effectsHtml } : null);
      }
      root.classList.remove('smh-main', 'smh-friends', 'smh-chat', 'smh-login', 'smh-settings', 'smh-overlay', 'smh-store');
      doc.getElementById('steam-mh-runtime')?.remove();
      if (!enabled) {
        ['steam-mh-vars', 'steam-mh-theme', 'steam-mh-custom', 'steam-mh-tweaks'].forEach(id => doc.getElementById(id)?.remove());
        if (!currentBundle.enabled) {
          const tw = doc.getElementById('steam-mh-tweaker');
          if (tw) (tw.closePanel || (() => tw.remove()))();
        }
        root.classList.remove('smh-enabled', 'smh-hide-whatsnew', 'smh-transparent-sidebar', 'smh-loading-active');
        root.removeAttribute('data-smh-rev');
        root.removeAttribute('data-smh-loader-mode');
        delete w.__steamMhConfig;
        applied.set(doc.body, revKey);
        log('INFO', 'apply', `cleared kind=${kind} main=${main} excluded=${excluded} rev=${currentBundle.rev}`);
        return;
      }

      root.classList.add('smh-enabled', kind);
      root.classList.toggle('smh-hide-whatsnew', !!currentBundle.hideWhatsNew);
      root.classList.toggle('smh-transparent-sidebar', !!currentBundle.transparentSidebar);
      root.setAttribute('data-smh-rev', String(currentBundle.rev));
      if (!currentBundle.overridesOnly && loadingAnim && loadingAnim.type && loadingAnim.type !== 'default' &&
          (loadingAnim.type !== 'custom' || !!loadingAnim.url) && loadingAnim.global !== false) {
        root.setAttribute('data-smh-loader-mode', 'custom');
      }

      function upsertStyle(id, css) {
        let el = doc.getElementById(id);
        if (!el) {
          el = doc.createElement('style');
          el.id = id;
          doc.head.appendChild(el);
        }
        if (el.textContent !== css) el.textContent = css;
      }
      upsertStyle('steam-mh-vars', currentBundle.varsCss || '');
      upsertStyle('steam-mh-theme', currentBundle.themeCss || '');
      upsertStyle('steam-mh-custom', currentBundle.customCss || '');
      applyTweaksToDoc(doc, true);

      w.__steamMhConfig = {
        rev: currentBundle.rev,
        kind,
        videoUrl,
        loadingVideoUrl,
        scrims: currentBundle.scrims || {},
        loadingAnim: currentBundle.loadingAnim || null,
        effectsHtml,
        overridesOnly: !!currentBundle.overridesOnly,
        bgPosition: currentBundle.bgPosition || 'center center',
        hideWhatsNew: !!currentBundle.hideWhatsNew,
        transparentSidebar: !!currentBundle.transparentSidebar
      };
      if (catalog && window.__steamMhMount) {
        window.__steamMhMount(w);
      } else {
        // Existing single-pack installations can still supply a per-window adapter.
        const sc = doc.createElement('script');
        sc.id = 'steam-mh-runtime';
        sc.src = staticRoot + 'theme_runtime.js?v=' + encodeURIComponent(catalog?.rev ?? currentBundle.rev);
        doc.head.appendChild(sc);
      }
      applied.set(doc.body, revKey);
      log('INFO', 'apply', `applied kind=${kind} main=${main} rev=${currentBundle.rev} video=${!!videoUrl} effects=${!!effectsHtml} overridesOnly=${!!currentBundle.overridesOnly}`);
    } catch (err) {
      log('WARN', 'apply', `applyToWindow error: ${err?.message || err}`);
    }
  }

  function trackPopup(popup, key) {
    if (!popup) return;
    const w = popup.m_popup || popup.window;
    track(w, popup.m_strName || (typeof key === 'string' && key) || popup.m_strTitle);
  }

  function scanPopupManager() {
    const pm = window.g_PopupManager;
    if (pm && pm !== popupManager && typeof pm.AddPopupCreatedCallback === 'function') {
      try {
        pm.AddPopupCreatedCallback(popup => {
          trackPopup(popup);
          if (popup) applyToWindow(popup.m_popup || popup.window);
        });
        popupManager = pm;
        log('INFO', 'popup', 'attached g_PopupManager callback');
      } catch (err) {
        log('WARN', 'popup', `AddPopupCreatedCallback failed: ${err?.message || err}`);
      }
    }
    pm?.m_mapPopups?.forEach(trackPopup);
    trackedWins.forEach((_, w) => applyToWindow(w));
  }

  async function readJson(file) {
    const response = await fetch(staticRoot + file + '?t=' + Date.now() + '_' + (++fetchSeq), {
      cache: 'no-store',
      headers: { 'Cache-Control': 'no-cache' }
    });
    return response.ok ? response.json() : null;
  }

  async function readOverrides(pack, rev) {
    if (typeof pack.styleFile !== 'string' || !/^styles\/override-[0-9a-f]{16}\.css$/.test(pack.styleFile)) return;
    try {
      const response = await fetch(staticRoot + pack.styleFile + '?v=' + encodeURIComponent(rev),
        { cache: 'no-store', redirect: 'error' });
      if (response.ok) {
        pack.customCss = await response.text();
        log('INFO', 'poll', `loaded override ${pack.styleFile} (${pack.customCss.length} chars)`);
      } else {
        log('WARN', 'poll', `override fetch HTTP ${response.status}: ${pack.styleFile}`);
      }
    } catch (err) {
      log('WARN', 'poll', `override fetch error (${pack.styleFile}): ${err?.message || err}`);
    }
  }

  async function pollBundle() {
    try {
      // The editor publishes the tiny revision marker after all files are ready.
      let expected;
      if (catalog) {
        const marker = await readJson('revision.json');
        if (!marker?.rev || marker.rev === catalog.rev) return;
        expected = marker.rev;
        const revKey = `${catalog.rev}->${expected}`;
        if (revKey !== lastRevLogKey) {
          lastRevLogKey = revKey;
          log('INFO', 'poll', `revision changed ${catalog.rev} -> ${expected}`);
        }
      }
      const data = await readJson('bundle.json');
      if (!data?.rev || (catalog && data.rev === catalog.rev)) {
        if (catalog && expected) {
          const mk = `${expected}:${data?.rev || 'none'}`;
          if (mk !== lastMismatchLogKey) {
            lastMismatchLogKey = mk;
            log('WARN', 'poll', `bundle rev mismatch expected=${expected} got=${data?.rev || 'none'}`);
          }
        }
        return;
      }
      lastMismatchLogKey = '';
      lastRevLogKey = '';
      lastPollErrKey = '';
      if (Array.isArray(data.packs) && data.packs.length) {
        log('INFO', 'poll', `bundle loaded rev=${data.rev} packs=${data.packs.length} default="${data.defaultPack || ''}" live=${data.liveUpdates === true} forceNonce=${!!data.activateNonce}`);
        const tasks = data.packs.map(pack => readOverrides(pack, data.rev));
        if (!catalog) tasks.push(loadSharedRuntime(data.rev));
        await Promise.all(tasks);
        loadCatalog(data);
      } else if (!catalog && currentBundle?.rev !== data.rev) {
        currentBundle = data;
        log('INFO', 'poll', `legacy single bundle loaded rev=${data.rev}`);
        scanPopupManager();
      }
    } catch (err) {
      const key = String(err?.message || err);
      if (key !== lastPollErrKey) {
        lastPollErrKey = key;
        log('WARN', 'poll', `pollBundle failed: ${key}`);
      }
    }
    finally {
      if (!catalog) setTimeout(pollBundle, 1400); // Legacy single-theme hot reload.
      else if (catalog.liveUpdates === true) setTimeout(pollBundle, 650);
    }
  }

  pollBundle();
  const bootPollStart = Date.now();
  const fastPopupPoll = setInterval(() => {
    scanPopupManager();
    if (popupManager || Date.now() - bootPollStart > 8000) clearInterval(fastPopupPoll);
  }, 100);
  setInterval(scanPopupManager, 1400);
})();
