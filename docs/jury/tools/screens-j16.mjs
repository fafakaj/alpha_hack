// Снимки и проверки «после» по J16: те же действия, что в screens-client.mjs и screens-bank.mjs. Сбрасывает демо-данные: только на отдельном стенде.
// Запуск из docs/jury/img: SUFFIX=after node ../tools/screens-j16.mjs (нужен npm-пакет playwright)
import { chromium } from 'playwright';
import fs from 'node:fs';
const B = process.env.WEB_URL || 'http://localhost:3100', A = (process.env.API_URL || 'http://localhost:8188') + '/api/v1', OUT = process.env.OUT || './', SFX = process.env.SUFFIX || 'after';
const log = [];
const L = (...x) => { console.log(...x); log.push(x.join(' ')); };
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const j = async (m, p, b, t) => { const r = await fetch(A + p, { method: m, headers: { 'Content-Type': 'application/json', ...(t ? { Authorization: 'Bearer ' + t } : {}) }, body: b ? JSON.stringify(b) : undefined }); return [r.status, await r.json().catch(() => null)]; };
await j('POST', '/demo/reset'); await wait(9000);
const br = await chromium.launch();
const page = async () => { const p = await (await br.newContext({ viewport: { width: 1440, height: 900 }, locale: 'ru-RU', reducedMotion: 'reduce' })).newPage(); p.setDefaultTimeout(12000); p.on('pageerror', (e) => L('ОШИБКА СТРАНИЦЫ', e.message)); return p; };
const shot = async (p, n, full = false) => { await p.waitForTimeout(900); await p.screenshot({ path: `${OUT}${n}-${SFX}.png`, fullPage: full }); };
const step = async (n, f) => { try { await f(); } catch (e) { L('FAIL', n, String(e).split('\n')[0]); } };
const login = async (pid, user, role) => { const p = await page(); await p.goto(B + '/start'); await p.evaluate(([personaId, userName, role]) => localStorage.setItem('alfa-vovremya-session', JSON.stringify({ personaId, userName, role })), [pid, user, role]); return p; };
const bank = async (l) => { const p = await page(); await p.goto(B + '/backoffice'); await p.waitForTimeout(1500); await p.locator('form input:not([type=checkbox]):not([type=radio]):not([type=password])').first().fill(l); await p.locator('input[type=password]').fill('alfa-demo'); await p.locator('form button[type=submit]').click(); await p.waitForTimeout(2500); return p; };
const flat = async (l) => (await l.innerText()).replace(/\s+/g, ' ');
const vals = (p) => p.locator('.calc-form input').evaluateAll((x) => x.map((i) => i.value));

