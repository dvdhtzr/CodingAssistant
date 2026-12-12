import { defineConfig } from 'vite';
import { fileURLToPath } from 'node:url';

export default defineConfig({
  base: '/product/',
  build: {
    outDir: fileURLToPath(new URL('../CodingAssistant.Host/wwwroot/product/', import.meta.url)),
    emptyOutDir: true,
    sourcemap: false,
    rollupOptions: { input: fileURLToPath(new URL('./product.html', import.meta.url)) },
  },
});
