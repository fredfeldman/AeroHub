import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    // Loopback only: the proxy forwards to an API with no authentication (it can start
    // decoders and change settings), so the dev server must not be reachable from the LAN.
    host: '127.0.0.1',
    port: 5173,
    proxy: {
      '/api': 'http://localhost:5157',
      '/hubs': {
        target: 'http://localhost:5157',
        ws: true,
      },
    },
  },
})
