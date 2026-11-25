import type { PreviewServer, ViteDevServer } from 'vite';
import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

// Без @types/node: конфиг читается Node, но типы проекта — браузерные
const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env ?? {};

function serveAppEntry(server: ViteDevServer | PreviewServer) {
  server.middlewares.use((incoming, _res, next) => {
    // Проект проверяет браузерные типы без @types/node. HTTP-поля доступны в Connect при запуске Vite.
    const req = incoming as typeof incoming & { url?: string; headers: { accept?: string } };
    if (req.headers.accept?.includes('text/html')) {
      const path = req.url?.split('?')[0] ?? '';
      if (path === '/start') {
        const res = _res as typeof _res & { writeHead(code: number, headers: Record<string, string>): void; end(): void };
        res.writeHead(308, { Location: '/app/start' + (req.url ?? '').slice(path.length) });
        res.end();
        return;
      }
      const entry = /^\/(agent|app|backoffice)(?:\/|$)/.exec(path);
      if (entry) req.url = '/' + entry[1] + '/index.html';
    }
    next();
  });
}

export default defineConfig({
  test: {
    coverage: {
      provider: 'v8',
      include: ['src/shared/**/*.{ts,tsx}'],
      thresholds: { lines: 80 },
      reporter: ['text-summary', 'json-summary', 'lcov'],
    },
  },
  plugins: [react(), {
    name: 'app-entries',
    configureServer: serveAppEntry,
    configurePreviewServer: serveAppEntry,
  }],
  build: { manifest: true, rolldownOptions: { input: ['index.html', 'app/index.html', 'agent/index.html', 'backoffice/index.html'] } },
  server: {
    port: 5173,
    host: true,
    // API бэкенда (docker compose: http://localhost:8088, другой — через API_TARGET). В проде тот же путь проксирует nginx
    proxy: { '/api': { target: env.API_TARGET ?? 'http://localhost:8088', changeOrigin: true } },
  },
});
