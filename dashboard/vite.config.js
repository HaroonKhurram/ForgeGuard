import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig(({ mode }) => {
  // Set VITE_API_TARGET (e.g. http://localhost:5000) in .env.local to use the C# backend.
  const target = loadEnv(mode, process.cwd()).VITE_API_TARGET;
  return {
    plugins: [react()],
    server: target
      ? {
          proxy: {
            '/api': target,
            '/hubs': { target, ws: true },
          },
        }
      : {},
  };
});
