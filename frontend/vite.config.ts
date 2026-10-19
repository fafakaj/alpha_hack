import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    host: true,
    // API бэкенда (docker compose: http://localhost:8088). В проде тот же путь проксирует nginx
    proxy: { '/api': { target: 'http://localhost:8088', changeOrigin: true } },
  },
});
