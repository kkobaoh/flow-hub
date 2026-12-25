import { act } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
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

describe('編集中に権限が変わったとき', () => {
  beforeAll(() => import('../pages/MapEditPage')); // 遅れて読み込む画面を、先に読んでおく

  const buttonOf = (container: HTMLElement, text: string) => {
    const found = [...container.querySelectorAll('button')].find((b) => b.textContent === text);
    if (!found) throw new Error(`「${text}」のボタンがありません`);
    return found;
  };
  const notice = (container: HTMLElement) => container.querySelector('[role="alert"]')?.textContent ?? '';
  const unsaved = (container: HTMLElement) => container.textContent?.includes('保存していない変更があります') ?? false;

  /** マップの編集で、下書きを変えておく。change で本人情報を変え、つなぎ直して読み直させる。 */
  async function editing() {
    window.location.hash = '#/mapEdit';
    let current: { userId: string; roleName: string; permissions: string[]; language?: string } = { userId: 'night', roleName: '夜勤', permissions: ['viewMapEdit', 'mapEdit'] };
    vi.stubGlobal('fetch', vi.fn(async () => Response.json(current)));
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'stopped' } });
    const { container } = render(<App link={link} />);
    await act(async () => {});
    await act(async () => {}); // 下書きが届くのを待つ
    click(container.querySelector('[aria-label="置くもの"] button[data-tool="Normal"]')!);
    click(container.querySelector('[data-cell]')!);
    expect(unsaved(container)).toBe(true);
    return {
      container,
      async change(next: Partial<typeof current>) {
        current = { ...current, ...next };
        act(() => link.emitConnection('reconnecting'));
        await act(async () => link.emitConnection('connected'));
        await act(async () => {});
      },
    };
  }

  it('確かめるまで画面を作り直さず、「編集を捨てて切り替える」で新しい権限に切り替える', async () => {
    const { container, change } = await editing();

    await change({ permissions: ['viewMapEdit'] });
    expect(unsaved(container)).toBe(true);
    expect(notice(container)).toContain('あなたの権限が変わりました');

    await act(async () => click(buttonOf(container, '編集を捨てて切り替える')));
    expect(unsaved(container)).toBe(false);
    expect(notice(container)).toBe('');
  });

  it('権限が元に戻ったら、知らせを消して編集を続けられる', async () => {
    const { container, change } = await editing();

    await change({ permissions: ['viewMapEdit'] });
    await change({ permissions: ['viewMapEdit', 'mapEdit'] });

    expect(notice(container)).toBe('');
    expect(unsaved(container)).toBe(true);
  });

  it('ほかの人のログインに変わったら、前の人の編集を残さず、すぐに切り替える', async () => {
    const { container, change } = await editing();

    await change({ userId: 'day' });

    expect(unsaved(container)).toBe(false);
    expect(container.querySelector('header')?.textContent).toContain('day');
  });

  it('言語を変えたときも、編集中のものがあれば、確かめるまで画面を作り直さない', async () => {
    const { container, change } = await editing();

    await change({ language: 'en' });
    expect(unsaved(container)).toBe(true);
    expect(notice(container)).toContain('画面の言語を変えました');

    await act(async () => click(buttonOf(container, '編集を捨てて切り替える')));
    expect(document.documentElement.lang).toBe('en');
    expect(container.querySelector('h1')?.textContent).toBe('Map editing');
  });
});

describe('画面の言語', () => {
  /** 本人情報の言語を覚えて返すサーバー。変えるのを断らせることもできる。 */
  function serve(accepts: boolean) {
    let language = 'notChosen';
    vi.stubGlobal('fetch', vi.fn(async (path: string, init?: RequestInit) => {
      if (path === '/identity/user/session') return Response.json({ requestToken: 't' });
      if (path === '/identity/user/language') {
        if (!accepts) return new Response(null, { status: 503 });
        language = JSON.parse(String(init?.body)).language;
        return Response.json({ result: 'chosen' });
      }
      return Response.json({ userId: 'night', roleName: '夜勤', permissions: ['viewStation'], language });
    }));
  }
  const menu = (container: HTMLElement) => container.querySelector('[aria-controls="main-menu"]')!;

  async function chooseEnglish() {
    window.location.hash = '';
    const { container } = render(<App link={createFakeLink({ connection: 'connected' })} />);
    await act(async () => {});
    expect(menu(container).textContent).toBe('メニュー'); // 選んでいない人には、日本語で出す
    click(menu(container));
    await act(async () => click(container.querySelector('#main-menu button[lang="en"]')!));
    await act(async () => {});
    return container;
  }

  it('メニューで選ぶと、サーバーに残し、画面をその言語で作り直す', async () => {
    serve(true);
    const container = await chooseEnglish();

    expect(menu(container).textContent).toBe('Menu');
    expect(document.documentElement.lang).toBe('en');
    click(menu(container));
    expect(container.querySelector('#main-menu button[lang="en"]')?.getAttribute('aria-pressed')).toBe('true');
  });

  it('サーバーに残せなければ、言語を変えずに知らせる', async () => {
    serve(false);
    const container = await chooseEnglish();

    expect(menu(container).textContent).toBe('メニュー');
    expect(container.querySelector('[role="alert"]')?.textContent).toContain('画面の言語を変えられませんでした');
  });
});
