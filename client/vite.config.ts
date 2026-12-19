/// <reference types="vitest/config" />
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  test: {
    // Component tests need a DOM; jsdom provides it.
    environment: 'jsdom',
    globals: true,
    // Runs before each test file: extends expect with jest-dom matchers.
    setupFiles: ['./src/test/setup.ts'],
  },
})
