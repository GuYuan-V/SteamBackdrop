// npm install --prefix build/switcher --no-save playwright@1.66.1
// node tests/switcher.cjs   (requires Edge, or set BROWSER_CHANNEL=chrome)
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const path = require('node:path');
const { chromium, expect } = require(require.resolve('playwright/test', {
  paths: [__dirname, path.resolve(__dirname, '../build/switcher')]
}));

const origin = 'https://steamloopback.host';
const asset = file => readFileSync(path.join(__dirname, '../theme_pack', file), 'utf8');
const video = origin + '/steam_mh_bg/main.webm';
const pack = (name, color, themeFriends) => ({
  name, themeFriends, hideWhatsNew: false, transparentSidebar: true, bgPosition: 'center',
  varsCss: ':root { --test-pack: ' + color + '; --smh-bg-friends: linear-gradient(red, blue) }',
  themeCss: asset('theme.css'), customCss: '',
  videos: { main: themeFriends ? video : '', friends: '', chat: '', login: '', settings: '', overlay: '' }
});
const catalog = (liveUpdates = false) => ({
  rev: 'offline-1', defaultPack: '海风', enabled: true, liveUpdates,
  packs: [pack('海风', 'blue', true), pack('霞光 & 云', 'pink', false)]
});

async function popup(shared, name, title) {
  const opened = shared.waitForEvent('popup');
  await shared.evaluate(name => { window.open('about:blank?createflags=1&pid=123', name); }, name);
  const page = await opened;
  await page.evaluate(title => {
    document.title = title;
    const item = { m_popup: window, m_strName: window.name, m_strTitle: title };
    opener.g_PopupManager.m_mapPopups.set(window.name, item);
    opener.g_PopupManager.callback?.(item);
  }, title);
  return page;
}

async function selectPack(main, name) {
  const switcher = main.locator('#steam-mh-switcher');
  await switcher.locator('button#toggle').click();
  const sel = switcher.locator('select#pack-select');
  await sel.selectOption(name);
  await expect(sel).toHaveValue(name);
}

async function expectOriginal(page) {
  await expect(page.locator('html')).not.toHaveClass(/smh-enabled/);
  await expect(page.locator('#smh-bg-layer, #smh-effects, #steam-mh-theme, #steam-mh-vars, #steam-mh-custom, #steam-mh-tweaks')).toHaveCount(0);
}

async function fixture(t, bundle) {
  const browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || 'msedge' });
  t.after(() => browser.close());
  const context = await browser.newContext({ offline: true, serviceWorkers: 'block' });
  const errors = [];
  const reads = { bundle: 0, revision: 0 };
  context.on('page', page => page.on('pageerror', e => errors.push(e.message)));
  await context.route('**/*', route => {
    const url = new URL(route.request().url());
    if (url.origin !== origin) return route.abort();
    switch (url.pathname) {
      case '/': return route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>SharedJSContext</title>' });
      case '/steam_mh_static/bundle.json':
        reads.bundle++;
        return route.fulfill({ json: bundle });
      case '/steam_mh_static/revision.json':
        reads.revision++;
        return route.fulfill({ json: { rev: bundle.rev } });
      case '/steam_mh_static/theme_runtime.js':
        return route.fulfill({ contentType: 'text/javascript', body: asset('theme_runtime.js') });
      case '/steam_mh_static/styles/override-0123456789abcdef.css':
        return route.fulfill({ contentType: 'text/css', body: 'body { color: rgb(147, 23, 76) !important }' });
      default: return route.abort(); // Test media selection, not decoding.
    }
  });

  async function start() {
    // Reopen every window while retaining only this isolated profile's storage.
    await Promise.all(context.pages().map(page => page.close()));
    const shared = await context.newPage();
    await shared.goto(origin);
    await shared.evaluate(() => {
      window.g_PopupManager = {
        m_mapPopups: new Map(), AddPopupCreatedCallback(fn) { this.callback = fn; }
      };
    });
    const main = await popup(shared, 'SP Desktop_uid123', 'Steam');
    await shared.addScriptTag({ content: asset('style_picker.js') + '\n;\n' + asset('static_bootstrap.js') });
    await expect(main.locator('#steam-mh-switcher #toggle')).toBeVisible();
    return { shared, main };
  }

  return { start, errors, reads };
}

test('Steam 内切换、同步、新窗口、恢复和重启记忆', async t => {
  const bundle = catalog();
  const { start, errors, reads } = await fixture(t, bundle);
  const { shared, main } = await start();
  await expect(main.locator('#smh-bg-video')).toHaveAttribute('src', video);
  const friends = await popup(shared, 'friendslist_uid123', '好友列表');
  const chat = await popup(shared, 'chat_uid123', '聊天');
  const login = await popup(shared, 'SP DesktopLoginWindow_uid123', 'Steam 登录');
  const overlay = await popup(shared, 'desktopoverlay_uid123', 'SP Overlay');
  await expect(friends.locator('#smh-bg-layer')).toHaveCSS('background-image', /linear-gradient/);
  await expect(friends.locator('#smh-bg-video, #steam-mh-switcher')).toHaveCount(0);
  await expect(chat.locator('html')).toHaveClass(/smh-chat/);
  await expect(login.locator('html')).toHaveClass(/smh-login/);
  await expect(overlay.locator('html')).toHaveClass(/smh-overlay/);

  await selectPack(main, '霞光 & 云');
  await expect(main.locator('html')).toHaveCSS('--test-pack', 'pink');
  await expect(main.locator('#smh-bg-video')).toHaveCount(0);
  await expectOriginal(friends);
  await expectOriginal(chat);
  await expect(overlay.locator('html')).toHaveCSS('--test-pack', 'pink');
  const settings = await popup(shared, 'settings_uid123', '设置');
  await expect(settings.locator('html')).toHaveCSS('--test-pack', 'pink');
  await expect(settings.locator('#steam-mh-switcher')).toHaveCount(0);

  const next = await start();
  await expect(next.main.locator('html')).toHaveCSS('--test-pack', 'pink');
  await selectPack(next.main, '');
  await expectOriginal(next.main);
  const original = await start();
  await expectOriginal(original.main);
  await selectPack(original.main, '海风');
  await expect(original.main.locator('#smh-bg-video')).toHaveAttribute('src', video);

  bundle.rev = 'offline-2';
  bundle.defaultPack = '霞光 & 云';
  const updated = await start();
  await expect(updated.main.locator('html')).toHaveCSS('--test-pack', 'pink');
  expect(reads.revision).toBe(0);
  expect(errors).toEqual([]);
});

test('同默认包重导入/同步保留 Steam 内选择且紧凑下拉菜单不越界', async t => {
  const bundle = catalog();
  bundle.packs.push(
    pack('星河漫游（超长名称用于校验省略号截断效果）', 'teal', true),
    pack('晨雾', 'silver', true),
    pack('樱落', 'rose', true),
    pack('极夜', 'navy', true),
    pack('琥珀', 'orange', true),
    pack('翡翠', 'emerald', true)
  );
  const { start, errors } = await fixture(t, bundle);
  const { main } = await start();
  await main.setViewportSize({ width: 1200, height: 760 });
  const switcher = main.locator('#steam-mh-switcher');
  await switcher.locator('#toggle').click();
  const box = await switcher.locator('#packs').boundingBox();
  expect(box.height).toBeLessThanOrEqual(42);
  expect(box.y + box.height).toBeLessThanOrEqual(70);
  expect(box.width).toBeLessThanOrEqual(450);
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(1200);
  const sel = switcher.locator('select#pack-select');
  await expect(sel.locator('option')).toHaveCount(9);
  await expect(switcher.locator('#quick-tweak')).toBeVisible();
  await expect(switcher.locator('#show-logs')).toBeVisible();
  await expect(switcher.locator('#uninstall-pack')).toBeVisible();
  await sel.selectOption('霞光 & 云');

  bundle.rev = 'offline-3';
  const next = await start();
  await expect(next.main.locator('html')).toHaveCSS('--test-pack', 'pink');

  await selectPack(next.main, '');
  bundle.rev = 'offline-4';
  const stillOriginal = await start();
  await expectOriginal(stillOriginal.main);
  expect(errors).toEqual([]);
});

