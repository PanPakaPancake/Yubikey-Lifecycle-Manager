import { test, expect, devLogin, chooseTenant, pairSimulatedAgent, insertFreshKey, e2eInfo, OPERATOR } from './fixtures';
import { readFile } from 'node:fs/promises';

// Kernablauf: Agent koppeln, Key für eine Person registrieren, PIN-Brief herunterladen, Key im Inventar.
test.describe.configure({ mode: 'serial' });

test('Agent koppeln', async ({ page, request }) => {
  await devLogin(page, OPERATOR);
  await pairSimulatedAgent(page, request);
  await page.reload();
  await expect(page.getByText('online', { exact: true }).first()).toBeVisible();
  expect((await e2eInfo(request)).agentConnected).toBeTruthy();
});

test('Key für Anna registrieren und PIN-Brief herunterladen', async ({ page, request }) => {
  const serial = 40_000_000 + Math.floor(Math.random() * 1_000_000);
  await insertFreshKey(request, serial);
  await devLogin(page, OPERATOR);
  if (!(await e2eInfo(request)).agentConnected) await pairSimulatedAgent(page, request);

  await page.goto('/register');
  await chooseTenant(page);
  await page.getByPlaceholder('Name, UPN oder Mail eintippen').fill('anna');
  await page.getByRole('button', { name: /Anna Beispiel/ }).click();

  // Schritt Key: der simulierte Agent meldet den eingesteckten Key.
  await expect(page.getByText(String(serial)).first()).toBeVisible();
  await page.getByRole('button', { name: 'Weiter' }).click();

  // Schritt Profil & Prüfung.
  await page.getByRole('button', { name: 'Prüfen' }).click();
  await page.getByRole('button', { name: 'Registrierung starten' }).click();

  // Fertig: PIN-Brief als PDF.
  await expect(page.getByText('Der Key ist für Anna Beispiel registriert.')).toBeVisible({ timeout: 45_000 });
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'PIN-Brief (PDF)' }).click();
  const pdf = await readFile(await (await download).path());
  expect(pdf.subarray(0, 4).toString('ascii')).toBe('%PDF');

  const info = await e2eInfo(request);
  expect(info.registered).toContain('u-anna');
  expect(info.key.pin, 'Der Key hat eine PIN bekommen').not.toBeNull();

  // Key-Detailseite.
  await page.getByRole('link', { name: 'Key ansehen' }).click();
  await expect(page.getByText('anna@contoso.com').first()).toBeVisible();
  await expect(page.getByText(String(serial)).first()).toBeVisible();
});

test('Key für Ben mit festgelegter PIN registrieren', async ({ page, request }) => {
  const serial = 41_000_000 + Math.floor(Math.random() * 1_000_000);
  await insertFreshKey(request, serial);
  await devLogin(page, OPERATOR);
  if (!(await e2eInfo(request)).agentConnected) await pairSimulatedAgent(page, request);

  await page.goto('/register');
  await chooseTenant(page);
  await page.getByPlaceholder('Name, UPN oder Mail eintippen').fill('ben');
  await page.getByRole('button', { name: /Ben Muster/ }).click();
  await expect(page.getByText(String(serial)).first()).toBeVisible();
  await page.getByRole('button', { name: 'Weiter' }).click();
  await page.getByRole('button', { name: 'Prüfen' }).click();

  // Standardmäßig aus: ohne Haken gilt die PIN aus dem Profil.
  const option = page.getByLabel('Key mit einer festgelegten PIN bereitstellen');
  await expect(option).not.toBeChecked();
  await option.check();
  const start = page.getByRole('button', { name: 'Registrierung starten' });
  await page.getByLabel('PIN', { exact: true }).fill('1234');
  await page.getByLabel('PIN wiederholen').fill('1234');
  await expect(page.getByText('Die PIN ist zu einfach')).toBeVisible();
  await expect(start).toBeDisabled();
  await page.getByLabel('PIN', { exact: true }).fill('582093');
  await page.getByLabel('PIN wiederholen').fill('582094');
  await expect(page.getByText('Die beiden PINs stimmen nicht überein.')).toBeVisible();
  await page.getByLabel('PIN wiederholen').fill('582093');
  await expect(start).toBeEnabled();
  await start.click();

  await expect(page.getByText('Der Key ist für Ben Muster registriert.')).toBeVisible({ timeout: 45_000 });
  expect((await e2eInfo(request)).key.pin).toBe('582093');
});

test('Inventar zeigt registrierte und selbst registrierte Keys', async ({ page }) => {
  await devLogin(page, OPERATOR);
  await page.goto('/keys');
  await expect(page.getByText('Anna Beispiel').first()).toBeVisible();
  // Carla hat ihren Key selbst in Entra registriert, er kam über den Sync ins Inventar.
  await expect(page.getByText('Carla Selbst').first()).toBeVisible();
});
