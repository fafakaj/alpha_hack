import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// Без @types/node: конфиг читается Node, но типы проекта — браузерные
const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env ?? {};

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    host: true,
    // API бэкенда (docker compose: http://localhost:8088, другой — через API_TARGET). В проде тот же путь проксирует nginx
    proxy: { '/api': { target: env.API_TARGET ?? 'http://localhost:8088', changeOrigin: true } },
  },
});
