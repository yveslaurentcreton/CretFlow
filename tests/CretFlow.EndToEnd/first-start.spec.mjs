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

test('Settings shows the image version, and "Back up now" writes a backup', async ({ page }) => {
  await page.goto('/');
  await page.getByLabel('User name').fill(owner.userName);
  await page.getByLabel('Password').fill(owner.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Overview', level: 1 })).toBeVisible();

  await page.goto('/settings');
  await expect(page.getByRole('definition')).toHaveText(imageVersion());

  // In the same session, since each sign-in counts against the attempts allowed per minute. The backup is written
  // by the image's own user into its data volume, and the page names the file.
  const backups = page.getByRole('region', { name: 'Backups' });
  // The status region is known to assistive technology before the result arrives, so that the result is announced.
  await expect(backups.getByRole('status')).toHaveText('');
  await backups.getByRole('button', { name: 'Back up now' }).click();
  // The time stands alone when the backup is of today, and after its date when the day has just changed.
  await expect(backups.getByRole('status')).toHaveText(/^Backup cretflow-manual-\d{8}T\d{9}Z\.db written at (\d{1,2} \w{3}, )?\d\d:\d\d\.$/);
  await expect(backups.getByRole('alert')).toHaveCount(0);
});

test('the connections screen adds a Microsoft 365 and a Google connection up to the sign-in', async ({ page }) => {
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
  // Arriving at "App details" shows no field error: nothing was typed or sent yet (S-056). The focus goes with the step,
  // to its first field.
  await expect(wizard.getByLabel('Connection name')).toBeVisible();
  await expect(wizard.locator('.field-error, [aria-invalid="true"]')).toHaveCount(0);
  await expect(wizard.getByLabel('Connection name')).toBeFocused();

  // The redirect URIs come from the server, built from the public URL of this instance. At http://localhost the wizard
  // preselects Mobile and desktop, which returns here by itself and needs no secret; Web is one click away.
  await expect(wizard.getByRole('radio', { name: /^Mobile and desktop platform, no secret/ })).toBeChecked();
  await expect(wizard.locator('.copy-field code')).toHaveText('http://localhost/cretflow/oauth/callback');
  await expect(wizard.getByRole('textbox', { name: 'Client secret' })).toHaveCount(0);
  await expect(wizard.locator('.perms code')).toHaveText(['Calendars.ReadBasic', 'offline_access', 'openid', 'profile']);
  await wizard.getByRole('radio', { name: /^Web platform with a client secret/ }).check();
  await expect(wizard.locator('.copy-field code')).toHaveText(`http://localhost:${port}/oauth/callback`);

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

  // A click beside the dialog, on the scrim, leaves the focus outside it; Escape closes the dialog all the same.
  await page.locator('.scrim').click({ position: { x: 10, y: 10 } });
  await page.keyboard.press('Escape');
  await expect(wizard).toBeHidden();
  await expect(page.getByRole('row', { name: /Contoso/ })).toContainText('Pending');

  // The Google path, in the same session: each sign-in counts against the attempts allowed per minute.
  await page.getByRole('button', { name: 'Add connection' }).first().click();
  const google = page.getByRole('dialog', { name: 'Add connection' });
  // The card is the label around its radio.
  const googleCard = google.getByRole('radio', { name: /^Google/ });
  await google.locator('label', { has: page.getByRole('radio', { name: /^Google/ }) }).click();
  await expect(googleCard).toBeChecked();
  await google.getByRole('button', { name: 'Continue' }).click();
  await expect(google.getByLabel('Connection name')).toBeVisible();
  await expect(google.locator('.field-error, [aria-invalid="true"]')).toHaveCount(0);
  await expect(google.getByLabel('Connection name')).toBeFocused();

  // The redirect URI and the scopes come from the server; at localhost Google accepts the public redirect.
  await expect(google.getByText('Consent screen first.')).toBeVisible();
  await expect(google.locator('.copy-field code')).toHaveText(`http://localhost:${port}/oauth/callback`);
  await expect(google.getByRole('radio', { name: /^Let CretFlow create its own calendar/ })).toBeChecked();
  await expect(google.locator('.perms code')).toHaveText(['https://www.googleapis.com/auth/calendar.app.created']);
  await expect(google.locator('.scopes-label')).toContainText('also openid and email');

  await google.getByLabel('Connection name').fill('Personal Google');
  await google.getByLabel('Client ID').fill('000000000000-example.apps.googleusercontent.com');
  await google.getByRole('textbox', { name: 'Client secret' }).fill('synthetic-secret-1');
  await google.getByRole('button', { name: 'Continue' }).click();

  // The sign-in itself needs a real Google account; the test stops at its link.
  await expect(google.getByRole('heading', { name: 'Sign in to Google' })).toBeVisible();
  const googleSignIn = google.getByRole('link', { name: 'Sign in with Google' });
  await expect(googleSignIn).toHaveAttribute('target', '_blank');
  await expect(googleSignIn).toHaveAttribute('href', /^https:\/\/accounts\.google\.com\//);
  await expect(googleSignIn).toHaveAttribute('href', new RegExp(`redirect_uri=${encodeURIComponent(`http://localhost:${port}/oauth/callback`)}`));

  await expect(googleSignIn).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(google).toBeHidden();
  await expect(page.getByRole('row', { name: /Personal Google/ })).toContainText('Pending');
});
