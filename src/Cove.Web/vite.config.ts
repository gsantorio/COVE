import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The product's version has one home: Directory.Build.props at the top of the repository. About shows it.
// (The image build copies that file to the same place relative to this folder.)
const props = readFileSync(fileURLToPath(new URL('../../Directory.Build.props', import.meta.url)), 'utf8');
const version = /<Version>([^<]+)<\/Version>/.exec(props)?.[1];
if (!version) throw new Error('No <Version> in Directory.Build.props');

const target = process.env.COVE_API_TARGET ?? 'http://localhost:8080';
const proxy = Object.fromEntries(['/api', '/auth', '/health'].map((path) => [path, { target }]));

export default defineConfig({
  base: '/',
  plugins: [react(), tailwindcss()],
  define: { __APP_VERSION__: JSON.stringify(version) },
  // Keep every asset a same-origin file so a strict Content-Security-Policy works.
  build: { outDir: 'dist', assetsInlineLimit: 0, sourcemap: false },
  server: { proxy },
  preview: { proxy },
  test: {
    environment: 'jsdom',
    environmentOptions: { jsdom: { url: 'http://localhost:3000/' } },
    setupFiles: ['./src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    restoreMocks: true,
    // A fixed zone that is not UTC, so a test sees the difference between UTC and local time on every machine.
    env: { TZ: 'America/New_York' },
  },
});
