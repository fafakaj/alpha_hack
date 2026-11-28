// Снимки и проверки «после»: J3 (сигналы, досрочное, новый график, сторно, овердрафт) и J2 (совет, транши). Сбрасывает демо-данные: только на отдельном стенде.
// Запуск из docs/jury/img: node ../tools/screens-j2j3.mjs (нужен npm-пакет playwright)
import { chromium } from 'playwright';
const B = process.env.WEB_URL || 'http://localhost:3200', A = (process.env.API_URL || 'http://localhost:8288') + '/api/v1', OUT = process.env.OUT || './';
const L = (...x) => console.log(...x);
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const j = async (m, p, b, t, h) => { const r = await fetch(A + p, { method: m, headers: { 'Content-Type': 'application/json', ...(t ? { Authorization: 'Bearer ' + t } : {}), ...h }, body: b ? JSON.stringify(b) : undefined }); return [r.status, await r.json().catch(() => null)]; };
const need = async (...a) => { const [s, b] = await j(...a); if (s >= 400) throw new Error(`${a[0]} ${a[1]}: ${s} ${JSON.stringify(b)}`); return b; };
const COFFEE = '165552601875', FACTORY = '5260913900', consents = { creditBureau: true, personalData: true, taxData: true };
await j('POST', '/demo/reset'); await wait(4000);
const token = async (inn) => (await need('POST', `/companies/${inn}/session`, { password: 'alfa-demo' })).accessToken;
const staff = async (login) => (await need('POST', '/backoffice/login', { login, password: 'alfa-demo' })).accessToken;
const ct = await token(COFFEE), ft = await token(FACTORY), an = await staff('analyst'), an2 = await staff('analyst2');
await j('POST', '/demo/income', { inn: COFFEE, factor: 1 }, an);
const status = async (inn, id, t, ...want) => { for (let i = 0; i < 80; i++) { const [, a] = await j('GET', `/companies/${inn}/applications/${id}`, null, t); if (want.includes(a.status)) return a; await wait(500); } throw new Error('не дождались ' + want); };
const issue = async (inn, t, body) => {
  const app = await need('POST', `/companies/${inn}/applications`, { umbrella: false, collateral: false, consents, source: 'MANUAL', ...body }, t);
  let a = await status(inn, app.id, t, 'APPROVED', 'MANUAL_REVIEW', 'COUNTER_OFFER', 'REJECTED');
  if (a.status === 'MANUAL_REVIEW') { for (const who of [an, an2]) { const [s, r] = await j('POST', `/backoffice/applications/${app.id}/decision`, { verdict: 'APPROVE', comment: 'Согласовано' }, who); if (s >= 400) L('решение', s, r?.detail); if (s < 400 && r.status === 'APPROVED') break; } a = await status(inn, app.id, t, 'APPROVED'); }
  await need('POST', `/companies/${inn}/applications/${app.id}/offer/accept`, null, t); await need('POST', `/companies/${inn}/applications/${app.id}/sign`, null, t); await status(inn, app.id, t, 'DISBURSED');
  return (await need('GET', `/companies/${inn}/loans`, null, t)).find((l) => l.applicationId === app.id);
};
const advance = async (id, body) => { const { until } = await need('POST', `/demo/loans/${id}/advance`, body, an); for (let i = 0; i < 60; i++) { const c = await need('GET', `/backoffice/loans/${id}`, null, an); if (c.details.loan.businessDate >= until || c.details.loan.status === 'CLOSED') return c; await wait(500); } throw new Error('дни не обработаны'); };
const loan = await issue(COFFEE, ct, { product: 'EXPRESS', amount: 800000, termMonths: 24, purpose: 'Кофемашина' });
const [offS, off] = await j('POST', `/companies/${FACTORY}/applications`, {}, ft); void offS; void off;
const queue = await need('GET', `/companies/${FACTORY}/applications`, null, ft);
for (const a of queue) if (!['DISBURSED', 'REJECTED', 'CANCELLED'].includes(a.status)) await j('POST', `/companies/${FACTORY}/applications/${a.id}/cancel`, null, ft);
const plan = [{ no: 1, amount: 20e6, month: 0, purpose: 'Станки', document: 'Договор поставки' }, { no: 2, amount: 15e6, month: 3, purpose: 'Монтаж', document: 'Акт монтажа' }, { no: 3, amount: 10e6, month: 6, purpose: 'Пуск линии', document: 'Акт пуска' }];
const big = await issue(FACTORY, ft, { product: 'SECURED', amount: 45e6, termMonths: 120, purpose: 'Модернизация производства', collateral: true, collateralType: 'REAL_ESTATE', collateralValue: 95e6, tranches: plan });
L('транши', big.principalOutstanding, 'не выдано', big.undrawnAmount);
const br = await chromium.launch();
const page = async (w = 1440, h = 900) => { const p = await (await br.newContext({ viewport: { width: w, height: h }, locale: 'ru-RU', reducedMotion: 'reduce' })).newPage(); p.setDefaultTimeout(12000); p.on('pageerror', (e) => L('ОШИБКА СТРАНИЦЫ', e.message)); p.on('console', (m) => m.type() === 'error' && L('КОНСОЛЬ', m.text())); return p; };
const shot = async (p, n, full = true) => { await p.waitForTimeout(1200); const w = await p.evaluate(() => document.documentElement.scrollWidth - innerWidth); if (w > 0) L('ГОРИЗОНТАЛЬНАЯ ПРОКРУТКА', n, w); await p.screenshot({ path: `${OUT}${n}-after.png`, fullPage: full }); L('снимок', n); };
const client = async (persona, name, w, h) => { const p = await page(w, h); await p.goto(B + '/start'); await p.evaluate((s) => localStorage.setItem('alfa-vovremya-session', JSON.stringify(s)), { personaId: persona, userName: name, role: 'Владелец' }); return p; };
const bank = async () => { const p = await page(); await p.goto(B + '/backoffice'); await p.waitForTimeout(1500); await p.locator('form input:not([type=checkbox]):not([type=radio]):not([type=password])').first().fill('analyst'); await p.locator('input[type=password]').fill('alfa-demo'); await p.locator('form button[type=submit]').click(); await p.waitForTimeout(2500); return p; };
const c = await client('coffee', 'Анна Смирнова'), f = await client('factory', 'Директор'), b = await bank();

