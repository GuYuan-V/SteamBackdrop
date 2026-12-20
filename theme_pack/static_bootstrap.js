// Runs in Steam's SharedJSContext. One selection drives all desktop popups.
(function () {
  if (window.__steamMhStaticBooted) return;
  window.__steamMhStaticBooted = true;

  const trackedWins = new Map();
  const applied = new WeakMap();
  const staticRoot = 'https://steamloopback.host/steam_mh_static/';
  let popupManager;
  let catalog = null;
  let menuKey = '';
  let selected = null;
  let currentBundle = null;

  function track(w, name) {
    if (!w) return;
    const previous = trackedWins.get(w);
    trackedWins.set(w, typeof name === 'string' && name ? name : previous || '');
    if (previous === undefined) {
      setTimeout(() => applyToWindow(w), 120);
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

  function classifyWindow(title, popupName) {
    const label = title + ' ' + popupName;
    if (/overlay/i.test(label)) return 'smh-overlay';
    if (/sign in|login|登录/i.test(label)) return 'smh-login';
    if (/settings|properties|设置|属性/i.test(label)) return 'smh-settings';
    if (/friends[ _-]*list|好友列表/i.test(label)) return 'smh-friends';
    if (/chat|聊天|好友/i.test(label) && !/root menu/i.test(label)) return 'smh-chat';
    return 'smh-main';
  }

  function selectPack(name, remember) {
    const index = catalog.packs.findIndex(pack => pack.name === name);
    selected = catalog.packs[index] || null;
    currentBundle = { ...selected, enabled: !!selected, rev: catalog.rev + ':' + index };
    window.__steamMhStorePayload = selected && selected.themeStore !== false
      ? {
          rev: currentBundle.rev,
          enabled: true,
          varsCss: currentBundle.varsCss || '',
          themeCss: currentBundle.themeCss || '',
          customCss: currentBundle.customCss || ''
        }
      : { rev: currentBundle.rev, enabled: false };
    if (remember) {
      try {
        localStorage.setItem('steam-mh-selection', JSON.stringify({ rev: catalog.rev, name, defaultPack: catalog.defaultPack }));
      } catch (_) { /* Selection still works when storage is disabled. */ }
    }
    scanPopupManager();
  }

  function loadCatalog(data) {
    const previous = catalog;
    catalog = data;
    menuKey = JSON.stringify(data.packs.map(pack => pack.name));
    const names = data.packs.map(pack => pack.name);
    let name = data.enabled === false ? '' : data.defaultPack || data.packs[0].name;
    if (previous) {
      // Keep the pick made in Steam unless the editor published a different default pack.
      const current = selected ? selected.name : '';
      if (data.defaultPack === previous.defaultPack && (current === '' || names.includes(current))) name = current;
    } else {
      try {
        const saved = JSON.parse(localStorage.getItem('steam-mh-selection'));
        if (saved && typeof saved.name === 'string' && (saved.name === '' || names.includes(saved.name)) &&
            (saved.rev === data.rev || (saved.defaultPack !== undefined && saved.defaultPack === data.defaultPack)))
          name = saved.name;
      } catch (_) {}
    }
    if (name && !names.includes(name)) name = data.packs[0].name;
    selectPack(name, !!previous);
  }

  // Steam's about:blank popups share this context's origin. Load the adapter
  // once here, then apply it synchronously even to a newly opened popup.
  function loadSharedRuntime(rev) {
    return new Promise(resolve => {
      const script = document.createElement('script');
      script.id = 'steam-mh-shared-runtime';
      script.src = staticRoot + 'theme_runtime.js?v=' + encodeURIComponent(rev);
      script.onload = script.onerror = resolve;
      document.head.appendChild(script);
    });
  }

  // Keep the picker outside Steam's React tree and isolate its styles from themes.
  function buildSwitcher(doc) {
    const host = doc.createElement('steam-mh-switcher');
    host.id = 'steam-mh-switcher';
    host.menuKey = menuKey;
    host.style.cssText = 'position:fixed!important;top:5px!important;left:50%!important;transform:translateX(-50%)!important;z-index:2147483647!important;-webkit-app-region:no-drag;pointer-events:auto';
    const root = host.attachShadow({ mode: 'open' });
    const style = doc.createElement('style');
    style.textContent = `
      button {
        font: 13px/20px "Microsoft YaHei UI", "Segoe UI", sans-serif;
        color:#dce5f0; background:transparent; border:0; border-radius:3px;
        cursor:pointer; -webkit-app-region:no-drag;
      }
      button:hover,button:focus-visible,#toggle[aria-expanded=true] { background:#394857; color:white }
      #toggle { display:block; font-size:12px; padding:2px 10px; background:rgba(25,33,44,.85) }
      #toggle::after { content:''; display:inline-block; margin:0 1px 3px 8px; width:5px; height:5px;
        border:solid currentColor; border-width:0 1px 1px 0; transform:rotate(45deg) }
      #packs { position:absolute; top:26px; left:50%; transform:translateX(-50%); background:#202934;
        display:flex; align-items:center; gap:4px; width:max-content; max-width:min(92vw,960px);
        overflow-x:auto; overflow-y:hidden; padding:3px 5px; border:1px solid #415165;
        border-radius:6px; box-shadow:0 6px 18px #0007; -webkit-app-region:no-drag }
      #packs[hidden] { display:none }
      #packs::-webkit-scrollbar { height:3px }
      #packs::-webkit-scrollbar-thumb { background:#54677d; border-radius:3px }
      #packs button { flex:0 0 auto; max-width:180px; padding:3px 10px; line-height:20px; text-align:center;
        text-overflow:ellipsis; overflow:hidden; white-space:nowrap; border-radius:4px }
      #packs button::before { display:inline-block; content:'' }
      #packs button[aria-pressed=true] { background:#2e4051; color:#fff }
      #packs button[aria-pressed=true]::before { content:'✓'; margin-right:5px; color:var(--smh-accent,#7bd5ff) }
      #packs button[data-pack=""] { margin-left:4px; padding-left:12px; border-left:1px solid #415165; border-radius:0 4px 4px 0 }
      #pick-style::before { content:'◎'!important; margin-right:5px; color:#92e4d5 }
    `;
    const toggle = doc.createElement('button');
    toggle.id = 'toggle';
    toggle.textContent = '美化包';
    toggle.setAttribute('aria-controls', 'packs');
    toggle.setAttribute('aria-expanded', 'false');
    const menu = doc.createElement('div');
    menu.id = 'packs';
    menu.hidden = true;
    root.append(style, toggle, menu);

    function close() {
      menu.hidden = true;
      toggle.setAttribute('aria-expanded', 'false');
      doc.removeEventListener('pointerdown', outside, true);
      doc.removeEventListener('keydown', escape, true);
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
      menu.hidden = false;
      toggle.setAttribute('aria-expanded', 'true');
      doc.addEventListener('pointerdown', outside, true);
      doc.addEventListener('keydown', escape, true);
      menu.querySelector('[aria-pressed=true]')?.focus();
    };
    for (const name of [...catalog.packs.map(pack => pack.name), '']) {
      const button = doc.createElement('button');
      button.dataset.pack = name;
      button.textContent = button.title = name || '恢复原版';
      button.onclick = () => {
        close();
        window.__steamMhPicker?.stop();
        toggle.focus();
        selectPack(name, true);
      };
      menu.appendChild(button);
    }
    if (window.__steamMhPicker) {
      const button = doc.createElement('button');
      button.id = 'pick-style';
      button.textContent = '选取样式';
      button.onclick = () => {
        close();
        scanPopupManager();
        window.__steamMhPicker.start([...trackedWins.keys()]);
      };
      menu.appendChild(button);
    }
    host.dismiss = close;
    doc.body.appendChild(host);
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
    const name = selected?.name || '';
    if (host.dataset.selected === name) return;
    host.dataset.selected = name;
    host.shadowRoot.getElementById('toggle').title = '当前 · ' + (name || '原版 Steam');
    host.shadowRoot.querySelectorAll('[data-pack]').forEach(button => {
      button.setAttribute('aria-pressed', String(button.dataset.pack === name));
    });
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
      const kind = classifyWindow(doc.title, popupName);
      const main = kind === 'smh-main' && (doc.title === 'Steam' || /^(SP Desktop|MainWindow)(?:_uid\d+)?$/i.test(popupName));
      if (catalog) syncSwitcher(doc, main);

      const revKey = currentBundle.rev + ':' + kind;
      if (applied.get(doc.body) === revKey) return;
      const root = doc.documentElement;
      const excluded = (kind === 'smh-friends' || kind === 'smh-chat') && currentBundle.themeFriends === false;
      const enabled = currentBundle.enabled && !excluded;
      // Each slot is resolved at export. An empty video URL means an image.
      const videoUrl = currentBundle.videos?.[kind.slice(4)] || '';
      const effectsHtml = typeof currentBundle.effectsHtml === 'string' ? currentBundle.effectsHtml : '';
      if (!enabled || catalog) {
        // Keep unchanged animations running while editing colors, opacity or blur.
        w.__steamMhCleanup?.(enabled ? { videoUrl, effectsHtml } : null);
      }
      root.classList.remove('smh-main', 'smh-friends', 'smh-chat', 'smh-login', 'smh-settings', 'smh-overlay', 'smh-store');
      doc.getElementById('steam-mh-runtime')?.remove();
      if (!enabled) {
        ['steam-mh-vars', 'steam-mh-theme', 'steam-mh-custom'].forEach(id => doc.getElementById(id)?.remove());
        root.classList.remove('smh-enabled', 'smh-hide-whatsnew', 'smh-transparent-sidebar');
        root.removeAttribute('data-smh-rev');
        delete w.__steamMhConfig;
        applied.set(doc.body, revKey);
        return;
      }

      root.classList.add('smh-enabled', kind);
      root.classList.toggle('smh-hide-whatsnew', !!currentBundle.hideWhatsNew);
      root.classList.toggle('smh-transparent-sidebar', !!currentBundle.transparentSidebar);
      root.setAttribute('data-smh-rev', String(currentBundle.rev));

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

      w.__steamMhConfig = {
        rev: currentBundle.rev,
        kind,
        videoUrl,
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
    } catch (_) { /* A popup may navigate away or close during the scan. */ }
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
      } catch (_) {}
    }
    pm?.m_mapPopups?.forEach(trackPopup);
    trackedWins.forEach((_, w) => applyToWindow(w));
  }

  async function readJson(file) {
    const response = await fetch(staticRoot + file + '?t=' + Date.now(), { cache: 'no-store' });
    return response.ok ? response.json() : null;
  }

  async function readOverrides(pack, rev) {
    if (typeof pack.styleFile !== 'string' || !/^styles\/override-[0-9a-f]{16}\.css$/.test(pack.styleFile)) return;
    try {
      const response = await fetch(staticRoot + pack.styleFile + '?v=' + encodeURIComponent(rev),
        { cache: 'no-store', redirect: 'error' });
      if (response.ok) pack.customCss = await response.text();
    } catch (_) { /* Keep the embedded fallback if the separate file is unavailable. */ }
  }

  async function pollBundle() {
    try {
      // The editor publishes the tiny revision marker after all files are ready.
      let expected;
      if (catalog) {
        const marker = await readJson('revision.json');
        if (!marker?.rev || marker.rev === catalog.rev) return;
        expected = marker.rev;
      }
      const data = await readJson('bundle.json');
      if (!data || (catalog && data.rev !== expected)) return;
      if (Array.isArray(data.packs) && data.packs.length) {
        if (!catalog) await loadSharedRuntime(data.rev);
        await Promise.all(data.packs.map(pack => readOverrides(pack, data.rev)));
        loadCatalog(data);
      } else if (!catalog && currentBundle?.rev !== data.rev) {
        currentBundle = data;
        scanPopupManager();
      }
    } catch (_) { /* Retry while Steam's local files are becoming available. */ }
    finally {
      if (!catalog) setTimeout(pollBundle, 1400); // Legacy single-theme hot reload.
      else if (catalog.liveUpdates === true) setTimeout(pollBundle, 650);
    }
  }

  pollBundle();
  setInterval(scanPopupManager, 1400);
})();
