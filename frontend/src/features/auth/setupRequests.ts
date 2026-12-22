/**
 * 初期設定の窓口（サーバーの SetupEndpoints）への頼み。サーバーは、成功も業務の断り（もう済んでいる）も 200 と result で返す
 * （上位の窓口と同じ形。2026-12-21）。パスワードが合わない 401、ロック中の 429、形の誤り 400、初期設定のアカウントでない 401・403 は、状態コードのまま。
 */

/** 応答の result（読めなければ空）。 */
async function resultOf(response: Response): Promise<{ readonly result: string; readonly [key: string]: unknown }> {
  const body: unknown = await response.json().catch(() => null);
  const result = (body as { result?: unknown } | null)?.result;
  return { ...(body as object), result: typeof result === 'string' ? result : '' };
}

/** 初期設定のパスワードでログインする。 */
export async function loginSetup(password: string): Promise<void> {
  const form = await fetch('/identity/setup/login-form', { cache: 'no-store' });
  if (!form.ok) throw new Error('初期設定画面を開けませんでした。');
  const { requestToken } = await form.json();
  const response = await fetch('/identity/setup/login', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-FlowHub-CSRF': requestToken },
    body: JSON.stringify({ password }),
  });
  if (response.status === 429) throw new Error('ログインはロックされています。時間をおいてやり直してください。');
  if (response.status === 401) throw new Error('パスワードが一致しません。');
  const { result } = response.ok ? await resultOf(response) : { result: '' };
  if (result === 'allowed') return;
  if (result === 'completed') throw new Error('初期設定はすでに完了しています。');
  throw new Error('ログインできませんでした。');
}

const ALREADY_CREATED = '最初の管理者はすでに作成されています。';

/** 最初の管理者を作り、一度だけ発行された仮のパスワードを返す。 */
export async function createAdministrator(userId: string): Promise<string> {
  const form = await fetch('/identity/setup/form', { cache: 'no-store' });
  if (!form.ok) throw setupError(form.status);
  const opened = await resultOf(form);
  if (opened.result === 'completed') throw new Error(ALREADY_CREATED);
  if (opened.result !== 'ready') throw setupError(form.status);
  const response = await fetch('/identity/setup/administrator', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-FlowHub-CSRF': String(opened.requestToken) },
    body: JSON.stringify({ userId }),
  });
  if (!response.ok) throw setupError(response.status);
  const created = await resultOf(response);
  if (created.result === 'created') return String(created.temporaryPassword);
  if (created.result === 'completed') throw new Error(ALREADY_CREATED);
  throw setupError(response.status);
}

function setupError(status: number) {
  if (status === 401 || status === 403) return new Error('初期設定専用アカウントでログインしてください。');
  return new Error('管理者の作成結果を確認できませんでした。');
}
