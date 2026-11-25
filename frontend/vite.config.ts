import { defineConfig, type PreviewServer, type ViteDevServer } from 'vite';
import react from '@vitejs/plugin-react';

// Без @types/node: конфиг читается Node, но типы проекта — браузерные
const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env ?? {};

function serveAgentEntry(server: ViteDevServer | PreviewServer) {
  server.middlewares.use((incoming, _res, next) => {
    // Проект проверяет браузерные типы без @types/node. HTTP-поля доступны в Connect при запуске Vite.
    const req = incoming as typeof incoming & { url?: string; headers: { accept?: string } };
    if (req.headers.accept?.includes('text/html') && /^\/agent(?:\/|$)/.test(req.url?.split('?')[0] ?? ''))
      req.url = '/agent/index.html';
    next();
  });
}

export default defineConfig({
  plugins: [react(), {
    name: 'agent-html',
    configureServer: serveAgentEntry,
    configurePreviewServer: serveAgentEntry,
  }],
  build: { rolldownOptions: { input: ['index.html', 'agent/index.html'] } },
  server: {
    port: 5173,
    host: true,
    // API бэкенда (docker compose: http://localhost:8088, другой — через API_TARGET). В проде тот же путь проксирует nginx
    proxy: { '/api': { target: env.API_TARGET ?? 'http://localhost:8088', changeOrigin: true } },
  },
});
