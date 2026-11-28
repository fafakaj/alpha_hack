// verifies: J4-R6
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { build, preview } from 'vite';

const { chromium } = createRequire(import.meta.url)('playwright');
const directory = await mkdtemp(join(tmpdir(), 'demo-profiles-'));
const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_BIN });
try {
  process.env.VITE_DEMO_CONTROLS = 'false';
  for (const flag of ['false', 'true']) {
    process.env.VITE_DEMO = flag;
    const outDir = join(directory, flag);
    await build({ build: { outDir }, logLevel: 'error' });
    const server = await preview({ build: { outDir }, preview: { host: '127.0.0.1', port: 0 } });
    try {
      const page = await browser.newPage();
      await page.addInitScript(() => {
        const inn = '7707083893';
        const persona = { id: inn, shortName: 'Тестовый клиент', user: { name: 'Анна', role: 'Владелица' },
          company: { inn, name: 'Тестовый клиент', registeredAt: '2020-01-01', industry: 'retail' } };
        localStorage.setItem('alfa-vovremya-session', JSON.stringify({
          personaId: inn, registeredPersona: persona, userName: persona.user.name, role: persona.user.role,
        }));
        sessionStorage.setItem('alfa-vovremya-client-tokens', JSON.stringify({
          [inn]: { token: 'local-profile-test', expiresAt: Date.now() + 600000 },
        }));
      });
      await page.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
      for (const path of ['/app/applications', '/backoffice/']) {
        await page.goto('http://127.0.0.1:' + server.httpServer.address().port + path);
        const ready = path.startsWith('/app') ? page.getByRole('button', { name: 'Выйти', exact: true })
          : page.getByRole('heading', { name: 'Вход для сотрудников банка' });
        await ready.waitFor();
        assert.equal(await page.locator('.demo-bar').count(), Number(flag === 'true'), path);
        if (flag === 'true') {
          const roles = page.getByRole('group', { name: 'Роль' });
          for (const name of ['Кабинет клиента', 'Бэк-офис банка']) {
            assert(await roles.getByRole('button', { name, exact: true }).isVisible());
          }
        }
        assert.equal(await page.getByRole('button', { name: 'Сбросить данные' }).count(), 0);
      }
      await page.close();
      console.log('VITE_DEMO=' + flag + ' — клиент и банк проверены');
    } finally {
      await server.close();
    }
  }
} finally {
  await browser.close();
  await rm(directory, { recursive: true, force: true });
}
