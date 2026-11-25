// Снимки пяти дашбордов через банковский вход (J12): BANK_WEB_URL=http://localhost:3001 OUT=/tmp/g node docs/jury/tools/grafana_shots.mjs
import { createRequire } from 'node:module';
import { mkdir } from 'node:fs/promises';

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_PATH || 'playwright');
const base = (process.env.BANK_WEB_URL || 'http://localhost:3001').replace(/\/$/, '') + '/grafana';
const out = process.env.OUT || '/tmp/grafana';
await mkdir(out, { recursive: true });
const browser = await chromium.launch();
const page = await (await browser.newContext({ viewport: { width: 1600, height: 1000 } })).newPage();
await page.goto(`${base}/login`);
await page.locator('input[name=user]').fill('admin');
await page.locator('input[name=password]').fill(process.env.GRAFANA_PASSWORD || 'alfa-demo');
await page.locator('button[type=submit]').click();
await page.waitForURL((u) => !u.pathname.endsWith('/login'));
for (const uid of ['tech', 'applications', 'agents', 'portfolio', 'sales']) {
  await page.setViewportSize({ width: 1600, height: uid === 'tech' ? 2050 : 1150 });
  await page.goto(`${base}/d/alfa-${uid}?from=now-30m&to=now&kiosk`);
  await page.waitForLoadState('networkidle').catch(() => {});
  await page.waitForTimeout(3500);
  const panels = await page.locator('[data-testid^="data-testid Panel header"]').count();
  const empty = await page.getByText('No data', { exact: true }).count();
  console.log(uid, 'панелей', panels, 'без данных', empty);
  await page.screenshot({ path: `${out}/J12-${uid}-after.png` });
}
await browser.close();
