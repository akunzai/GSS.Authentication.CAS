import { test, type Locator, type Page } from '@playwright/test';

/** The CAS servers the suite runs against; a Playwright project names its own in `metadata.casServer`. */
export type CasServer = 'keycloak' | 'apereo';

const HOSTS: Record<CasServer, string> = {
  keycloak: 'auth.dev.localhost',
  apereo: 'cas.dev.localhost',
};

const BASE_URLS: Record<CasServer, string> = {
  keycloak: 'https://auth.dev.localhost:8443/realms/demo/protocol/cas',
  apereo: 'https://cas.dev.localhost:8444/cas',
};

/** The current project's CAS server URL base, the sample's CAS:ServerUrlBase. */
export function casServerUrlBase(): string {
  return BASE_URLS[currentCasServer()];
}

/** The CAS server of the running project; Keycloak unless the project says otherwise. */
export function currentCasServer(): CasServer {
  return (test.info().project.metadata?.casServer as CasServer | undefined) ?? 'keycloak';
}

/** Matches a URL on the current project's CAS server. */
export function casServerUrlPattern(): RegExp {
  return new RegExp(`^https://${HOSTS[currentCasServer()].replaceAll('.', '\\.')}[:/]`);
}

/** The CAS server's own login form. Keycloak and Apereo CAS share the field ids but not the submit button. */
export class CasServerLoginPage {
  readonly usernameInput: Locator;
  readonly passwordInput: Locator;
  readonly loginButton: Locator;

  constructor(
    private readonly page: Page,
    casServer: CasServer = currentCasServer(),
  ) {
    this.usernameInput = page.locator('#username');
    this.passwordInput = page.locator('#password');
    this.loginButton = page.locator(casServer === 'apereo' ? '#submitBtn' : '#kc-login');
  }

  async isOnLoginPage(timeout = 5000): Promise<boolean> {
    return this.usernameInput
      .waitFor({ timeout })
      .then(() => true)
      .catch(() => false);
  }

  async login(username: string, password: string): Promise<void> {
    await this.usernameInput.fill(username);
    await this.passwordInput.fill(password);
    await this.loginButton.click();
  }

  /** Waits until the CAS redirect lands back on the sample app's host, regardless of port (the React sample's dev proxy can hop ports). */
  async waitForRedirect(expectedBaseUrl: string, timeout = 30000): Promise<void> {
    const host = new URL(expectedBaseUrl).hostname;
    await this.page.waitForURL((url) => url.hostname === host, { timeout });
  }
}