test('快速导入新增包和同名更新，窗口同步且相同视频不重新加载', async t => {
  const bundle = catalog(true);
  const { start, errors, reads } = await fixture(t, bundle);
  const { shared, main } = await start();
  const friends = await popup(shared, 'friendslist_uid123', '好友列表');
  const movie = main.locator('#smh-bg-video');
  await expect(friends.locator('html')).toHaveCSS('--test-pack', 'blue');
  await expect.poll(() => reads.revision).toBeGreaterThan(0);
  expect(reads.bundle).toBe(1);

  const effectsHtml = `<!doctype html><body><output></output><script>
    const result = document.querySelector('output');
    try { void parent.document; result.textContent = 'host accessible'; }
    catch (error) { result.textContent = error.name; }
  </script></body>`;
  bundle.packs.push({ ...pack('新壁纸', 'green', true), effectsHtml });
  bundle.defaultPack = '新壁纸';
  bundle.rev = 'live-2';
  await expect(main.locator('html')).toHaveCSS('--test-pack', 'green');
  await expect(friends.locator('html')).toHaveCSS('--test-pack', 'green');
  await expect(main.locator('#steam-mh-switcher select#pack-select')).toHaveValue('新壁纸');
  const effect = main.locator('iframe#smh-effects');
  await expect(effect).toHaveAttribute('sandbox', 'allow-scripts');
  await expect(effect).toHaveCSS('pointer-events', 'none');
  await expect(effect).toHaveCSS('color-scheme', 'normal');
  const output = main.frameLocator('#smh-effects').locator('output');
  await expect(output).toHaveText('SecurityError');
  await output.evaluate(el => { el.dataset.running = 'yes'; });
  await expect(friends.locator('#smh-effects')).toHaveCount(1);
  await expect(movie).toHaveAttribute('src', video);
  // Replacing the element, rewriting src, or invoking load() invalidates this marker.
  await movie.evaluate(el => {
    el.dataset.continuous = 'yes';
    const invalidate = () => { delete el.dataset.continuous; };
    new MutationObserver(invalidate).observe(el, { attributeFilter: ['src'] });
    const original = el.load;
    el.load = () => { invalidate(); original.call(el); };
  });

  bundle.packs[2] = { ...pack('新壁纸', 'gold', true), effectsHtml };
  bundle.rev = 'live-3';
  await expect(main.locator('html')).toHaveCSS('--test-pack', 'gold');
  await expect(friends.locator('html')).toHaveCSS('--test-pack', 'gold');
  await expect(movie).toHaveAttribute('data-continuous', 'yes');
  await expect(output).toHaveAttribute('data-running', 'yes');
  expect(reads.bundle).toBe(3);
  await selectPack(main, '霞光 & 云');
  await expect(effect).toHaveCount(0);
  await expectOriginal(friends);
  await selectPack(main, '新壁纸');
  await expect(output).toHaveText('SecurityError');
  await selectPack(main, '');
  await expectOriginal(main);
  await expectOriginal(friends);
  await selectPack(main, '新壁纸');
  await expect(friends.locator('html')).toHaveCSS('--test-pack', 'gold');
  expect(errors).toEqual([]);
});

test('仅覆盖样式时读取独立 CSS，不创建背景，切换与恢复后无残留', async t => {
  const bundle = catalog();
  bundle.packs.unshift({
    ...pack('仅样式', 'green', true), overridesOnly: true, themeCss: '', varsCss: '',
    styleFile: 'styles/override-0123456789abcdef.css'
  });
  bundle.defaultPack = '仅样式';
  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();
  const color = 'rgb(147, 23, 76)';
  const friends = await popup(shared, 'friendslist_uid123', '好友列表');
  for (const page of [main, friends]) {
    await expect(page.locator('body')).toHaveCSS('color', color);
    await expect(page.locator('#smh-bg-layer')).toHaveCount(0);
  }
  await selectPack(main, '海风');
  await expect(main.locator('#smh-bg-video')).toHaveAttribute('src', video);
  await expect(main.locator('body')).not.toHaveCSS('color', color);
  await selectPack(main, '仅样式');
  await expect(main.locator('body')).toHaveCSS('color', color);
  await expect(main.locator('#smh-bg-layer')).toHaveCount(0);
  await selectPack(main, '');
  for (const page of [main, friends]) {
    await expectOriginal(page);
    await expect(page.locator('body')).not.toHaveCSS('color', color);
  }
  expect(errors).toEqual([]);
});

test('样式选取匹配宿主规则、隔离私人内容，并在原版下可用', async t => {
  const bundle = catalog();
  bundle.packs[0].customCss = '.PlayButton { color: rgb(19, 92, 155) !important }';
  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();
  const friends = await popup(shared, 'friendslist_uid123', '好友列表');
  for (const page of [shared, main, friends]) {
    await page.evaluate(() => {
      // Keep even explicit copy tests entirely inside the temporary browser context.
      window.copies = [];
      Object.defineProperty(navigator, 'clipboard', {
        value: { writeText: async text => { window.copies.push(text); } }
      });
      document.execCommand = command => { window.copies.push(command); return true; };
      window.clicks = 0;
      const style = document.createElement('style');
      style.textContent = `
        .GameList { position: fixed !important; top: 185px; left: 128px }
        .GameList > .PlayButton {
          width: 175px; height: 48px; color: rgb(125, 66, 95);
          content: "PRIVATE_MESSAGE"; --user-info: "PRIVATE_NAME"; background-image: url("/PRIVATE_MEDIA.png");
        }
        .PlayButton[title="PRIVATE_TITLE"] { border-radius: 5px }
        @media (max-width: 1px) { .PlayButton { width: 999px } }
        .GameList > .OtherButton { background-color: red }
      `;
      document.head.appendChild(style);
      const card = document.createElement('section');
      card.className = 'GameList';
      card.innerHTML = '<button class="PlayButton" aria-label="PRIVATE_LABEL" title="PRIVATE_TITLE">PRIVATE_TEXT</button>' +
        '<button class="PlayButton">Second</button>';
      card.firstChild.onclick = () => window.clicks++;
      document.body.appendChild(card);
    });
  }
  const menu = main.locator('#steam-mh-switcher');
  const hosts = page => page.locator('#steam-mh-picker');
  async function inspect(page, color) {
    const picker = hosts(page);
    const target = page.locator('.PlayButton').first();
    const prior = await target.evaluate(el => el.outerHTML);
    await menu.locator('#toggle').click();
    await menu.locator('#pick-style').click();
    await expect(picker.locator('#panel')).toBeHidden();
    await target.hover();
    const highlight = picker.locator('#highlight');
    await expect(highlight).toBeVisible();
    const area = await target.boundingBox();
    const box = await highlight.boundingBox();
    for (const key of ['x', 'y', 'width', 'height']) expect(Math.abs(area[key] - box[key])).toBeLessThan(5);
    await target.click();
    await expect(picker.locator('#panel')).toBeVisible();
    expect(await page.evaluate(() => window.clicks)).toBe(0);
    const selector = picker.locator('#selector');
    const selected = await selector.inputValue();
    await expect(page.locator('css=' + selected)).toHaveCount(1);
    expect(await target.evaluate((el, css) => el.matches(css), selected)).toBe(true);
    expect(await picker.locator('#computed').inputValue()).toContain(color);
    const rules = await picker.locator('#rules').inputValue();
    expect(rules).toContain('.GameList > .PlayButton');
    expect(rules).toContain('rgb(125, 66, 95)');
    expect(rules).not.toContain('.OtherButton');
    expect(rules).not.toContain('999px');
    expect(rules).not.toContain('rgb(19, 92, 155)');
    await picker.locator('#parent').click();
    expect(await page.locator('.GameList').evaluate((el, css) => el.matches(css), await selector.inputValue())).toBe(true);
    await picker.locator('#child').click();
    await expect(selector).toHaveValue(selected);
    expect(await picker.evaluate(host => host.shadowRoot.textContent +
      Array.from(host.shadowRoot.querySelectorAll('textarea'), el => el.value).join(' '))).not.toContain('PRIVATE_');
    expect(await target.evaluate(el => el.outerHTML)).toBe(prior);
    expect(await page.evaluate(() => window.copies)).toEqual([]);
    return selected;
  }

  const selected = await inspect(main, 'rgb(19, 92, 155)');
  await hosts(main).locator('#copy-selector').click();
  expect(await main.evaluate(() => window.copies)).toEqual([selected]);
  await hosts(main).locator('#copy-computed').click();
  const css = await hosts(main).locator('#computed').inputValue();
  expect(css.startsWith(selected + ' {')).toBe(true);
  expect(css.endsWith('}')).toBe(true);
  expect(await main.evaluate(() => window.copies)).toEqual([selected, css]);
  await main.keyboard.press('Escape');
  for (const page of [main, friends]) await expect(hosts(page)).toHaveCount(0);
  await main.locator('.PlayButton').first().click();
  expect(await main.evaluate(() => window.clicks)).toBe(1);
  await selectPack(main, '');
  await expectOriginal(main);
  await inspect(friends, 'rgb(125, 66, 95)');
  await friends.evaluate(() => { navigator.clipboard.writeText = async () => { throw Error('Clipboard disabled'); }; });
  await hosts(friends).locator('#copy-computed').click();
  await expect(hosts(friends).locator('#status')).toContainText('Ctrl+C');
  const manual = await hosts(friends).locator('#computed').evaluate(el => el.value.slice(el.selectionStart, el.selectionEnd));
  expect(manual.startsWith(await hosts(friends).locator('#selector').inputValue() + ' {')).toBe(true);
  expect(manual.endsWith('}')).toBe(true);
  await hosts(friends).locator('#close').click();
  for (const page of [main, friends]) await expect(hosts(page)).toHaveCount(0);
  expect(await shared.evaluate(() => window.copies)).toEqual([]);
  expect(errors).toEqual([]);
});

