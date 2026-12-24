import { act } from 'react';
import { expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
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
