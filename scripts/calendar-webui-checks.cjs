// Run inside the disposable safe-mode server from test-daily-webui.cjs.
module.exports = async function checkCalendar({ page, api, base, check }) {
  const empty = await api('/calendar');
  check('calendar read is passive in safe mode', empty.safeMode && !empty.refreshing && !empty.automatic &&
    !empty.nextAt && !empty.events.length && !('accounts' in empty));
  const denied = await fetch(base + '/api/calendar/refresh', { method: 'POST' });
  check('calendar requires a valid write token', denied.status === 403);
  await api('/calendar/refresh', 'POST', {}, 409);
  const root = page.locator('html');
  await page.emulateMedia({ colorScheme: 'dark' });
  await page.waitForSelector('html[data-theme="dark"]');
  check('system dark palette applied', await root.evaluate(el => getComputedStyle(el).colorScheme === 'dark'));
  await page.emulateMedia({ colorScheme: 'light' });
  await page.waitForSelector('html[data-theme="light"]');
  await page.locator('[data-mode="dark"]').focus();
  await page.keyboard.press('Space');
  await page.locator('a[href="/calendar.html"]').click();
  await page.waitForSelector('#timeline[aria-busy="false"]');
  check('manual theme persists on calendar', await root.getAttribute('data-theme') === 'dark' &&
    await page.locator('[data-mode="dark"]').getAttribute('aria-pressed') === 'true');
  check('empty cache visible and refresh disabled', await page.locator('#empty').isVisible() && await page.locator('#refresh').isDisabled());
  const sample = {
    now: '2026-12-29T02:30:00Z', updatedAt: '2026-12-29T02:30:00Z', nextAt: '2026-12-29T08:30:00Z',
    automatic: true, safeMode: false, wikiAvailable: false, refreshing: false, events: [
      { name: '亚煞极之战活动', start: '2026-12-02T04:00:00Z', end: '2026-12-22T16:00:00Z', newsId: '24316976' },
      { name: '冬幕节活动', start: '2026-12-23T04:00:00Z', end: '2026-12-29T16:00:00Z', newsId: '24316976' },
      { name: '新年活动', start: '2026-12-30T04:00:00Z', end: '2027-01-12T16:00:00Z', newsId: '24316976' }
    ]
  };
  for (const event of sample.events) event.source = '37.2补丁说明';
  let posts = 0;
  await page.route('**/api/calendar', route => route.fulfill({ json: sample }));
  await page.route('**/api/calendar/refresh', async route => {
    if (route.request().method() === 'POST' && route.request().headers()['x-hscentric-token']) posts++;
    await route.fulfill({ json: { ...sample, refreshing: true } });
  });
  await page.reload();
  await page.waitForSelector('.event-row.upcoming');
  check('past, active, next, Beijing clock and cross-year end date', await page.locator('.event-row').count() === 3 &&
    await page.locator('.event-row.active h3').textContent() === '冬幕节活动' &&
    (await page.locator('.event-row.upcoming').textContent()).includes('2027/01/13') &&
    (await page.locator('#updated').textContent()).includes('10:30'));
  check('official source linked', await page.locator('.event-row.active a').getAttribute('href') === 'https://hs.blizzard.cn/news/24316976/index.html' &&
    (await page.locator('.event-row.active a').textContent()).includes('37.2'));
  for (const width of [1440, 1024, 768, 390, 320]) {
    await page.setViewportSize({ width, height: 900 });
    check('calendar fits ' + width, await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth &&
      document.querySelector('.brand').getBoundingClientRect().left < 60 &&
      document.querySelector('.event-axis').getBoundingClientRect().height < 65 &&
      [...document.querySelectorAll('.bar')].every(el => el.getBoundingClientRect().width > 0)));
    if (process.env.CALENDAR_PREVIEW === '1') {
      await page.screenshot({ path: 'artifacts/calendar-' + width + '.png', fullPage: true });
    }
  }
  await page.locator('[data-filter="upcoming"]').click();
  check('phase filter', await page.locator('.event-row').count() === 1 && await page.locator('.event-row.upcoming').isVisible());
  await page.locator('[data-filter="all"]').click();
  await page.locator('#refresh').click();
  await page.waitForSelector('#refresh.running');
  check('refresh disables duplicate submissions and retains results', await page.locator('#refresh').isDisabled() && await page.locator('.event-row').count() === 3);
  await page.waitForSelector('#refresh:not(:disabled)');
  check('refresh polls and completes', posts === 1 && (await page.locator('#status').textContent()).includes('抓取完成'));
  sample.error = '抓取失败';
  await page.locator('#refresh').click();
  await page.waitForSelector('#calendar-warning:not([hidden])');
  await page.waitForSelector('#refresh:not(:disabled)');
  check('error keeps old list and allows retry', posts === 2 && await page.locator('.event-row').count() === 3);
  sample.error = null;
  sample.events[0].newsId = 'x" onclick="broken()';
  sample.events[0].name = '<em>未转义</em>';
  await page.reload();
  await page.waitForSelector('.event-row.ended');
  check('plain text from sources and only numeric article links', !await page.locator('.ended a, .ended em').count() &&
    (await page.locator('.ended h3').textContent()).includes('<em>'));
  await page.locator('[data-mode="light"]').click();
  await page.locator('.header-nav a').click();
  await page.waitForSelector('#account-rows tr');
  check('explicit light preference remains on home', await root.getAttribute('data-theme') === 'light');
  await page.locator('[data-mode="system"]').click();
  await page.emulateMedia({ colorScheme: 'dark' });
  await page.waitForSelector('html[data-theme="dark"]');
};
