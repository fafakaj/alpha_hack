// Снимки и проверки «после» по J3. Сбрасывает демо-данные: только на отдельном стенде.
// Запуск из docs/jury/img: SUFFIX=after node ../tools/screens-j3.mjs (нужен npm-пакет playwright)
import { chromium } from 'playwright';
const B = process.env.WEB_URL || 'http://localhost:3200', A = (process.env.API_URL || 'http://localhost:8288') + '/api/v1', OUT = process.env.OUT || './', SFX = process.env.SUFFIX || 'after';
const L = (...x) => console.log(...x);
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const j = async (m, p, b, t, h) => { const r = await fetch(A + p, { method: m, headers: { 'Content-Type': 'application/json', ...(t ? { Authorization: 'Bearer ' + t } : {}), ...h }, body: b ? JSON.stringify(b) : undefined }); return [r.status, await r.json().catch(() => null)]; };
const INN = '165552601875';
await j('POST', '/demo/reset'); await wait(5000);
const [, { accessToken: ct }] = await j('POST', `/companies/${INN}/session`, { password: 'alfa-demo' });
const [, app] = await j('POST', `/companies/${INN}/applications`, { product: 'EXPRESS', amount: 800000, termMonths: 24, purpose: 'Кофемашина', collateral: false, umbrella: false, consents: { creditBureau: true, personalData: true, taxData: true }, source: 'MANUAL' }, ct);
const status = async (s) => { for (let i = 0; i < 60; i++) { const [, a] = await j('GET', `/companies/${INN}/applications/${app.id}`, null, ct); if (a.status === s) return; await wait(500); } throw new Error('не дождались ' + s); };
await status('APPROVED'); await j('POST', `/companies/${INN}/applications/${app.id}/offer/accept`, null, ct); await j('POST', `/companies/${INN}/applications/${app.id}/sign`, null, ct); await status('DISBURSED');
const br = await chromium.launch();
const page = async (width = 1440, height = 900) => { const p = await (await br.newContext({ viewport: { width, height }, locale: 'ru-RU', reducedMotion: 'reduce' })).newPage(); p.setDefaultTimeout(12000); p.on('pageerror', (e) => L('ОШИБКА СТРАНИЦЫ', e.message)); p.on('console', (m) => m.type() === 'error' && L('КОНСОЛЬ', m.text())); return p; };
const shot = async (p, n, full = false) => { await p.waitForTimeout(1200); const w = await p.evaluate(() => document.documentElement.scrollWidth - innerWidth); if (w > 0) L('ГОРИЗОНТАЛЬНАЯ ПРОКРУТКА', n, w); await p.screenshot({ path: `${OUT}${n}-${SFX}.png`, fullPage: full }); L('снимок', n); };
const client = async (w, h) => { const p = await page(w, h); await p.goto(B + '/start'); await p.evaluate(() => localStorage.setItem('alfa-vovremya-session', JSON.stringify({ personaId: 'coffee', userName: 'Анна Смирнова', role: 'Владелец' }))); return p; };
const bank = async () => { const p = await page(); await p.goto(B + '/backoffice'); await p.waitForTimeout(1500); await p.locator('form input:not([type=checkbox]):not([type=radio]):not([type=password])').first().fill('analyst'); await p.locator('input[type=password]').fill('alfa-demo'); await p.locator('form button[type=submit]').click(); await p.waitForTimeout(2500); return p; };
const c = await client(), b = await bank();

await c.goto(`${B}/app/applications/${app.id}`); await c.getByText('График и платежи').waitFor(); await shot(c, 'J3-after-disbursement');
await c.goto(B + '/app/loans'); await c.locator('.loan-card').waitFor(); await shot(c, 'J3-my-loans');
await c.locator('.loan-card h2 a').click(); await c.getByText('График платежей').waitFor();
const loanUrl = c.url();
await b.getByRole('link', { name: /Портфель/ }).click(); await b.locator('.loan-bucket').first().waitFor();
await b.locator('.table tbody a').first().click(); await b.getByText('Имитация времени').waitFor();
const step = async (who, label) => { await b.getByText(who, { exact: true }).click(); await b.getByRole('button', { name: label }).click(); await b.getByText(/Кредит обработан по/).waitFor({ timeout: 20000 }); await b.waitForTimeout(1500); L(who, label, '→', (await b.locator('h3').first().innerText()), '·', await b.locator('.loan-demo .small.muted').innerText()); };
await step('Платит всё', '+1 месяц'); await shot(b, 'J3-bank-loan-paid', true);
await step('Не платит', '+1 месяц'); await step('Не платит', '+10 дней'); await shot(b, 'J3-bank-loan-overdue', true);
await b.goto(B + '/backoffice/loans'); await b.locator('.loan-bucket').first().waitFor(); await shot(b, 'J3-portfolio');
await c.waitForTimeout(4500); await shot(c, 'J3-client-loan-overdue', true);
await c.goto(B + '/app/simulator?product=growth&amount=1500000&term=24'); await c.waitForTimeout(3500); await shot(c, 'J3-stop-factor'); L('стоп-фактор на экране:', await c.getByText(/Просрочка по кредиту/).count());
const m = await client(390, 844); await m.goto(loanUrl); await m.getByText('Внести платёж').waitFor(); await shot(m, 'J3-client-loan-390');
await m.goto(B + '/app/loans'); await m.locator('.loan-card').waitFor(); await shot(m, 'J3-my-loans-390');
await c.goto(loanUrl); const f = c.locator('.loan-field input'); await f.waitFor(); await c.waitForTimeout(1000);
for (const bad of ['', 'абв', '99999999']) { await f.fill(bad); L('ввод', JSON.stringify(bad), '→', await c.locator('.loan-pay .gated-reason').innerText()); }
await c.reload(); await f.waitFor(); await c.waitForTimeout(1500); L('предложено', await f.inputValue());
await c.getByRole('button', { name: 'Внести' }).click(); await c.getByText(/Платёж .* принят/).waitFor(); await shot(c, 'J3-client-loan-paid', true);
await br.close();
