import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readdir, readFile } from 'node:fs/promises';
import { test } from 'node:test';
import { join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const frontend = fileURLToPath(new URL('..', import.meta.url));

test('responsive.css stays frozen', async () => {
  const css = await readFile(join(frontend, 'src', 'responsive.css'));
  assert.equal(
    createHash('sha256').update(css).digest('hex'),
    '6d2068d1cd74e7323202491aecfecc8c1aa8e83c279ac56b5d414d6ae2f7c7f2',
  );
});

// tsconfig files allow // and /* */ comments; strip them outside strings before parsing.
const stripJsonComments = (text) => {
  let out = '';
  let inString = false;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (inString) {
      out += ch;
      if (ch === '\\') out += text[++i] ?? '';
      else if (ch === '"') inString = false;
      continue;
    }
    if (ch === '"') {
      inString = true;
      out += ch;
    } else if (ch === '/' && text[i + 1] === '/') {
      while (i < text.length && text[i] !== '\n') i++;
      out += '\n';
    } else if (ch === '/' && text[i + 1] === '*') {
      i += 2;
      while (i < text.length && !(text[i] === '*' && text[i + 1] === '/')) i++;
      i++;
    } else {
      out += ch;
    }
  }
  return out;
};

test('tsconfig files never declare path aliases', async () => {
  for (const name of ['tsconfig.json', 'tsconfig.app.json', 'tsconfig.spec.json']) {
    const config = JSON.parse(stripJsonComments(await readFile(join(frontend, name), 'utf8')));
    assert.equal(config.compilerOptions?.paths, undefined, `${name} sets compilerOptions.paths`);
    assert.equal(
      config.compilerOptions?.baseUrl,
      undefined,
      `${name} sets compilerOptions.baseUrl`,
    );
  }
});

const storagePattern = /\b(localStorage|sessionStorage|indexedDB)\b|document\.cookie/;

const listSources = async (dir) => {
  const entries = await readdir(dir, { withFileTypes: true });
  const files = [];
  for (const entry of entries) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) files.push(...(await listSources(path)));
    else if (
      entry.isFile() &&
      entry.name.endsWith('.ts') &&
      !entry.name.endsWith('.spec.ts')
    ) {
      files.push(path);
    }
  }
  return files;
};

test('browser storage stays inside the reviewed allowlist', async () => {
  const appDir = join(frontend, 'src', 'app');
  const offenders = [];
  for (const file of await listSources(appDir)) {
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
