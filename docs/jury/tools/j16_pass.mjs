// Проход калькулятора и овердрафта в браузере: 5 компаний × 4 продукта (J16). Экран сверяем с ответом API, который он получил.
//   WEB_URL=http://localhost:3000 OUT=/tmp/j16 node docs/jury/tools/j16_pass.mjs   (нужен playwright, PLAYWRIGHT_PATH — если он не рядом)
import { createRequire } from 'node:module';
import { mkdir, writeFile } from 'node:fs/promises';

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_PATH || 'playwright');
const web = (process.env.WEB_URL || 'http://localhost:3000').replace(/\/$/, '');
const out = process.env.OUT || '/tmp/j16';
await mkdir(out, { recursive: true });
const browser = await chromium.launch();
const rows = [];
for (const persona of ['coffee', 'logistics', 'construction', 'retail', 'factory']) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, locale: 'ru-RU', reducedMotion: 'reduce' });
  const page = await context.newPage();
  const problems = [];
  page.on('pageerror', (e) => problems.push(e.message));
  page.on('console', (m) => m.type() === 'error' && !m.text().includes('422') && problems.push(m.text()));
  await page.goto(`${web}/app/start?as=${persona}`);
  await page.waitForURL('**/app');
  for (const product of ['overdraft', 'express', 'growth', 'secured']) {
    problems.length = 0;
    let answer = null;
    const seen = async (r) => {
      if (r.url().endsWith('/simulations') && r.request().method() === 'POST') answer = { status: r.status(), body: await r.json().catch(() => null) };
    };
    page.on('response', seen);
    await page.goto(`${web}/app/simulator?product=${product}`);
    await page.waitForLoadState('networkidle');
    await page.waitForTimeout(900);
    page.off('response', seen);
    const text = await page.locator('main').innerText();
    if (/NaN|undefined|Infinity|\[object/.test(text)) problems.push('мусор в тексте');
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth);
    if (overflow > 0) problems.push(`горизонтальная прокрутка ${overflow}px`);
    // 422 — отказ с объяснением (например, нет оценки залога): его текст обязан быть на экране
    if (answer?.status === 422 && !text.replace(/\s/g, '').includes(answer.body.detail.replace(/\s/g, '').replace(/\.$/, ''))) problems.push(`нет объяснения «${answer.body.detail}»`);
    if (!answer) problems.push('расчёта не было');
    const d = answer?.status === 200 ? answer.body : null;
    const digits = text.replace(/[\s  ]/g, '');
    // Ежемесячный платёж оферты, который прислал сервер, виден на экране тем же числом (у овердрафта — дневной процент и плата за лимит)
    const shown = d?.offer && !d.offer.revolving ? digits.includes(String(Math.round(d.offer.monthlyPayment))) : null;
    if (shown === false) problems.push(`платёж ${Math.round(d.offer.monthlyPayment)} из ответа не найден на экране`);
    await page.screenshot({ path: `${out}/${persona}-${product}.png` });
    rows.push({ persona, product, http: answer?.status ?? null, outcome: d?.outcome ?? null, amount: d?.offer?.amount ?? null, payment: d?.offer?.monthlyPayment ?? null, shown, problems: [...problems] });
  }
  await context.close();
}
await browser.close();
await writeFile(`${out}/j16-pass.json`, JSON.stringify(rows, null, 1) + '\n');
for (const r of rows) console.log(r.persona.padEnd(13), r.product.padEnd(10), String(r.http).padEnd(5), String(r.outcome).padEnd(14), String(r.amount ?? '—').padEnd(10), r.problems.join('; ') || 'ok');
process.exitCode = rows.some((r) => r.problems.length) ? 1 : 0;
