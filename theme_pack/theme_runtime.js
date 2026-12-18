// SteamBackdrop Resilient DOM Adapter (Zone Mode)
(function () {
  if (!document.body) return;

  function ensureBgLayer() {
    var bg = document.getElementById('smh-bg-layer');
    if (!bg) {
      bg = document.createElement('div');
      bg.id = 'smh-bg-layer';
      bg.setAttribute('aria-hidden', 'true');
      document.body.insertBefore(bg, document.body.firstChild);
    }

    var cfg = window.__steamMhConfig || {};
    var videoUrl = cfg.videoUrl || '';
    var existingVideo = document.getElementById('smh-bg-video');

    if (videoUrl) {
      if (!existingVideo) {
        existingVideo = document.createElement('video');
        existingVideo.id = 'smh-bg-video';
        existingVideo.autoplay = true;
        existingVideo.loop = true;
        existingVideo.muted = true;
        existingVideo.playsInline = true;
        existingVideo.setAttribute('muted', '');
        existingVideo.setAttribute('playsinline', '');
        bg.appendChild(existingVideo);
      }
      if (existingVideo.getAttribute('data-smh-src') !== videoUrl) {
        existingVideo.setAttribute('data-smh-src', videoUrl);
        existingVideo.src = videoUrl;
        try { existingVideo.load(); } catch (e) {}
      }
      if (!document.hidden && existingVideo.paused) {
        try { existingVideo.play().catch(function(){}); } catch (e) {}
      }
      if (!window.__steamMhVisBound) {
        window.__steamMhVisBound = true;
        document.addEventListener('visibilitychange', function () {
          var v = document.getElementById('smh-bg-video');
          if (!v) return;
          if (document.hidden) {
            try { v.pause(); } catch (e) {}
          } else {
            try { v.play().catch(function(){}); } catch (e) {}
          }
        });
      }
    } else if (existingVideo) {
      try { existingVideo.pause(); existingVideo.removeAttribute('src'); existingVideo.load(); } catch (e) {}
      existingVideo.remove();
    }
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

  function isSteamDarkSlate(rgba) {
    if (!rgba || rgba.a < 0.78) return false;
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

  function scanSurfaces() {
    if (!document.documentElement.classList.contains('smh-enabled')) return;

    var vw = window.innerWidth || 0;
    var vh = window.innerHeight || 0;
    var cfg = window.__steamMhConfig || {};

    if (vw < 300 || vh < 220) return;

    ensureBgLayer();

    var nodes = document.querySelectorAll('div, main, section, aside, header, nav, span, a');
    var maxScan = Math.min(nodes.length, 1200);

    for (var i = 0; i < maxScan; i++) {
      var el = nodes[i];
      if (!el || el.id === 'smh-bg-layer') continue;

      var rect = el.getBoundingClientRect();
      if (rect.width < 12 || rect.height < 2) continue;

      var cs = window.getComputedStyle(el);
      if (!cs) continue;

      // Tint Steam active-tab blue (#1a9fff) to custom accent color
      var textColor = parseRgba(cs.color);
      if (textColor && textColor.r <= 45 && textColor.g >= 135 && textColor.g <= 185 && textColor.b >= 230) {
        el.setAttribute('data-smh-accent-text', '1');
      }
      var rgba = parseRgba(cs.backgroundColor);
      if (rgba && rgba.r <= 45 && rgba.g >= 135 && rgba.g <= 185 && rgba.b >= 230 && rect.height <= 6) {
        el.setAttribute('data-smh-accent-bg', '1');
      }

      if (rect.width < 120 || rect.height < 36) continue;
      if (el.getAttribute('data-smh-checked') === String(cfg.rev || 1)) continue;

      // Never tag Steam's transparent window drag overlays or nested friend groups
      var clsStr = (el.className || '').toString();
      if (clsStr.indexOf('title-area') !== -1 || clsStr.indexOf('chatTitleBar') !== -1 ||
          clsStr.indexOf('friendGroup') !== -1) {
        el.removeAttribute('data-smh-surface');
        continue;
      }
      if ((cs.position === 'absolute' || cs.position === 'fixed') && (el.textContent || '').trim() === '') {
        continue;
      }

      // Never strip real artwork/hero image banners
      if (cs.backgroundImage && cs.backgroundImage.indexOf('url(') !== -1) {
        continue;
      }

      var darkBg = isSteamDarkSlate(rgba) || isSteamDarkGradient(cs.backgroundImage);
      if (!darkBg) continue;

      el.setAttribute('data-smh-checked', String(cfg.rev || 1));

      // 1) Full-window root wrapper -> clear so wallpaper shows through
      if (rect.width >= vw * 0.78 && rect.height >= vh * 0.74) {
        el.setAttribute('data-smh-surface', 'clear');
      }
      // 2) Left GameList sidebar -> independent GameList blur & opacity
      else if (rect.left <= 24 && rect.width >= 180 && rect.width <= 460 && rect.height >= vh * 0.50) {
        el.setAttribute('data-smh-surface', 'sidebar');
      }
      // 3) Right MainContent library / game details region -> independent MainContent blur & darkness
      else if (rect.left >= 180 && rect.width >= vw * 0.45 && rect.height >= vh * 0.45) {
        el.setAttribute('data-smh-surface', 'maincontent');
      }
      // 4) Topbar / bottombar / cards
      else if (rect.width >= 180 && rect.height >= 36) {
        el.setAttribute('data-smh-surface', 'glass');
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

  window.__steamMhCleanup = function () {
    if (window.__steamMhObserver) {
      try { window.__steamMhObserver.disconnect(); } catch (e) {}
      window.__steamMhObserver = null;
    }
    var bg = document.getElementById('smh-bg-layer');
    if (bg) bg.remove();
    var tagged = document.querySelectorAll('[data-smh-surface],[data-smh-whatsnew],[data-smh-checked],[data-smh-accent-text],[data-smh-accent-bg]');
    for (var i = 0; i < tagged.length; i++) {
      tagged[i].removeAttribute('data-smh-surface');
      tagged[i].removeAttribute('data-smh-whatsnew');
      tagged[i].removeAttribute('data-smh-checked');
      tagged[i].removeAttribute('data-smh-accent-text');
      tagged[i].removeAttribute('data-smh-accent-bg');
    }
  };

  scanSurfaces();
  setTimeout(scanSurfaces, 400);
  setTimeout(scanSurfaces, 1200);

  if (!window.__steamMhObserver) {
    var timer = null;
    window.__steamMhObserver = new MutationObserver(function () {
      if (timer) return;
      timer = setTimeout(function () {
        timer = null;
        scanSurfaces();
      }, 240);
    });
    window.__steamMhObserver.observe(document.body, {
      childList: true,
      subtree: true
    });
  }
})();