test('Steam 内日志面板展示、切换记录、复制与清空', async t => {
  const bundle = catalog();
  const { start, errors } = await fixture(t, bundle);
  const { main } = await start();
  await main.evaluate(() => {
    window.logCopies = [];
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText: async text => { window.logCopies.push(text); } }
    });
  });

  const switcher = main.locator('#steam-mh-switcher');
  await switcher.locator('#toggle').click();
  await switcher.locator('#show-logs').click();

  const viewer = main.locator('#steam-mh-log-viewer');
  await expect(viewer).toBeVisible();
  await expect(viewer.locator('#log-meta')).toContainText('海风');
  const initialLogs = await viewer.locator('#log-text').inputValue();
  expect(initialLogs).toMatch(/\[\d{2}:\d{2}:\d{2}\.\d{3}\] \[INFO\]/);
  expect(initialLogs).toContain('selected="海风"');

  await selectPack(main, '霞光 & 云');
  await viewer.locator('#refresh-logs').click();
  await expect(viewer.locator('#log-meta')).toContainText('霞光 & 云');
  expect(await viewer.locator('#log-text').inputValue()).toContain('selected="霞光 & 云"');

  await viewer.locator('#copy-logs').click();
  await expect(viewer.locator('#log-status')).toContainText('已复制');
  const copied = await main.evaluate(() => window.logCopies);
  expect(copied.length).toBe(1);
  expect(copied[0]).toContain('霞光 & 云');

  await viewer.locator('#clear-logs').click();
  await expect(viewer.locator('#log-text')).toHaveValue('（暂无日志记录）');

  await main.keyboard.press('Escape');
  await expect(viewer).toHaveCount(0);
  expect(errors).toEqual([]);
});

test('Store 覆盖层保持 fixed 定位、窄好友窗生效且 style_picker 处理 html 根节点', async t => {
  const bundle = catalog();
  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();
  const friends = await popup(shared, 'friendslist_uid123', '好友列表');

  // Verify fixed modal directly under body keeps position:fixed and high z-index (not clobbered by #smh-bg-layer CSS).
  await main.evaluate(() => {
    const modal = document.createElement('div');
    modal.id = 'test-fixed-modal';
    modal.style.position = 'fixed';
    modal.style.zIndex = '1000';
    modal.style.inset = '0';
    document.body.appendChild(modal);
  });
  const modalStyle = await main.evaluate(() => {
    const cs = getComputedStyle(document.getElementById('test-fixed-modal'));
    return { position: cs.position, zIndex: cs.zIndex };
  });
  expect(modalStyle.position).toBe('fixed');
  expect(modalStyle.zIndex).toBe('1000');

  // Verify narrow friends window (260x400) still gets #smh-bg-layer and runtime tagging.
  await friends.setViewportSize({ width: 260, height: 400 });
  await friends.evaluate(() => window.dispatchEvent(new Event('resize')));
  await friends.waitForTimeout(350);
  await expect(friends.locator('#smh-bg-layer')).toHaveCount(1);

  // Exercise real style_picker.js on a store-classed document walking up to <html>.
  await main.evaluate(() => {
    document.getElementById('test-fixed-modal')?.remove();
    document.documentElement.classList.add('smh-store');
    const hero = document.createElement('div');
    hero.className = 'StoreHero';
    hero.style.cssText = 'position:fixed;top:160px;left:120px;width:160px;height:60px;';
    hero.textContent = 'Hero';
    document.body.appendChild(hero);
  });
  const menu = main.locator('#steam-mh-switcher');
  await menu.locator('#toggle').click();
  await menu.locator('#pick-style').click();
  const picker = main.locator('#steam-mh-picker');
  await expect(picker.locator('#panel')).toBeHidden();
  await main.locator('.StoreHero').click();
  await expect(picker.locator('#panel')).toBeVisible();
  // Click #parent until it is disabled (reached <html> root).
  while (await picker.locator('#parent').isEnabled()) {
    await picker.locator('#parent').click();
  }
  const htmlSel = await picker.locator('#selector').inputValue();
  expect(htmlSel.startsWith('html.smh-enabled.smh-store')).toBe(true);
  expect(htmlSel.includes('smh-store html')).toBe(false);
  await main.keyboard.press('Escape');
  await expect(picker).toHaveCount(0);
  await main.evaluate(() => {
    document.querySelector('.StoreHero')?.remove();
    document.documentElement.classList.remove('smh-store');
  });
  expect(errors).toEqual([]);
});

test('模式徽标实时刷新、固定/自动向上隐藏记忆、卸载触发与商店视频载荷', async t => {
  const bundle = catalog();
  bundle.packs[0].themeStore = true;
  bundle.packs[0].bgPosition = 'left center';
  bundle.packs[0].videos = {
    main: origin + '/steam_mh_static/media/live-demo.mp4',
    store: origin + '/steam_mh_static/media/live-store.mp4',
    friends: '', chat: '', login: '', settings: '', overlay: ''
  };
  bundle.packs[1].themeStore = true;
  bundle.packs[1].overridesOnly = true;
  bundle.packs[1].videos = {
    main: origin + '/steam_mh_static/media/live-demo.mp4',
    store: origin + '/steam_mh_static/media/live-store.mp4',
    friends: '', chat: '', login: '', settings: '', overlay: ''
  };

  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();

  // Verify Store payload carries videoUrl & bgPosition for video pack.
  const storePayload = await shared.evaluate(() => window.__steamMhStorePayload);
  expect(storePayload.enabled).toBe(true);
  expect(storePayload.videoUrl).toBe(origin + '/steam_mh_static/media/live-store.mp4');
  expect(storePayload.bgPosition).toBe('left center');

  // Verify mode badge starts as 零 DLL, then updates live when DLL status arrives.
  const switcher = main.locator('#steam-mh-switcher');
  const badge = switcher.locator('#mode-badge');
  await expect(badge).toHaveText('零 DLL');
  await expect(badge).toHaveAttribute('data-mode', 'static');
  await main.evaluate(() => {
    window.__steamMhDllStatus = '方案 A (version.dll, CDP 127.0.0.1:8080)';
  });
  await shared.evaluate(() => {
    window.__steamMhDllStatus = '方案 A (version.dll, CDP 127.0.0.1:8080)';
    window.__steamMhRefreshMode?.();
  });
  await expect(badge).toHaveText('DLL');
  await expect(badge).toHaveAttribute('data-mode', 'dll');

  // Verify pin/auto-hide toggle defaults pinned, hides upward on unpin + mouse leave, reveals on hover-zone.
  const pin = switcher.locator('#pin-switcher');
  const bar = switcher.locator('#bar');
  const hoverZone = switcher.locator('#hover-zone');
  await expect(switcher).toHaveAttribute('data-pinned', 'true');
  await expect(switcher).toHaveAttribute('data-revealed', 'true');
  await expect(pin).toHaveAttribute('aria-pressed', 'true');

  await pin.click();
  await expect(switcher).toHaveAttribute('data-pinned', 'false');
  await expect(pin).toHaveAttribute('aria-pressed', 'false');
  await main.mouse.move(600, 320);
  await expect(switcher).toHaveAttribute('data-revealed', 'false');
  await expect.poll(async () => {
    const hiddenBox = await bar.boundingBox();
    return hiddenBox ? hiddenBox.y + hiddenBox.height : 999;
  }).toBeLessThanOrEqual(4);

  const zoneBox = await hoverZone.boundingBox();
  await main.mouse.move(zoneBox.x + zoneBox.width / 2, zoneBox.y + 4);
  await expect(switcher).toHaveAttribute('data-revealed', 'true');

  // Verify unpinned state persists across restart.
  const restarted = await start();
  const s2 = restarted.main.locator('#steam-mh-switcher');
  await expect(s2).toHaveAttribute('data-pinned', 'false');
  await expect(s2).toHaveAttribute('data-revealed', 'false');
  const z2 = await s2.locator('#hover-zone').boundingBox();
  await restarted.main.mouse.move(z2.x + z2.width / 2, z2.y + 4);
  await expect(s2).toHaveAttribute('data-revealed', 'true');

  // Verify uninstall button sets __steamMhUninstallReq and invokes protocol hook in 方案 B.
  await restarted.shared.evaluate(() => {
    window.__testUninstallHookCalls = [];
    window.__steamMhUninstallHook = (uri, req) => window.__testUninstallHookCalls.push({ uri, req });
  });
  await s2.locator('#toggle').click();
  await s2.locator('#uninstall-pack').click();
  const uninstallInfo = await restarted.shared.evaluate(() => ({
    req: window.__steamMhUninstallReq,
    hooks: window.__testUninstallHookCalls
  }));
  expect(uninstallInfo.req.pack).toBe('海风');
  expect(uninstallInfo.hooks.length).toBe(1);
  expect(uninstallInfo.hooks[0].uri).toContain('steambackdrop://uninstall?pack=');
  expect(decodeURIComponent(uninstallInfo.hooks[0].uri)).toContain('海风');

  // Verify overridesOnly pack clears videoUrl in Store payload.
  await selectPack(restarted.main, '霞光 & 云');
  const overridePayload = await restarted.shared.evaluate(() => window.__steamMhStorePayload);
  expect(overridePayload.videoUrl).toBe('');
  expect(errors).toEqual([]);
});