const coffee = await login('coffee', 'Анна Смирнова', 'Владелец');
await step('4-5-7-11', async () => {
  await coffee.goto(B + '/app/simulator?product=overdraft&amount=600000&term=12'); await coffee.waitForTimeout(3000);
  L('J16-4 вариантов', await coffee.locator('.calc-alt').count());
  L('J16-11 статус', await flat(coffee.locator('.calc-status')));
  L('J16-5 калькулятор', await flat(coffee.locator('.od-cost')), '· главное', await flat(coffee.locator('.calc-main')));
  L('J16-7 шкала', await coffee.locator('.calc-form [role=slider]').first().getAttribute('aria-valuemax'), '· ввод', (await vals(coffee))[0], '·', await flat(coffee.locator('.limit-scale')));
  await shot(coffee, 'J16-4-5-calc-overdraft', true);
});
await step('R3', async () => {
  const field = coffee.locator('.calc-form input').first();
  for (const v of ['', 'абв', '-5', '250 000', '12,7', '999999999999999']) {
    await field.fill(v); await field.blur(); await coffee.waitForTimeout(900);
    L('J16-R3 ввод', JSON.stringify(v), '→', (await vals(coffee))[0], '· кнопки', (await coffee.locator('.calc-summary button').allInnerTexts()).join(' | '));
  }
  // Быстрая смена параметров: на экране — ответ на последние
  for (const v of ['100000', '300000', '450000']) await field.fill(v);
  await coffee.waitForTimeout(1500);
  L('J16-R3 быстрая смена', (await coffee.locator('.calc-summary button').allInnerTexts()).join(' | '));
});
await step('R3-apply', async () => {
  const p = await login('coffee', 'Анна Смирнова', 'Владелец');
  await p.goto(B + '/app/apply/overdraft?amount=300000'); await p.waitForTimeout(2500);
  const f = p.locator('.apply-fields input').first(); await f.fill(''); await f.pressSequentially('450000', { delay: 60 }); await f.blur(); await p.waitForTimeout(1500);
  L('J16-R3 заявка: стёрли и набрали 450000 →', await f.inputValue(), '· шкала', await p.locator('.apply-fields [role=slider]').first().getAttribute('aria-valuemax'));
});
await step('8', async () => {
  const p = await login('logistics', 'Игорь Белов', 'Генеральный директор');
  await p.goto(B + '/app/simulator?product=growth'); await p.waitForTimeout(2500); L('J16-8 growth напрямую', JSON.stringify(await vals(p)));
  await p.goto(B + '/app/simulator?product=overdraft'); await p.waitForTimeout(2500); L('J16-8 overdraft', JSON.stringify(await vals(p)));
  await p.locator('.calc-products').getByText('На развитие').first().click(); await p.waitForTimeout(2000); L('J16-8 growth после овердрафта', JSON.stringify(await vals(p)));
  await shot(p, 'J16-8-term-kept');
});
await step('6', async () => {
  const p = await login('factory', 'Марина Ларина', 'Финансовый директор');
  await p.goto(B + '/app/simulator?product=overdraft&amount=5000000&term=12'); await p.waitForTimeout(3500); await shot(p, 'J16-6-calc-factory-5m', true);
  // Пути подачи — карточки выбора, кнопка одна: её подпись меняется с выбором
  const cta = p.locator('.calc-summary button:not([role=radio])');
  const routes = await p.locator('.calc-summary [role=radio]').count();
  const labels = [];
  for (let i = 0; i < Math.max(routes, 1); i++) { if (routes) await p.locator('.calc-summary [role=radio]').nth(i).click(); labels.push(await cta.first().innerText()); }
  L('J16-6 кнопки', labels.join(' | '));
  for (const i of labels.keys()) {
    await p.goto(B + '/app/simulator?product=overdraft&amount=5000000&term=12'); await p.waitForTimeout(3000);
    if (routes) await p.locator('.calc-summary [role=radio]').nth(i).click();
    await cta.first().click(); await p.waitForTimeout(2000);
    L('J16-6', labels[i], '→', new URL(p.url()).pathname + new URL(p.url()).search, '· поле', await p.locator('.apply-fields input').first().inputValue());
    L('J16-5 заявка', await flat(p.locator('.apply-estimate')));
    if (i === labels.length - 1) await shot(p, 'J16-6-apply-amount-changed', true);
  }
});
const submit = async (inn, b) => {
  const [, t] = await j('POST', `/companies/${inn}/session`, { password: 'alfa-demo' }); const tok = t.accessToken;
  const [s, a] = await j('POST', `/companies/${inn}/applications`, { purpose: 'Запас', collateral: false, umbrella: false, ...b, consents: { creditBureau: true, personalData: true, taxData: true }, source: 'MANUAL' }, tok);
  if (s !== 201) throw new Error(JSON.stringify(a));
  let x = a; const get = async () => ([, x] = await j('GET', `/companies/${inn}/applications/${a.id}`, null, tok));
  for (let i = 0; i < 40 && !['APPROVED', 'COUNTER_OFFER', 'MANUAL_REVIEW', 'REJECTED'].includes(x.status); i++) { await wait(700); await get(); }
  return { id: a.id, tok, status: () => x.status, disburse: async () => { await j('POST', `/companies/${inn}/applications/${a.id}/offer/accept`, {}, tok); await j('POST', `/companies/${inn}/applications/${a.id}/sign`, {}, tok); for (let i = 0; i < 20 && x.status !== 'DISBURSED'; i++) { await wait(700); await get(); } } };
};
await step('2-9', async () => {
  const inn = '6316159084'; const last = (c) => c.points.filter((x) => x.isForecast).at(-1).balance;
  const od = await submit(inn, { product: 'OVERDRAFT', amount: 600000, termMonths: 12 });
  const [, before] = await j('GET', `/companies/${inn}/cashflow`, null, od.tok);
  await od.disburse();
  const [, after] = await j('GET', `/companies/${inn}/cashflow`, null, od.tok);
  L('J16-9 прогноз до и после овердрафта', last(before), last(after), '· разрыв', JSON.stringify(after.gap ?? null), '· coverage', JSON.stringify(after.coverage ?? null));
  const p = await login('logistics', 'Игорь Белов', 'Генеральный директор');
  await p.goto(B + '/app/applications/' + od.id); await p.waitForTimeout(3000);
  L('J16-2 ВолгаТранс, разрыва нет', await flat(p.locator('.stack .card').first())); await shot(p, 'J16-2-overdraft-gap-closed', true);
});
await step('2-coffee', async () => {
  const od = await submit('165552601875', { product: 'OVERDRAFT', amount: 500000, termMonths: 12 });
  await coffee.goto(B + '/app/applications/' + od.id); await coffee.waitForTimeout(6000);
  L('J16-5 оферта', od.status(), await flat(coffee.locator('.od-cost').first())); await shot(coffee, 'J16-5-offer', true);
  await od.disburse(); await coffee.goto(B + '/app/applications/' + od.id); await coffee.waitForTimeout(3000);
  L('J16-2 кофейня, разрыв есть', await flat(coffee.locator('.stack .card').first()));
});
await step('3', async () => {
  const ex = await submit('6316159084', { product: 'EXPRESS', amount: 500000, termMonths: 24, purpose: 'Закупка товара' }); await ex.disburse();
  const p = await login('logistics', 'Игорь Белов', 'Генеральный директор'); await p.goto(B + '/app/applications/' + ex.id); await p.waitForTimeout(3000);
  L('J16-3', ex.status(), 'обещание предупредить:', /предупредим|сдвинуть/.test(await p.locator('main').innerText()) ? 'ЕСТЬ' : 'нет'); await shot(p, 'J16-3-after-disbursement', true);
});
await step('1-10', async () => {
  const app = await submit('5260913900', { product: 'OVERDRAFT', amount: 1000000, termMonths: 12, purpose: 'Зарплата и налоги' });
  const p = await bank('analyst'); await p.goto(B + '/backoffice/' + app.id); await p.waitForTimeout(2500);
  await p.getByText('Предложить другие условия').first().click(); const n = p.locator('.uw-terms input');
  await n.nth(0).fill('500000'); await n.nth(2).fill('25'); await p.waitForTimeout(1500);
  L('J16-1 экран аналитика', await flat(p.locator('.uw-terms')));
  await p.locator('.uw-terms').screenshot({ path: `${OUT}J16-1-counteroffer-form-${SFX}.png` });
  await n.nth(2).fill('24'); await p.waitForTimeout(1500);
  L('J16-10 ставка 24%', await flat(p.locator('.uw-terms .gated-reason')), '· кнопка неактивна', await p.locator('.uw-terms button').getAttribute('aria-disabled'));
  await p.locator('.uw-terms').screenshot({ path: `${OUT}J16-10-min-rate-${SFX}.png` });
  const tokens = []; for (const l of ['analyst', 'analyst2']) tokens.push((await j('POST', '/backoffice/login', { login: l, password: 'alfa-demo' }))[1].accessToken);
  const d = { verdict: 'COUNTER_OFFER', comment: 'проверка', amount: 500000, termMonths: 12, rate: 0.25 }; let r;
  for (const t of tokens) { const [s, x] = await j('POST', `/backoffice/applications/${app.id}/decision`, d, t); if (s === 200) r = x; }
  L('J16-1 оферта сервера', r.status, JSON.stringify(r.decision.offer));
});
await br.close();
fs.writeFileSync(process.env.RAW || '../raw/after-j16.txt', log.join('\n') + '\n');
