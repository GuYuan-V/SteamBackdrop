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
  const choice = switcher.locator('button[data-pack="' + name + '"]');
  await expect(choice).toHaveText(name || '恢复原版');
  await choice.click();
  await expect(choice).toHaveAttribute('aria-pressed', 'true');
}

async function expectOriginal(page) {
  await expect(page.locator('html')).not.toHaveClass(/smh-enabled/);
  await expect(page.locator('#smh-bg-layer, #smh-effects, #steam-mh-theme, #steam-mh-vars, #steam-mh-custom')).toHaveCount(0);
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

test('同默认包重导入/同步保留 Steam 内选择且横向切换条不越界', async t => {
  const bundle = catalog();
  const { start, errors } = await fixture(t, bundle);
  const { main } = await start();
  await main.setViewportSize({ width: 1200, height: 760 });
  const switcher = main.locator('#steam-mh-switcher');
  await switcher.locator('#toggle').click();
  const box = await switcher.locator('#packs').boundingBox();
  expect(box.height).toBeLessThanOrEqual(42);
  expect(box.y + box.height).toBeLessThanOrEqual(70);
  await switcher.locator('button[data-pack="霞光 & 云"]').click();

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
  const choice = main.locator('#steam-mh-switcher button[data-pack="新壁纸"]');
  await expect(choice).toHaveAttribute('aria-pressed', 'true');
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
