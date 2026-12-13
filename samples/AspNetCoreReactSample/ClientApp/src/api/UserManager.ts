import { User } from '../types';
import { fetchJson } from './fetchClient';

export class UserManager {
  public async isAuthenticated() {
    const user = await this.getUser();
    return !!user;
  }

  public async getUser(): Promise<User | null> {
    return await fetchJson<User>('/api/account/profile');
  }

  public async getAuthenticationSchemes(): Promise<string[]> {
    return await fetchJson<string[]>('/api/account/auth-schemes');
  }

  public async signIn(scheme: string): Promise<void> {
    const loginUrl = `/account/login?scheme=${scheme}`;
    window.location.assign(loginUrl);
  }

  public async signOut(): Promise<void> {
    // Logout is a form POST with an antiforgery token, not a link: the server answers with a redirect to the
    // CAS server, and a GET would let any other site sign the user out.
    const token = await fetchJson<{ fieldName: string; value: string }>(
      '/api/account/antiforgery-token',
    );
    const form = document.createElement('form');
    form.method = 'post';
    form.action = '/account/logout';
    const input = document.createElement('input');
    input.type = 'hidden';
    input.name = token.fieldName;
    input.value = token.value;
    form.appendChild(input);
    document.body.appendChild(form);
    form.submit();
  }
}