test('登录页独立显示切换器并可在登录前切换美化包、同步主窗口与固定状态', async t => {
  const bundle = catalog();
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  t.after(() => browser.close());
  const context = await browser.newContext();
  const errors = [];
  context.on('page', page => page.on('pageerror', e => errors.push(e.message)));
  await context.route('**/*', route => {
    const url = new URL(route.request().url());
    if (url.origin !== origin) return route.abort();
    switch (url.pathname) {
      case '/': return route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>SharedJSContext</title>' });
      case '/steam_mh_static/bundle.json': return route.fulfill({ json: bundle });
      case '/steam_mh_static/revision.json': return route.fulfill({ json: { rev: bundle.rev } });
      case '/steam_mh_static/theme_runtime.js': return route.fulfill({ contentType: 'text/javascript', body: asset('theme_runtime.js') });
      default: return route.abort();
    }
  });

  const shared = await context.newPage();
  await shared.goto(origin);
  await shared.evaluate(() => {
    window.g_PopupManager = {
      m_mapPopups: new Map(), AddPopupCreatedCallback(fn) { this.callback = fn; }
    };
  });

  // Open ONLY a Login window before any Main window exists.
  const login = await popup(shared, 'SP DesktopLoginWindow_uid123', 'Steam 登录');
  await shared.addScriptTag({ content: asset('style_picker.js') + '\n;\n' + asset('static_bootstrap.js') });
  const loginSwitcher = login.locator('#steam-mh-switcher');
  await expect(loginSwitcher.locator('#toggle')).toBeVisible();
  await expect(login.locator('html')).toHaveClass(/smh-login/);
  await expect(login.locator('html')).toHaveCSS('--test-pack', 'blue');

  // Switch packs directly from the Login window.
  await selectPack(login, '霞光 & 云');
  await expect(login.locator('html')).toHaveCSS('--test-pack', 'pink');

  await selectPack(login, '');
  await expect(login.locator('html')).not.toHaveClass(/smh-enabled/);

  await selectPack(login, '霞光 & 云');
  await expect(login.locator('html')).toHaveCSS('--test-pack', 'pink');

  // Unpin on Login window, then open Main window and verify pack & pin state propagate.
  await loginSwitcher.locator('#pin-switcher').click();
  await expect(loginSwitcher).toHaveAttribute('data-pinned', 'false');

  const main = await popup(shared, 'SP Desktop_uid123', 'Steam');
  await expect(main.locator('#steam-mh-switcher')).toBeVisible();
  await expect(main.locator('html')).toHaveCSS('--test-pack', 'pink');
  await expect(main.locator('#steam-mh-switcher')).toHaveAttribute('data-pinned', 'false');

  // Friends and Settings windows must still have zero switchers.
  // Under '霞光 & 云' (themeFriends: false), '好友与聊天' is excluded because it classifies as smh-friends (not smh-chat).
  const friends = await popup(shared, 'friendslist_uid123', '好友与聊天');
  const settings = await popup(shared, 'settings_uid123', '设置');
  await expect(friends.locator('html')).not.toHaveClass(/smh-enabled|smh-chat|smh-friends/);
  await expect(friends.locator('#steam-mh-switcher')).toHaveCount(0);
  await expect(settings.locator('#steam-mh-switcher')).toHaveCount(0);

  // Switch back to '海风' (themeFriends: true) and verify '好友与聊天' gets smh-friends (NOT smh-chat).
  await main.locator('#steam-mh-switcher #hover-zone').hover();
  await selectPack(main, '海风');
  await expect(friends.locator('html')).toHaveClass(/smh-friends/);
  await expect(friends.locator('html')).not.toHaveClass(/smh-chat/);

  // Standalone chat window titled only with friend's nickname containing .chatWindow gets smh-chat,
  // and sent message cards / timestamps / date dividers respond to --smh-chat-msg-* variables.
  const chatWin = await popup(shared, 'chat_uid456', '牢叁');
  await chatWin.evaluate(() => {
    const el = document.createElement('div');
    el.className = 'chatWindow';
    el.innerHTML = '<div class="msg timeDivision">2026年12月22日</div><div class="ChatMessageBlock"><span class="speakerTimeStamp">11:09</span><div class="msgText">hello</div></div>';
    document.body.appendChild(el);
    document.documentElement.style.setProperty('--smh-chat-msg-alpha', '0.62');
    document.documentElement.style.setProperty('--smh-chat-msg-backdrop', 'blur(12px) saturate(120%)');
  });
  await expect(chatWin.locator('html')).toHaveClass(/smh-chat/);
  await expect(chatWin.locator('#steam-mh-switcher')).toHaveCount(0);
  const chatStyles = await chatWin.evaluate(() => {
    const block = getComputedStyle(document.querySelector('.ChatMessageBlock'));
    const ts = getComputedStyle(document.querySelector('.speakerTimeStamp'));
    const div = getComputedStyle(document.querySelector('.msg.timeDivision'));
    return {
      blockBg: block.backgroundColor,
      blockBf: block.backdropFilter,
      tsColor: ts.color,
      divColor: div.color,
      divBg: div.backgroundColor
    };
  });
  expect(chatStyles.blockBg).toBe('rgba(8, 13, 20, 0.62)');
  expect(chatStyles.blockBf).toBe('blur(12px) saturate(1.2)');
  expect(chatStyles.tsColor).not.toBe('rgb(85, 85, 85)');
  expect(chatStyles.divColor).not.toBe('rgb(79, 82, 87)');
  expect(chatStyles.divBg).toBe('rgba(8, 13, 20, 0.62)');

  // Also verify Traditional Chinese "登入" login title AND "谁要玩游戏?" account chooser collage stripping.
  const loginTc = await popup(shared, 'SP DesktopAuth_uid999', 'Steam 登入');
  await expect(loginTc.locator('html')).toHaveClass(/smh-login/);
  await expect(loginTc.locator('#steam-mh-switcher')).toBeVisible();

  const chooser = await popup(shared, 'SP DesktopChooser_uid777', '谁要玩游戏?');
  await expect(chooser.locator('html')).toHaveClass(/smh-login/);
  await chooser.evaluate(() => {
    const st = document.createElement('style');
    st.textContent = '#test-pseudo-host::before { content:""; position:absolute; inset:0; background-image:url("https://steamloopback.host/images/client_login_bg_grid.jpg"); }';
    document.head.appendChild(st);
    const grid = document.createElement('div');
    grid.id = 'test-login-grid';
    grid.style.cssText = 'position:absolute;inset:0;width:800px;height:500px;background-image:url("https://steamloopback.host/images/client_login_bg_grid.jpg");';
    document.body.appendChild(grid);
    const pseudo = document.createElement('div');
    pseudo.id = 'test-pseudo-host';
    pseudo.style.cssText = 'position:relative;width:700px;height:300px;';
    pseudo.textContent = 'Header';
    document.body.appendChild(pseudo);
  });
  await expect(chooser.locator('#test-login-grid')).toHaveAttribute('data-smh-surface', 'clear');
  await expect(chooser.locator('#test-pseudo-host')).toHaveAttribute('data-smh-clear-pseudo', '1');
  const chooserBg = await chooser.evaluate(() => ({
    gridBg: getComputedStyle(document.getElementById('test-login-grid')).backgroundImage,
    pseudoBg: getComputedStyle(document.getElementById('test-pseudo-host'), '::before').backgroundImage
  }));
  expect(chooserBg.gridBg).toBe('none');
  expect(chooserBg.pseudoBg).toBe('none');

  await chooser.locator('#steam-mh-switcher #hover-zone').hover();
  await selectPack(chooser, '');
  await expect(chooser.locator('#test-login-grid')).not.toHaveAttribute('data-smh-surface');
  await expect(chooser.locator('#test-pseudo-host')).not.toHaveAttribute('data-smh-clear-pseudo');
  expect(errors).toEqual([]);
});

