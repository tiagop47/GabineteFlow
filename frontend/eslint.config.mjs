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
    files: ['src/**/*.html'],
    extends: [...angular.configs.templateRecommended, ...angular.configs.templateAccessibility],
  },
);
