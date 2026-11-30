import js from '@eslint/js';
import globals from 'globals';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';
import tseslint from 'typescript-eslint';

export default tseslint.config(
  { ignores: ['dist', 'node_modules'] },
  {
    extends: [js.configs.recommended, ...tseslint.configs.recommended],
    files: ['**/*.{ts,tsx}'],
    languageOptions: {
      ecmaVersion: 2022,
      globals: globals.browser,
    },
    plugins: {
      'react-hooks': reactHooks,
      'react-refresh': reactRefresh,
    },
    rules: {
      ...reactHooks.configs.recommended.rules,
      'react-refresh/only-export-components': [
        'warn',
        { allowConstantExport: true, allowExportNames: ['useAuth'] },
      ],
    },
  },
  {
    files: ['src/components/ui/**/*.{ts,tsx}'],
    rules: {
      'react-refresh/only-export-components': 'off',
    },
  },
  {
    files: ['src/**/*.{ts,tsx}'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          paths: [
            {
              name: 'antd',
              message: 'Ant Design has been removed; use shadcn/ui components instead.',
            },
            {
              name: '@formily/antd-v5',
              message: '@formily/antd-v5 has been removed; use shadcn/ui components instead.',
            },
          ],
          patterns: [
            {
              group: ['antd/*'],
              message: 'Ant Design has been removed; use shadcn/ui components instead.',
            },
            {
              group: ['@ant-design/*'],
              message: 'Ant Design has been removed; use shadcn/ui components instead.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/shared/**/*.{ts,tsx}'],
    languageOptions: {
      globals: {
        ...globals.es2022,
      },
    },
    rules: {
      'no-restricted-imports': [
        'error',
        {
          paths: [
            { name: 'react', message: 'src/shared must stay UI-framework agnostic.' },
            { name: 'react-dom', message: 'src/shared must stay UI-framework agnostic.' },
            { name: 'react-router-dom', message: 'src/shared must stay UI-framework agnostic.' },
            { name: 'antd', message: 'src/shared must not import antd.' },
            { name: '@formily/antd-v5', message: 'src/shared must not import @formily/antd-v5.' },
          ],
          patterns: [
            { group: ['react/*'], message: 'src/shared must not import react.' },
            { group: ['react-dom/*'], message: 'src/shared must not import react-dom.' },
            { group: ['@ant-design/*'], message: 'src/shared must not import @ant-design/*.' },
            { group: ['antd/*'], message: 'src/shared must not import antd/*.' },
          ],
        },
      ],
      'no-restricted-globals': [
        'error',
        { name: 'window', message: 'src/shared must not use browser global window.' },
        { name: 'document', message: 'src/shared must not use browser global document.' },
        { name: 'localStorage', message: 'src/shared must not use localStorage.' },
        { name: 'sessionStorage', message: 'src/shared must not use sessionStorage.' },
        { name: 'navigator', message: 'src/shared must not use navigator.' },
        { name: 'location', message: 'src/shared must not use location.' },
        { name: 'history', message: 'src/shared must not use history.' },
      ],
    },
  },
);