test('窗口自适应遮罩层支持视频与多锚点，登录加载页自动切换背景与自定义动画并可完整还原', async t => {
  const bundle = catalog();
  bundle.packs[0].videos.main = origin + '/steam_mh_static/media/main.mp4';
  bundle.packs[0].videos.loading = origin + '/steam_mh_static/media/loading.mp4';
  bundle.packs[0].scrims = {
    main: [
      { name: '左栏暗底', shape: 'rect', anchor: 'left', x: 0, y: 0, w: 0.25, h: 1, refW: 1200, refH: 720, colorHex: '#080d14', opacity: 60, cornerRadiusPx: 12, featherPx: 20, backdropBlurPx: 4 },
      { name: '比例块', shape: 'ellipse', anchor: 'percent', x: 0.5, y: 0.2, w: 0.3, h: 0.4, refW: 1200, refH: 720, colorHex: '#000000', opacity: 45, cornerRadiusPx: 0, featherPx: 10, backdropBlurPx: 0 }
    ],
    loading: [
      { name: '加载居中遮罩', shape: 'rect', anchor: 'center', x: 0.25, y: 0.25, w: 0.5, h: 0.5, refW: 700, refH: 440, colorHex: '#05090e', opacity: 55, cornerRadiusPx: 20, featherPx: 24, backdropBlurPx: 0 }
    ]
  };
  bundle.packs[0].loadingAnim = {
    type: 'ring', url: '', isVideo: false, sizePx: 88, speedMs: 900, color: '#5de2d8', global: false
  };
  bundle.packs[1].loadingAnim = {
    type: 'custom', url: origin + '/steam_mh_static/media/custom-loader.gif', isVideo: false, sizePx: 96, speedMs: 1200, color: '#ff75a0', global: true
  };

  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();

  // Main window renders responsive scrims over video background.
  await expect(main.locator('#smh-bg-video')).toHaveCount(1);
  await expect(main.locator('#smh-scrim-layer > div')).toHaveCount(2);
  const leftScrimStyle = await main.locator('#smh-scrim-layer > div').nth(0).getAttribute('style');
  expect(leftScrimStyle).toMatch(/width:\s*300px/);
  expect(leftScrimStyle).toMatch(/left:\s*0px/);
  const pctScrimStyle = await main.locator('#smh-scrim-layer > div').nth(1).getAttribute('style');
  expect(pctScrimStyle).toMatch(/left:\s*50(?:\.000)?%/);
  expect(pctScrimStyle).toMatch(/border-radius:\s*50%/);

  // Login window with form visible must NOT activate loading mode.
  const login = await popup(shared, 'SP DesktopLoginWindow_uid222', 'Steam 登录');
  await login.evaluate(() => {
    const f = document.createElement('form');
    f.innerHTML = '<input type="text" value="user">';
    f.style.cssText = 'width:260px;height:120px;display:block';
    document.body.appendChild(f);
    const th = document.createElement('div');
    th.className = 'SteamLogoThrobber';
    th.style.cssText = 'width:64px;height:64px;display:block';
    th.innerHTML = '<div class="orig-react-child">orig</div>';
    document.body.appendChild(th);
  });
  await expect(login.locator('html')).not.toHaveClass(/smh-loading-active/);

  // Removing <form> simulates Steam transitioning into the login loading screen.
  await login.evaluate(() => document.querySelector('form')?.remove());
  await expect(login.locator('html')).toHaveClass(/smh-loading-active/);
  await expect(login.locator('#smh-bg-video')).toHaveAttribute('data-smh-src', /loading\.mp4/);
  await expect(login.locator('#smh-scrim-layer > div')).toHaveCount(1);
  const centerScrimStyle = await login.locator('#smh-scrim-layer > div').first().getAttribute('style');
  expect(centerScrimStyle).toMatch(/left:\s*50%/);
  expect(centerScrimStyle).toMatch(/width:\s*350px/);

  // Custom ring loader mounts without deleting React's original child node.
  await expect(login.locator('html')).toHaveAttribute('data-smh-loader-mode', 'custom');
  await expect(login.locator('.SteamLogoThrobber > .orig-react-child')).toHaveCount(1);
  await expect(login.locator('.SteamLogoThrobber > .orig-react-child')).toHaveCSS('visibility', 'hidden');
  await expect(login.locator('.SteamLogoThrobber > .smh-loader-custom[data-smh-loader-type="ring"]')).toHaveCount(1);

  // Switch to pack 2 with custom image loader.
  await selectPack(login, '霞光 & 云');
  await expect(login.locator('.SteamLogoThrobber > .smh-loader-custom img')).toHaveAttribute('src', /custom-loader\.gif/);

  // Restore stock cleans up scrim layer, loading state, and custom loader while preserving React child.
  await selectPack(login, '');
  await expect(login.locator('#smh-scrim-layer')).toHaveCount(0);
  await expect(login.locator('.smh-loader-custom')).toHaveCount(0);
  await expect(login.locator('html')).not.toHaveClass(/smh-loading-active/);
  await expect(login.locator('html')).not.toHaveAttribute('data-smh-loader-mode');
  await expect(login.locator('.SteamLogoThrobber > .orig-react-child')).toHaveCount(1);

  // Also verify Steam's real <div class="largeThrobber"><svg class="SVGIcon_Throbber"> markup works without .SteamLogoThrobber.
  await selectPack(login, '海风');
  await login.evaluate(() => {
    document.querySelector('.SteamLogoThrobber')?.remove();
    const wrap = document.createElement('div');
    wrap.className = 'largeThrobber';
    wrap.style.cssText = 'width:64px;height:64px;display:block';
    wrap.innerHTML = '<svg class="SVGIcon_Throbber" width="64" height="64"></svg>';
    document.body.appendChild(wrap);
  });
  await expect(login.locator('html')).toHaveClass(/smh-loading-active/);
  await expect(login.locator('.largeThrobber')).toHaveAttribute('data-smh-loader-host', '1');
  await expect(login.locator('.largeThrobber > .smh-loader-custom[data-smh-loader-type="ring"]')).toHaveCount(1);
  await expect(login.locator('.largeThrobber > svg.SVGIcon_Throbber')).toHaveCount(1);
  await selectPack(login, '');
  await expect(login.locator('.largeThrobber > .smh-loader-custom')).toHaveCount(0);
  await expect(login.locator('.largeThrobber > svg.SVGIcon_Throbber')).toHaveCount(1);

  // Real Steam "等待网络..." screen uses <img alt="Steam Spinner"> + yHPcFV--zo0- client_login_bg_grid.jpg.
  await selectPack(login, '海风');
  await login.evaluate(() => {
    document.querySelector('.largeThrobber')?.remove();
    const bg = document.createElement('div');
    bg.id = 'test-wait-bg';
    bg.className = 'yHPcFV--zo0-';
    bg.style.cssText = 'position:fixed;inset:0;background-image:url(https://steamloopback.host/images/client_login_bg_grid.jpg);display:flex;align-items:center;justify-content:center;';
    const wrap = document.createElement('div');
    wrap.className = 'spinner-wrap';
    wrap.style.cssText = 'display:flex;flex-direction:column;align-items:center;';
    wrap.innerHTML = '<img alt="Steam Spinner" width="96" height="96" src="data:image/svg+xml,<svg xmlns=%22http://www.w3.org/2000/svg%22 width=%2296%22 height=%2296%22/>"><div class="wait-text">等待网络...</div><img alt="Steam Spinner Preload" style="display:none">';
    bg.appendChild(wrap);
    document.body.appendChild(bg);
  });
  await expect(login.locator('html')).toHaveClass(/smh-loading-active/);
  await expect(login.locator('#test-wait-bg')).toHaveAttribute('data-smh-surface', 'clear');
  await expect(login.locator('#test-wait-bg')).toHaveCSS('background-image', 'none');
  await expect(login.locator('img[alt="Steam Spinner"]')).toHaveAttribute('data-smh-loader-hidden', '1');
  await expect(login.locator('img[alt="Steam Spinner"]')).toHaveCSS('display', 'none');
  await expect(login.locator('.spinner-wrap > .smh-loader-custom[data-smh-spinner-replacement="1"]')).toHaveCount(1);
  await expect(login.locator('.spinner-wrap > .smh-loader-custom[data-smh-spinner-replacement="1"]')).toBeVisible();
  await expect(login.locator('.wait-text')).toBeVisible();
  await expect(login.locator('img[alt="Steam Spinner Preload"]')).not.toHaveAttribute('data-smh-loader-hidden');

  // Subsequent DOM mutation must NOT flicker smh-loading-active off.
  await login.evaluate(() => {
    const marker = document.createElement('span');
    marker.textContent = 'tick';
    document.body.appendChild(marker);
  });
  await login.waitForTimeout(350);
  await expect(login.locator('html')).toHaveClass(/smh-loading-active/);
  await expect(login.locator('.spinner-wrap > .smh-loader-custom[data-smh-spinner-replacement="1"]')).toHaveCount(1);

  await selectPack(login, '');
  await expect(login.locator('img[alt="Steam Spinner"]')).not.toHaveAttribute('data-smh-loader-hidden');
  await expect(login.locator('.smh-loader-custom')).toHaveCount(0);

  // Instant zero-debounce spinner replacement: inserting <img alt="Steam Spinner"> swaps in < 80ms (faster than 240ms scanSurfaces debounce).
  await selectPack(login, '霞光 & 云');
  await login.evaluate(() => document.getElementById('test-wait-bg')?.remove());
  const fastResult = await login.evaluate(() => new Promise(resolve => {
    const t0 = performance.now();
    const wrap = document.createElement('div');
    wrap.id = 'fast-spinner-wrap';
    wrap.style.cssText = 'position:fixed;inset:0;display:flex;align-items:center;justify-content:center;';
    wrap.innerHTML = '<img alt="Steam Spinner" width="96" height="96" src="data:image/svg+xml,<svg xmlns=%22http://www.w3.org/2000/svg%22 width=%2296%22 height=%2296%22/>">';
    document.body.appendChild(wrap);
    const check = () => {
      const rep = wrap.querySelector('.smh-loader-custom[data-smh-spinner-replacement="1"]');
      const img = wrap.querySelector('img[alt="Steam Spinner"]');
      if (rep && img && img.getAttribute('data-smh-loader-hidden') === '1') {
        resolve({ ms: performance.now() - t0, loading: document.documentElement.classList.contains('smh-loading-active') });
        return;
      }
      if (performance.now() - t0 > 150) {
        resolve({ ms: performance.now() - t0, loading: document.documentElement.classList.contains('smh-loading-active'), timeout: true });
        return;
      }
      requestAnimationFrame(check);
    };
    requestAnimationFrame(check);
  }));
  expect(fastResult.timeout).toBeFalsy();
  expect(fastResult.loading).toBe(true);
  expect(fastResult.ms).toBeLessThan(80);
  expect(errors).toEqual([]);
});

