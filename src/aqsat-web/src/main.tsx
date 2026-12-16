import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { QueryClientProvider } from '@tanstack/react-query'
import './index.css'
// Floating layers (dialogs, menus, popups) get a frosted surface in dark mode. Must come
// after index.css: the rules read the same tokens and only win where nothing is set.
import './glass.css'
import App from './App.tsx'
import { ErrorBoundary } from './app/ErrorBoundary.tsx'
import { queryClient } from './lib/queryClient.ts'

// The shared QueryClient lives in lib/queryClient.ts (see that file for why) — imported here so the
// provider and the auth store's logout / org-switch both clear the same cache.

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ErrorBoundary>
      <QueryClientProvider client={queryClient}>
        <App />
      </QueryClientProvider>
    </ErrorBoundary>
  </StrictMode>,
)
