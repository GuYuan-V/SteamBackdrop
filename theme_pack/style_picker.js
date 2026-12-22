// Bundled before static_bootstrap.js. Nothing is installed until the user picks a style.
(function __steamMhInitPicker() {
  const sessions = new Set();
  const properties = [
    'color', 'background-color', 'opacity', 'font-family', 'font-size', 'font-weight',
    'line-height', 'border', 'border-radius', 'box-shadow', 'backdrop-filter',
    'display', 'width', 'height', 'padding', 'margin', 'gap'
  ];
  let seq = 0;
  window.__steamMhPickerState = { active: false, id: 0 };

  function mhLog(level, scope, msg) {
    try { (window.__steamMhLog || window.opener?.__steamMhLog)?.(level, scope, msg); } catch (_) {}
  }

  function selectorFor(target) {
    const doc = target.ownerDocument;
    const path = [];
    // Prefer a reusable class. Only add structure when the same class repeats.
    for (let node = target; node; node = node.parentElement) {
      const classes = Array.from(node.classList).filter(c => !/^smh-|\d{7,}/i.test(c));
      const part = classes.length ? classes.map(c => '.' + CSS.escape(c)).join('') : CSS.escape(node.localName);
      path.unshift(part);
      const selector = path.join(' > ');
      if (doc.querySelectorAll(selector).length === 1) return selector;
      if (!node.parentElement) break;
      const siblings = Array.from(node.parentElement.children);
      if (siblings.some(other => other !== node && other.matches(part))) {
        const sameType = siblings.filter(other => other.localName === node.localName);
        const tag = CSS.escape(node.localName);
        path[0] = (classes.length ? tag + part : tag) + ':nth-of-type(' + (sameType.indexOf(node) + 1) + ')';
      }
    }
    return path.join(' > ');
  }

  function declarations(style, names) {
    const lines = [];
    for (const name of names) {
      // Exclude generated content, arbitrary custom values and resource paths.
      if (name.startsWith('--') || /^(content|quotes|src|counter-increment|counter-reset)$/.test(name)) continue;
      const value = style.getPropertyValue(name);
      if (!value || /(?:url|image-set|attr|src)\s*\(/i.test(value)) continue;
      lines.push(name + ': ' + value + (style.getPropertyPriority(name) ? ' !important' : '') + ';');
    }
    return lines;
  }

  function matchingRules(w, target) {
    const results = [];
    const visited = new Set();
    function inspectRules(rules, source) {
      for (const rule of rules) {
        try {
          if (rule.media?.mediaText && !w.matchMedia(rule.media.mediaText).matches) continue;
          if (rule.type === CSSRule.SUPPORTS_RULE && !CSS.supports(rule.conditionText)) continue;
          if (rule.type === CSSRule.IMPORT_RULE) {
            inspectSheet(rule.styleSheet);
          } else if (rule.type === CSSRule.STYLE_RULE) {
            const selector = rule.selectorText;
            // Do not inspect arbitrary attributes or user-specific identifiers.
            if (/\[(?!class\b)|\d{7,}/i.test(selector) || !target.matches(selector)) continue;
            const lines = declarations(rule.style, Array.from(rule.style));
            if (lines.length) results.push('/* ' + source + ' */\n' + selector + ' {\n  ' + lines.join('\n  ') + '\n}');
          } else if (rule.cssRules) {
            inspectRules(rule.cssRules, source);
          }
        } catch (_) { /* Unsupported selector or inaccessible nested stylesheet. */ }
      }
    }
    function inspectSheet(sheet) {
      if (!sheet || visited.has(sheet) || sheet.disabled) return;
      visited.add(sheet);
      if (sheet.ownerNode?.matches('#steam-mh-vars, #steam-mh-theme, #steam-mh-custom')) return;
      if (sheet.media?.mediaText && !w.matchMedia(sheet.media.mediaText).matches) return;
      try {
        const rules = sheet.cssRules;
        const file = sheet.href && new URL(sheet.href).pathname.split('/').pop();
        const source = file && /^[\w.~_-]+\.css$/i.test(file) ? file : '内嵌样式 ' + visited.size;
        inspectRules(rules, source);
      } catch (_) { /* Only use stylesheets the document can already read. */ }
    }
    for (const sheet of w.document.styleSheets) inspectSheet(sheet);
    for (const sheet of w.document.adoptedStyleSheets || []) inspectSheet(sheet);
    return results.join('\n\n');
  }

  function stop(except) {
    const hadActive = sessions.size > 0;
    for (const dispose of sessions) {
      if (dispose !== except) dispose();
    }
    if (!except) {
      window.__steamMhPickerState = { active: false, id: seq };
      if (hadActive) mhLog('INFO', 'picker', 'stopped');
    }
  }

  function install(w, windows) {
    if (!w || w.closed || w.origin !== window.origin) return;
    const doc = w.document;
    if (!doc.body) return;
    const host = doc.createElement('steam-mh-picker');
    host.id = 'steam-mh-picker';
    host.style.cssText = 'position:fixed!important;inset:0!important;z-index:2147483647!important;pointer-events:none!important';
    const root = host.attachShadow({ mode: 'open' });
    // Static markup only. All dynamic values go into read-only text fields.
    root.innerHTML = `
      <style>
        :host { font:13px/1.5 "Microsoft YaHei UI",sans-serif; color:#e8edf3; color-scheme:dark }
        * { box-sizing:border-box }
        [hidden] { display:none!important }
        #highlight { position:absolute; outline:2px solid #5df3d6; outline-offset:-2px; background:#3bdfc027 }
        #hint,#panel { position:absolute; background:#1d2631; border:1px solid #4b6073; border-radius:5px;
          pointer-events:auto; -webkit-app-region:no-drag; box-shadow:0 6px 28px #0008 }
        #hint { top:38px; left:50%; transform:translateX(-50%); padding:5px 7px 5px 12px;
          width:max-content; max-width:97vw; display:flex; align-items:center; gap:12px; pointer-events:none }
        #cancel { pointer-events:auto }
        #panel { top:40px; right:10px; width:min(404px,calc(100vw - 20px)); max-height:calc(100vh - 50px);
          overflow:auto; padding:13px }
        header { display:flex; align-items:center; gap:6px }
        strong { font-size:15px; margin-right:auto }
        label { display:flex; justify-content:space-between; align-items:center; margin:10px 0 4px; color:#b9c8d9 }
        button { border:none; border-radius:3px; padding:4px 9px; color:#edf3f8; background:#34485b;
          cursor:pointer; font:inherit; white-space:nowrap }
        button:hover { background:#40647a }
        button:disabled { opacity:.42; cursor:default }
        textarea { display:block; width:100%; background:#10171f; color:#e6f5ff; resize:vertical;
          font:13px/1.5 Consolas,monospace; border:1px solid #334355; padding:6px 8px; border-radius:3px;
          cursor:text; user-select:text; -webkit-user-select:text }
        #selector { color:#83e5d2 }
        #status { display:block; font-size:12px; margin-top:9px; color:#adbdcb }
      </style>
      <div id="highlight" hidden></div>
      <div id="hint">单击界面元素选取样式（下拉/悬停可按 F2 直接捕获）<button id="cancel">取消 Esc</button></div>
      <section id="panel" hidden aria-label="样式详情">
        <header><strong>选取样式</strong><button id="parent">父级</button><button id="child">子级</button>
          <button id="again">重选</button><button id="close" title="Esc">关闭</button></header>
        <label for="selector">元素选择器<button id="copy-selector">复制选择器</button></label>
        <textarea id="selector" rows="2" readonly spellcheck="false"></textarea>
        <label for="computed">当前样式<button id="copy-computed">复制为 CSS</button></label>
        <textarea id="computed" rows="4" readonly spellcheck="false"></textarea>
        <label for="rules">匹配的原版规则<button id="copy-rules">复制规则</button></label>
        <textarea id="rules" rows="7" readonly spellcheck="false" placeholder="没有可读取的匹配规则"></textarea>
        <span id="status" role="status"></span>
      </section>`;
    const get = id => root.getElementById(id);
    const panel = get('panel');
    const highlight = get('highlight');
    const controller = new w.AbortController();
    const options = { capture: true, signal: controller.signal };
    const chain = [];
    let index = 0;
    let lastHover = null;
    function dispose() {
      sessions.delete(dispose);
      controller.abort();
      host.remove();
    }

    function mark(target) {
      const r = target.getBoundingClientRect();
      Object.assign(highlight.style, {
        left: r.left + 'px', top: r.top + 'px', width: r.width + 'px', height: r.height + 'px'
      });
      highlight.hidden = false;
    }
    function show() {
      const el = chain[index];
      mark(el);
      get('parent').disabled = index === chain.length - 1;
      get('child').disabled = index === 0;
      const isStore = doc.documentElement.classList.contains('smh-store');
      const rawSel = selectorFor(el);
      const finalSel = isStore && !rawSel.startsWith('html.smh-enabled')
        ? (/^html(?=[.#:\s>\[,]|$)/i.test(rawSel)
            ? rawSel.replace(/^html/i, 'html.smh-enabled.smh-store')
            : 'html.smh-enabled.smh-store ' + rawSel)
        : rawSel;
      get('selector').value = finalSel;
      // Keep the selector in the text area too, so Ctrl+C still copies a complete rule.
      const values = declarations(w.getComputedStyle(el), properties);
      get('computed').value = finalSel + ' {\n  ' + values.join('\n  ') + '\n}';
      get('rules').value = matchingRules(w, el);
      get('copy-rules').disabled = !get('rules').value;
      get('status').textContent = isStore
        ? '商店/社区部分跨域样式表受浏览器保护无法读取，直接点「复制为 CSS」或「复制选择器」即可在效果编辑器中修改。'
        : '原版规则仅列出可读取的直接匹配项，省略资源地址和内容。';
    }

    function selectTarget(target, clientX, via = 'click') {
      stop(dispose);
      window.__steamMhPickerState = { active: false, id: seq };
      for (let el = target; el; el = el.parentElement) chain.push(el);
      get('hint').hidden = true;
      if (clientX > w.innerWidth / 2) panel.style.left = '10px';
      panel.hidden = false;
      show();
      mhLog('INFO', 'picker', `captured via=${via} selector=${get('selector').value}`);
    }

    function onPointer(event) {
      if (!panel.hidden || event.target?.closest?.('steam-mh-picker,steam-mh-switcher')) return;
      const target = event.target;
      if (!target?.classList || target.ownerDocument !== doc) return;
      if (event.type === 'pointermove') {
        lastHover = target;
        mark(target);
        return;
      }
      if (event.button !== 0) return;
      event.preventDefault();
      event.stopImmediatePropagation();
      if (event.type !== 'click') return;
      selectTarget(target, event.clientX);
    }

    for (const id of ['selector', 'computed', 'rules']) {
      get('copy-' + id).onclick = async event => {
        if (!event.isTrusted) return;
        const field = get(id);
        const text = field.value;
        try {
          await w.navigator.clipboard.writeText(text);
          get('status').textContent = id === 'selector'
            ? '已复制选择器，可在「查看原版样式」中搜索。'
            : '已复制。回到效果编辑器点「粘贴选取样式…」即可逐项修改。';
        } catch (_) {
          field.focus();
          field.select();
          get('status').textContent = '无法自动复制，已选中文本，请按 Ctrl+C。';
          mhLog('WARN', 'picker', `clipboard write failed for field=${id}, fell back to manual select`);
        }
      };
    }
    get('parent').onclick = () => { index++; show(); };
    get('child').onclick = () => { index--; show(); };
    get('again').onclick = () => start(windows);
    get('close').onclick = get('cancel').onclick = () => stop();
    w.addEventListener('keydown', event => {
      if (event.key === 'F2' && panel.hidden && lastHover && lastHover.isConnected) {
        event.preventDefault();
        event.stopImmediatePropagation();
        selectTarget(lastHover, lastHover.getBoundingClientRect().left, 'F2');
        return;
      }
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopImmediatePropagation();
      stop();
    }, options);
    w.addEventListener('pagehide', dispose, options);
    for (const type of ['pointermove', 'pointerdown', 'pointerup', 'mousedown', 'mouseup', 'click'])
      w.addEventListener(type, onPointer, options);
    sessions.add(dispose);
    doc.body.appendChild(host);
  }

  function start(windows, opts) {
    stop();
    if (!opts?.storePage) {
      window.__steamMhPickerState = { active: true, id: ++seq };
    }
    mhLog('INFO', 'picker', `started windows=${windows.length} storePage=${!!opts?.storePage} id=${seq}`);
    for (const w of windows) {
      try { install(w, windows); } catch (_) { /* Closed or cross-origin popup. */ }
    }
  }
  function isWaiting() {
    return Array.from(document.querySelectorAll('steam-mh-picker')).some(h => h.shadowRoot?.getElementById('panel')?.hidden);
  }
  window.__steamMhPicker = { start, stop, isWaiting };
  window.__steamMhPickerCode = '(' + __steamMhInitPicker.toString() + ')();';
})();
