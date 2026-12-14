import { expect, test } from '@playwright/test';
import { casServerUrlBase } from '../support/cas-server';
import { loginWithCas, verifyHomePageAnonymously } from '../support/helpers';

// Runs only in the `apereo` project, with the sample started with CAS__SingleLogout=true.
// Logging out at the CAS server, not at the sample, leaves the sample's cookie in the browser:
// only the back-channel logoutRequest CAS sends can end that session.
test('logging out at the CAS server ends the sample session', async ({ page, baseURL }) => {
  await page.goto('/Account/Login');
  expect(await loginWithCas(page, baseURL!)).toBe(true);
  await page.goto('/');
  await expect(page.getByRole('button', { name: 'Logout' })).toBeVisible();

  await page.goto(`${casServerUrlBase()}/logout`);

  await page.goto('/');
  await verifyHomePageAnonymously(page);
});
