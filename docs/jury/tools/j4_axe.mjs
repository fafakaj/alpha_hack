// axe на экранах лендинга, клиента и банка: 390 и 1440 px (J4-R9). Экраны агента проверяет scripts/agent_browser.mjs.
//   WEB_URL=… BANK_WEB_URL=… PLAYWRIGHT_PATH=… AXE_PATH=… node docs/jury/tools/j4_axe.mjs > raw/after-j4-axe.json
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_PATH || 'playwright');
const axe = await readFile(process.env.AXE_PATH, 'utf8');
const web = process.env.WEB_URL || 'http://localhost:3000';
const bank = process.env.BANK_WEB_URL || 'http://localhost:3001';
const session = JSON.stringify({ personaId: 'coffee', userName: 'Анна Смирнова', role: 'Владелец' });

const screens = [
  ...['/', '/app/start'].map((path) => ({ app: path === '/' ? 'лендинг' : 'клиент', base: web, path })),
  ...['', '/offers', '/applications', '/loans', '/agents', '/simulator', '/products', '/apply/express']
    .map((path) => ({ app: 'клиент', base: web, path: `/app${path}`, client: true })),
  { app: 'банк', base: bank, path: '/backoffice' },
  ...['', '/metrics', '/loans'].map((path) => ({ app: 'банк', base: bank, path: `/backoffice${path}`, login: 'analyst' })),
  { app: 'банк', base: bank, path: '/backoffice/offers', login: 'manager' },
  { app: 'банк', base: bank, path: '/backoffice/feed', login: 'marketing' },
];

const browser = await chromium.launch();
const rows = [];
for (const width of [390, 1440]) {
  for (const s of screens) {
    const context = await browser.newContext({ viewport: { width, height: 900 }, locale: 'ru-RU', reducedMotion: 'reduce' });
    const page = await context.newPage();
    if (s.client) await page.addInitScript((value) => localStorage.setItem('alfa-vovremya-session', value), session);
    await page.goto(s.base + (s.login ? '/backoffice' : s.path));
    if (s.login) {
      await page.locator('form input:not([type=checkbox]):not([type=radio]):not([type=password])').first().fill(s.login);
      await page.locator('input[type=password]').fill('alfa-demo');
      await page.locator('form button[type=submit]').click();
      await page.locator('input[type=password]').waitFor({ state: 'detached' });
      await page.goto(s.base + s.path);
    }
    await page.waitForLoadState('networkidle');
    await page.waitForTimeout(800);
    await page.evaluate(axe);
    const found = await page.evaluate(async () => (await window.axe.run(document, {
      runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'] },
    })).violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length, target: v.nodes[0].target.join(' '), html: v.nodes[0].html.slice(0, 160) })));
    rows.push({
      app: s.app, path: s.path, login: s.login ?? null, width, opened: new URL(page.url()).pathname,
      scroll: await page.evaluate(() => Math.max(0, document.documentElement.scrollWidth - innerWidth)), violations: found,
    });
    await context.close();
  }
}
await browser.close();
const count = (impact) => rows.reduce((n, r) => n + r.violations.filter((v) => v.impact === impact).length, 0);
console.log(JSON.stringify({ screens: rows.length, critical: count('critical'), serious: count('serious'), moderate: count('moderate'), rows }, null, 1));
