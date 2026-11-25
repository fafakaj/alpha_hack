// Собирает приложения по одному: у каждого свой набор файлов, общих кусков между сборками нет (J4).
import { execFileSync } from 'node:child_process';
import { rmSync } from 'node:fs';

rmSync('dist', { recursive: true, force: true });
for (const app of ['landing', 'client', 'agent', 'bank']) {
  execFileSync(process.execPath, ['node_modules/vite/bin/vite.js', 'build'], { stdio: 'inherit', env: { ...process.env, APP: app } });
}
