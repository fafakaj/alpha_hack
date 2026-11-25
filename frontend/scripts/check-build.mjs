import assert from 'node:assert/strict';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import ts from 'typescript';

const src = resolve('src');
// verifies: J4-R1
function checkDirectory(dir) {
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) { checkDirectory(path); continue; }
    if (!/\.tsx?$/.test(path)) continue;
    const file = ts.createSourceFile(path, readFileSync(path, 'utf8'), ts.ScriptTarget.Latest, true);
    const owner = relative(src, path).split('/').slice(0, 2).join('/');
    function visit(node) {
      const dependency = ts.isImportDeclaration(node) || ts.isExportDeclaration(node) ? node.moduleSpecifier :
        ts.isCallExpression(node) && node.expression.kind === ts.SyntaxKind.ImportKeyword ? node.arguments[0] : null;
      if (dependency && ts.isStringLiteral(dependency) && dependency.text.startsWith('.')) {
        const target = relative(src, resolve(dirname(path), dependency.text)).split('/').slice(0, 2).join('/');
        assert(!target.startsWith('apps/') || owner === target, `${path} импортирует ${dependency.text}`);
      }
      ts.forEachChild(node, visit);
    }
    visit(file);
  }
}
checkDirectory(src);

const manifest = JSON.parse(readFileSync('dist/.vite/manifest.json', 'utf8'));
for (const entry of ['index.html', 'app/index.html', 'agent/index.html', 'backoffice/index.html']) {
  assert(manifest[entry]?.isEntry, entry);
}
const initial = new Set();
function include(id) {
  if (initial.has(id)) return;
  initial.add(id);
  for (const dep of manifest[id].imports ?? []) include(dep);
}
include('index.html');
const bytes = [...initial].reduce((sum, id) => sum + statSync(join('dist', manifest[id].file)).size, 0);
// verifies: J4-R3
assert(bytes <= 678000 * 0.4, `Лендинг загружает ${bytes} байт JS`);
console.log(`Лендинг: ${bytes} байт JS с зависимостями. Четыре входа, границы импортов проверены.`);
