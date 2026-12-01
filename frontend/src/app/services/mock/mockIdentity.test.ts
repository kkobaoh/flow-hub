import { describe, expect, it } from 'vitest';
import { createMockIdentity, MOCK_TEMPORARY_PASSWORD, MOCK_USER } from './mockIdentity';

const signal = new AbortController().signal;

describe('createMockIdentity（サーバーなしの本人とログイン）', () => {
  it('管理者としてログインしていることにする', async () => {
    const account = await createMockIdentity().loadAccount(signal);

    expect(account.userId).toBe(MOCK_USER);
    expect(account.permissions).toContain('userAdmin');
  });

  it('ユーザーを加えると仮のパスワードを返し、一覧に出る。同じ ID は断る', async () => {
    const { directory } = createMockIdentity();

    expect(await directory.addUser('new01')).toBe(MOCK_TEMPORARY_PASSWORD);
    await expect(directory.addUser('new01')).rejects.toThrow('このユーザー ID はすでに登録されています。');

    const loaded = await directory.load(signal);
    expect(loaded.users.find((u) => u.id === 'new01')?.state).toEqual({ kind: 'mustChangePassword' });
  });

  it('割り当て済みのロールは消せず、パーミッションの変更は一覧に出る', async () => {
    const { directory } = createMockIdentity();

    await expect(directory.deleteRole('operator')).rejects.toThrow('削除できません');
    await directory.savePermissions([{ roleId: 'viewer', permission: 'userAdmin', enabled: true }]);

    const loaded = await directory.load(signal);
    expect(loaded.roles.find((r) => r.id === 'viewer')?.permissions.has('userAdmin')).toBe(true);
  });
});