test('视频壁纸自动播放属性、菜单弹窗跳过视频解码、大游戏库下右侧主面板正确接管且 0px 模糊不启用 filter', async t => {
  const bundle = catalog();
  bundle.packs[0].varsCss = ':root { --smh-page-bg-filter: none; --smh-page-bg-transform: none; --smh-maincontent-alpha: 0.35; --smh-maincontent-blur: 12px; --smh-maincontent-backdrop: blur(12px) saturate(120%); --smh-header-alpha: 0.36; --smh-sidebar-alpha: 0.20; --smh-gamelist-blur: 8px; --smh-gamelist-backdrop: blur(8px) saturate(118%); }';
  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();

  // 1) Video attributes & playback triggers (canplay/loadeddata, visibilitychange hidden->visible, focus)
  await expect(main.locator('#smh-bg-video')).toHaveCount(1);
  const videoAttrs = await main.evaluate(() => {
    const v = document.getElementById('smh-bg-video');
    window.__playCalls = 0;
    window.__pauseCalls = 0;
    v.play = () => { window.__playCalls++; return Promise.resolve(); };
    v.pause = () => { window.__pauseCalls++; };
    Object.defineProperty(v, 'paused', { configurable: true, get: () => true });
    let hidden = false;
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
    v.dispatchEvent(new Event('canplay'));
    const afterCanplay = window.__playCalls;
    hidden = true;
    document.dispatchEvent(new Event('visibilitychange'));
    const afterHide = window.__pauseCalls;
    hidden = false;
    document.dispatchEvent(new Event('visibilitychange'));
    const afterShow = window.__playCalls;
    window.dispatchEvent(new Event('focus'));
    const afterFocus = window.__playCalls;
    return {
      muted: v.muted,
      defaultMuted: v.defaultMuted,
      autoplay: v.autoplay,
      loop: v.loop,
      playsInline: v.playsInline,
      preload: v.preload,
      hasMutedAttr: v.hasAttribute('muted'),
      hasAutoplayAttr: v.hasAttribute('autoplay'),
      hasLoopAttr: v.hasAttribute('loop'),
      hasPlaysinlineAttr: v.hasAttribute('playsinline'),
      afterCanplay,
      afterHide,
      afterShow,
      afterFocus
    };
  });
  expect(videoAttrs.muted).toBe(true);
  expect(videoAttrs.defaultMuted).toBe(true);
  expect(videoAttrs.autoplay).toBe(true);
  expect(videoAttrs.loop).toBe(true);
  expect(videoAttrs.playsInline).toBe(true);
  expect(videoAttrs.preload).toBe('auto');
  expect(videoAttrs.hasMutedAttr).toBe(true);
  expect(videoAttrs.hasAutoplayAttr).toBe(true);
  expect(videoAttrs.hasLoopAttr).toBe(true);
  expect(videoAttrs.hasPlaysinlineAttr).toBe(true);
  expect(videoAttrs.afterCanplay).toBeGreaterThanOrEqual(1);
  expect(videoAttrs.afterHide).toBeGreaterThanOrEqual(1);
  expect(videoAttrs.afterShow).toBeGreaterThan(videoAttrs.afterCanplay);
  expect(videoAttrs.afterFocus).toBeGreaterThan(videoAttrs.afterShow);

  // 2) Tiny menu popups must NOT spawn #smh-bg-video
  const supernav = await popup(shared, 'Menu_StoreSupernav', 'Store Supernav');
  const notif = await popup(shared, 'Menu_Notifications', 'Notifications Menu');
  await expect(supernav.locator('html')).toHaveClass(/smh-enabled/);
  await expect(notif.locator('html')).toHaveClass(/smh-enabled/);
  await expect(supernav.locator('#smh-bg-video')).toHaveCount(0);
  await expect(notif.locator('#smh-bg-video')).toHaveCount(0);

  // 3) 0px blur must keep #smh-bg-layer filter: none & transform: none
  const bgStyle = await main.evaluate(() => {
    const cs = getComputedStyle(document.getElementById('smh-bg-layer'));
    return { filter: cs.filter, transform: cs.transform };
  });
  expect(bgStyle.filter).toBe('none');
  expect(bgStyle.transform).toBe('none');

  // 4) Large Library DOM (1700x900) with 1350 preceding sidebar nodes + nested dark right-pane wrappers
  await main.setViewportSize({ width: 1700, height: 900 });
  await main.evaluate(() => {
    const rootWrap = document.createElement('div');
    rootWrap.id = 'test-lib-root';
    rootWrap.style.cssText = 'position:fixed;left:0;top:0;width:1700px;height:900px;background:rgb(23,29,37);';

    const sidebar = document.createElement('div');
    sidebar.id = 'test-lib-sidebar';
    sidebar.style.cssText = 'position:absolute;left:0;top:78px;width:272px;height:780px;background:rgb(25,30,38);';
    const frag = document.createDocumentFragment();
    for (let i = 0; i < 1350; i++) {
      const row = document.createElement('div');
      row.textContent = 'Game ' + i;
      frag.appendChild(row);
    }
    sidebar.appendChild(frag);
    rootWrap.appendChild(sidebar);

    const outerRight = document.createElement('div');
    outerRight.id = 'test-right-outer';
    outerRight.className = '_5vCM-W9orgY-';
    outerRight.style.cssText = 'position:absolute;left:275px;top:78px;width:1425px;height:780px;background:rgb(34,36,42);';

    const innerRight = document.createElement('div');
    innerRight.id = 'test-right-inner';
    innerRight.className = '_4jbG0oe2QO4-';
    innerRight.style.cssText = 'position:absolute;left:0;top:0;width:1425px;height:780px;background-image:linear-gradient(rgb(45,51,60) 0%, rgb(35,39,45) 20%, rgb(23,29,37) 60%);';

    const whatsNew = document.createElement('div');
    whatsNew.id = 'test-whats-new';
    whatsNew.className = 'txLryFC2Jig-';
    whatsNew.textContent = '新情报速递';
    whatsNew.style.cssText = 'position:absolute;left:0;top:0;width:1425px;height:300px;background-image:linear-gradient(rgb(45,51,60) 20%, rgb(23,29,37) 100%);';

    innerRight.appendChild(whatsNew);
    outerRight.appendChild(innerRight);
    rootWrap.appendChild(outerRight);
    document.body.appendChild(rootWrap);
    window.dispatchEvent(new Event('resize'));
  });

  await expect(main.locator('#test-lib-root')).toHaveAttribute('data-smh-surface', 'clear');
  await expect(main.locator('#test-lib-sidebar')).toHaveAttribute('data-smh-surface', 'sidebar');
  await expect(main.locator('#test-right-outer')).toHaveAttribute('data-smh-surface', 'maincontent');
  await expect(main.locator('#test-right-inner')).toHaveAttribute('data-smh-surface', 'clear');
  await expect(main.locator('#test-whats-new')).toHaveAttribute('data-smh-surface', 'clear');
  expect(errors).toEqual([]);
});

