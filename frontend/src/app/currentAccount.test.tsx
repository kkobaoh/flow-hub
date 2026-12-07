import { act } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from './App';
import { createFakeLink } from '../testing/fakeLink';
import { render, click } from '../testing/render';
import { screenFetch } from '../shared/api/screenSession';
import { sampleLayout } from './demo/sampleLayout';

afterEach(() => vi.unstubAllGlobals());

it('画面切り替え・再接続・操作の403で本人情報を更新し、失敗中は閲覧と再取得ができる', async () => {
  window.location.hash = '#/map';
  const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'started' },
    map: { version: 1, mapVersion: 1, layout: sampleLayout, equipment: [] } });
  let permissions = ['viewMap', 'systemStart', 'systemStop'];
  let fail = false;
  const fetch = vi.fn(async (path: string) => path === '/system/stop' ? new Response(null, { status: 403 })
    : fail ? new Response(null, { status: 503 }) : Response.json({ userId: 'night', roleName: '夜勤', permissions }));
  vi.stubGlobal('fetch', fetch);
  const connect = vi.spyOn(link, 'connect');
  const { container } = render(<App link={link} />);
  expect(connect).not.toHaveBeenCalled();
  expect(container.querySelector('[aria-controls="main-menu"]')).toBeNull();
  const buttons = () => [...container.querySelectorAll<HTMLButtonElement>('[role="group"][aria-label="運転状態"] button')].map(b => b.disabled);
  await act(async () => {});
  expect(connect).toHaveBeenCalledTimes(1);
  expect(container.querySelector('[aria-controls="main-menu"]')).not.toBeNull();
  expect(container.querySelector('header')?.textContent).toContain('night（夜勤）');
  expect(buttons()).toEqual([false, false]);
  permissions = ['viewMap'];
  await act(async () => { await screenFetch('/system/stop', { method: 'POST' }); });
  expect(buttons()).toEqual([true, true]);
  permissions = ['viewMap', 'systemStart', 'systemStop'];
  act(() => link.emitConnection('reconnecting'));
  await act(async () => link.emitConnection('connected'));
  expect(buttons()).toEqual([false, false]);
  fail = true;
  await act(async () => {
    window.location.hash = '#/map/AG0001';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
  expect(container.querySelector('svg[aria-label="マップ"]')).not.toBeNull();
  expect(buttons()).toEqual([true, true]);
  const retry = container.querySelector('[role="alert"] button')!;
  expect(retry.textContent).toBe('再取得');
  fail = false;
  await act(async () => click(retry));
  expect(buttons()).toEqual([false, false]);
});

it('閲覧を許可していないマップの代わりに許可ページだけを案内する', async () => {
  window.location.hash = '';
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({ userId: 'ops', roleName: '夜勤', permissions: ['viewStation'] })));
  const { container } = render(<App link={createFakeLink({ connection: 'connected' })} />);
  await act(async () => {});
  expect(container.querySelector('main')?.textContent).toContain('ステーションの在庫');
  expect(container.querySelector('main')?.textContent).not.toContain('マップを読み込んでいます');
});
