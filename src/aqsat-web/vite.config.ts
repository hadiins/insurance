import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { VitePWA } from 'vite-plugin-pwa'
import { readFileSync } from 'node:fs'

// The single source of the version the UI displays (login page, sidebar footer) is
// package.json — injected at build time so it can never drift from the release tag.
const version = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')).version

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
    // Installable shell only: the precache holds the built JS/CSS/fonts/icons, and nothing under
    // /api is ever cached, so an agent offline sees an error, never yesterday's balances.
    // manifest.json (not .webmanifest) because IIS on the shared host has no MIME map for it.
    VitePWA({
      registerType: 'autoUpdate',
      injectRegister: 'script',
      manifestFilename: 'manifest.json',
      includeAssets: ['favicon.png', 'apple-touch-icon.png'],
      manifest: {
        name: 'Credix | دفتر اقساط',
        short_name: 'دفتر اقساط',
        description: 'سررسید اقساط بیمه، یادآوری پیامکی و وصول مطالبات نمایندگی',
        lang: 'fa',
        dir: 'rtl',
        start_url: '/',
        scope: '/',
        display: 'standalone',
        background_color: '#ffffff',
        theme_color: '#072553',
        icons: [
          { src: '/pwa-192.png', sizes: '192x192', type: 'image/png' },
          { src: '/pwa-512.png', sizes: '512x512', type: 'image/png' },
          { src: '/pwa-maskable-512.png', sizes: '512x512', type: 'image/png', purpose: 'maskable' },
        ],
      },
      workbox: {
        globPatterns: ['**/*.{js,css,html,woff2,png,svg}'],
        maximumFileSizeToCacheInBytes: 5 * 1024 * 1024,
        navigateFallback: '/index.html',
        navigateFallbackDenylist: [/^\/api\//, /^\/hubs\//, /^\/health/, /^\/swagger/],
        runtimeCaching: [],
        cleanupOutdatedCaches: true,
        clientsClaim: true,
        skipWaiting: true,
      },
    }),
  ],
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
