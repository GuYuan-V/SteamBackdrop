// SteamBackdrop Zero-DLL Bootstrapper (runs inside SharedJSContext via steamui/index.html)
(function () {
  if (window.__steamMhStaticBooted) return;
  window.__steamMhStaticBooted = true;

  var trackedWins = new Set();
  var injectedRev = new WeakMap();
  var currentBundle = null;
  var popupHooked = false;

  // Hook window.open early so Login / Main / Friends popups are tracked from frame 1
  if (typeof window.open === 'function') {
    var origOpen = window.open;
    window.open = function () {
      var w = origOpen.apply(this, arguments);
      if (w) {
        trackedWins.add(w);
        setTimeout(function () { applyToWindow(w); }, 120);
        setTimeout(function () { applyToWindow(w); }, 650);
      }
      return w;
    };
  }

  function classifyWindow(w, popupName) {
    var title = '';
    try { title = (w.document && w.document.title) ? w.document.title : ''; } catch (e) {}
    var low = (title + ' ' + (popupName || '')).toLowerCase();

    if (low.indexOf('sp overlay') !== -1 || low.indexOf('overlay') !== -1) return 'smh-overlay';
    if (low.indexOf('sign in') !== -1 || low.indexOf('login') !== -1 || title.indexOf('登录') !== -1) return 'smh-login';
    if (low.indexOf('settings') !== -1 || low.indexOf('properties') !== -1 || title.indexOf('设置') !== -1 || title.indexOf('属性') !== -1) return 'smh-settings';
    if (low.indexOf('friends list') !== -1 || title.indexOf('好友列表') !== -1) return 'smh-friends';
    if ((low.indexOf('chat') !== -1 || title.indexOf('聊天') !== -1 || title.indexOf('好友') !== -1) && low.indexOf('root menu') === -1) return 'smh-chat';
    return 'smh-main';
  }

  function pickVideoUrl(bundle, kind) {
    var v = bundle.videos || {};
    var mainV = v.main || '';
    var frV = v.friends || mainV;
    if (kind === 'smh-friends') return frV;
    if (kind === 'smh-chat') return v.chat || frV;
    if (kind === 'smh-login') return v.login || mainV;
    if (kind === 'smh-settings') return v.settings || mainV;
    if (kind === 'smh-overlay') return v.overlay || mainV;
    return mainV;
  }

  function applyToWindow(w, popupName) {
    if (!w || !currentBundle) return;
    try {
      if (w.closed) {
        trackedWins.delete(w);
        return;
      }
      var doc = w.document;
      if (!doc || !doc.documentElement || !doc.head) return;

      var kind = classifyWindow(w, popupName);
      if ((kind === 'smh-friends' || kind === 'smh-chat') && !currentBundle.themeFriends) {
        return;
      }

      var revKey = currentBundle.rev + ':' + kind;
      if (injectedRev.get(w) === revKey) return;

      var root = doc.documentElement;
      if (!currentBundle.enabled) {
        ['steam-mh-vars', 'steam-mh-theme', 'steam-mh-custom', 'steam-mh-runtime'].forEach(function (id) {
          var el = doc.getElementById(id);
          if (el) el.remove();
        });
        root.classList.remove('smh-enabled', 'smh-main', 'smh-friends', 'smh-chat', 'smh-login', 'smh-settings', 'smh-overlay', 'smh-store', 'smh-hide-whatsnew', 'smh-transparent-sidebar');
        if (typeof w.__steamMhCleanup === 'function') {
          try { w.__steamMhCleanup(); } catch (e) {}
        }
        injectedRev.set(w, revKey);
        return;
      }

      root.classList.remove('smh-main', 'smh-friends', 'smh-chat', 'smh-login', 'smh-settings', 'smh-overlay', 'smh-store');
      root.classList.add('smh-enabled', kind);
      root.classList.toggle('smh-hide-whatsnew', !!currentBundle.hideWhatsNew);
      root.classList.toggle('smh-transparent-sidebar', !!currentBundle.transparentSidebar);
      root.setAttribute('data-smh-rev', String(currentBundle.rev));

      function upsertStyle(id, css) {
        var el = doc.getElementById(id);
        if (!el) {
          el = doc.createElement('style');
          el.id = id;
          el.type = 'text/css';
          doc.head.appendChild(el);
        }
        if (el.textContent !== css) el.textContent = css;
      }

      upsertStyle('steam-mh-vars', currentBundle.varsCss || '');
      upsertStyle('steam-mh-theme', currentBundle.themeCss || '');
      upsertStyle('steam-mh-custom', currentBundle.customCss || '');

      w.__steamMhConfig = {
        rev: currentBundle.rev,
        kind: kind,
        videoUrl: pickVideoUrl(currentBundle, kind),
        bgPosition: currentBundle.bgPosition || 'center center',
        hideWhatsNew: !!currentBundle.hideWhatsNew,
        transparentSidebar: !!currentBundle.transparentSidebar
      };

      // Load theme_runtime.js via same-origin <script> (100% CSP-safe, zero eval)
      var oldSc = doc.getElementById('steam-mh-runtime');
      if (oldSc) oldSc.remove();
      var sc = doc.createElement('script');
      sc.id = 'steam-mh-runtime';
      sc.src = 'https://steamloopback.host/steam_mh_static/theme_runtime.js?v=' + encodeURIComponent(currentBundle.rev);
      doc.head.appendChild(sc);

      injectedRev.set(w, revKey);
    } catch (e) {}
  }

  function scanPopupManager() {
    var pm = window.g_PopupManager;
    if (pm && !popupHooked && typeof pm.AddPopupCreatedCallback === 'function') {
      popupHooked = true;
      try {
        pm.AddPopupCreatedCallback(function (popup) {
          var w = popup && (popup.m_popup || popup.window);
          if (w) {
            trackedWins.add(w);
            applyToWindow(w, popup.m_strName || popup.m_strTitle || '');
            setTimeout(function () { applyToWindow(w, popup.m_strName || popup.m_strTitle || ''); }, 350);
          }
        });
      } catch (e) {}
    }

    if (pm && pm.m_mapPopups && typeof pm.m_mapPopups.forEach === 'function') {
      pm.m_mapPopups.forEach(function (popup, key) {
        var w = popup && (popup.m_popup || popup.window);
        if (w) {
          trackedWins.add(w);
          applyToWindow(w, key || (popup.m_strTitle || ''));
        }
      });
    }

    trackedWins.forEach(function (w) {
      applyToWindow(w, '');
    });
  }

  function pollBundle() {
    fetch('https://steamloopback.host/steam_mh_static/bundle.json?t=' + Date.now(), { cache: 'no-store' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (data) {
        if (!data) return;
        var changed = !currentBundle || currentBundle.rev !== data.rev;
        currentBundle = data;
        if (changed) {
          injectedRev = new WeakMap();
        }
        scanPopupManager();
      })
      .catch(function () {});
  }

  pollBundle();
  setInterval(pollBundle, 1400);
})();
