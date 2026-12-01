import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { readFileSync } from 'node:fs'

// The single source of the version the UI displays (login page, sidebar footer) is
// package.json — injected at build time so it can never drift from the release tag.
const version = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')).version

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), tailwindcss()],
  define: {
    __APP_VERSION__: JSON.stringify(version),
  },
  // 127.0.0.1, not localhost: the API binds 127.0.0.1 explicitly (scripts/*.ps1), while Node can
  // resolve localhost to ::1 first and then fail to proxy in a clean CI runner.
  server: {
    proxy: {
      '/api': 'http://127.0.0.1:5027',
      '/hubs': { target: 'http://127.0.0.1:5027', ws: true },
    },
  },
  // `vite preview` (serving a built dist) does NOT inherit server.proxy — without this, every
  // /api and /hubs call through the preview server hits the static fallback instead of the API
  // and the app times out on «امروز» (found the hard way 2026-11-11). Keep both in sync.
  preview: {
    proxy: {
      '/api': 'http://127.0.0.1:5027',
      '/hubs': { target: 'http://127.0.0.1:5027', ws: true },
    },
  },
})
