import { defineConfig } from 'vite';
import { fileURLToPath } from 'node:url';

export default defineConfig({
  base: '/observatory/',
  build: {
    outDir: fileURLToPath(new URL('../CodingAssistant.Host/wwwroot/observatory/', import.meta.url)),
    emptyOutDir: true,
    sourcemap: false,
  },
});
