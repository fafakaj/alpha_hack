// @ts-nocheck — Node-модули без @types/node
import { readFileSync, readdirSync } from 'node:fs';
import { dirname, join, normalize } from 'node:path';
import { describe, expect, it } from 'vitest';

const files = readdirSync('src', { recursive: true, encoding: 'utf8' })
  .filter((f) => /\.tsx?$/.test(f))
  .map((f) => join('src', f));

const source = (file: string) => readFileSync(file, 'utf8');
/** Только то, что попадёт в сборку: импорты типов исчезают */
const runtime = (file: string) => source(file).replace(/import type [^;]+;/g, '');

/** Куда ведут импорты файла, путь от src */
const imports = (file: string, code = source(file)) =>
  [...code.matchAll(/(?:from|import)\s*\(?\s*['"](\.[^'"]+)['"]/g)].map((m) => normalize(join(dirname(file), m[1])));

const appOf = (path: string) => /^src\/apps\/([^/]+)/.exec(path)?.[1];

describe('J4-R1: границы приложений', () => {
  it('всё лежит в apps/{landing,client,agent,bank} и shared', () => {
    expect(readdirSync('src').filter((f) => !f.startsWith('.')).sort()).toEqual(['apps', 'shared']);
    expect(readdirSync('src/apps').filter((f) => !f.startsWith('.')).sort()).toEqual(['agent', 'bank', 'client', 'landing']);
  });

  it('приложение не импортирует другое приложение', () => {
    const foreign = files.flatMap((f) => imports(f).filter((to) => appOf(f) && appOf(to) && appOf(to) !== appOf(f)).map((to) => `${f} → ${to}`));
    expect(foreign).toEqual([]);
  });

  it('shared не импортирует приложения', () => {
    expect(files.filter((f) => f.startsWith('src/shared')).flatMap((f) => imports(f).filter(appOf).map((to) => `${f} → ${to}`))).toEqual([]);
  });

  it('J4-R3: лендинг без роутера, стора, токенов и запросов к API', () => {
    const seen = new Set<string>();
    const walk = (f: string) => {
      if (seen.has(f)) return;
      seen.add(f);
      for (const to of imports(f, runtime(f))) {
        const file = files.find((x) => x === to || x === `${to}.ts` || x === `${to}.tsx`);
        if (file) walk(file);
      }
    };
    walk('src/apps/landing/main.tsx');
    const text = [...seen].map(runtime).join('\n');
    expect(seen.size).toBeGreaterThan(3);
    expect(text).not.toMatch(/react-router-dom|shared\/api|\/api\/v1|Authorization|-token'/);
    expect(text).not.toMatch(/\/backoffice/);
  });
});

describe('J4-R5: у каждого приложения свой ключ токена', () => {
  it('ключ хранения встречается только в своём приложении', () => {
    const keys = { client: 'alfa-vovremya-client-tokens', agent: 'alfa-vovremya-agent-token', bank: 'alfa-vovremya-bank-token' };
    for (const [app, key] of Object.entries(keys))
      expect(files.filter((f) => readFileSync(f, 'utf8').includes(key)).map(appOf)).toEqual([app]);
  });
});
