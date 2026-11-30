import fs from 'node:fs';
import path from 'node:path';
import { defineConfig } from 'vitest/config';
import preact from '@preact/preset-vite';

function readAppVersion(): string {
  try {
    const repoRoot = path.resolve(__dirname, '..', '..');
    const props = fs.readFileSync(path.join(repoRoot, 'Directory.Build.props'), 'utf8');
    const major = props.match(/<VersionMajor>(\d+)<\/VersionMajor>/)?.[1] ?? '0';
    const minor = props.match(/<VersionMinor>(\d+)<\/VersionMinor>/)?.[1] ?? '1';
    const patch = fs.readFileSync(path.join(repoRoot, 'version.txt'), 'utf8').trim() || '1';
    return `${major}.${minor}.${patch}`;
  } catch {
    return '0.1.0';
  }
}

export default defineConfig({
  plugins: [preact()],
  define: {
    __APP_VERSION__: JSON.stringify(readAppVersion())
  },
  build: {
    outDir: './wwwroot/dist',
    emptyOutDir: false,
    sourcemap: false,
    rollupOptions: {
      input: {
        app: path.resolve(__dirname, 'src/frontend/app.entry.tsx')
      },
      output: {
        entryFileNames: 'js/[name].bundle.js',
        chunkFileNames: 'js/[name]-[hash].js',
        assetFileNames: 'assets/[name]-[hash][extname]'
      }
    }
  },
  test: {
    environment: 'node',
    include: ['src/frontend/**/*.test.{ts,tsx}'],
    exclude: ['tests/e2e/**', 'node_modules/**']
  }
});
