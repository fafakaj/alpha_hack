// Снимки и проверки «после» по J5. Сбрасывает демо-данные: только на отдельном стенде.
import { chromium } from 'playwright';
import fs from 'node:fs';
const B = process.env.WEB_URL || 'http://localhost:3100', A = (process.env.API_URL || 'http://localhost:8188') + '/api/v1', OUT = process.env.OUT || './', SFX = process.env.SUFFIX || 'after';
const log = []; const L = (...x) => { console.log(...x); log.push(x.join(' ')); };
await fetch(A + '/demo/reset', { method: 'POST' }); await new Promise((r) => setTimeout(r, 9000));
const br = await chromium.launch();
const page = async (viewport = { width: 1440, height: 900 }) => { const p = await (await br.newContext({ viewport, locale: 'ru-RU', reducedMotion: 'reduce' })).newPage(); p.setDefaultTimeout(12000); p.on('pageerror', (e) => L('ОШИБКА СТРАНИЦЫ', e.message)); return p; };
const shot = async (p, n, full = false) => { await p.waitForTimeout(700); await p.screenshot({ path: `${OUT}${n}-${SFX}.png`, fullPage: full }); };
const step = async (n, f) => { try { await f(); } catch (e) { L('FAIL', n, String(e).split('\n')[0]); } };
const login = async (pid, user, role, vp) => { const p = await page(vp); await p.goto(B + '/start'); await p.evaluate(([personaId, userName, role]) => localStorage.setItem('alfa-vovremya-session', JSON.stringify({ personaId, userName, role })), [pid, user, role]); return p; };
const bank = async (l) => { const p = await page(); await p.goto(B + '/backoffice'); await p.waitForTimeout(1500); await p.locator('form input:not([type=checkbox]):not([type=password])').first().fill(l); await p.locator('input[type=password]').fill('alfa-demo'); await p.locator('form button[type=submit]').click(); await p.waitForTimeout(2500); return p; };
// Недоступные кнопки: текст, причина по aria-describedby, достаётся ли фокусом
const gates = (p) => p.locator('button[aria-disabled=true], main button:disabled').evaluateAll((x) => x.map((b) => { const id = b.getAttribute('aria-describedby'); b.focus(); return `${b.innerText.trim()} → ${id ? document.getElementById(id)?.innerText : 'НЕТ ПРИЧИНЫ'}${document.activeElement === b ? '' : ' (без фокуса)'}`; }));
await step('marketing', async () => {
  const p = await bank('marketing'); L('маркетинг после входа →', new URL(p.url()).pathname);
  for (const [u, n] of [['/backoffice', 'J5-marketing-redirect'], ['/backoffice/00000000-0000-0000-0000-000000000001', 'J5-marketing-card']]) { await p.goto(B + u); await p.waitForTimeout(2500); L('маркетинг', u, '→', new URL(p.url()).pathname, '·', (await p.locator('main').innerText()).replace(/\s+/g, ' ')); await shot(p, n); }
  await p.goto(B + '/backoffice/feed'); await p.waitForTimeout(1500); L('маркетинг, лента: выключателей недоступно', await p.locator('input[type=checkbox]:disabled').count());
});
await step('analyst', async () => {
  const p = await bank('analyst'); await p.locator('tbody a', { hasText: 'A-' }).first().click(); await p.waitForTimeout(2500);
  L('аналитик, карточка:', (await gates(p)).join(' | '), '· title у кнопок:', await p.locator('button[title]').count());
  await p.locator('button', { hasText: 'Запросить документы' }).click({ force: true }); L('нажали «Запросить документы»:', await p.locator('.gated-reason.pressed').innerText(), '· статус на экране:', (await p.locator('.page-head').innerText()).split('\n').pop()); await shot(p, 'J5-analyst-card', true);
  await p.goto(B + '/backoffice/feed'); await p.waitForTimeout(1500); L('аналитик, лента: пояснений у выключателей', await p.getByText('Меняет роль «Маркетинг»').count(), 'из', await p.locator('input[type=checkbox]:disabled').count()); await shot(p, 'J5-analyst-feed');
});
await step('apply', async () => {
  const p = await login('coffee', 'Анна Смирнова', 'Владелец'); await p.goto(B + '/app/apply/express'); await p.waitForTimeout(2000);
  for (let i = 0; i < 2; i++) { await p.getByRole('button', { name: 'Далее' }).click(); await p.waitForTimeout(700); }
  L('заявка, согласия:', (await gates(p)).join(' | '));
  await p.getByRole('button', { name: 'Отправить заявку' }).click({ force: true }); await p.waitForTimeout(500); L('нажали — осталась форма:', new URL(p.url()).pathname); await shot(p, 'J5-apply-disabled', true);
  const f = await login('factory', 'Марина Ларина', 'Финансовый директор'); await f.goto(B + '/app/apply/secured'); await f.waitForTimeout(2000);
  const v = f.locator('.collateral-fields input:not([type=radio])'); await v.fill(''); await f.waitForTimeout(700); L('заявка, залог без оценки:', (await gates(f)).join(' | '));
  const c = await login('construction', 'Клиент', 'Владелец'); await c.goto(B + '/app/products'); await c.waitForTimeout(2500); await c.locator('main .grid-3 button').first().click(); await c.waitForTimeout(3000); L('подбор, стройка:', (await gates(c)).join(' | ')); await shot(c, 'J5-products', true);
});
await step('onboarding', async () => { const p = await page({ width: 390, height: 844 }); await p.goto(B + '/start'); await p.waitForTimeout(1500); L('вход, 390 px:', (await gates(p)).join(' | ')); await shot(p, 'J5-onboarding-390'); });
await br.close();
fs.writeFileSync(process.env.RAW || '../raw/after-j5.txt', log.join('\n') + '\n');