test('Steam 内快速微调：实时同步多窗口与商店载荷、按包持久化、重置与恢复原版清理', async t => {
  const bundle = catalog();
  bundle.packs[0].themeStore = true;
  bundle.packs[0].varsCss = ':root { --test-pack: blue; --smh-page-scrim: 0.16; --smh-maincontent-alpha: 0.38; --smh-sidebar-alpha: 0.20; --smh-store-alpha: 0.72; --smh-chat-msg-alpha: 0.42; }';
  bundle.packs[1].themeFriends = true;
  bundle.packs[1].varsCss = ':root { --test-pack: pink; --smh-page-scrim: 0.24; --smh-maincontent-alpha: 0.44; }';
  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();
  const friends = await popup(shared, 'friendslist_uid123', '好友列表');
  const switcher = main.locator('#steam-mh-switcher');

  // Open quick tweaker and verify baseline values parsed from pack 0's :root.
  await switcher.locator('#toggle').click();
  await switcher.locator('#quick-tweak').click();
  const tweaker = main.locator('#steam-mh-tweaker');
  await expect(tweaker).toBeVisible();
  await expect(tweaker.locator('#tweak-pack-name')).toHaveText('海风');
  await expect(tweaker.locator('#tw-pageScrim')).toHaveValue('16');
  await expect(tweaker.locator('#tw-mainAlpha')).toHaveValue('38');
  await expect(tweaker.locator('#tw-chatMsgAlpha')).toHaveValue('42');
  await expect(tweaker.locator('#reset-tweaks')).toBeDisabled();

  // Adjust sliders and toggle text-shadow enhancement.
  await tweaker.locator('#tw-pageScrim').fill('55');
  await tweaker.locator('#tw-mainAlpha').fill('72');
  await tweaker.locator('#tw-chatMsgAlpha').fill('80');
  await tweaker.locator('#tw-textShadow').check();
  await expect(tweaker.locator('#reset-tweaks')).toBeEnabled();

  for (const winPage of [main, friends]) {
    await expect(winPage.locator('#steam-mh-tweaks')).toHaveCount(1);
    const computed = await winPage.evaluate(() => {
      const root = getComputedStyle(document.documentElement);
      return {
        scrim: root.getPropertyValue('--smh-page-scrim').trim(),
        mainAlpha: root.getPropertyValue('--smh-maincontent-alpha').trim(),
        chatMsg: root.getPropertyValue('--smh-chat-msg-alpha').trim(),
        textShadow: getComputedStyle(document.body).textShadow
      };
    });
    expect(computed.scrim).toBe('0.55');
    expect(computed.mainAlpha).toBe('0.72');
    expect(computed.chatMsg).toBe('0.80');
    expect(computed.textShadow).not.toBe('none');
  }

  // Verify Store/Community payload receives tweak CSS & bumped :tw revision.
  const storePayload = await shared.evaluate(() => window.__steamMhStorePayload);
  expect(storePayload.enabled).toBe(true);
  expect(storePayload.rev).toMatch(/:tw\d+$/);
  expect(storePayload.customCss).toContain('--smh-page-scrim: 0.55');

  // Switch to pack 1: tweaks are isolated per pack.
  await selectPack(main, '霞光 & 云');
  await expect(tweaker.locator('#tweak-pack-name')).toHaveText('霞光 & 云');
  await expect(main.locator('#steam-mh-tweaks')).toHaveCount(0);
  await expect(main.locator('html')).toHaveCSS('--smh-page-scrim', '0.24');

  // Switch back to pack 0 and restart: tweaks persist automatically.
  await selectPack(main, '海风');
  const next = await start();
  await expect(next.main.locator('#steam-mh-tweaks')).toHaveCount(1);
  const persisted = await next.main.evaluate(() => ({
    scrim: getComputedStyle(document.documentElement).getPropertyValue('--smh-page-scrim').trim(),
    mainAlpha: getComputedStyle(document.documentElement).getPropertyValue('--smh-maincontent-alpha').trim(),
    textShadow: getComputedStyle(document.body).textShadow
  }));
  expect(persisted.scrim).toBe('0.55');
  expect(persisted.mainAlpha).toBe('0.72');
  expect(persisted.textShadow).not.toBe('none');

  // Reset tweaks restores pack baseline cleanly.
  await next.main.locator('#steam-mh-switcher #toggle').click();
  await next.main.locator('#steam-mh-switcher #quick-tweak').click();
  const nextTweaker = next.main.locator('#steam-mh-tweaker');
  await nextTweaker.locator('#reset-tweaks').click();
  await expect(next.main.locator('#steam-mh-tweaks')).toHaveCount(0);
  await expect(next.main.locator('html')).toHaveCSS('--smh-page-scrim', '0.16');

  // Re-apply a tweak and restore stock Steam: #steam-mh-tweaks removed & tweaker closed.
  await nextTweaker.locator('#tw-pageScrim').fill('45');
  await expect(next.main.locator('#steam-mh-tweaks')).toHaveCount(1);
  await selectPack(next.main, '');
  await expectOriginal(next.main);
  await expect(nextTweaker).toHaveCount(0);
  expect(errors).toEqual([]);
});

test('库筛选条件浮层不被右侧主面板遮挡、保持高可读底色并在恢复原版时完整清理', async t => {
  const bundle = catalog();
  bundle.packs[0].varsCss = ':root { --smh-sidebar-alpha: 0.25; --smh-gamelist-blur: 6px; --smh-gamelist-backdrop: blur(6px) saturate(118%); --smh-maincontent-alpha: 0.35; --smh-maincontent-blur: 10px; --smh-maincontent-backdrop: blur(10px) saturate(120%); --smh-accent-rgb: 57, 197, 187; --smh-radius: 6px; }';
  const { start, errors } = await fixture(t, bundle);
  const { main } = await start();
  await main.setViewportSize({ width: 1280, height: 720 });

  await main.evaluate(() => {
    const sb = document.createElement('div');
    sb.id = 'test-lib-sidebar';
    sb.style.cssText = 'width:260px;height:680px;background-color:rgb(23,29,37);display:inline-block;vertical-align:top;';

    // Simulate Steam's "库筛选条件" panel anchored inside sidebar and overflowing to the right.
    const pop = document.createElement('div');
    pop.id = 'test-filter-popover';
    pop.style.cssText = 'position:absolute;left:264px;top:90px;width:620px;height:420px;background-color:rgb(35,38,46);box-shadow:0 8px 24px rgba(0,0,0,0.5);';
    pop.innerHTML = '<div id="test-filter-inner" style="width:280px;height:180px;background-color:rgb(28,32,40);">库筛选条件</div>';
    sb.appendChild(pop);

    // Main content comes AFTER sidebar in DOM order (previously painted on top due to backdrop-filter stacking context).
    const mc = document.createElement('div');
    mc.id = 'test-lib-main';
    mc.style.cssText = 'width:980px;height:680px;margin-left:260px;margin-top:-680px;background-color:rgb(27,40,56);';
    mc.textContent = '游戏详情与横幅';

    document.body.appendChild(sb);
    document.body.appendChild(mc);
  });

  await expect(main.locator('#test-lib-sidebar')).toHaveAttribute('data-smh-surface', 'sidebar');
  await expect(main.locator('#test-lib-main')).toHaveAttribute('data-smh-surface', 'maincontent');
  await expect(main.locator('#test-filter-popover')).toHaveAttribute('data-smh-surface', 'popover');
  await expect(main.locator('#test-filter-inner')).not.toHaveAttribute('data-smh-surface');

  const check = await main.evaluate(() => {
    const sb = document.getElementById('test-lib-sidebar');
    const mc = document.getElementById('test-lib-main');
    const pop = document.getElementById('test-filter-popover');
    const r = pop.getBoundingClientRect();
    const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return {
      sbZ: getComputedStyle(sb).zIndex,
      sbPos: getComputedStyle(sb).position,
      mcZ: getComputedStyle(mc).zIndex,
      popZ: getComputedStyle(pop).zIndex,
      popBg: getComputedStyle(pop).backgroundColor,
      hitInsidePopover: !!(hit && pop.contains(hit))
    };
  });
  expect(check.sbZ).toBe('6');
  expect(check.sbPos).toBe('relative');
  expect(check.mcZ).toBe('1');
  expect(Number(check.popZ)).toBeGreaterThanOrEqual(40);
  expect(check.popBg).toBe('rgba(14, 20, 30, 0.94)');
  expect(check.hitInsidePopover).toBe(true);

  await selectPack(main, '');
  await expect(main.locator('#test-lib-sidebar')).not.toHaveAttribute('data-smh-surface');
  await expect(main.locator('#test-lib-sidebar')).not.toHaveAttribute('data-smh-pos-rel');
  await expect(main.locator('#test-filter-popover')).not.toHaveAttribute('data-smh-surface');
  await expect(main.locator('#test-filter-popover')).not.toHaveAttribute('data-smh-popover-z');
  expect(errors).toEqual([]);
});

