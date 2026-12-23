import { afterEach, describe, expect, it, vi } from 'vitest';
import { createAdministrator, loginSetup } from './setupRequests';

afterEach(() => vi.unstubAllGlobals());

const replies = (...bodies: Response[]) => {
  const fetch = vi.fn();
  for (const body of bodies) fetch.mockResolvedValueOnce(body);
  vi.stubGlobal('fetch', fetch);
  return fetch;
};

describe('初期設定のログイン（サーバーは、成功も業務の断りも 200 と result。2026-12-21）', () => {
  it('allowed なら、ログインできた', async () => {
    const fetch = replies(Response.json({ requestToken: 'csrf' }), Response.json({ result: 'allowed' }));
    await expect(loginSetup('pw')).resolves.toBeUndefined();
    expect(fetch).toHaveBeenLastCalledWith('/identity/setup/login', expect.objectContaining({
      method: 'POST', headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf' }), body: JSON.stringify({ password: 'pw' }),
    }));
  });

  it.each([
    [Response.json({ result: 'completed' }), '初期設定はすでに完了しています。'],
    [new Response(null, { status: 429 }), 'ログインはロックされています。時間をおいてやり直してください。'],
    [new Response(null, { status: 401 }), 'パスワードが一致しません。'],
    [Response.json({ result: 'somethingElse' }), 'ログインできませんでした。'],
  ])('断られたら、わけを文にする（%#）', async (response, message) => {
    replies(Response.json({ requestToken: 'csrf' }), response);
    await expect(loginSetup('pw')).rejects.toThrow(message);
  });
});

describe('最初の管理者を作る', () => {
  it('ready の画面のトークンで送り、created なら、発行されたパスワードを返す', async () => {
    replies(Response.json({ result: 'ready', requestToken: 'csrf' }), Response.json({ result: 'created', temporaryPassword: 'issued' }));
    await expect(createAdministrator('first')).resolves.toBe('issued');
  });

  it('画面を開く前に、もう作られていたら断る', async () => {
    replies(Response.json({ result: 'completed' }));
    await expect(createAdministrator('first')).rejects.toThrow('最初の管理者はすでに作成されています。');
  });

  it('送ったときに、もう作られていたら断る', async () => {
    replies(Response.json({ result: 'ready', requestToken: 'csrf' }), Response.json({ result: 'completed' }));
    await expect(createAdministrator('first')).rejects.toThrow('最初の管理者はすでに作成されています。');
  });

  it('初期設定のアカウントでないとき（401・403）と、わからない応答は、それぞれの文にする', async () => {
    replies(new Response(null, { status: 401 }));
    await expect(createAdministrator('first')).rejects.toThrow('初期設定専用アカウントでログインしてください。');
    replies(Response.json({ result: 'ready', requestToken: 'csrf' }), new Response(null, { status: 500 }));
    await expect(createAdministrator('first')).rejects.toThrow('管理者の作成結果を確認できませんでした。');
  });
});
