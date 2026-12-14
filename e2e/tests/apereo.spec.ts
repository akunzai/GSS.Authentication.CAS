import { expect, test, type Page } from '@playwright/test';
import { loginWithCas, TEST_USERNAME } from '../support/helpers';

// Runs only in the `apereo` project: the basic sample against Apereo CAS, which
// releases the stub attributes cn and email (.devcontainer/cas/config/cas.properties).
// The sample must be started with the same CAS__ProtocolVersion as CAS_PROTOCOL_VERSION.
const PROTOCOL_VERSION = Number(process.env.CAS_PROTOCOL_VERSION || '3');

const NAME_IDENTIFIER = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier';
const EMAIL = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress';
const NAME = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name';

/** Reads the claims list the sample's home page renders, keyed by claim type. */
async function readClaims(page: Page): Promise<Map<string, string[]>> {
  const pairs = await page
    .locator('details', { hasText: 'Claims' })
    .locator('dl')
    .evaluate((dl) => {
      const result: [string, string][] = [];
      for (const dt of dl.querySelectorAll('dt')) {
        result.push([dt.textContent ?? '', dt.nextElementSibling?.textContent ?? '']);
      }
      return result;
    });
  const claims = new Map<string, string[]>();
  for (const [type, value] of pairs) {
    claims.set(type, [...(claims.get(type) ?? []), value]);
  }
  return claims;
}

test.beforeEach(async ({ page, baseURL }) => {
  await page.goto('/Account/Login');
  expect(await loginWithCas(page, baseURL!)).toBe(true);
  await page.goto('/');
  await expect(page.getByRole('button', { name: 'Logout' })).toBeVisible();
});

test(`CAS ${PROTOCOL_VERSION}.0 validation yields the principal`, async ({ page }) => {
  const claims = await readClaims(page);
  expect(claims.get('auth_scheme')).toEqual(['CAS']);
  expect(claims.get(NAME_IDENTIFIER)).toEqual([TEST_USERNAME]);
});

test(`CAS ${PROTOCOL_VERSION}.0 validation ${PROTOCOL_VERSION === 1 ? 'carries no' : 'maps the released'} attributes`, async ({
  page,
}) => {
  const claims = await readClaims(page);
  if (PROTOCOL_VERSION === 1) {
    // /validate answers only "yes" and the user name.
    expect(claims.get(EMAIL)).toBeUndefined();
    expect(claims.get(NAME) ?? []).not.toContain('Test User');
  } else {
    // CAS 3.0 releases attributes by specification; Apereo's CAS 2.0 /serviceValidate
    // releases them too, which exercises the forward-compatible parsing.
    expect(claims.get(EMAIL)).toEqual(['test@example.org']);
    expect(claims.get(NAME)).toContain('Test User');
  }
});
