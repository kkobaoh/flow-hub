import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { IdentityContext, realIdentity, realSession, type UserDirectoryClient } from '../features/auth/identity';
import { PermissionChangesCanceledError } from '../features/user-management/api/userDirectory';
import { UserDirectoryPage } from './UserDirectoryPage';

it('保存済みのユーザーとロールを表示し、未接続の変更操作は実行させない', async () => {
  const load = vi.fn(async () => ({
    canAddUser: false,
    currentUserId: 'first-admin',
    users: [{ id: 'first-admin', role: 'admin', state: { kind: 'active' as const }, lastLogin: null }],
    roles: [{ id: 'admin', name: '現場管理者', isDefault: false, fixed: true, timeout: { amount: 8, unit: 'hours' as const }, permissions: new Set<'userAdmin'>(['userAdmin']) }],
  }));
  const { container } = render(<UserDirectoryPage offline={false} load={load} />);
  await act(async () => {});
  expect(container.textContent).toContain('first-admin');
  expect(container.querySelector('select')?.disabled).toBe(true);
  click(container.querySelectorAll('[role=tab]')[1]!);
  expect(container.textContent).toContain('現場管理者');
  expect(container.querySelectorAll('[role=tab]')).toHaveLength(2); // 操作の記録は、管理者にだけ出す
});

it('管理者には操作の記録のタブを出す', async () => {
  const load = async () => ({ canAddUser: true, currentUserId: 'first-admin', users: [], roles: [] });
  const { container } = render(<UserDirectoryPage offline={false} load={load} />);
  await act(async () => {});
  const tab = container.querySelectorAll('[role=tab]')[2]!;
  expect(tab.textContent).toBe('操作の記録');
  click(tab);
  expect(container.querySelector('section[aria-label="操作の記録"]')).not.toBeNull();
});

it('開いたままロック期限に達したらサーバーから状態を読み直す', async () => {
  vi.useFakeTimers();
  try {
    const load = vi.fn().mockResolvedValueOnce({ users: [], roles: [], refreshAfterMs: 5000 })
      .mockResolvedValue({ users: [], roles: [] });
    render(<UserDirectoryPage offline={false} load={load} />);
    await act(async () => {});
    await act(async () => { await vi.advanceTimersByTimeAsync(5000); });
    expect(load).toHaveBeenCalledTimes(2);
  } finally {
    vi.useRealTimers();
  }
});

it('送っているあいだは操作を押せず、応答がなければ、英語の文ではなく、届いたかわからないと知らせる', async () => {
  const role = (id: string, fixed: boolean) => ({ id, name: id, isDefault: !fixed, fixed, timeout: { amount: 8, unit: 'hours' as const }, permissions: new Set<never>() });
  const load = async () => ({
    canAddUser: true,
    currentUserId: 'a1',
    users: ['a1', 'a2'].map((id) => ({ id, role: 'admin', state: { kind: 'active' as const }, lastLogin: null })),
    roles: [role('admin', true), role('viewer', false)],
  });
  let fail = (_: Error) => {};
  vi.stubGlobal('fetch', vi.fn(() => new Promise((_, reject) => { fail = reject; })));
  try {
    const { container } = render(<UserDirectoryPage offline={false} load={load} />);
    await act(async () => {});
    const choice = () => container.querySelector<HTMLSelectElement>('select[aria-label="a2 のロール"]')!;
    await act(async () => { change(choice(), 'viewer'); });
    expect(choice().disabled).toBe(true);
    expect(container.textContent).toContain('送って、結果を待っています。');

    await act(async () => { fail(new TypeError('Failed to fetch')); await Promise.resolve(); });

    expect(choice().disabled).toBe(false);
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('サーバーから応答がなく、届いたかわかりません。表示を確かめてください。');
  } finally {
    vi.unstubAllGlobals();
  }
});

describe('パーミッションの保存', () => {
  const role = (id: string, name: string, permissions: readonly 'systemStart'[] = []) =>
    ({ id, name, isDefault: false, fixed: false, timeout: { amount: 8, unit: 'hours' as const }, permissions: new Set(permissions) });
  const directoryOf = (roles: ReturnType<typeof role>[]) => ({ canAddUser: true, currentUserId: 'a', users: [], roles });
  const show = async (directory: Pick<UserDirectoryClient, 'load' | 'savePermissions'>) => {
    const identity = { ...realIdentity, directory: { ...realIdentity.directory, ...directory } };
    const { container } = render(
      <IdentityContext.Provider value={{ identity, session: realSession }}>
        <UserDirectoryPage offline={false} />
      </IdentityContext.Provider>,
    );
    await act(async () => {});
    click(container.querySelectorAll('[role=tab]')[1]!);
    const box = (label: string) => container.querySelector<HTMLInputElement>(`input[aria-label="${label}"]`)!;
    const save = () => [...container.querySelectorAll('button')].find((b) => b.textContent === 'パーミッションを保存する')!;
    return { container, box, save };
  };

  it('断られたら、わけを出し、入れた変更は残す', async () => {
    const { container, box, save } = await show({
      load: async () => directoryOf([role('night', '夜勤')]),
      savePermissions: async () => {
        throw new Error('保存できませんでした。');
      },
    });
    click(box('夜勤：運転状態のスタート'));
    await act(async () => click(save()));
    expect(container.querySelector('[role=alert]')?.textContent).toBe('保存できませんでした。');
    expect(box('夜勤：運転状態のスタート').checked).toBe(true);
    expect(save().disabled).toBe(false);
  });

  it('変えようとしたロールが消されていて断られたら、入れた変更をすべて取り消す', async () => {
    const load = vi.fn().mockResolvedValueOnce(directoryOf([role('night', '夜勤'), role('day', '日勤')])).mockResolvedValue(directoryOf([role('day', '日勤')]));
    const savePermissions = vi.fn().mockRejectedValue(new PermissionChangesCanceledError('そのロールが、もうありません。'));
    const { container, box, save } = await show({ load, savePermissions });
    click(box('夜勤：運転状態のスタート'));
    click(box('日勤：運転状態のスタート'));
    await act(async () => click(save()));
    expect(container.querySelector('[role=alert]')?.textContent).toBe('そのロールが、もうありません。');
    expect(box('日勤：運転状態のスタート').checked).toBe(false);
    expect(save().disabled).toBe(true);
  });
});
