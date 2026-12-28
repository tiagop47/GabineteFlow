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
    // Ratchet: functions above complexity 15 are warnings and package.json caps their count.
    // When you simplify one, lower --max-warnings so the debt can only shrink.
    files: ['src/**/*.ts'],
    ignores: ['src/**/*.spec.ts'],
    rules: { complexity: ['error', 15] },
  },
  {
    // Strict architectural layer boundaries (core -> never features/layout/shared; layout -> never features; shared/ui -> pure).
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
              ],
              message: 'Layer violation: shared/ui/ primitives must stay domain-agnostic.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/**/*.html'],
    extends: [...angular.configs.templateRecommended, ...angular.configs.templateAccessibility],
  },
);
