import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readdirSync } from 'node:fs';
import { readdir, readFile } from 'node:fs/promises';
import { test } from 'node:test';
import { join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import ts from 'typescript';

const frontend = fileURLToPath(new URL('..', import.meta.url));

test('responsive.css stays frozen', async () => {
  const css = await readFile(join(frontend, 'src', 'responsive.css'));
  assert.equal(
    createHash('sha256').update(css).digest('hex'),
    '6d2068d1cd74e7323202491aecfecc8c1aa8e83c279ac56b5d414d6ae2f7c7f2',
  );
});

test('tsconfig files never declare path aliases', () => {
  const names = readdirSync(frontend)
    .filter((name) => /^tsconfig(\..+)?\.json$/.test(name))
    .sort();
  assert.ok(names.length > 0, 'no tsconfig*.json found under frontend/');
  const parseHost = {
    ...ts.sys,
    onUnRecoverableConfigFileDiagnostic: (diagnostic) => {
      throw new Error(ts.flattenDiagnosticMessageText(diagnostic.messageText, '\n'));
    },
  };
  for (const name of names) {
    const filePath = join(frontend, name);
    const parsed = ts.getParsedCommandLineOfConfigFile(filePath, undefined, parseHost);
    assert.ok(parsed, `${name}: could not parse tsconfig`);
    for (const diagnostic of parsed.errors) {
      assert.fail(`${name}: ${ts.flattenDiagnosticMessageText(diagnostic.messageText, '\n')}`);
    }
    assert.equal(parsed.options.paths, undefined, `${name} sets compilerOptions.paths`);
    assert.equal(parsed.options.baseUrl, undefined, `${name} sets compilerOptions.baseUrl`);
  }
});

const storagePattern = /\b(localStorage|sessionStorage|indexedDB)\b|document\.cookie/;

const listSources = async (dir, root = dir) => {
  const entries = await readdir(dir, { withFileTypes: true });
  const files = [];
  for (const entry of entries) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) files.push(...(await listSources(path, root)));
    else if (
      entry.isFile() &&
      entry.name.endsWith('.ts') &&
      !entry.name.endsWith('.spec.ts') &&
      relative(root, path).split(sep).join('/') !== 'test-cleanup.ts'
    ) {
      files.push(path);
    }
  }
  return files;
};

test('browser storage stays inside the reviewed allowlist', async () => {
  const srcDir = join(frontend, 'src');
  const offenders = [];
  for (const file of await listSources(srcDir)) {
    if (storagePattern.test(await readFile(file, 'utf8'))) {
      offenders.push(relative(frontend, file).split(sep).join('/'));
    }
  }
  offenders.sort();
  assert.deepEqual(offenders, [
    'src/app/core/auth.ts',
    'src/app/core/pwa.ts',
    'src/app/core/screen-lock-storage.ts',
    'src/app/core/session-sync.ts',
    'src/app/features/agenda/agenda.store.ts',
    'src/app/features/cash-register/cash-movement-recovery.ts',
    'src/app/features/online-booking/patient-portal-session-sync.ts',
    'src/app/features/online-booking/public-booking-draft.ts',
    'src/app/features/sales/sale-recovery.ts',
  ]);
});
