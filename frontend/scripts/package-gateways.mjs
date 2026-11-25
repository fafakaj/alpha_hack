import { copyFileSync, cpSync, mkdirSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';

const manifest = JSON.parse(readFileSync('dist/.vite/manifest.json', 'utf8'));

function packageGateway(name, entries) {
  const root = join('dist/gateways', name);
  mkdirSync(root, { recursive: true });
  cpSync('public', root, { recursive: true });
  const files = new Set(entries);
  const modules = new Set();
  function visit(id) {
    if (modules.has(id)) return;
    modules.add(id);
    const chunk = manifest[id];
    for (const asset of [chunk.file, ...(chunk.css ?? []), ...(chunk.assets ?? [])]) files.add(asset);
    for (const dependency of [...(chunk.imports ?? []), ...(chunk.dynamicImports ?? [])]) visit(dependency);
  }
  entries.forEach(visit);
  for (const file of files) {
    const target = join(root, file);
    mkdirSync(dirname(target), { recursive: true });
    copyFileSync(join('dist', file), target);
  }
}

packageGateway('public', ['index.html', 'app/index.html', 'agent/index.html']);
packageGateway('bank', ['backoffice/index.html']);
