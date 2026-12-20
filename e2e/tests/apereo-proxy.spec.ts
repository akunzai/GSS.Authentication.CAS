import { expect, test } from '@playwright/test';
import { loginWithCas, TEST_USERNAME } from '../support/helpers';

// Runs only in the `apereo` project, with the sample started with CAS__ProxyCallbackPath and
// CAS__SingleLogout (which turns on SaveTokens). See docs/agents/verification.md.
const PROTOCOL_VERSION = Number(process.env.CAS_PROTOCOL_VERSION || '3');

test.skip(PROTOCOL_VERSION < 2, 'CAS 1.0 has no proxy tickets');

test('a Proxy Granting Ticket buys a Proxy Ticket that validates as the user', async ({
  page,
  baseURL,
}) => {
  await page.goto('/Account/Login');
  expect(await loginWithCas(page, baseURL!)).toBe(true);

  await page.goto('/');
  await page.getByRole('link', { name: 'Try a Proxy Ticket' }).click();

  await expect(page.getByTestId('proxy-error')).toHaveCount(0);
  await expect(page.getByTestId('proxy-principal')).toHaveText(TEST_USERNAME);
  // The proxy chain names the callback CAS delivered the Proxy Granting Ticket to.
  await expect(page.getByTestId('proxy-chain')).toHaveText([
    `${new URL(baseURL!).origin}/proxy-callback-cas`,
  ]);
});
