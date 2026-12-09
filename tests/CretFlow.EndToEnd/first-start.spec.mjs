import { expect, test } from '@playwright/test';
import { imageVersion, setupCode } from './compose.mjs';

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
