import { defineConfig, type PreviewServer, type ViteDevServer } from 'vite';
import react from '@vitejs/plugin-react';

// Без @types/node: конфиг читается Node, но типы проекта — браузерные
const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env ?? {};

// Четыре приложения — четыре сборки (J4): APP=landing|client|agent|bank, все сразу — npm run build.
// dist/public — публичный вход, dist/bank — банковский (J11): кода бэк-офиса на публичном входе нет
const APPS = {
  landing: { html: 'index.html', out: 'public' },
  client: { html: 'app/index.html', out: 'public' },
  agent: { html: 'agent/index.html', out: 'public' },
  bank: { html: 'backoffice/index.html', out: 'bank' },
};
const name = (env.APP ?? 'landing') as keyof typeof APPS;
const app = APPS[name];
if (!app) throw new Error(`APP=${name}: есть ${Object.keys(APPS).join(', ')}`);

/** Глубокие ссылки и F5 при разработке: у каждого приложения своя страница, как в nginx */
function serveApps(server: ViteDevServer | PreviewServer) {
  server.middlewares.use((incoming, res, next) => {
    // Проект проверяет браузерные типы без @types/node. HTTP-поля доступны в Connect при запуске Vite.
    const req = incoming as typeof incoming & { url?: string; headers: { accept?: string } };
    const answer = res as unknown as { writeHead(code: number, headers: Record<string, string>): void; end(): void };
    const [path, query] = (req.url ?? '').split('?');
    if (path === '/start') {
      answer.writeHead(308, { Location: `/app/start${query ? `?${query}` : ''}` });
      return answer.end();
    }
    const page = /^\/(app|agent|backoffice)(?:\/|$)/.exec(path)?.[1];
    if (page && req.headers.accept?.includes('text/html')) req.url = `/${page}/index.html`;
    next();
  });
}

export default defineConfig({
  plugins: [react(), { name: 'apps-html', configureServer: serveApps, configurePreviewServer: serveApps }],
  build: {
    outDir: `dist/${app.out}`,
    emptyOutDir: false,
    assetsDir: `assets/${name}`,
    rolldownOptions: { input: app.html },
  },
  server: {
    port: 5173,
    host: true,
    // API бэкенда (docker compose: http://localhost:8088, другой — через API_TARGET). В проде тот же путь проксирует nginx
    proxy: { '/api': { target: env.API_TARGET ?? 'http://localhost:8088', changeOrigin: true } },
  },
});
