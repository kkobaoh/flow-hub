import { say } from '../../../shared/i18n/language';
import { readResult } from '../../../shared/api/wire';

/**
 * 初期設定の窓口（サーバーの SetupEndpoints）への頼み。サーバーは、成功も業務の断り（もう済んでいる）も 200 と result で返す
 * （上位の窓口と同じ形。2026-12-21）。パスワードが合わない 401、ロック中の 429、形の誤り 400、初期設定のアカウントでない 401・403 は、状態コードのまま。
 */

/** 初期設定のパスワードでログインする。 */
export async function loginSetup(password: string): Promise<void> {
  const form = await fetch('/identity/setup/login-form', { cache: 'no-store' });
  if (!form.ok) throw new Error(say({ ja: '初期設定画面を開けませんでした。', en: 'The setup screen could not be opened.' }));
  const { requestToken } = await form.json();
  const response = await fetch('/identity/setup/login', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-FlowHub-CSRF': requestToken },
    body: JSON.stringify({ password }),
  });
  if (response.status === 429) throw new Error(say({ ja: 'ログインはロックされています。時間をおいてやり直してください。', en: 'Login is locked. Try again later.' }));
  if (response.status === 401) throw new Error(say({ ja: 'パスワードが一致しません。', en: 'The password does not match.' }));
  const { result } = response.ok ? await readResult(response) : { result: '' };
  if (result === 'allowed') return;
  if (result === 'completed') throw new Error(say({ ja: '初期設定はすでに完了しています。', en: 'Setup is already complete.' }));
  throw new Error(say({ ja: 'ログインできませんでした。', en: 'Login failed.' }));
}

const ALREADY_CREATED = { ja: '最初の管理者はすでに作成されています。', en: 'The first administrator has already been created.' };

/** 最初の管理者を作り、一度だけ発行された仮のパスワードを返す。 */
export async function createAdministrator(userId: string): Promise<string> {
  const form = await fetch('/identity/setup/form', { cache: 'no-store' });
  if (!form.ok) throw setupError(form.status);
  const opened = await readResult(form);
  if (opened.result === 'completed') throw new Error(say(ALREADY_CREATED));
  if (opened.result !== 'ready') throw setupError(form.status);
  const response = await fetch('/identity/setup/administrator', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-FlowHub-CSRF': String(opened.requestToken) },
    body: JSON.stringify({ userId }),
  });
  if (!response.ok) throw setupError(response.status);
  const created = await readResult(response);
  if (created.result === 'created') return String(created.temporaryPassword);
  if (created.result === 'completed') throw new Error(say(ALREADY_CREATED));
  throw setupError(response.status);
}

function setupError(status: number) {
  if (status === 401 || status === 403) return new Error(say({ ja: '初期設定専用アカウントでログインしてください。', en: 'Log in with the setup account.' }));
  return new Error(say({ ja: '管理者の作成結果を確認できませんでした。', en: 'The result of creating the administrator could not be confirmed.' }));
}
