import baseConfig from './vite.config';
import { mergeConfig, defineConfig } from 'vitest/config';

export default mergeConfig(
  baseConfig,
  defineConfig({
    server: {
      port: 5274,
      strictPort: true,
      proxy: {
        '/api': {
          target: 'http://localhost:5100',
          changeOrigin: true,
        },
        '/swagger': {
          target: 'http://localhost:5100',
          changeOrigin: true,
        },
      },
    },
  }),
);
