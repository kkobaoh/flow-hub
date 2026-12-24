import { act } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { App } from './App';
import type { ServerHandlers, ServerLink } from './realtime/link';
import { createMockIdentity } from './services/mock/mockIdentity';
import { createMockLink } from './services/mock/mockLink';
import { createMockWorld } from './services/mock/mockWorld';
import { IdentityContext, realSession } from '../features/auth/identity';
import { initialRoles } from '../features/auth/permissions';

vi.mock('./lazyPages', async () => ({
  FleetPage: (await import('../pages/FleetPage')).FleetPage,
  ToolSettingsPage: (await import('../pages/ToolSettingsPage')).ToolSettingsPage,
  ConsumablesPage: (await import('../pages/ConsumablesPage')).ConsumablesPage,
  DevicesPage: (await import('../pages/DevicesPage')).DevicesPage,
  MapEditPage: (await import('../pages/MapEditPage')).MapEditPage,
  StationPage: (await import('../pages/StationPage')).StationPage,
  DispatchPage: (await import('../pages/DispatchPage')).DispatchPage,
  UserDirectoryPage: (await import('../pages/UserDirectoryPage')).UserDirectoryPage,
  WorksPage: (await import('../pages/WorksPage')).WorksPage,
  ContainersPage: (await import('../pages/ContainersPage')).ContainersPage,
}));

const admin = { userId: 'admin', roleName: '管理者', permissions: initialRoles.管理者 };

/** 見本の世界につなぎ、つながりを切ったり戻したりできるアプリを開く。 */
async function open(hash: string) {
  window.location.hash = hash;
  const link = createMockLink(createMockWorld());
  const connected: ServerHandlers[] = [];
  const watched: ServerLink = { ...link, connect: (h) => { connected.push(h); return link.connect(h); } };
  const { container } = render(
    <IdentityContext value={{ identity: createMockIdentity(), session: realSession }}>
      <App link={watched} fixtureAccount={admin} />
    </IdentityContext>,
  );
  await act(async () => { await new Promise((resolve) => setTimeout(resolve, 0)); });
  return { container, setConnection: (state: 'reconnecting' | 'connected') => act(() => { for (const h of connected) h.onConnection(state); }) };
}

const button = (root: ParentNode, label: string) => {
  const found = [...root.querySelectorAll('button')].filter((b) => b.textContent === label && !b.disabled);
  if (found[0] === undefined) throw new Error(`押せる「${label}」がない: ${[...root.querySelectorAll('button')].map((b) => b.textContent).join('|')}`);
  return found[0];
};

afterEach(() => { window.location.hash = ''; });

describe('入力の画面を開いたあとに、つながりが切れたとき（docs/screens.md「どの画面にも共通の決まり」）', () => {
  it.each([
    ['AGV の登録', '#/agvs', null, 'AGV を加える', 'AGV を保存する'],
    ['AGV の種類', '#/agvs', null, '種類を加える', '種類を保存する'],
    ['消耗品の構成', '#/consumableConfig', '加工の種類', '加工の種類を加える', '加工の種類を保存する'],
    ['装置の構成', '#/consumableConfig', '装置', '装置を加える', '装置を保存する'],
    ['レシピ', '#/consumableConfig', 'レシピ', 'レシピを加える', 'レシピを保存する'],
    ['ワークの優先度', '#/works', null, '優先度を変える', '優先度を保存する'],
    ['在庫の手入力', '#/consumables', null, '手入力で登録する', '記録を保存する'],
    ['要確認の消耗品', '#/station', null, '確かめて直す', '直して、要確認を外す'],
    ['ユーザー', '#/users', null, 'ユーザーを加える', 'ユーザーを加える'],
  ] as const)('%s：保存を押せなくしてわけを出し、入れた値は残す。戻ったら、続きから保存できる', async (_, hash, tab, opener, save) => {
    const { container, setConnection } = await open(hash);
    if (tab !== null) click([...container.querySelectorAll('[role="tab"]')].find((t) => t.textContent === tab)!);
    click(button(container, opener));
    const dialog = () => container.querySelector('[role="dialog"]')!;
    const first = () => dialog().querySelector<HTMLInputElement>('input:not([type="radio"]):not([type="checkbox"])');
    const typed = first() === null ? null : first()!.type === 'number' ? '7' : 'TYPED-1';
    if (typed !== null) change(first()!, typed);
    const saveButton = () => [...dialog().querySelectorAll('button')].filter((b) => b.textContent === save).at(-1)!;

    setConnection('reconnecting');
    expect(saveButton().disabled).toBe(true);
    expect(dialog().querySelector('[data-confirm-blocked]')?.textContent).toContain('サーバーとつながっていないので、');
    if (typed !== null) expect(first()!.value).toBe(typed);

    setConnection('connected');
    expect(dialog().querySelector('[data-confirm-blocked]')).toBeNull();
    if (typed !== null) expect(first()!.value).toBe(typed);
  });

  it('ユーザーとロールの管理も、つながっていないあいだは、ロールの付け替えなどを押せない', async () => {
    const { container, setConnection } = await open('#/users');
    const choices = () => [...container.querySelectorAll<HTMLSelectElement>('select[aria-label$="のロール"]')];
    expect(choices().some((s) => !s.disabled)).toBe(true);

    setConnection('reconnecting');

    expect(choices().every((s) => s.disabled)).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、ユーザーとロールを変えられません。');
  });
});
