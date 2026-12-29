import tseslint from 'typescript-eslint';
import angular from 'angular-eslint';
export default tseslint.config(
  {
    ignores: [
      'dist/**',
      'node_modules/**',
      '.angular/**',
      'playwright-report/**',
      'test-results/**',
    ],
  },
  {
    files: ['src/**/*.ts'],
    extends: [...tseslint.configs.recommended, ...angular.configs.tsRecommended],
    processor: angular.processInlineTemplates,
    rules: {
      '@angular-eslint/prefer-on-push-component-change-detection': 'error',
      '@angular-eslint/component-selector': [
        'error',
        { type: 'element', prefix: 'gf', style: 'kebab-case' },
      ],
    },
  },
  {
    // Ratchet: functions above complexity 15 are errors; the count can only shrink.
    files: ['src/**/*.ts'],
    ignores: ['src/**/*.spec.ts'],
    rules: { complexity: ['error', 15] },
  },
  {
    // Strict architectural layer boundaries between core, layout, domain, shared and features.
    files: ['src/app/core/**/*.ts'],
    ignores: ['src/app/core/**/*.spec.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['../*/features/*', '../*/features/**', '../features/*', '../features/**'],
              message: 'Layer violation: core/ must never import from features/.',
            },
            {
              group: ['../*/layout/*', '../*/layout/**', '../layout/*', '../layout/**'],
              message: 'Layer violation: core/ must never import from layout/.',
            },
            {
              group: ['../*/shared/*', '../*/shared/**', '../shared/*', '../shared/**'],
              message: 'Layer violation: core/ must never import from shared/.',
            },
            {
              group: ['../*/domain/*', '../*/domain/**', '../domain/*', '../domain/**'],
              message: 'Layer violation: core/ must never import from domain/.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/app/layout/**/*.ts'],
    ignores: ['src/app/layout/**/*.spec.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['../*/features/*', '../*/features/**', '../features/*', '../features/**'],
              message: 'Layer violation: layout/ must never import from features/.',
            },
            {
              group: ['../*/domain/*', '../*/domain/**', '../domain/*', '../domain/**'],
              message: 'Layer violation: layout/ must never import from domain/.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/app/domain/**/*.ts'],
    ignores: ['src/app/domain/**/*.spec.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: [
                '../*/features/*',
                '../*/features/**',
                '../features/*',
                '../features/**',
                '../*/layout/*',
                '../*/layout/**',
                '../layout/*',
                '../layout/**',
              ],
              message: 'Layer violation: domain/ must never import from features/ or layout/.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/app/shared/**/*.ts'],
    ignores: ['src/app/shared/ui/**/*.ts', 'src/app/shared/**/*.spec.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['../*/domain/*', '../*/domain/**', '../domain/*', '../domain/**'],
              message: 'Layer violation: shared/ must never import from domain/.',
            },
            {
              group: ['../*/features/*', '../*/features/**', '../features/*', '../features/**'],
              message: 'Layer violation: shared/ must never import from features/.',
            },
            {
              group: ['../*/layout/*', '../*/layout/**', '../layout/*', '../layout/**'],
              message: 'Layer violation: shared/ must never import from layout/.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/app/shared/ui/**/*.ts'],
    ignores: ['src/app/shared/ui/**/*.spec.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: [
                '../*/core/*',
                '../*/core/**',
                '../core/*',
                '../core/**',
                '../*/layout/*',
                '../*/layout/**',
                '../layout/*',
                '../layout/**',
                '../*/features/*',
                '../*/features/**',
                '../features/*',
                '../features/**',
                '../*/domain/*',
                '../*/domain/**',
                '../domain/*',
                '../domain/**',
              ],
              message: 'Layer violation: shared/ui/ primitives must stay domain-agnostic.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/app/features/**/*.ts'],
    ignores: ['src/app/features/**/*.spec.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['../*/layout/*', '../*/layout/**', '../layout/*', '../layout/**'],
              message: 'Layer violation: features/ must never import from layout/.',
            },
          ],
        },
      ],
    },
  },
  {
    // Specs share one jsdom per worker: never mock Dialog's lifecycle hook nor leave
    // HTMLDialogElement.prototype patched — test-cleanup.ts owns the global stub.
    files: ['src/**/*.spec.ts'],
    ignores: ['src/app/shared/dialog.spec.ts'],
    rules: {
      'no-restricted-syntax': [
        'error',
        {
          selector: "MemberExpression[property.name='ngAfterViewInit']",
          message:
            'Do not reference ngAfterViewInit in specs; Angular keeps the hook it first saw.',
        },
        {
          selector:
            "AssignmentExpression[left.object.object.name='HTMLDialogElement'][left.object.property.name='prototype'][left.property.name=/^(showModal|close)$/]",
          message:
            'Do not assign HTMLDialogElement.prototype.showModal/close; use vi.spyOn, restored by test-cleanup.ts.',
        },
      ],
    },
  },
  {
    files: ['src/**/*.html'],
    extends: [...angular.configs.templateRecommended, ...angular.configs.templateAccessibility],
  },
);
