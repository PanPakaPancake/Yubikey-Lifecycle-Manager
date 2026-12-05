import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

// Unit-Tests der Web-Oberfläche: npm test (läuft auch in der CI). Browser-Tests der ganzen App: tests/e2e.
export default defineConfig({
  plugins: [react()],
  test: { environment: 'jsdom', include: ['src/**/*.test.{ts,tsx}'] },
});