test('亮色主题安装弹窗选盘与存储下拉菜单可正常点击切换、不被 glass 覆盖且独立弹窗不裁切', async t => {
  const bundle = catalog();
  bundle.packs[0].varsCss = ':root { --smh-accent: #0969da; --smh-accent-hover: #218bff; --smh-accent-rgb: 9, 105, 218; --smh-global-alpha: 0; --smh-sidebar-alpha: 0.88; --smh-maincontent-alpha: 0.86; --smh-gamelist-blur: 10px; --smh-maincontent-blur: 12px; --smh-radius: 6px; --smh-font-family: "Microsoft YaHei UI", sans-serif; }';
  bundle.packs[0].customCss = asset('light_theme.css');
  const { start, errors } = await fixture(t, bundle);
  const { shared, main } = await start();
  await main.setViewportSize({ width: 1280, height: 720 });

  // 场景 A：主窗口 <dialog> 内 InstallRequestDialog（模拟 Steam 原生未选中深灰底 #3d4450 与选中蓝底 #1a9fff）
  await main.evaluate(() => {
    const st = document.createElement('style');
    st.textContent = `
      #popup_target > div { overflow: visible; background: transparent; }
      .FullModalOverlay { position: fixed; inset: 0; z-index: 1500; }
      .ModalOverlayContent { position: fixed; inset: 0; }
      .ModalPosition { display: flex; flex-direction: column; height: 100%; align-items: center; justify-content: center; }
      dialog.djO4HBSaVEk- { outline: none; padding: 0; border: 0; background: transparent; }
      .DesktopUI .-L1rZRFyJLA- { display: flex; align-items: center; height: 48px; padding: 8px 16px; margin: 4px 0; background: rgb(61, 68, 80); color: rgb(220, 222, 223); cursor: pointer; }
      .DesktopUI .-L1rZRFyJLA-.VWhP9TyH8qM- { background: rgb(26, 159, 255); color: rgb(255, 255, 255); }
      .DesktopUI .InstallRequestDialog .DialogBody { overflow-y: auto; max-height: 360px; }
    `;
    document.head.appendChild(st);
    document.body.className = 'DesktopUI';

    const pt = document.createElement('div');
    pt.id = 'popup_target';
    pt.innerHTML = '<div id="main-root-wrap" style="width:1280px;height:720px;"></div>';
    const fmo = document.createElement('div');
    fmo.className = 'FullModalOverlay';
    fmo.innerHTML = `
      <dialog class="djO4HBSaVEk-">
        <div class="ModalOverlayContent active">
          <div class="ModalPosition InstallRequestDialog">
            <div class="DialogContent JZOtoRuE4jA-" style="width:540px;height:420px;background:rgb(37,40,46);">
              <div class="DialogBody">
                <div class="ElrCIVFSG1A-">
                  <div class="_1RWxG4fspZg-">安装到</div>
                  <div id="drive-list">
                    <div id="drive-c" class="-L1rZRFyJLA- Focusable VWhP9TyH8qM-"><span>系统盘 (C:)</span></div>
                    <div id="drive-d" class="-L1rZRFyJLA- Focusable"><span>游戏盘 (D:)</span></div>
                    <div id="drive-e" class="-L1rZRFyJLA- Focusable"><span>固态盘 (E:)</span></div>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </dialog>
    `;
    fmo.querySelectorAll('.-L1rZRFyJLA-').forEach(row => {
      row.addEventListener('click', () => {
        fmo.querySelectorAll('.-L1rZRFyJLA-').forEach(r => r.classList.remove('VWhP9TyH8qM-'));
        row.classList.add('VWhP9TyH8qM-');
      });
    });
    document.body.appendChild(pt);
    document.body.appendChild(fmo);
    fmo.querySelector('dialog').showModal();
    window.dispatchEvent(new Event('resize'));
  });

  // 等待超过 scanSurfaces 240ms 防抖后再验证（复现此前“过一会就点不了”的时序）
  await main.waitForTimeout(400);
  await main.evaluate(() => window.dispatchEvent(new Event('resize')));
  await main.waitForTimeout(300);

  const mainChecks = await main.evaluate(() => {
    const rootWrap = document.getElementById('main-root-wrap');
    const cs = getComputedStyle(rootWrap);
    const d = document.getElementById('drive-d');
    const r = d.getBoundingClientRect();
    const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return {
      overflowX: cs.overflowX,
      overflowY: cs.overflowY,
      bg: cs.backgroundColor,
      dHit: !!(hit && d.contains(hit)),
      headerColor: getComputedStyle(document.querySelector('._1RWxG4fspZg-')).color,
      driveSurfaces: Array.from(document.querySelectorAll('.-L1rZRFyJLA-')).map(el => el.getAttribute('data-smh-surface'))
    };
  });
  expect(mainChecks.overflowX).not.toBe('hidden');
  expect(mainChecks.overflowY).not.toBe('hidden');
  expect(mainChecks.bg).not.toBe('rgb(255, 255, 255)');
  expect(mainChecks.dHit).toBe(true);
  expect(mainChecks.headerColor).toBe('rgb(51, 65, 85)');
  expect(mainChecks.driveSurfaces).toEqual([null, null, null]);

  await main.locator('#drive-d').click();
  await expect(main.locator('#drive-d')).toHaveClass(/VWhP9TyH8qM-/);
  await expect(main.locator('#drive-d')).toHaveCSS('background-color', 'rgb(9, 105, 218)');
  await expect(main.locator('#drive-d')).toHaveCSS('color', 'rgb(255, 255, 255)');
  await expect(main.locator('#drive-c')).toHaveCSS('background-color', 'rgb(238, 244, 251)');
  await expect(main.locator('#drive-c')).toHaveCSS('color', 'rgb(24, 34, 48)');

  // 二次扫描后再次切换 E 盘，确认不会被后续 scanSurfaces 锁死
  await main.waitForTimeout(350);
  await main.locator('#drive-e').click();
  await expect(main.locator('#drive-e')).toHaveClass(/VWhP9TyH8qM-/);
  await expect(main.locator('#drive-e')).toHaveCSS('background-color', 'rgb(9, 105, 218)');
  await expect(main.locator('#drive-e')).not.toHaveAttribute('data-smh-surface');

  // 场景 B1：独立弹出 InstallModal（onlyPopoutIfNeeded）不强制 overflow: hidden，多盘可滚动
  const installPopup = await popup(shared, 'InstallModal_uid99', '安装');
  await installPopup.setViewportSize({ width: 540, height: 420 });
  await installPopup.evaluate(() => {
    document.documentElement.classList.add('ModalDialogPopup');
    document.body.className = 'fullheight ModalDialogBody DesktopUI';
    const pt = document.createElement('div');
    pt.id = 'popup_target';
    pt.innerHTML = `
      <div class="PopupFullWindow fullheight" id="pop-install-root" style="width:540px;height:420px;">
        <div class="ModalPosition InstallRequestDialog">
          <div class="DialogContent JZOtoRuE4jA-" style="height:400px;">
            <div class="DialogBody" id="pop-install-body">
              <div class="ElrCIVFSG1A-">
                <div id="pop-drive-1" class="-L1rZRFyJLA- Focusable VWhP9TyH8qM-" style="height:56px;background:rgb(26,159,255);"><span>C:</span></div>
                <div id="pop-drive-2" class="-L1rZRFyJLA- Focusable" style="height:56px;background:rgb(61,68,80);"><span>D:</span></div>
                <div id="pop-drive-3" class="-L1rZRFyJLA- Focusable" style="height:56px;background:rgb(61,68,80);"><span>E:</span></div>
                <div id="pop-drive-4" class="-L1rZRFyJLA- Focusable" style="height:56px;background:rgb(61,68,80);"><span>F:</span></div>
              </div>
            </div>
          </div>
        </div>
      </div>
    `;
    pt.querySelectorAll('.-L1rZRFyJLA-').forEach(row => {
      row.addEventListener('click', () => {
        pt.querySelectorAll('.-L1rZRFyJLA-').forEach(r => r.classList.remove('VWhP9TyH8qM-'));
        row.classList.add('VWhP9TyH8qM-');
      });
    });
    document.body.appendChild(pt);
    window.dispatchEvent(new Event('resize'));
  });
  await expect(installPopup.locator('html')).toHaveClass(/smh-enabled/);
  await installPopup.waitForTimeout(350);
  const popCheck = await installPopup.evaluate(() => ({
    rootOverflowX: getComputedStyle(document.getElementById('pop-install-root')).overflowX,
    rootOverflowY: getComputedStyle(document.getElementById('pop-install-root')).overflowY,
    bodyOverflowY: getComputedStyle(document.getElementById('pop-install-body')).overflowY,
    d2Surface: document.getElementById('pop-drive-2').getAttribute('data-smh-surface')
  }));
  expect(popCheck.rootOverflowX).not.toBe('hidden');
  expect(popCheck.rootOverflowY).not.toBe('hidden');
  expect(popCheck.bodyOverflowY).toBe('auto');
  expect(popCheck.d2Surface).toBeNull();
  await installPopup.locator('#pop-drive-2').click();
  await expect(installPopup.locator('#pop-drive-2')).toHaveClass(/VWhP9TyH8qM-/);

  // 场景 B2：ContextMenuPopupBody 存储下拉菜单 DialogDropDown 选项清晰且可滚动/点击
  const menuPopup = await popup(shared, 'contextmenu_99', 'Menu');
  await menuPopup.setViewportSize({ width: 280, height: 180 });
  await menuPopup.evaluate(() => {
    const st = document.createElement('style');
    st.textContent = '.DialogMenuPosition { z-index: 1600; overflow: auto; }';
    document.head.appendChild(st);
    document.body.className = 'ContextMenuPopupBody';
    const pt = document.createElement('div');
    pt.id = 'popup_target';
    pt.innerHTML = `
      <div class="DialogMenuPosition visible" id="dd-pos" style="max-height:140px;">
        <div class="AWM2T-sfNd0- _DialogInputContainer" id="dd-ctn">
          <button type="button" role="option" class="S7ceo4XABGY-" id="opt-c" aria-selected="true"><div>系统盘 (C:)</div></button>
          <button type="button" role="option" class="S7ceo4XABGY-" id="opt-d" aria-selected="false"><div>游戏盘 (D:)</div></button>
          <button type="button" role="option" class="S7ceo4XABGY-" id="opt-e" aria-selected="false"><div>固态盘 (E:)</div></button>
        </div>
      </div>
    `;
    pt.querySelectorAll('button[role="option"]').forEach(btn => {
      btn.addEventListener('click', () => {
        pt.querySelectorAll('button[role="option"]').forEach(b => b.setAttribute('aria-selected', 'false'));
        btn.setAttribute('aria-selected', 'true');
      });
    });
    document.body.appendChild(pt);
    window.dispatchEvent(new Event('resize'));
  });
  await expect(menuPopup.locator('html')).toHaveClass(/smh-enabled/);
  await menuPopup.waitForTimeout(300);
  const ddCheck = await menuPopup.evaluate(() => ({
    posOverflowY: getComputedStyle(document.getElementById('dd-pos')).overflowY,
    ctnBg: getComputedStyle(document.getElementById('dd-ctn')).backgroundColor,
    ctnOverflowY: getComputedStyle(document.getElementById('dd-ctn')).overflowY,
    optColor: getComputedStyle(document.getElementById('opt-d')).color
  }));
  expect(ddCheck.posOverflowY).toBe('auto');
  expect(ddCheck.ctnBg).toBe('rgb(255, 255, 255)');
  expect(ddCheck.ctnOverflowY).toBe('auto');
  expect(ddCheck.optColor).toBe('rgb(24, 34, 48)');
  await menuPopup.locator('#opt-d').click();
  await expect(menuPopup.locator('#opt-d')).toHaveAttribute('aria-selected', 'true');
  await expect(menuPopup.locator('#opt-d')).toHaveCSS('color', 'rgb(9, 105, 218)');
  expect(errors).toEqual([]);
});
