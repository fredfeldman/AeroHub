import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
// Leaflet's stylesheet, then shared app styles; each feature imports its own on top.
import 'leaflet/dist/leaflet.css'
import './styles/base.css'
import App from './App.tsx'
import { ErrorBoundary } from './ErrorBoundary.tsx'

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ErrorBoundary>
      <App />
    </ErrorBoundary>
  </StrictMode>,
)
