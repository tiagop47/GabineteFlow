import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import {
  BindingType,
  LiteralMap,
  LiteralPrimitive,
  RecursiveAstVisitor,
  TmplAstRecursiveVisitor,
  parseTemplate,
} from '@angular/compiler';
import postcss from 'postcss';
import ts from 'typescript';

const root = fileURLToPath(new URL('../..', import.meta.url));
const args = process.argv.slice(2);
const revision = args.find((arg) => !arg.startsWith('--'));
const fixedPathDirs =
  process.platform === 'win32'
    ? [
        'C:\\Program Files\\Git\\cmd',
        'C:\\Program Files (x86)\\Git\\cmd',
        ...(process.env['LOCALAPPDATA']
          ? [`${process.env['LOCALAPPDATA']}\\Programs\\Git\\cmd`]
          : []),
        'C:\\ProgramData\\chocolatey\\bin',
        'C:\\Windows\\System32',
      ]
    : [
        '/usr/local/bin',
        '/usr/bin',
        '/bin',
        '/opt/homebrew/bin',
        '/usr/local/sbin',
        '/usr/sbin',
        '/sbin',
      ];
const gitEnv = {
  ...process.env,
  PATH: fixedPathDirs.join(process.platform === 'win32' ? ';' : ':'),
};
const git = (...args) => execFileSync('git', args, { cwd: root, encoding: 'utf8', env: gitEnv });
const read = (file) =>
  revision
    ? git('show', `${revision}:${file}`)
    : readFileSync(new URL(`../../${file}`, import.meta.url), 'utf8');

const sourceFiles = revision
  ? git('ls-tree', '-r', '--name-only', revision, '--', 'frontend/src/app', 'frontend/e2e')
  : git(
      'ls-files',
      '--cached',
      '--others',
      '--exclude-standard',
      '--',
      'frontend/src/app',
      'frontend/e2e',
    );
const historicalStyles = revision
  ? git('ls-tree', '-r', '--name-only', revision, '--', 'frontend/src').split('\n')
  : [];
const legacy = new Set();
for (const name of ['styles.css', 'styles-components.css', 'responsive.css']) {
  const file = `frontend/src/${name}`;
  const exists = revision
    ? historicalStyles.includes(file)
    : existsSync(new URL(`../../${file}`, import.meta.url));
  if (!exists) continue;
  postcss.parse(read(file)).walkRules(({ selector }) => {
    for (const [, token] of selector.matchAll(/\.([a-z][\w-]*)/g)) legacy.add(token);
  });
}

const uses = [];
for (const file of new Set(sourceFiles.trim().split('\n'))) {
  if (!/\.(html|ts)$/.test(file)) continue;
  // App specs assert on classes without rendering them; e2e specs are real usage.
  if (file.startsWith('frontend/src/app/') && file.endsWith('.spec.ts')) continue;
  const source = read(file);
  const lineOf = (offset) => source.slice(0, offset).split('\n').length;
  const record = (value, offset) => {
    for (const name of value.split(/\s+/)) {
      if (legacy.has(name)) {
        uses.push({ file, line: lineOf(offset), name });
      }
    }
  };
  // E2E files hold selectors, not templates: `.foo` tokens inside strings are class uses.
  const recordSelector = (value, offset) => {
    for (const [, name] of value.matchAll(/\.([a-zA-Z][\w-]*)/g)) {
      if (legacy.has(name)) uses.push({ file, line: lineOf(offset), name });
    }
  };
  class ClassExpressionVisitor extends RecursiveAstVisitor {
    visitLiteralPrimitive(node) {
      if (node instanceof LiteralPrimitive && typeof node.value === 'string') {
        record(node.value, node.sourceSpan.start + this.offset);
      }
    }

    visitLiteralMap(node) {
      if (node instanceof LiteralMap) {
        node.keys.forEach(({ key }, i) =>
          record(key, node.values[i].sourceSpan.start + this.offset),
        );
      }
    }

    offset = 0;
  }
  const inspectTemplate = (template, offset) => {
    const parsed = parseTemplate(template, file);
    if (parsed.errors?.length) throw new Error(parsed.errors.join('\n'));
    class TemplateVisitor extends TmplAstRecursiveVisitor {
      visitTextAttribute({ name, value, sourceSpan }) {
        if (name === 'class') record(value, offset + sourceSpan.start.offset);
      }

      visitBoundAttribute({ name, type, value, sourceSpan }) {
        if (type === BindingType.Class) record(name, offset + sourceSpan.start.offset);
        if (['class', 'ngClass', 'className'].includes(name)) {
          const visitor = new ClassExpressionVisitor();
          visitor.offset = offset;
          value.visit(visitor);
        }
      }

      visitTemplate(node) {
        super.visitTemplate(node);
        node.templateAttrs.forEach((attribute) => attribute.visit(this));
      }
    }
    const visitor = new TemplateVisitor();
    parsed.nodes.forEach((node) => node.visit(visitor));
  };
  if (file.endsWith('.html')) {
    inspectTemplate(source, 0);
    continue;
  }

  if (file.startsWith('frontend/e2e/')) {
    const ast = ts.createSourceFile(file, source, ts.ScriptTarget.Latest, true);
    const visitStrings = (node) => {
      if (ts.isStringLiteralLike(node)) {
        recordSelector(node.text, node.getStart(ast) + 1);
        record(node.text, node.getStart(ast) + 1);
      }
      if (ts.isTemplateExpression(node)) {
        recordSelector(node.head.text, node.head.getStart(ast) + 1);
        node.templateSpans.forEach((span) =>
          recordSelector(span.literal.text, span.literal.getStart(ast) + 1),
        );
      }
      ts.forEachChild(node, visitStrings);
    };
    visitStrings(ast);
    continue;
  }

  const ast = ts.createSourceFile(file, source, ts.ScriptTarget.Latest, true);
  const visit = (node) => {
    if (ts.isPropertyAssignment(node)) {
      const { name, initializer } = node;
      const key = name.getText(ast).replace(/^['"]|['"]$/g, '');
      if (ts.isStringLiteralLike(initializer)) {
        const offset = initializer.getStart(ast) + 1;
        if (key === 'template') inspectTemplate(initializer.text, offset);
        if (
          ts.isPropertyAssignment(node.parent.parent) &&
          node.parent.parent.name.getText(ast) === 'host'
        ) {
          if (key === 'class') record(initializer.text, offset);
          if (key.startsWith('[class.')) record(key.slice(7, -1), offset);
        }
      }
    }
    ts.forEachChild(node, visit);
  };
  visit(ast);
}

const byFile = new Map();
for (const use of uses) {
  if (!byFile.has(use.file)) byFile.set(use.file, []);
  byFile.get(use.file).push(use);
}
if (args.includes('--json')) {
  console.log(JSON.stringify({ total: uses.length, uses }, null, 2));
} else {
  for (const [file, entries] of [...byFile].sort((a, b) => b[1].length - a[1].length)) {
    console.log(
      `${entries.length}\t${file}\t${entries.map(({ name, line }) => `${name}:${line}`).join(' ')}`,
    );
  }
  console.log(`Total: ${uses.length} uses in ${byFile.size} files`);
}
