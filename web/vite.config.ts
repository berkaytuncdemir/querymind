/// <reference types="vitest" />
import react from '@vitejs/plugin-react';
import { defineConfig, loadEnv } from 'vite';

// The dev server proxies the API and the SignalR hub, so the browser talks to a single origin.
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '');
  const target = env.QUERYMIND_API_URL ?? 'http://localhost:5080';
  return {
    plugins: [react()],
    server: {
      port: 5173,
      proxy: {
        '/api': { target, changeOrigin: true },
        '/health': { target, changeOrigin: true },
        '/hubs': { target, changeOrigin: true, ws: true },
      },
    },
    build: {
      sourcemap: true,
      chunkSizeWarningLimit: 600,
      rollupOptions: {
        output: {
          // Long-lived vendor chunks: app changes do not invalidate the heavy libraries' cache entries.
          manualChunks: {
            react: ['react', 'react-dom'],
            flow: ['@xyflow/react'],
            charts: ['recharts'],
            signalr: ['@microsoft/signalr'],
          },
        },
        onwarn(warning, warn) {
          // @microsoft/signalr ships /*#__PURE__*/ annotations Rollup cannot place; harmless and not ours to fix.
          if (warning.code === 'INVALID_ANNOTATION' && warning.id?.includes('node_modules')) return;
          warn(warning);
        },
      },
    },
    test: {
      environment: 'node',
      include: ['src/**/*.test.ts'],
    },
  };
});
