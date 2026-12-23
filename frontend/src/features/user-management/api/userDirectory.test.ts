import { afterEach, describe, expect, it, vi } from 'vitest';
import { addUser, changeUserRole, deleteRole, DirectoryAccessError, fetchUserDirectory, resetUserPassword, savePermissions, saveRole, setDefaultRole, unlockUser } from './userDirectory';

afterEach(() => vi.unstubAllGlobals());

it('ログイン中の利用者のトークンを付けて追加し、一度だけ発行されたパスワードを返す', async () => {
  const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
    .mockResolvedValueOnce(Response.json({ result: 'created', temporaryPassword: 'issued' }));
  vi.stubGlobal('fetch', fetch);
  expect(await addUser('ops')).toBe('issued');
  expect(fetch).toHaveBeenLastCalledWith('/identity/user/users', expect.objectContaining({
    method: 'POST', headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf' }), body: JSON.stringify({ userId: 'ops' }),
  }));
});

it('変更待ちでもロック中を優先し、ロックのない変更待ちと記録のない最終ログインも表示できる', async () => {
  const until = '2026-11-26T08:00:00Z';
  const user = { id: 'first', role: 'admin', mustChangePassword: true, lockedUntil: until, lastLogin: null };
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json([user, { ...user, lockedUntil: null, lastLogin: until }]))
    .mockResolvedValueOnce(Response.json([])).mockResolvedValueOnce(Response.json({ userId: 'first', roleName: '管理者', permissions: [], timeZone: 'Asia/Tokyo' })));
  const { users, canAddUser } = await fetchUserDirectory(new AbortController().signal);
  expect(canAddUser).toBe(false);
  expect(users[0]?.state).toEqual({ kind: 'locked', until: new Date(until) });
  expect(users[0]?.lastLogin).toBeNull();
  expect(users[1]?.state).toEqual({ kind: 'mustChangePassword' });
  expect(users[1]?.lastLogin).toEqual(new Date(until));
});

it('通常ログインがないときはロールの読み込みに進まない', async () => {
  const fetch = vi.fn().mockResolvedValue(new Response(null, { status: 401 }));
  vi.stubGlobal('fetch', fetch);
  await expect(fetchUserDirectory(new AbortController().signal)).rejects.toBeInstanceOf(DirectoryAccessError);
  expect(fetch).toHaveBeenCalledTimes(1);
});

it('ロールの無操作時間と権限を既存の表示形式に変換する', async () => {
  const fetch = vi.fn().mockResolvedValueOnce(Response.json([])).mockResolvedValueOnce(Response.json([
    { id: 'viewer', name: '閲覧のみ', isDefault: true, fixed: false, idleTimeoutMinutes: 10080, permissions: [] },
    { id: 'admin', name: '管理者', isDefault: false, fixed: true, idleTimeoutMinutes: 480, permissions: ['userAdmin'] },
  ])).mockResolvedValueOnce(Response.json({ userId: 'first', roleName: '管理者', permissions: ['userAdmin'], timeZone: 'Asia/Tokyo' }));
  vi.stubGlobal('fetch', fetch);
  const { roles, canAddUser } = await fetchUserDirectory(new AbortController().signal);
  expect(canAddUser).toBe(true);
  expect(roles[0]?.timeout).toEqual({ amount: 7, unit: 'days' });
  expect(roles[1]?.timeout).toEqual({ amount: 8, unit: 'hours' });
  expect(roles[1]?.permissions.has('userAdmin')).toBe(true);
});

describe('サーバーは、成功も業務の断りも 200 と result で返す（上位の窓口と同じ形。2026-12-21）', () => {
  const reply = (body: unknown) =>
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json(body)));
  const timeout = { amount: 8, unit: 'hours' } as const;

  it.each([
    ['ロールの保存', () => saveRole(null, { name: 'Ops', timeout }), 'saved'],
    ['パーミッションの保存', () => savePermissions([]), 'saved'],
    ['ロールの削除', () => deleteRole('ops'), 'deleted'],
    ['デフォルトロールの変更', () => setDefaultRole('ops'), 'changed'],
    ['利用者のロールの変更', () => changeUserRole('u', 'ops'), 'changed'],
    ['ロックの解除', () => unlockUser('u', '1'), 'unlocked'],
  ] as const)('%s：成功の result なら、そのまま終わる', async (_, run, result) => {
    reply({ result });
    await expect(run()).resolves.toBeUndefined();
  });

  it('仮パスワードの再発行：issued なら、発行されたパスワードを返す', async () => {
    reply({ result: 'issued', temporaryPassword: 'again' });
    await expect(resetUserPassword('u')).resolves.toBe('again');
  });

  it.each([
    ['ロールの保存（名前の重なり）', () => saveRole(null, { name: 'Ops', timeout }), 'duplicate', 'このロール名はすでに使われています。'],
    ['ロールの保存（知らないロール）', () => saveRole('gone', { name: 'Ops', timeout }), 'notFound', '対象のロールが見つかりません。'],
    ['パーミッションの保存（知らないロール）', () => savePermissions([]), 'notFound', '対象のロールが削除されたため、変更をすべて取り消しました。一覧を読み直します。'],
    ['ロールの削除（消せないロール）', () => deleteRole('admin'), 'protected', '固定・デフォルト・ユーザーに割り当て済みのロールは削除できません。一覧を確認してください。'],
    ['デフォルトロールの変更（知らないロール）', () => setDefaultRole('gone'), 'notFound', '指定したロールが見つかりません。一覧を確認してください。'],
    ['利用者のロールの変更（最後の管理者）', () => changeUserRole('first', 'viewer'), 'lastAdministrator', '最後の管理者のロールは変更できません。'],
    ['利用者のロールの変更（知らない利用者）', () => changeUserRole('nobody', 'viewer'), 'notFound', '対象のユーザーが見つかりません。一覧を確認してください。'],
    ['ロックの解除（ロックが変わった）', () => unlockUser('u', '1'), 'lockChanged', '表示後に新しいロックがかかりました。一覧を確認してください。'],
    ['ロックの解除（知らない利用者）', () => unlockUser('nobody', '1'), 'notFound', '対象のユーザーが見つかりません。一覧を確認してください。'],
    ['利用者の追加（ID の重なり）', () => addUser('ops'), 'duplicate', 'このユーザー ID はすでに登録されています。'],
    ['仮パスワードの再発行（知らない利用者）', () => resetUserPassword('nobody'), 'notFound', '対象のユーザーが見つかりません。一覧を確認してください。'],
  ] as const)('%s：断りの result を文にする', async (_, run, result, message) => {
    reply({ result });
    await expect(run()).rejects.toThrow(message);
  });

  it('知らない result は、結果を確かめられなかったとする', async () => {
    reply({ result: 'somethingElse' });
    await expect(deleteRole('ops')).rejects.toThrow('ロールの削除結果を確認できませんでした。');
  });
});
