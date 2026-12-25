import { say } from '../../../shared/i18n/language';
export interface LoginSession {
  readonly userId: string;
  readonly mustChangePassword: boolean;
  readonly minimumLength: number;
  readonly requestToken: string;
}

export class SessionExpired extends Error {}

async function post(path: string, input: object, token: string) {
  return fetch('/identity/user/' + path, {
    method: 'POST', cache: 'no-store',
    headers: { 'Content-Type': 'application/json', 'X-FlowHub-CSRF': token },
    body: JSON.stringify(input),
  });
}

export async function changeOwnPassword(currentPassword: string, password: string, token: string) {
  const response = await post('password', { currentPassword, password }, token);
  if (response.status === 401) throw new SessionExpired(say({ ja: 'もう一度ログインしてください。', en: 'Please log in again.' }));
  if (response.status === 429) throw new Error(say({ ja: 'ログインがロックされています。時間をおいてやり直してください。', en: 'Login is locked. Try again later.' }));
  if (response.status === 400) {
    const problem = await response.json().catch(() => ({}));
    if (problem.reason === 'incorrect') throw new Error(say({ ja: '現在のパスワードが一致しません。', en: 'The current password does not match.' }));
    if (problem.reason === 'unchanged') throw new Error(say({ ja: '現在と異なるパスワードを入力してください。', en: 'Enter a password different from the current one.' }));
    if (problem.reason === 'tooShort') throw new Error(say({ ja: `新しいパスワードは${problem.minimumLength}文字以上で入力してください。`, en: `The new password must be at least ${problem.minimumLength} characters.` }));
  }
  if (!response.ok) throw new Error(say({ ja: 'パスワードの変更結果を確認できませんでした。', en: 'The result of the password change could not be confirmed.' }));
}

export const userLogin = {
  async session(): Promise<LoginSession | null> {
    const response = await fetch('/identity/user/session', { cache: 'no-store' });
    if (response.status === 401) return null;
    if (!response.ok) throw new Error(say({ ja: 'ログイン状態を確認できませんでした。', en: 'Your login status could not be confirmed.' }));
    return response.json();
  },
  async login(userId: string, password: string) {
    const form = await fetch('/identity/user/form', { cache: 'no-store' });
    if (!form.ok) throw new Error(say({ ja: 'ログイン画面を開けませんでした。', en: 'The login screen could not be opened.' }));
    const response = await post('login', { userId, password }, (await form.json()).requestToken);
    if (response.status === 401) throw new Error(say({ ja: 'ユーザー ID またはパスワードが一致しません。', en: 'The user ID or password does not match.' }));
    if (response.status === 429) throw new Error(say({ ja: 'ログインがロックされています。時間をおいてやり直してください。', en: 'Login is locked. Try again later.' }));
    if (!response.ok) throw new Error(say({ ja: 'ログインできませんでした。', en: 'Login failed.' }));
  },
  async update(password: string, token: string) {
    const response = await post('initial-password', { password }, token);
    if (response.status === 401) throw new SessionExpired(say({ ja: 'もう一度ログインしてください。', en: 'Please log in again.' }));
    if (response.status === 400) {
      const problem = await response.json().catch(() => ({}));
      if (problem.reason === 'unchanged') throw new Error(say({ ja: '仮パスワードと異なるパスワードを入力してください。', en: 'Enter a password different from the temporary one.' }));
      if (problem.reason === 'tooShort') throw new Error(say({ ja: `パスワードは${problem.minimumLength}文字以上で入力してください。`, en: `The password must be at least ${problem.minimumLength} characters.` }));
    }
    if (!response.ok) throw new Error(say({ ja: 'パスワードを変更できませんでした。', en: 'The password could not be changed.' }));
  },
  async logout(token: string) {
    const response = await post('logout', {}, token);
    if (!response.ok && response.status !== 401) throw new Error(say({ ja: 'ログアウトできませんでした。', en: 'Logout failed.' }));
  },
};