await advance(loan.id, { months: 1, behaviour: 'PAY' }); await advance(loan.id, { days: 10, behaviour: 'MISS' });
await c.goto(`${B}/app/loans/${loan.id}`); await c.getByRole('button', { name: 'Рассчитать' }).click(); await c.getByText('Сэкономите').waitFor(); await shot(c, 'J3-early-quote');
await b.goto(`${B}/backoffice/loans/${loan.id}`); await b.getByRole('button', { name: 'Нет поступлений' }).click(); await b.getByText(/Внимание|Риск/).first().waitFor(); await shot(b, 'J3-bank-signals');
await c.reload(); await c.getByText(/Внимание: Поступления/).waitFor(); await shot(c, 'J3-client-signals');
await advance(loan.id, { months: 1, behaviour: 'MISS' });
await c.reload(); await c.getByRole('button', { name: 'Посмотреть варианты' }).click(); await c.locator('textarea').fill('Спад продаж после праздников'); await c.waitForTimeout(800); await shot(c, 'J3-restructuring-request'); await c.getByRole('button', { name: 'Отправить запрос' }).click(); await c.getByText('Запрос отправлен').waitFor();
await b.goto(`${B}/backoffice/loans`); await b.getByText('Ждут решения').waitFor(); await shot(b, 'J3-portfolio-requests');
await b.goto(`${B}/backoffice/loans/${loan.id}`); await b.getByText('DSCR при новом графике').waitFor(); await shot(b, 'J3-restructuring-decision'); await b.getByRole('button', { name: 'Одобрить' }).click(); await b.getByText('Новый график', { exact: true }).first().waitFor();
await j('POST', '/demo/income', { inn: COFFEE, factor: 1 }, an);
const now = await need('GET', `/companies/${COFFEE}/loans/${loan.id}`, null, ct);
if (now.loan.dueNow > 0) await need('POST', `/companies/${COFFEE}/loans/${loan.id}/payments`, { amount: now.loan.dueNow }, ct, { 'Idempotency-Key': 'pen' });
await c.reload(); await c.getByRole('button', { name: 'Рассчитать' }).click(); await c.getByText('Сэкономите').waitFor(); await c.getByRole('button', { name: /^Погасить \d/ }).click(); await c.getByText('Закрыт', { exact: true }).first().waitFor(); await shot(c, 'J3-closed-early');

await f.goto(`${B}/app/loans/${big.id}`); await f.getByText('Транш 2:').waitFor(); await f.getByText('Нужно:').first().waitFor(); await shot(f, 'J2-tranches-blocked');
const pdf = { name: 'akt.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4 demo') };
await f.locator('input[type=file]').nth(0).setInputFiles(pdf); await f.getByText(/Траты подтверждены/).waitFor(); await f.locator('input[type=file]').nth(1).setInputFiles(pdf); await f.getByText(/Основание: akt/).waitFor(); await f.waitForTimeout(1500);
await f.getByRole('button', { name: 'Запросить транш 2' }).click(); await f.getByText('На решении', { exact: true }).waitFor(); await shot(f, 'J2-tranche-requested');
await b.goto(`${B}/backoffice/loans/${big.id}`); await b.getByText('Решение по траншу 2').waitFor(); await shot(b, 'J2-tranche-decision'); await b.getByRole('button', { name: 'Выдать' }).click(); await b.waitForTimeout(2500); await shot(b, 'J2-tranche-issued');
L('после второго транша долг', (await need('GET', `/companies/${FACTORY}/loans/${big.id}`, null, ft)).loan.principalOutstanding);
await f.goto(`${B}/app/apply/secured?amount=45000000&term=120&purpose=${encodeURIComponent('Модернизация производства')}`); await f.getByText(/Выгоднее частями|Лучше одной/).waitFor(); await f.getByText('Частями, под этапы').click(); const months = f.locator('.tranche-plan fieldset label:nth-of-type(2) input'); await months.nth(1).fill('3'); await months.nth(2).fill('6'); await f.waitForTimeout(1500); await shot(f, 'J2-advice-apply');
await f.goto(`${B}/app/simulator?product=secured&amount=45000000&term=120`); await f.getByText('Одной суммой или частями').waitFor(); await shot(f, 'J2-advice-calculator');
const m = await client('factory', 'Директор', 390, 844); await m.goto(`${B}/app/loans/${big.id}`); await m.getByRole('heading', { name: 'Транши' }).waitFor(); await shot(m, 'J2-tranches-390');
await br.close();
