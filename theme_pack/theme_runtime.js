// @smh-meta ver=1.0.2 rev=2026123101
// SteamBackdrop Resilient DOM Adapter (Zone Mode)
(function (mount) {
  if (document.currentScript?.id === 'steam-mh-shared-runtime') {
    window.__steamMhMount = mount;
  } else {
    mount(window);
  }
})(function (window) {
  const document = window.document;
  // A previous pack's script can finish loading after it has been replaced.
  if (!document.body || !document.documentElement.classList.contains('smh-enabled')) return;
  if (document.currentScript?.id === 'steam-mh-runtime' && !document.currentScript.isConnected) return;

  function mhLog(level, scope, msg) {
    try { (window.__steamMhLog || window.opener?.__steamMhLog)?.(level, scope, msg); } catch (_) {}
  }

  // Author-provided scripts run only inside an opaque-origin visual layer.
  function syncEffects() {
    const html = window.__steamMhConfig?.effectsHtml;
    let frame = document.getElementById('smh-effects');
    if (!html) {
      frame?.remove();
      return;
    }
    if (frame && frame.srcdoc === html) return;
    frame?.remove();
    frame = document.createElement('iframe');
    frame.id = 'smh-effects';
    frame.setAttribute('sandbox', 'allow-scripts');
    frame.setAttribute('aria-hidden', 'true');
    frame.inert = true;
    frame.tabIndex = -1;
    frame.referrerPolicy = 'no-referrer';
    frame.style.cssText = 'color-scheme:normal!important;position:fixed!important;inset:0!important;width:100%!important;height:100%!important;border:0!important;background:transparent!important;pointer-events:none!important;z-index:2147483646!important';
    frame.srcdoc = html;
    document.body.appendChild(frame);
  }

  function releaseVideo(video) {
    try {
      video.pause();
      video.removeAttribute('src');
      video.load();
    } catch (_) {}
    video.remove();
  }

  function isVisibleElement(el) {
    if (!el || !el.isConnected) return false;
    var r = el.getBoundingClientRect();
    if (r.width <= 0 || r.height <= 0) return false;
    var cs = window.getComputedStyle(el);
    return !cs || (cs.display !== 'none' && cs.visibility !== 'hidden' && cs.opacity !== '0');
  }

  // Checks if a spinner node is structurally visible without being fooled by our own
  // instant CSS rule (opacity: 0; visibility: hidden) that prevents native spinner flash.
  function isSpinnerNodeVisible(el) {
    if (!el || !el.isConnected || !el.parentElement) return false;
    if (!isVisibleElement(el.parentElement)) return false;
    if (el.getAttribute('data-smh-loader-hidden') === '1') return true;
    var cs = window.getComputedStyle(el);
    if (cs && cs.display === 'none') return false;
    var r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  }

  function detectLoadingState() {
    var root = document.documentElement;
    if (!root) return false;
    var isLogin = root.classList.contains('smh-login');
    var isMain = root.classList.contains('smh-main');
    if (!isLogin && !isMain) return false;

    var hasForm = false;
    var forms = document.querySelectorAll('form');
    for (var fi = 0; fi < forms.length; fi++) {
      if (isVisibleElement(forms[fi])) { hasForm = true; break; }
    }
    if (hasForm) return false;

    if (isMain && document.querySelector('[data-smh-surface="sidebar"]')) return false;

    var throbbers = document.querySelectorAll('.SteamLogoThrobber, .SVGIcon_Throbber, .WaitingForInterFaceReadyThrobber, .throbber, .largeThrobber, .mediumThrobber, .smallThrobber, svg[class*="Throbber"], img[alt="Steam Spinner"]');
    for (var ti = 0; ti < throbbers.length; ti++) {
      var tel = throbbers[ti];
      if (tel.closest && tel.closest('.STV_Logo')) continue;
      if (!isSpinnerNodeVisible(tel)) continue;
      if (tel.tagName === 'IMG' && tel.getAttribute('alt') === 'Steam Spinner') return true;
      var tr = tel.getBoundingClientRect();
      if (tr.width < 14 && tr.height < 14) continue;
      return true;
    }
    return false;
  }

  function parseHexToRgba(hex, opacityPct) {
    var h = String(hex || '#080d14').trim().replace(/^#/, '');
    if (h.length !== 6 || !/^[0-9a-f]{6}$/i.test(h)) h = '080d14';
    var r = parseInt(h.slice(0, 2), 16);
    var g = parseInt(h.slice(2, 4), 16);
    var b = parseInt(h.slice(4, 6), 16);
    var a = Math.max(0, Math.min(100, Number(opacityPct) || 0)) / 100;
    return 'rgba(' + r + ',' + g + ',' + b + ',' + a.toFixed(3) + ')';
  }

  function applyScrimStyle(el, s) {
    var rw = Math.max(1, Number(s.refW) || 1280);
    var rh = Math.max(1, Number(s.refH) || 720);
    var x = Number(s.x) || 0;
    var y = Number(s.y) || 0;
    var w = Math.max(0.01, Number(s.w) || 0.2);
    var h = Math.max(0.01, Number(s.h) || 0.2);
    var anchor = String(s.anchor || 'percent').toLowerCase();

    var css = 'position:absolute;pointer-events:none;box-sizing:border-box;';
    if (anchor === 'left') {
      css += 'left:' + Math.round(x * rw) + 'px;width:' + Math.round(w * rw) + 'px;top:' + (y * 100).toFixed(3) + '%;height:' + (h * 100).toFixed(3) + '%;';
    } else if (anchor === 'right') {
      css += 'right:' + Math.round((1 - x - w) * rw) + 'px;width:' + Math.round(w * rw) + 'px;top:' + (y * 100).toFixed(3) + '%;height:' + (h * 100).toFixed(3) + '%;';
    } else if (anchor === 'top') {
      css += 'top:' + Math.round(y * rh) + 'px;height:' + Math.round(h * rh) + 'px;left:' + (x * 100).toFixed(3) + '%;width:' + (w * 100).toFixed(3) + '%;';
    } else if (anchor === 'bottom') {
      css += 'bottom:' + Math.round((1 - y - h) * rh) + 'px;height:' + Math.round(h * rh) + 'px;left:' + (x * 100).toFixed(3) + '%;width:' + (w * 100).toFixed(3) + '%;';
    } else if (anchor === 'center') {
      var dx = Math.round((x + w * 0.5 - 0.5) * rw);
      var dy = Math.round((y + h * 0.5 - 0.5) * rh);
      css += 'left:50%;top:50%;width:' + Math.round(w * rw) + 'px;height:' + Math.round(h * rh) + 'px;transform:translate(calc(-50% + ' + dx + 'px),calc(-50% + ' + dy + 'px));';
    } else {
      css += 'left:' + (x * 100).toFixed(3) + '%;top:' + (y * 100).toFixed(3) + '%;width:' + (w * 100).toFixed(3) + '%;height:' + (h * 100).toFixed(3) + '%;';
    }

    css += 'background:' + parseHexToRgba(s.colorHex, s.opacity) + ';';
    css += 'border-radius:' + (s.shape === 'ellipse' ? '50%' : (Math.max(0, Number(s.cornerRadiusPx) || 0) + 'px')) + ';';
    var feather = Number(s.featherPx) || 0;
    if (feather > 0) css += 'filter:blur(' + Math.round(feather * 0.65) + 'px);';
    var blur = Number(s.backdropBlurPx) || 0;
    if (blur > 0) css += 'backdrop-filter:blur(' + blur + 'px);-webkit-backdrop-filter:blur(' + blur + 'px);';
    el.style.cssText = css;
  }

  function syncScrims(bg, isLoading) {
    var cfg = window.__steamMhConfig || {};
    var scrimMap = cfg.scrims || {};
    var pageKey = isLoading ? 'loading' : String(cfg.kind || 'smh-main').replace(/^smh-/, '');
    var list = scrimMap[pageKey];
    if ((!Array.isArray(list) || list.length === 0) && pageKey === 'loading') {
      list = scrimMap.login;
    }
    var existing = document.getElementById('smh-scrim-layer');
    if (!Array.isArray(list) || list.length === 0) {
      if (existing) existing.remove();
      return;
    }
    var sig = pageKey + ':' + JSON.stringify(list);
    if (existing && existing.getAttribute('data-smh-sig') === sig) return;
    if (!existing) {
      existing = document.createElement('div');
      existing.id = 'smh-scrim-layer';
      existing.setAttribute('aria-hidden', 'true');
      bg.appendChild(existing);
    }
    existing.innerHTML = '';
    existing.setAttribute('data-smh-sig', sig);
    for (var i = 0; i < list.length; i++) {
      var item = list[i];
      if (!item || ((Number(item.opacity) || 0) <= 0 && (Number(item.backdropBlurPx) || 0) <= 0)) continue;
      var div = document.createElement('div');
      applyScrimStyle(div, item);
      existing.appendChild(div);
    }
  }

  function removeCustomLoaders() {
    document.documentElement?.removeAttribute('data-smh-loader-mode');
    var customs = document.querySelectorAll('.smh-loader-custom');
    for (var i = 0; i < customs.length; i++) customs[i].remove();
    var hosts = document.querySelectorAll('[data-smh-loader-host],[data-smh-loader-compact]');
    for (var j = 0; j < hosts.length; j++) {
      hosts[j].removeAttribute('data-smh-loader-host');
      hosts[j].removeAttribute('data-smh-loader-compact');
    }
    var hiddenImgs = document.querySelectorAll('[data-smh-loader-hidden]');
    for (var k = 0; k < hiddenImgs.length; k++) {
      hiddenImgs[k].removeAttribute('data-smh-loader-hidden');
    }
  }

  function buildCustomLoaderNode(anim) {
    var wrap = document.createElement('div');
    wrap.className = 'smh-loader-custom';
    var type = String(anim.type || 'ring').toLowerCase();
    wrap.setAttribute('data-smh-loader-type', type);
    wrap.setAttribute('aria-hidden', 'true');

    if (type === 'custom' && anim.url) {
      if (anim.isVideo) {
        var vid = document.createElement('video');
        vid.src = anim.url;
        vid.autoplay = true;
        vid.loop = true;
        vid.muted = true;
        vid.playsInline = true;
        vid.setAttribute('muted', '');
        vid.setAttribute('playsinline', '');
        wrap.appendChild(vid);
      } else {
        var img = document.createElement('img');
        img.src = anim.url;
        img.alt = '';
        wrap.appendChild(img);
      }
      return wrap;
    }

    var count = type === 'bars' ? 5 : (type === 'dots' ? 3 : (type === 'orbit' ? 3 : (type === 'ring' || type === 'pulse' ? 2 : 0)));
    for (var i = 0; i < count; i++) {
      var sp = document.createElement('span');
      wrap.appendChild(sp);
    }
    return wrap;
  }

  function syncLoadingAnimation(isLoading) {
    var anim = window.__steamMhConfig?.loadingAnim;
    var active = anim && anim.type && anim.type !== 'default' && (anim.global !== false || isLoading);
    if (!active) {
      removeCustomLoaders();
      return;
    }
    if (anim.type === 'custom' && !anim.url) {
      removeCustomLoaders();
      return;
    }
    document.documentElement.setAttribute('data-smh-loader-mode', 'custom');
    var sig = JSON.stringify(anim);
    var hostSet = new Set();
    var directHosts = document.querySelectorAll('.SteamLogoThrobber, .WaitingForInterFaceReadyThrobber, .throbber, .largeThrobber, .mediumThrobber, .smallThrobber');
    for (var d = 0; d < directHosts.length; d++) {
      var dh = directHosts[d];
      if (!dh.isConnected || (dh.closest && dh.closest('.STV_Logo'))) continue;
      hostSet.add(dh);
    }
    var svgThrobbers = document.querySelectorAll('.SVGIcon_Throbber, svg[class*="Throbber"]');
    for (var s = 0; s < svgThrobbers.length; s++) {
      var sv = svgThrobbers[s];
      if (!sv.isConnected || (sv.closest && sv.closest('.STV_Logo'))) continue;
      var svr = sv.getBoundingClientRect();
      if ((svr.width > 0 && svr.width < 14) && (svr.height > 0 && svr.height < 14)) continue;
      var chosen = null;
      var curEl = sv.parentElement;
      for (var depth = 0; depth < 3 && curEl && curEl !== document.body && curEl !== document.documentElement; depth++) {
        if (curEl.matches && curEl.matches('.SteamLogoThrobber, .WaitingForInterFaceReadyThrobber, .largeThrobber, .mediumThrobber, .smallThrobber, .throbber')) {
          chosen = curEl;
          break;
        }
        curEl = curEl.parentElement;
      }
      if (!chosen) {
        var p = sv.parentElement;
        while (p && p !== document.body && p !== document.documentElement && p.namespaceURI === 'http://www.w3.org/2000/svg') {
          p = p.parentElement;
        }
        if (p && p !== document.body && p !== document.documentElement) chosen = p;
      }
      if (chosen) hostSet.add(chosen);
    }

    // Deduplicate nested hosts so we never mount two custom loaders inside one spinner.
    var hosts = [];
    hostSet.forEach(function (candidate) {
      var p = candidate.parentElement;
      while (p && p !== document.body) {
        if (hostSet.has(p)) return;
        p = p.parentElement;
      }
      hosts.push(candidate);
    });

    for (var i = 0; i < hosts.length; i++) {
      var host = hosts[i];
      if (!host.isConnected) continue;
      host.setAttribute('data-smh-loader-host', '1');
      var hr = host.getBoundingClientRect();
      if (hr.width > 0 && hr.width <= 28 && !isLoading) host.setAttribute('data-smh-loader-compact', '1');
      else host.removeAttribute('data-smh-loader-compact');
      var cur = host.querySelector(':scope > .smh-loader-custom');
      if (cur && cur.getAttribute('data-smh-sig') === sig) continue;
      if (cur) cur.remove();
      var node = buildCustomLoaderNode(anim);
      node.setAttribute('data-smh-sig', sig);
      host.appendChild(node);
    }

    // Real Steam login/network/library loading screen uses <img alt="Steam Spinner">.
    // Insert a sibling replacement before the img so text below it ("等待网络...") stays visible.
    var spinnerImgs = document.querySelectorAll('img[alt="Steam Spinner"]');
    for (var si = 0; si < spinnerImgs.length; si++) {
      var img = spinnerImgs[si];
      if (!img.isConnected || !img.parentElement) continue;
      if (!isSpinnerNodeVisible(img)) continue;
      img.setAttribute('data-smh-loader-hidden', '1');
      var prev = img.previousElementSibling;
      if (prev && prev.classList && prev.classList.contains('smh-loader-custom') &&
          prev.getAttribute('data-smh-spinner-replacement') === '1') {
        if (prev.getAttribute('data-smh-sig') === sig) continue;
        prev.remove();
      }
      var rep = buildCustomLoaderNode(anim);
      rep.setAttribute('data-smh-spinner-replacement', '1');
      rep.setAttribute('data-smh-sig', sig);
      img.parentElement.insertBefore(rep, img);
    }
  }

  function tryPlayVideo(video, force) {
    if (!video || !video.isConnected || document.hidden || !video.paused) return;
    if (video.getAttribute('data-smh-error') === '1') return;
    var nowTs = Date.now();
    if (!force) {
      var lastPlayTry = Number(video.getAttribute('data-smh-play-ts') || 0);
      if (video.getAttribute('data-smh-play-wait') === '1' || nowTs - lastPlayTry < 1200) return;
    }
    video.setAttribute('data-smh-play-wait', '1');
    video.setAttribute('data-smh-play-ts', String(nowTs));
    try {
      var p = video.play();
      if (p && typeof p.then === 'function') {
        p.then(function () {
          video.removeAttribute('data-smh-play-wait');
        }, function (e) {
          video.removeAttribute('data-smh-play-wait');
          if (e && e.name !== 'AbortError') mhLog('WARN', 'runtime', 'bg video play rejected: ' + (e.name || e.message || e));
        });
      } else {
        video.removeAttribute('data-smh-play-wait');
      }
    } catch (e) {
      video.removeAttribute('data-smh-play-wait');
    }
  }

  function clearVideoWatchers() {
    if (window.__steamMhVideoWatchdog) {
      window.clearInterval(window.__steamMhVideoWatchdog);
      window.__steamMhVideoWatchdog = 0;
    }
    if (window.__steamMhVisHandler) {
      try { document.removeEventListener('visibilitychange', window.__steamMhVisHandler); } catch (e) {}
      window.__steamMhVisHandler = null;
    }
    if (window.__steamMhFocusHandler) {
      try { window.removeEventListener('focus', window.__steamMhFocusHandler); } catch (e) {}
      window.__steamMhFocusHandler = null;
    }
    if (window.__steamMhPageShowHandler) {
      try { window.removeEventListener('pageshow', window.__steamMhPageShowHandler); } catch (e) {}
      window.__steamMhPageShowHandler = null;
    }
  }

  function ensureVideoWatchers() {
    if (!window.__steamMhVisHandler) {
      window.__steamMhVisHandler = function () {
        var v = document.getElementById('smh-bg-video');
        if (!v) return;
        if (document.hidden) {
          try { v.pause(); } catch (e) {}
        } else {
          tryPlayVideo(v, true);
        }
      };
      document.addEventListener('visibilitychange', window.__steamMhVisHandler);
    }
    if (!window.__steamMhFocusHandler) {
      window.__steamMhFocusHandler = function () {
        var v = document.getElementById('smh-bg-video');
        if (v) tryPlayVideo(v, true);
      };
      window.addEventListener('focus', window.__steamMhFocusHandler);
    }
    if (!window.__steamMhPageShowHandler) {
      window.__steamMhPageShowHandler = function () {
        var v = document.getElementById('smh-bg-video');
        if (v) tryPlayVideo(v, true);
      };
      window.addEventListener('pageshow', window.__steamMhPageShowHandler);
    }
    if (!window.__steamMhVideoWatchdog) {
      window.__steamMhVideoWatchdog = window.setInterval(function () {
        if (document.hidden) return;
        var v = document.getElementById('smh-bg-video');
        if (v && v.paused) tryPlayVideo(v, false);
      }, 2500);
    }
  }

  function ensureBgLayer(isLoading) {
    var bg = document.getElementById('smh-bg-layer');
    if (!bg) {
      bg = document.createElement('div');
      bg.id = 'smh-bg-layer';
      bg.setAttribute('aria-hidden', 'true');
      document.body.insertBefore(bg, document.body.firstChild);
    }

    var cfg = window.__steamMhConfig || {};
    var videoUrl = (isLoading && cfg.loadingVideoUrl) ? cfg.loadingVideoUrl : (cfg.videoUrl || '');
    var existingVideo = document.getElementById('smh-bg-video');

    if (videoUrl) {
      if (!existingVideo) {
        existingVideo = document.createElement('video');
        existingVideo.id = 'smh-bg-video';
        existingVideo.defaultMuted = true;
        existingVideo.muted = true;
        existingVideo.autoplay = true;
        existingVideo.loop = true;
        existingVideo.playsInline = true;
        existingVideo.preload = 'auto';
        existingVideo.setAttribute('muted', '');
        existingVideo.setAttribute('autoplay', '');
        existingVideo.setAttribute('loop', '');
        existingVideo.setAttribute('playsinline', '');
        existingVideo.addEventListener('loadedmetadata', function () { tryPlayVideo(existingVideo, true); });
        existingVideo.addEventListener('loadeddata', function () { tryPlayVideo(existingVideo, true); });
        existingVideo.addEventListener('canplay', function () { tryPlayVideo(existingVideo, true); });
        existingVideo.addEventListener('error', function () {
          var code = existingVideo.error ? existingVideo.error.code : 0;
          if (code === 1) return; // Ignore transient MEDIA_ERR_ABORTED
          var file = (existingVideo.currentSrc || videoUrl).split('/').pop().split('?')[0];
          existingVideo.setAttribute('data-smh-error', '1');
          mhLog('WARN', 'runtime', 'bg video error code=' + (code || 'unknown') + ' file=' + file);
        });
        bg.appendChild(existingVideo);
      }
      if (existingVideo.getAttribute('data-smh-src') !== videoUrl) {
        existingVideo.setAttribute('data-smh-src', videoUrl);
        existingVideo.removeAttribute('data-smh-error');
        existingVideo.removeAttribute('data-smh-play-wait');
        existingVideo.removeAttribute('data-smh-play-ts');
        existingVideo.src = videoUrl;
        tryPlayVideo(existingVideo, true);
      } else {
        tryPlayVideo(existingVideo, false);
      }
      ensureVideoWatchers();
    } else {
      if (existingVideo) releaseVideo(existingVideo);
      clearVideoWatchers();
    }
    syncScrims(bg, !!isLoading);
  }

  function parseRgba(colorStr) {
    if (!colorStr || colorStr === 'transparent' || colorStr === 'rgba(0, 0, 0, 0)') {
      return null;
    }
    var m = colorStr.match(/rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)(?:\s*,\s*([\d.]+))?\s*\)/);
    if (!m) return null;
    return {
      r: parseInt(m[1], 10),
      g: parseInt(m[2], 10),
      b: parseInt(m[3], 10),
      a: m[4] === undefined ? 1 : parseFloat(m[4])
    };
  }

  function isSteamDarkSlate(rgba, minAlpha) {
    if (!rgba || rgba.a < (minAlpha === undefined ? 0.78 : minAlpha)) return false;
    if (rgba.r <= 68 && rgba.g <= 80 && rgba.b <= 104) {
      var maxC = Math.max(rgba.r, rgba.g, rgba.b);
      var minC = Math.min(rgba.r, rgba.g, rgba.b);
      if (maxC - minC <= 36) return true;
    }
    return false;
  }

  function isSteamDarkGradient(bgImg) {
    if (!bgImg || bgImg === 'none') return false;
    if (bgImg.indexOf('url(') !== -1) return false;
    if (bgImg.indexOf('gradient(') === -1) return false;
    var matches = bgImg.match(/rgba?\(\s*\d+\s*,\s*\d+\s*,\s*\d+(?:\s*,\s*[\d.]+)?\s*\)/g);
    if (!matches || matches.length === 0) return false;
    for (var i = 0; i < matches.length; i++) {
      var c = parseRgba(matches[i]);
      if (!c || c.r > 86 || c.g > 98 || c.b > 122) return false;
    }
    return true;
  }

  function isFloatingPopover(el, cs, rect, vw, vh) {
    if (!el || rect.width >= vw * 0.88 && rect.height >= vh * 0.85) return false;
    // 1) Filter/search popover overflowing out of the left GameList sidebar into the main pane.
    var sb = el.parentElement && el.parentElement.closest ? el.parentElement.closest('[data-smh-surface="sidebar"]') : null;
    if (sb && sb !== el) {
      var sbRect = sb.getBoundingClientRect();
      if (rect.left >= 180 || rect.right > sbRect.right + 40) {
        return true;
      }
    }
    // 2) Generic floating dialog/menu/filter panel (self or positioned ancestor within 3 levels).
    var cur = el;
    for (var depth = 0; depth <= 3 && cur && cur !== document.body && cur !== document.documentElement; depth++) {
      var curCs = depth === 0 ? cs : window.getComputedStyle(cur);
      if (curCs && (curCs.position === 'absolute' || curCs.position === 'fixed')) {
        var curRect = depth === 0 ? rect : cur.getBoundingClientRect();
        if (curRect.width < vw * 0.88 || curRect.height < vh * 0.85) {
          var role = String(cur.getAttribute('role') || '').toLowerCase();
          var roleHit = role === 'dialog' || role === 'menu' || role === 'listbox' || role === 'combobox';
          var cls = (cur.className || '').toString();
          var clsHit = /Popup|Popover|Modal|ContextMenu|DropDown|Dropdown|Filter|AdvancedSearch/i.test(cls);
          var hasShadow = curCs.boxShadow && curCs.boxShadow !== 'none';
          var z = parseInt(curCs.zIndex, 10);
          var zHit = !isNaN(z) && z >= 2 && curRect.width < vw * 0.72 && curRect.height < vh * 0.82;
          if (roleHit || clsHit || hasShadow || zHit) {
            return true;
          }
        }
      }
      cur = cur.parentElement;
    }
    return false;
  }

  function isModalOrInteractive(el) {
    if (!el || el.nodeType !== 1) return false;
    var tag = el.tagName;
    if (tag === 'BUTTON' || tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA' || tag === 'A') {
      return true;
    }
    var role = String(el.getAttribute('role') || '').toLowerCase();
    if (role === 'button' || role === 'option' || role === 'menuitem' || role === 'menuitemcheckbox' ||
        role === 'menuitemradio' || role === 'radio' || role === 'checkbox' || role === 'switch' ||
        role === 'tab' || role === 'combobox' || role === 'listbox' || role === 'slider') {
      return true;
    }
    var cl = el.classList;
    if (cl && (cl.contains('Focusable') || cl.contains('DialogButton') || cl.contains('DialogDropDown') ||
        cl.contains('DialogToggleField') || cl.contains('contextMenuItem') || cl.contains('-L1rZRFyJLA-'))) {
      return true;
    }
    if (el.closest && el.closest('dialog, .FullModalOverlay, .InstallRequestDialog, .JZOtoRuE4jA-, .ElrCIVFSG1A-, .DialogMenuPosition, .ContextMenuPopupBody')) {
      return true;
    }
    return false;
  }

  function scanSurfaces() {
    if (!document.documentElement.classList.contains('smh-enabled')) return;

    var vw = window.innerWidth || 0;
    var vh = window.innerHeight || 0;
    var cfg = window.__steamMhConfig || {};

    var isSmallPanel = document.documentElement.classList.contains('smh-friends') ||
                       document.documentElement.classList.contains('smh-chat');
    if (vw < (isSmallPanel ? 180 : 300) || vh < (isSmallPanel ? 180 : 220)) return;

    var isLoading = detectLoadingState();
    document.documentElement.classList.toggle('smh-loading-active', isLoading);
    ensureBgLayer(isLoading);
    syncLoadingAnimation(isLoading);

    if (document.documentElement.classList.contains('smh-login')) {
      var loginForm = document.querySelector('form');
      if (loginForm) {
        loginForm.setAttribute('data-smh-surface', 'login-panel');
      }
    }

    var checkKey = String(cfg.rev || 1) + '@' + vw + 'x' + vh;
    var isLoginWin = document.documentElement.classList.contains('smh-login');

    // 1) Block-container surface scan (separate from inline text so populated GameLists never truncate the right pane).
    var surfaceNodes = document.querySelectorAll('div, main, section, aside, header, nav');
    var maxSurfaceScan = Math.min(surfaceNodes.length, 4000);

    for (var i = 0; i < maxSurfaceScan; i++) {
      var el = surfaceNodes[i];
      if (!el || el.id === 'smh-bg-layer' || el.id === 'smh-scrim-layer') continue;
      if (el.closest && el.closest('#smh-bg-layer')) continue;

      var rect = el.getBoundingClientRect();
      if (rect.width < 120 || rect.height < 36) continue;
      if (isModalOrInteractive(el)) {
        el.removeAttribute('data-smh-surface');
        el.removeAttribute('data-smh-popover-z');
        el.removeAttribute('data-smh-pos-rel');
        continue;
      }
      if (!isLoginWin && el.getAttribute('data-smh-checked') === checkKey) continue;

      var cs = window.getComputedStyle(el);
      if (!cs) continue;

      // Never tag Steam's transparent window drag overlays or nested friend groups
      var clsStr = (el.className || '').toString();
      if (clsStr.indexOf('title-area') !== -1 || clsStr.indexOf('chatTitleBar') !== -1 ||
          clsStr.indexOf('friendGroup') !== -1) {
        el.removeAttribute('data-smh-surface');
        continue;
      }

      // Hash-agnostically strip Steam's tilted login/account-chooser game-cover collage & pseudo-elements.
      var isLoginGridBg = !!(cs.backgroundImage && cs.backgroundImage.indexOf('client_login_bg') !== -1);
      if (rect.width >= vw * 0.45 && rect.height >= 150) {
        var befCs = window.getComputedStyle(el, '::before');
        var aftCs = window.getComputedStyle(el, '::after');
        if ((befCs && befCs.backgroundImage && befCs.backgroundImage.indexOf('client_login_bg') !== -1) ||
            (aftCs && aftCs.backgroundImage && aftCs.backgroundImage.indexOf('client_login_bg') !== -1)) {
          el.setAttribute('data-smh-clear-pseudo', '1');
        }
      }
      if (isLoginGridBg) {
        el.setAttribute('data-smh-was-dark', '1');
        el.setAttribute('data-smh-checked', checkKey);
        el.setAttribute('data-smh-surface', 'clear');
        continue;
      }

      if ((cs.position === 'absolute' || cs.position === 'fixed') && (el.textContent || '').trim() === '') {
        continue;
      }

      // Never strip real artwork/hero image banners
      if (cs.backgroundImage && cs.backgroundImage.indexOf('url(') !== -1) {
        continue;
      }

      var wasDark = el.getAttribute('data-smh-was-dark') === '1';
      var isLargeRightPane = rect.left >= 180 && rect.width >= vw * 0.45 && rect.height >= 120;
      var rgba = parseRgba(cs.backgroundColor);
      var darkBg = wasDark || isSteamDarkSlate(rgba, isLargeRightPane ? 0.45 : 0.78) || isSteamDarkGradient(cs.backgroundImage);
      if (!darkBg) continue;

      el.setAttribute('data-smh-was-dark', '1');
      el.setAttribute('data-smh-checked', checkKey);

      var parent = el.parentElement;
      // 0) Keep floating popovers (e.g. Library Filter panel) opaque and above maincontent.
      if (parent && parent.closest('[data-smh-surface="popover"]')) {
        el.removeAttribute('data-smh-surface');
        el.removeAttribute('data-smh-popover-z');
        continue;
      }
      if (isFloatingPopover(el, cs, rect, vw, vh)) {
        el.setAttribute('data-smh-surface', 'popover');
        var curZ = parseInt(cs.zIndex, 10);
        if ((cs.position === 'absolute' || cs.position === 'fixed') && (isNaN(curZ) || curZ < 40)) {
          el.setAttribute('data-smh-popover-z', '1');
        } else {
          el.removeAttribute('data-smh-popover-z');
        }
        continue;
      }
      // 1) Full-window root wrapper -> clear so wallpaper shows through
      if (rect.left <= 24 && rect.width >= vw * 0.78 && rect.height >= vh * 0.74) {
        el.setAttribute('data-smh-surface', 'clear');
      }
      // 2) Left GameList sidebar -> independent GameList blur & opacity (no nested double-stacking)
      else if (rect.left <= 24 && rect.width >= 180 && rect.width <= 460 && rect.height >= vh * 0.50) {
        if (parent && parent.closest('[data-smh-surface="sidebar"]')) {
          el.setAttribute('data-smh-surface', 'clear');
          el.removeAttribute('data-smh-pos-rel');
        } else {
          el.setAttribute('data-smh-surface', 'sidebar');
          if (cs.position === 'static') el.setAttribute('data-smh-pos-rel', '1');
        }
      }
      // 3) Right MainContent library / game details region -> single outer surface controls blur & darkness
      else if (rect.left >= 180 && rect.width >= vw * 0.45 && rect.height >= vh * 0.45) {
        el.setAttribute('data-smh-surface',
          (parent && parent.closest('[data-smh-surface="maincontent"]')) ? 'clear' : 'maincontent');
      }
      // 4) Large dark section/shelf inside right pane (e.g. What's New) -> clear so outer maincontent controls it uniformly
      else if (isLargeRightPane && parent && parent.closest('[data-smh-surface="maincontent"]')) {
        el.setAttribute('data-smh-surface', 'clear');
      }
      // 5) Topbar / bottombar / cards
      else if (rect.width >= 180 && rect.height >= 36) {
        if (rect.width >= vw * 0.45 && parent && parent.closest('[data-smh-surface="glass"]')) {
          el.removeAttribute('data-smh-surface');
          continue;
        }
        el.setAttribute('data-smh-surface', 'glass');
      } else {
        el.removeAttribute('data-smh-surface');
      }
    }

    // 2) Accent-color tint scan for Steam active-tab blue (#1a9fff)
    var accentNodes = document.querySelectorAll('div, span, a');
    var maxAccentScan = Math.min(accentNodes.length, 1600);

    for (var ai = 0; ai < maxAccentScan; ai++) {
      var ael = accentNodes[ai];
      if (!ael || ael.id === 'smh-bg-layer') continue;

      var arect = ael.getBoundingClientRect();
      if (arect.width < 12 || arect.height < 2) continue;

      var acs = window.getComputedStyle(ael);
      if (!acs) continue;

      var textColor = parseRgba(acs.color);
      if (textColor && textColor.r <= 45 && textColor.g >= 135 && textColor.g <= 185 && textColor.b >= 230) {
        ael.setAttribute('data-smh-accent-text', '1');
      }
      var argba = parseRgba(acs.backgroundColor);
      if (argba && argba.r <= 45 && argba.g >= 135 && argba.g <= 185 && argba.b >= 230 && arect.height <= 6) {
        ael.setAttribute('data-smh-accent-bg', '1');
      }
    }

    // Optional: hide "What's New" / "最新动态" shelf
    if (cfg.hideWhatsNew) {
      var headings = document.querySelectorAll('div, span, h2, h3');
      for (var j = 0; j < Math.min(headings.length, 600); j++) {
        var h = headings[j];
        if (!h.firstChild || h.childElementCount > 2) continue;
        var txt = (h.textContent || '').trim();
        if (txt === "What's New" || txt === "最新动态" || txt === "新近动态") {
          var parent = h.parentElement;
          for (var depth = 0; depth < 4 && parent; depth++) {
            var pr = parent.getBoundingClientRect();
            if (pr.height >= 140 && pr.height <= 420 && pr.width >= vw * 0.45) {
              parent.setAttribute('data-smh-whatsnew', '1');
              break;
            }
            parent = parent.parentElement;
          }
        }
      }
    }
  }

  window.__steamMhCleanup = function (next) {
    window.clearTimeout(timer);
    window.clearTimeout(firstScan);
    window.clearTimeout(secondScan);
    if (window.__steamMhObserver) {
      try { window.__steamMhObserver.disconnect(); } catch (e) {}
      window.__steamMhObserver = null;
    }
    if (window.__steamMhResizeHandler) {
      try { window.removeEventListener('resize', window.__steamMhResizeHandler); } catch (e) {}
      window.__steamMhResizeHandler = null;
    }
    window.clearTimeout(resizeTimer);
    const previous = window.__steamMhConfig;
    if (!next || next.effectsHtml !== previous?.effectsHtml) {
      document.getElementById('smh-effects')?.remove();
    }
    var isLoadingNow = !!document.documentElement?.classList.contains('smh-loading-active');
    var nextActiveVideo = (isLoadingNow && next?.loadingVideoUrl) ? next.loadingVideoUrl : (next?.videoUrl || '');
    var prevActiveVideo = (isLoadingNow && previous?.loadingVideoUrl) ? previous.loadingVideoUrl : (previous?.videoUrl || '');
    if (!next || nextActiveVideo !== prevActiveVideo) {
      var video = document.getElementById('smh-bg-video');
      if (video) releaseVideo(video);
      clearVideoWatchers();
      var bg = document.getElementById('smh-bg-layer');
      if (bg) bg.remove();
    } else {
      document.getElementById('smh-scrim-layer')?.remove();
    }
    if (!next) {
      clearVideoWatchers();
      document.getElementById('smh-scrim-layer')?.remove();
      document.documentElement?.classList.remove('smh-loading-active');
      removeCustomLoaders();
    } else if (JSON.stringify(next.loadingAnim || null) !== JSON.stringify(previous?.loadingAnim || null)) {
      removeCustomLoaders();
    }
    var tagged = document.querySelectorAll('[data-smh-surface],[data-smh-whatsnew],[data-smh-checked],[data-smh-was-dark],[data-smh-clear-pseudo],[data-smh-pos-rel],[data-smh-popover-z],[data-smh-loader-compact],[data-smh-loader-hidden],[data-smh-accent-text],[data-smh-accent-bg]');
    for (var i = 0; i < tagged.length; i++) {
      tagged[i].removeAttribute('data-smh-surface');
      tagged[i].removeAttribute('data-smh-whatsnew');
      tagged[i].removeAttribute('data-smh-checked');
      tagged[i].removeAttribute('data-smh-was-dark');
      tagged[i].removeAttribute('data-smh-clear-pseudo');
      tagged[i].removeAttribute('data-smh-pos-rel');
      tagged[i].removeAttribute('data-smh-popover-z');
      tagged[i].removeAttribute('data-smh-loader-compact');
      tagged[i].removeAttribute('data-smh-loader-hidden');
      tagged[i].removeAttribute('data-smh-accent-text');
      tagged[i].removeAttribute('data-smh-accent-bg');
    }
  };

  syncEffects();
  if (window.__steamMhConfig?.overridesOnly) {
    // Keep Steam's own surfaces intact. Only the author's CSS and optional visual layer apply.
    document.getElementById('smh-bg-layer')?.remove();
    mhLog('INFO', 'runtime', 'overridesOnly mode active rev=' + (window.__steamMhConfig.rev || ''));
    return;
  }
  scanSurfaces();
  var firstScan = window.setTimeout(scanSurfaces, 400);
  var secondScan = window.setTimeout(scanSurfaces, 1200);

  var resizeTimer = null;
  window.__steamMhResizeHandler = function () {
    if (resizeTimer) return;
    resizeTimer = window.setTimeout(function () {
      resizeTimer = null;
      scanSurfaces();
    }, 240);
  };
  window.addEventListener('resize', window.__steamMhResizeHandler);

  if (!window.__steamMhPageHideBound) {
    window.__steamMhPageHideBound = true;
    window.addEventListener('pagehide', function () {
      if (typeof window.__steamMhCleanup === 'function') window.__steamMhCleanup(null);
    });
  }

  var syncingLoading = false;
  function fastSyncLoading() {
    if (syncingLoading) return;
    var root = document.documentElement;
    if (!root || !root.classList.contains('smh-enabled')) return;
    var cfg = window.__steamMhConfig || {};
    if (cfg.overridesOnly) return;
    var vw = window.innerWidth || 0;
    var vh = window.innerHeight || 0;
    var isSmallPanel = root.classList.contains('smh-friends') || root.classList.contains('smh-chat');
    if (vw < (isSmallPanel ? 180 : 300) || vh < (isSmallPanel ? 180 : 220)) return;
    var anim = cfg.loadingAnim;
    var hasCustomAnim = !!(anim && anim.type && anim.type !== 'default' && (anim.type !== 'custom' || anim.url));
    var watchLoading = root.classList.contains('smh-login') || root.classList.contains('smh-loading-active');
    if (!hasCustomAnim && !watchLoading) return;

    syncingLoading = true;
    try {
      var wasLoading = root.classList.contains('smh-loading-active');
      var isLoading = detectLoadingState();
      root.classList.toggle('smh-loading-active', isLoading);
      if (isLoading !== wasLoading || !document.getElementById('smh-bg-layer')) {
        ensureBgLayer(isLoading);
      }
      syncLoadingAnimation(isLoading);
    } finally {
      syncingLoading = false;
    }
  }

  function isInternalSmhNode(node) {
    if (!node || node.nodeType !== 1) return false;
    var el = node;
    if (el.id === 'smh-bg-layer' || el.id === 'smh-scrim-layer' || el.id === 'smh-effects' ||
        el.id === 'steam-mh-switcher' || el.id === 'steam-mh-tweaker' || el.id === 'steam-mh-log-viewer') {
      return true;
    }
    if (el.classList && el.classList.contains('smh-loader-custom')) return true;
    return !!(el.closest && el.closest('#smh-bg-layer, #steam-mh-switcher, #steam-mh-tweaker, #steam-mh-log-viewer, .smh-loader-custom'));
  }

  if (!window.__steamMhObserver) {
    var timer = null;
    window.__steamMhObserver = new window.MutationObserver(function (mutations) {
      var relevant = false;
      for (var mi = 0; mi < mutations.length; mi++) {
        var m = mutations[mi];
        if (isInternalSmhNode(m.target)) continue;
        if (m.addedNodes && m.addedNodes.length > 0) {
          var anyExternal = false;
          for (var ai = 0; ai < m.addedNodes.length; ai++) {
            if (!isInternalSmhNode(m.addedNodes[ai])) { anyExternal = true; break; }
          }
          if (!anyExternal && (!m.removedNodes || m.removedNodes.length === 0)) continue;
        }
        relevant = true;
        break;
      }
      if (!relevant) return;

      fastSyncLoading();
      if (timer) return;
      timer = window.setTimeout(function () {
        timer = null;
        scanSurfaces();
      }, 240);
    });
    window.__steamMhObserver.observe(document.body, {
      childList: true,
      subtree: true
    });
  }
});
