import { readFile, readdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const file = path.join(root, 'postman/GabineteFlow_API_Tests.postman_collection.json');
const collection = JSON.parse(await readFile(file, 'utf8'));
const requests = [];
const scripts = [];
function walk(node, prefix = '') {
  for (const event of node.event || []) {
    const source = event.script?.exec?.join('\n') || '';
    new vm.Script(source, { filename: `${prefix}:${event.listen}` });
    scripts.push(source);
  }
  for (const item of node.item || []) {
    const name = `${prefix}/${item.name}`;
    if (item.request) {
      const request = item.request;
      const url = typeof request.url === 'string' ? request.url : request.url.raw;
      if (!url.startsWith('{{baseUrl}}/')) throw new Error(`${name}: URL must use baseUrl`);
      if (
        !item.event?.some((e) => e.listen === 'test' && /pm\.test/.test(e.script.exec.join('\n')))
      )
        throw new Error(`${name}: missing assertion`);
      if (request.body?.mode === 'raw' && request.body.options?.raw?.language === 'json')
        JSON.parse(request.body.raw.replace(/\{\{[^}]+\}\}/g, '0'));
      requests.push({
        name,
        method: request.method,
        url: url.replace('{{baseUrl}}', '').split('?')[0],
      });
    }
    walk(item, name);
  }
}
walk(collection);
const environment = JSON.parse(
  await readFile(path.join(root, 'postman/local.postman_environment.json'), 'utf8'),
);
for (const variable of environment.values)
  if (/password|token/i.test(variable.key) && variable.value)
    throw new Error(`Environment contains a literal secret: ${variable.key}`);

const controllers = path.join(root, 'backend/src/GabineteFlow.Api/Controllers');
const operations = [];
for (const name of (await readdir(controllers)).filter((x) => x.endsWith('.cs')).sort()) {
  const source = await readFile(path.join(controllers, name), 'utf8');
  const route = source.match(/\[Route\("([^"]+)"\)\]/)?.[1];
  if (!route) continue;
  for (const match of source.matchAll(/\[Http(Get|Post|Put|Delete|Patch)(?:\("([^"]*)"\))?\]/g)) {
    const suffix = match[2] || '';
    const url = suffix.startsWith('~/')
      ? suffix.slice(1)
      : '/' + route + (suffix ? '/' + suffix : '');
    const pattern = '^' + url.replace(/\{[^}]+\}/g, '[^/]+') + '$';
    const method = match[1].toUpperCase();
    const matches = requests.filter((r) => r.method === method && new RegExp(pattern).test(r.url));
    operations.push({ method, url, covered: matches.length > 0, count: matches.length });
  }
}
const covered = operations.filter((x) => x.covered).length;
const report = [
  '# Cobertura da coleção Postman',
  '',
  `Gerado por \`npm run test:api:check -- --write\`. ${requests.length} pedidos; ${covered}/${operations.length} operações dos controllers da API clínica representadas.`,
  '',
  'Este inventário compara método e rota; não mede cobertura de código nem prova todos os cenários de negócio. Pedidos negativos também representam uma rota. Healthchecks e a API do painel administrativo não entram no denominador.',
  '',
  '| Método | Rota | Pedidos |',
  '| --- | --- | ---: |',
  ...operations.map((o) => `| ${o.method} | \`${o.url}\` | ${o.count || '—'} |`),
  '',
  'Os testes de volume, restauro, migrações e falhas de fornecedores continuam nas suites próprias. Os percursos XD que exigem uma integração configurada são identificados no README. A coleção de stress é uma carga sequencial; as corridas paralelas funcionais estão identificadas na coleção principal.',
  '',
].join('\n');
if (process.argv.includes('--write'))
  await writeFile(path.join(root, 'postman/COVERAGE.md'), report);
console.log(
  `Valid JSON, ${scripts.length} JavaScript scripts parsed, ${requests.length} requests with assertions.`,
);
console.log(`Controller operations represented: ${covered}/${operations.length}.`);
for (const operation of operations.filter((x) => !x.covered))
  console.log(`Missing: ${operation.method} ${operation.url}`);
if (covered !== operations.length) process.exitCode = 1;
