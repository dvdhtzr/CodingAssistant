// Lint configuration for Mission Control (Phase 0 guardrail, issue #244).
// Reporting only: `npm run lint` is not part of `npm run build` or the
// Test-CodingAssistant.ps1 gate until the Phase 1 cleanup brings the
// baseline to zero.
import js from '@eslint/js';
import tseslint from 'typescript-eslint';
import reactHooks from 'eslint-plugin-react-hooks';

export default tseslint.config(
  { ignores: ['dist/**', 'node_modules/**', 'tests/**'] },
  {
    files: ['src/**/*.{ts,tsx}'],
    extends: [js.configs.recommended, ...tseslint.configs.recommended],
    plugins: { 'react-hooks': reactHooks },
    rules: {
      ...reactHooks.configs.recommended.rules,
      // TypeScript already reports undefined identifiers.
      'no-undef': 'off',
    },
  },
);
