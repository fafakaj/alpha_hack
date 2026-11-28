// WEB_URL=http://localhost:23000 node scripts/agent_browser.mjs
// Отдельный демостенд с seed. Нужны playwright и Chromium. Снимки — в SCREEN_DIR, по умолчанию во временном каталоге.
import assert from 'node:assert/strict';
import { mkdir, mkdtemp, readFile, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createRequire } from 'node:module';

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_PATH || 'playwright');
const base = (process.env.WEB_URL || 'http://localhost:3000').replace(/\/$/, '');
const bankBase = (process.env.BANK_URL || 'http://localhost:3001').replace(/\/$/, '');
const dir = process.env.SCREEN_DIR || (await mkdtemp(join(tmpdir(), 'alfa-agent-browser-')));
await mkdir(dir, { recursive: true });
const browser = await chromium.launch({
  headless: process.env.HEADED !== 'true',
  args: ['--force-renderer-accessibility', ...(process.env.HEADED === 'true' && process.platform === 'linux' ? ['--ozone-platform=x11'] : [])],
  ...(process.env.CHROMIUM_BIN ? { executablePath: process.env.CHROMIUM_BIN } : {}),
});
const contexts = [];
const failures = [];
const axeSource = process.env.AXE_PATH ? await readFile(process.env.AXE_PATH, 'utf8') : null;
async function actor() {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, locale: 'ru-RU', reducedMotion: 'reduce' });
  contexts.push(context);
  const page = await context.newPage();
  page.setDefaultTimeout(30000);
  page.on('pageerror', (e) => failures.push(e.message));
  return page;
}
// verifies: J15-R5
async function shot(page, name) {
  await page.screenshot({ path: join(dir, `${name}.png`), fullPage: true, animations: 'disabled' });
  if (!axeSource || name.startsWith('failed-') || (!name.startsWith('J4-') && !new URL(page.url()).pathname.startsWith('/agent'))) return;
  if (!(await page.evaluate(() => Boolean(window.axe)))) await page.evaluate(axeSource);
  const report = await page.evaluate(async () => {
    const results = await window.axe.run(document, {
      runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'] },
    });
    return {
      route: location.pathname,
      width: innerWidth,
      version: results.testEngine.version,
      passed: results.passes.length,
      incomplete: results.incomplete.length,
      violations: results.violations.map((v) => ({
        id: v.id,
        impact: v.impact,
        help: v.help,
        nodes: v.nodes.map((n) => ({ target: n.target, summary: n.failureSummary })),
      })),
    };
  });
  await writeFile(join(dir, `${name}-axe.json`), JSON.stringify(report, null, 2) + '\n');
  const blocking = report.violations.filter((v) => ['critical', 'serious'].includes(v.impact)).map((v) => v.id);
  assert.deepEqual(blocking, [], `${name}: нарушения доступности ${blocking.join(', ')}`);
}
async function fits(page) {
  const size = await page.evaluate(() => ({ layout: document.documentElement.scrollWidth, viewport: innerWidth }));
  assert(size.layout <= size.viewport + 1, `Горизонтальная прокрутка ${size.layout}px при ${size.viewport}px`);
}
async function checkAgentScreen(page, name) {
  for (const width of [390, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    await fits(page);
    await shot(page, name + '-' + width);
  }
}

async function post(page, endsWith, trigger) {
  const [response] = await Promise.all([
    page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname.endsWith(endsWith)),
    trigger(),
  ]);
  assert(response.ok(), `${endsWith}: HTTP ${response.status()} ${response.ok() ? '' : await response.text()}`);
  if (response.status() !== 204) return response.json();
}
async function tick(box) {
  if (!(await box.isChecked())) {
    await box.focus();
    await box.press('Space');
  }
  assert(await box.isChecked(), 'Не отмечено согласие');
}
async function submitClientLogin(page) {
  await page.goto(base + '/start');
  await page.getByRole('button', { name: /Кофейня.*Зерно/ }).click();
  await page.getByRole('button', { name: 'Далее', exact: true }).click();
  const onboarding = page.locator('section').filter({ has: page.getByRole('heading', { name: 'Последний шаг' }) });
  for (const box of await onboarding.getByRole('checkbox').all()) await tick(box);
  await onboarding.getByRole('button', { name: 'Открыть кабинет' }).click();
  await page.waitForURL(/\/app\/?$/);
}
const agent = await actor();
const client = await actor();
const bank = await actor();
const inn = '165552601875';
const credentials = { agent: process.env.AGENT2_LOGIN || 'demin', password: process.env.AGENT2_PASSWORD || 'alfa-demo' };
const purpose = `Кофемашина для стойки ${Date.now()}`;
let mandate;
let revoked = false;
let agentName;
async function endMandate() {
  await client.goto(base + '/app/agents');
  const card = client
    .locator('article')
    .filter({ hasText: agentName })
    .filter({ has: client.getByRole('button', { name: /Отозвать доступ|Отклонить запрос/ }) });
  await card.getByRole('button', { name: /Отозвать доступ|Отклонить запрос/ }).click();
  await card.waitFor({ state: 'detached' });
}
try {
  const entries = [
    [base + '/', 'лендинг'],
    [base + '/app/start', 'клиент'],
    [base + '/agent/', 'агент'],
    [bankBase + '/backoffice/', 'банк'],
  ];
  const visitor = await actor();
  for (const [url, name] of entries) {
    await visitor.goto(url);
    if (name === 'лендинг') await visitor.getByRole('button', { name: 'Перейти', exact: true }).click();
    await visitor.locator('h1').first().waitFor();
    for (const width of [390, 1440]) {
      await visitor.setViewportSize({ width, height: 900 });
      await fits(visitor);
      await shot(visitor, `J4-${name}-${width}`);
    }
  }
  await visitor.context().close();
  await agent.goto(base + '/agent');
  await agent.getByLabel('Логин', { exact: true }).fill(credentials.agent);
  await agent.getByLabel('Пароль', { exact: true }).fill(credentials.password);
  await agent.getByRole('button', { name: 'Войти', exact: true }).click();
  await agent.getByRole('heading', { name: 'Задачи и заявки' }).waitFor();
  await agent.reload();
  await agent.getByRole('heading', { name: 'Задачи и заявки' }).waitFor();
  await fits(agent);
  await shot(agent, 'J8-agent-1440');
  await agent.setViewportSize({ width: 390, height: 844 });
  await fits(agent);
  await shot(agent, 'J8-agent-390');
  await agent.setViewportSize({ width: 1440, height: 900 });
  await agent.getByRole('link', { name: 'Клиенты', exact: true }).click();
  // Войти клиентом до создания тестового мандата, чтобы finally смог отозвать его при сбое.
  await submitClientLogin(client);
  await agent.getByLabel('ИНН клиента').fill(inn);
  mandate = await post(agent, '/agent/mandates', () => agent.getByRole('button', { name: 'Отправить запрос' }).click());
  agentName = mandate.agentName;
  assert.equal(mandate.status, 'PENDING');
  await client.goto(base + '/app/agents');
  const pending = client
    .locator('article')
    .filter({ hasText: agentName })
    .filter({ has: client.getByRole('button', { name: 'Подтвердить доступ' }) });
  await post(client, `/mandates/${mandate.id}/confirm`, () =>
    pending.getByRole('button', { name: 'Подтвердить доступ' }).click(),
  );
  await agent.goto(`${base}/agent/clients/${inn}`);
  await agent.getByText(/Регион: Казань/).waitFor();
  await checkAgentScreen(agent, 'client-profile');
  await agent.getByRole('link', { name: 'Новая заявка' }).click();
  await agent.getByText(/Регион: Казань/).waitFor();
  await agent.getByText(/ОКВЭД 56\.10/).waitFor();
  await checkAgentScreen(agent, 'draft-editor');
  const proposalPanel = agent
    .locator('section.card')
    .filter({ has: agent.getByRole('heading', { name: 'Подготовить условия с ассистентом' }) });
  await proposalPanel.getByLabel('Что нужно клиенту').fill('Нужно 450 тыс. рублей на оборудование на 24 месяца');
  const proposal = await post(agent, `/clients/${inn}/proposals`, () =>
    proposalPanel.getByRole('button', { name: 'Предложить условия' }).click(),
  );
  assert.equal(proposal.level, 2);
  assert.equal(proposal.applicationId ?? null, null);
  await proposalPanel.getByRole('heading', { name: 'Предложение ассистента' }).waitFor();
  await shot(agent, 'J18-agent-proposal');
  const prepared = await post(agent, `/proposals/${proposal.id}/confirm`, () =>
    proposalPanel.getByRole('button', { name: 'Подтвердить и создать черновик' }).click(),
  );
  assert.equal(prepared.status, 'DRAFT');
  const undo = agent.getByRole('button', { name: 'Отменить создание' });
  await undo.waitFor();
  await shot(agent, 'J18-agent-confirmed');
  agent.once('dialog', (dialog) => dialog.accept());
  const undone = await post(agent, `/proposals/${proposal.id}/undo`, () => undo.click());
  assert.equal(undone.status, 'CANCELLED');
  await agent.goto(`${base}/agent/clients/${inn}/new`);
  const draftForm = agent.locator('form').filter({ has: agent.getByRole('heading', { name: 'Новая заявка', exact: true }) });
  await draftForm.getByLabel('Цель кредита').fill(purpose);
  await draftForm.getByLabel('Продукт', { exact: true }).selectOption('EXPRESS');
  await draftForm.getByLabel('Сумма, ₽', { exact: true }).fill('450000');
  await draftForm.getByLabel('Срок, месяцев').fill('24');
  const draft = await post(agent, `/clients/${inn}/applications`, () =>
    draftForm.getByRole('button', { name: 'Сохранить черновик' }).click(),
  );
  assert.equal(draft.status, 'DRAFT');
  const draftUrl = `${base}/agent/clients/${inn}/applications/${draft.id}`;
  await agent.waitForURL(draftUrl);
  const docsGate = agent.locator('li').filter({ has: agent.getByText('Комплект документов', { exact: true }) });
  await docsGate.getByText(/Предупреждение/).waitFor();
  await checkAgentScreen(agent, 'draft-before-upload');
  const fileField = agent.locator('#agent-upload input[type=file]');
  const upload = agent.locator('#agent-upload').getByRole('button', { name: 'Загрузить', exact: true });
  await agent.bringToFront();
  await fileField.focus();
  await agent.keyboard.press('Tab');
  assert(await upload.evaluate(el => el === document.activeElement));
  assert(await upload.isDisabled());
  assert.match(await upload.getAttribute('aria-describedby'), /agent-upload-help/);
  const send = agent.getByRole('button', { name: 'Отправить клиенту', exact: true });
  // Подпись у кнопки меняется, когда допроверятся остальные проверки редакции: ждём её, а не читаем сразу (P15)
  await agent.waitForFunction(
    el => /подтвердите предупреждения/.test(document.getElementById(el.getAttribute('aria-describedby'))?.innerText ?? ''),
    await send.elementHandle(), { timeout: 30_000 });
  await agent.getByRole('checkbox', { name: 'Я ознакомился с предупреждениями' }).focus();
  await agent.keyboard.press('Tab');
  assert(await send.evaluate(el => el === document.activeElement));
  assert(await send.isDisabled());
  assert.match(await send.evaluate(el => document.getElementById(el.getAttribute('aria-describedby')).innerText), /подтвердите предупреждения/);
  await send.press('Enter');
  await agent.waitForURL(draftUrl);

  await fileField.setInputFiles({ name: 'invoice.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.7 invoice') });
  await post(agent, `/applications/${draft.id}/documents`, () =>
    agent.locator('#agent-upload').getByRole('button', { name: 'Загрузить', exact: true }).click(),
  );
  await docsGate.getByText(/Пройдено/).waitFor();
  await shot(agent, 'J17-agent-checked');
  const warnings = agent.getByRole('checkbox', { name: 'Я ознакомился с предупреждениями' });
  if (await warnings.count()) await warnings.check();
  const sent = await post(agent, `/applications/${draft.id}/send`, () =>
    agent.getByRole('button', { name: 'Отправить клиенту', exact: true }).click(),
  );
  assert.equal(sent.status, 'AWAITING_CLIENT');

  const clientUrl = `${base}/app/applications/${draft.id}`;
  await client.goto(clientUrl);
  const approvals = client.getByRole('group', { name: 'Ваши согласия' });
  await approvals.waitFor();
  await shot(client, 'J8-client-review');
  for (const box of await approvals.getByRole('checkbox').all()) await tick(box);
  const confirmed = await post(client, `/applications/${draft.id}/confirm`, () =>
    client.getByRole('button', { name: 'Подтвердить и отправить в банк' }).click(),
  );
  assert.equal(confirmed.status, 'SUBMITTED');

  await bank.goto(`${bankBase}/backoffice/${draft.id}`);
  await bank.locator('input[autocomplete=username]').fill(process.env.UNDERWRITER_LOGIN || 'analyst');
  await bank.locator('input[autocomplete=current-password]').fill(process.env.UNDERWRITER_PASSWORD || 'alfa-demo');
  await bank.getByRole('button', { name: 'Войти', exact: true }).click();

  await bank.getByText(`Агентский канал · ${agentName}`, { exact: false }).waitFor();
  await shot(bank, 'J8-bank-card');

  await client.getByRole('button', { name: 'Принять условия', exact: true }).click({ timeout: 60000 });
  await tick(client.getByRole('checkbox', { name: /С условиями и графиком платежей ознакомлен/ }));
  await post(client, `/applications/${draft.id}/sign`, () =>
    client.getByRole('button', { name: 'Подписать договор', exact: true }).click(),
  );
  await agent.goto(draftUrl);
  await agent.getByText('Кредит: Действует', { exact: true }).waitFor({ timeout: 60000 });
  await agent.getByRole('link', { name: 'Вознаграждение', exact: true }).click();
  const paid = agent.locator('section').filter({ has: agent.getByRole('heading', { name: /^Начислено/ }) });
  const credit = paid.locator('li').filter({ has: agent.getByRole('link', { name: draft.number, exact: true }) });
  await credit.waitFor({ timeout: 60000 });
  const amount = Number((await credit.locator('b').innerText()).replace(/[^\d]/g, ''));
  assert.equal(amount, 2250, 'За выдачу 450 000 ₽ должно быть начислено 2 250 ₽');
  await shot(agent, 'J8-agent-commission');
  await endMandate();
  revoked = true;
  await agent.goto(draftUrl);
  await agent.getByText(/Для просмотра нужен действующий доступ/).waitFor();
  assert.deepEqual(failures, []);
  console.log(`Сценарий трёх ролей пройден. ${draft.number}. Снимки: ${dir}`);
} catch (error) {
  for (const [role, page] of Object.entries({ agent, client, bank })) {
    console.error(`${role}: ${page.url()}`);
    await shot(page, `failed-${role}`).catch(() => {});
    console.error(
      (
        await page
          .locator('main')
          .innerText({ timeout: 800 })
          .catch(() => '')
      ).slice(-1200),
    );
  }
  throw error;
} finally {
  if (mandate && !revoked && client.url().includes('/app')) {
    await endMandate().catch(() => console.error(`Тестовый доступ ${mandate.id} остался на стенде`));
  }
  await Promise.all(contexts.map((c) => c.close()));
  await browser.close();
}
