import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { test, expect, devLogin, useTenant, OWNER } from './fixtures';

// Barrierefreiheit: axe-core prüft die Hauptseiten nach WCAG 2.1 A/AA. Schwere Verstöße (serious, critical)
// lassen den Test scheitern; leichtere stehen als Anhang im Bericht.
const pages = ['/', '/keys', '/rollout', '/register', '/batches', '/audit', '/tenants', '/users', '/platform', '/agents', '/passkey'];

async function scan(page: Page, name: string) {
  // Animationen (Logo, Glow) abwarten, damit Farbkontraste stabil gemessen werden.
  await page.waitForTimeout(300);
  const result = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze();
  const summary = result.violations.map((v) => `${v.impact} ${v.id}: ${v.help} (${v.nodes.length}x) – ${v.nodes.slice(0, 3).map((n) => n.target.join(' ')).join(' | ')}`);
  await test.info().attach(`axe-${name}`, { body: summary.join('\n') || 'keine Funde', contentType: 'text/plain' });
  const severe = result.violations.filter((v) => v.impact === 'serious' || v.impact === 'critical');
  expect(severe.map((v) => `${v.id}: ${v.help} – ${v.nodes.slice(0, 3).map((n) => n.target.join(' ')).join(' | ')}`), `axe auf ${name}`).toEqual([]);
}

test('Anmeldeseite ist barrierefrei', async ({ page }) => {
  await page.goto('/login');
  await expect(page.getByText('Entwicklungs-Anmeldung')).toBeVisible();
  await scan(page, 'login');
});

for (const path of pages) {
  test(`Barrierefreiheit ${path}`, async ({ page, request }) => {
    await devLogin(page, OWNER);
    await useTenant(page, request);
    await page.goto(path);
    await expect(page.locator('h1').first()).toBeVisible();
    await scan(page, path);
  });
}
