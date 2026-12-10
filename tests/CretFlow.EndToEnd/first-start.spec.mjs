import { expect, test } from '@playwright/test';
import { imageVersion, port, setupCode } from './compose.mjs';

// The tests share one fresh instance and run in order: the first creates the owner.
test.describe.configure({ mode: 'serial' });

const owner = { displayName: 'Alex Example', userName: 'alex@example.com', password: 'example-password-1' };

test('first start, sign out, sign in and a reload on a deep route', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Create the owner account' })).toBeVisible();
  await expect(page.getByText('docker logs cretflow')).toBeVisible();

  // A code that is not the one in the log is refused at its field, and nothing is created.
  await page.getByLabel('Setup code').fill('K7QF-2MXP-9RTD-4HWN');
  await page.getByLabel('Your name').fill(owner.displayName);
  await page.getByLabel('User name').fill(owner.userName);
  await page.getByLabel('Password', { exact: true }).fill(owner.password);
  await page.getByLabel('Repeat password').fill(owner.password);
  await page.getByRole('button', { name: 'Create account and continue' }).click();
  await expect(page.getByRole('alert')).toHaveText('This setup code is not valid. Copy it again from the container log; a restart creates a new code.');
  await expect(page.getByLabel('Setup code')).toHaveAttribute('aria-invalid', 'true');

  await page.getByLabel('Setup code').fill(setupCode());
  await page.getByLabel('Your name').fill(owner.displayName);
  await page.getByLabel('User name').fill(owner.userName);
  await page.getByLabel('Password', { exact: true }).fill(owner.password);
  await page.getByLabel('Repeat password').fill(owner.password);
  await page.getByRole('button', { name: 'Create account and continue' }).click();
  await expect(page.getByRole('heading', { name: 'Overview', level: 1 })).toBeVisible();

  await page.getByRole('button', { name: `Owner menu, ${owner.displayName}` }).click();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();

  await page.getByLabel('User name').fill(owner.userName);
  await page.getByLabel('Password').fill(owner.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Overview', level: 1 })).toBeVisible();

  await page.goto('/settings/account');
  await page.reload();
  await expect(page.getByRole('heading', { name: 'Account', level: 1 })).toBeVisible();
  await expect(page.getByText(owner.userName)).toBeVisible();
});

test('the version in Settings is the image version', async ({ page }) => {
  await page.goto('/');
  await page.getByLabel('User name').fill(owner.userName);
  await page.getByLabel('Password').fill(owner.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Overview', level: 1 })).toBeVisible();

  await page.goto('/settings');
  await expect(page.getByRole('definition')).toHaveText(imageVersion());
});

test('the connections screen adds a connection up to the sign-in', async ({ page }) => {
  await page.goto('/connections');
  await page.getByLabel('User name').fill(owner.userName);
  await page.getByLabel('Password').fill(owner.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Connections', level: 1 })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'No connections yet' })).toBeVisible();

  await page.getByRole('button', { name: 'Add connection' }).first().click();
  const wizard = page.getByRole('dialog', { name: 'Add connection' });
  await expect(wizard).toBeVisible();
  await wizard.getByRole('button', { name: 'Continue' }).click();

  // The redirect URI comes from the server, built from the public URL of this instance.
  await expect(wizard.locator('.copy-field code')).toHaveText(`http://localhost:${port}/oauth/callback`);
  await expect(wizard.locator('.perms code')).toHaveText(['Calendars.ReadBasic', 'offline_access', 'openid', 'profile']);

  await wizard.getByLabel('Connection name').fill('Contoso');
  await wizard.getByLabel('Directory (tenant) ID').fill('00000000-0000-0000-0000-0000000000a1');
  await wizard.getByLabel('Application (client) ID').fill('00000000-0000-0000-0000-0000000000b1');
  await wizard.getByRole('textbox', { name: 'Client secret' }).fill('synthetic-secret-1');
  await wizard.getByRole('button', { name: 'Continue' }).click();

  // The sign-in itself needs a real tenant; the test stops at its link.
  await expect(wizard.getByRole('heading', { name: 'Sign in to Microsoft 365' })).toBeVisible();
  const signIn = wizard.getByRole('link', { name: 'Sign in with Microsoft' });
  await expect(signIn).toHaveAttribute('target', '_blank');
  await expect(signIn).toHaveAttribute('rel', /noopener/);
  await expect(signIn).toHaveAttribute('href', /^https:\/\/login\.microsoftonline\.com\//);

  await page.keyboard.press('Escape');
  await expect(wizard).toBeHidden();
  await expect(page.getByRole('row', { name: /Contoso/ })).toContainText('Pending');
});
