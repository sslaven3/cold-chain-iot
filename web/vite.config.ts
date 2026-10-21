import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// In dev, forward API and SignalR calls to Cargo.Api (dotnet run -> :8080).
// In production Caddy routes the same paths, so the app always uses relative URLs.
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      '/api': 'http://localhost:8080',
      '/swagger': 'http://localhost:8080',
      '/hubs': { target: 'http://localhost:8080', ws: true },
    },
  },
})
