import { describe, expect, it, vi } from 'vitest';
import { click, pressKey, render } from '../../testing/render';
import { AppHeader, type AppHeaderProps } from './AppHeader';

const base: AppHeaderProps = {
  run: 'running',
  user: { name: '[ユーザー名]', role: '運用' },
  current: 'map',
  mapVersion: 'マップ 版3（公開済み）',
  onNavigate: () => {},
  onChangePassword: () => {},
  onLogout: () => {},
  onChooseLanguage: () => {},
};

function q<T extends Element = HTMLElement>(root: ParentNode, selector: string): T {
  const found = root.querySelector<T>(selector);
  if (!found) {
    throw new Error(`${selector} がありません`);
  }
  return found;
}

const menuButton = (c: HTMLElement) => q<HTMLButtonElement>(c, 'button[aria-controls="main-menu"]');

describe('AppHeader（上位との連携）', () => {
  const hostLink = (c: HTMLElement) => c.querySelector('[data-host-link]');
  const alert = (c: HTMLElement) => c.querySelector('[role="alert"]');
  const stoppedBy = (c: HTMLElement) => c.querySelector('[data-stopped-by]');
  /** 上位とつないでいない（今までの）様子。 */
  const none = { workHost: 'none', stoppedBy: 'none' } as const;
  /** ワークのインテグレーテッドで、上位とつないでいる現場の様子。 */
  const linked = { kind: 'known', work: 'integrated', consumable: 'integrated', connection: 'connected', workHost: 'linked', stoppedBy: 'none', workLinked: false, consumableLinked: false, workCellLinked: true, sendsReports: true } as const;

  it('届くまでと、ワークも消耗品もインテグレーテッドのときは、モードを出さない（今までと同じ見た目）', () => {
    const { container, rerender } = render(<AppHeader {...base} />);
    expect(hostLink(container)).toBeNull();

    rerender(<AppHeader {...base} hostLink={{ kind: 'known', work: 'integrated', consumable: 'integrated', connection: 'notLinked', ...none, workLinked: false, consumableLinked: false, workCellLinked: false, sendsReports: false }} />);
    expect(hostLink(container)).toBeNull();
    expect(alert(container)).toBeNull();
  });

  it('上位と連携していれば、ワークと消耗品それぞれの、今のモードを出す', () => {
    const { container } = render(<AppHeader {...base} hostLink={{ kind: 'known', work: 'standard', consumable: 'integrated', connection: 'connected', ...none, workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true }} />);

    expect([...hostLink(container)!.children].map((e) => e.textContent)).toEqual(['ワーク：スタンダード', '消耗品：インテグレーテッド']);
    expect(alert(container)).toBeNull();
  });

  it('上位との通信が切れているあいだは、そのことを帯のすぐ下に目立つ形で出す', () => {
    const { container, rerender } = render(<AppHeader {...base} hostLink={{ kind: 'known', work: 'standard', consumable: 'integrated', connection: 'disconnected', ...none, workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true }} />);

    expect(alert(container)?.textContent).toBe(
      '上位システムとの通信が切れています。受けた搬送は最後まで運び、報告はためておいて、つながったら送ります。つながるまで、上位システムからの新しい搬送の頼みは届きません。',
    );

    rerender(<AppHeader {...base} hostLink={{ kind: 'known', work: 'standard', consumable: 'integrated', connection: 'connected', ...none, workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true }} />);
    expect(alert(container)).toBeNull(); // 戻ったら消す
  });

  it('ワークのインテグレーテッドで上位とつないでいれば、そのことを添えてモードを出す（消耗品も並べる）', () => {
    const { container } = render(<AppHeader {...base} hostLink={linked} />);

    expect([...hostLink(container)!.children].map((e) => e.textContent)).toEqual(['ワーク：インテグレーテッド（上位とつないでいる）', '消耗品：インテグレーテッド']);
    expect(alert(container)).toBeNull();
  });

  it('上位とつなぐインテグレーテッドでも、上位との通信が切れているあいだは、赤い帯を出す', () => {
    const { container } = render(<AppHeader {...base} hostLink={{ ...linked, connection: 'disconnected' }} />);

    // 搬送の頼みは受けないモードなので、文は、ワークの指定と報告のことを言う
    expect(alert(container)?.textContent).toBe(
      '上位システムとの通信が切れています。指定の済んだワークは最後まで加工して運び、報告はためておいて、つながったら送ります。入庫の指定を上位システムがする現場では、つながるまで、画面で指定できます。',
    );
  });

  it('上位とつなぐインテグレーテッドで停止中なら、運転状態のそばに、だれが止めたかを出す', () => {
    const { container, rerender } = render(<AppHeader {...base} run="stopped" hostLink={{ ...linked, stoppedBy: 'screen' }} />);
    expect(q(container, '[role="status"]').textContent).toBe('停止中');
    expect(stoppedBy(container)?.textContent).toBe('画面で停止（上位システムからは、スタートできません）');
    expect(q(container, '[role="status"]').parentElement!.nextElementSibling).toBe(stoppedBy(container)); // 運転状態（の囲み）のすぐとなり

    rerender(<AppHeader {...base} run="stopped" hostLink={{ ...linked, stoppedBy: 'host' }} />);
    expect(stoppedBy(container)?.textContent).toBe('上位システムが停止');
  });

  it('スタートしているときと、上位とつないでいないときは、だれが止めたかを出さない（今までと同じ見た目）', () => {
    const { container, rerender } = render(<AppHeader {...base} run="running" hostLink={{ ...linked, stoppedBy: 'screen' }} />);
    expect(stoppedBy(container)).toBeNull();

    rerender(<AppHeader {...base} run="stopped" hostLink={{ kind: 'known', work: 'integrated', consumable: 'integrated', connection: 'notLinked', ...none, workLinked: false, consumableLinked: false, workCellLinked: false, sendsReports: false }} />);
    expect(stoppedBy(container)).toBeNull();

    rerender(<AppHeader {...base} run="stopped" />);
    expect(stoppedBy(container)).toBeNull();
  });
});

describe('AppHeader', () => {
  it('システムの名前と、運転状態を出す', () => {
    const { container, rerender } = render(<AppHeader {...base} />);

    expect(container.textContent).toContain('FlowHub');
    expect(q(container, '[role="status"]').textContent).toBe('運転中');

    rerender(<AppHeader {...base} run="stopped" />);
    expect(q(container, '[role="status"]').textContent).toBe('停止中');

    rerender(<AppHeader {...base} run="unknown" />);
    expect(q(container, '[role="status"]').textContent).toBe('運転状態を確かめています'); // サーバーから届くまでは、停止中とも運転中とも出さない
  });

  it('名前を押すと、マップの画面へ移る', () => {
    const onNavigate = vi.fn();
    const { container } = render(<AppHeader {...base} current="agvs" onNavigate={onNavigate} />);

    click(q<HTMLButtonElement>(container, 'button[data-home]'));

    expect(onNavigate).toHaveBeenCalledWith('map');
  });

  it('メニューは閉じていて、押すと開く', () => {
    const { container } = render(<AppHeader {...base} />);

    expect(menuButton(container).getAttribute('aria-expanded')).toBe('false');
    expect(container.querySelector('#main-menu')).toBeNull();

    click(menuButton(container));

    expect(menuButton(container).getAttribute('aria-expanded')).toBe('true');
    expect(container.querySelector('#main-menu')).not.toBeNull();
  });

  it('メニューには、すべての画面を出し、今いる画面に印を付ける。構成を変える画面は「設定」の下に出す', () => {
    const { container } = render(<AppHeader {...base} current="transports" />);
    click(menuButton(container));
    const nav = q(container, '#main-menu');

    const items = [...nav.querySelectorAll('[data-screen]')].map((e) => e.getAttribute('data-screen'));
    expect(items).toEqual(['map', 'transports', 'devices', 'station', 'consumables', 'works', 'mapEdit', 'agvs', 'consumableConfig', 'users']);
    expect(q(nav, '[aria-current="page"]').getAttribute('data-screen')).toBe('transports');
    const settingHeading = [...nav.querySelectorAll('*')].findIndex((e) => e.textContent === '設定');
    const mapEdit = [...nav.querySelectorAll('*')].findIndex((e) => e.getAttribute('data-screen') === 'mapEdit');
    expect(settingHeading).toBeGreaterThan(-1);
    expect(settingHeading).toBeLessThan(mapEdit);
  });

  it('画面を選ぶと知らせて、メニューを閉じる', () => {
    const onNavigate = vi.fn();
    const { container } = render(<AppHeader {...base} onNavigate={onNavigate} />);
    click(menuButton(container));

    click(q(container, '[data-screen="devices"]'));

    expect(onNavigate).toHaveBeenCalledWith('devices');
    expect(container.querySelector('#main-menu')).toBeNull();
  });

  it('メニューの一番上に、ユーザー名とロール、パスワードの変更とログアウトを出す。一番下にマップの版を出す', () => {
    const onChangePassword = vi.fn();
    const onLogout = vi.fn();
    const { container } = render(<AppHeader {...base} onChangePassword={onChangePassword} onLogout={onLogout} />);
    click(menuButton(container));
    const nav = q(container, '#main-menu');

    expect(nav.textContent).toContain('[ユーザー名]');
    expect(nav.textContent).toContain('運用');
    expect(nav.textContent).toContain('マップ 版3（公開済み）');
    const buttons = [...nav.querySelectorAll('button')];
    click(buttons.find((b) => b.textContent === 'パスワードを変える')!);
    click(menuButton(container));
    click([...q(container, '#main-menu').querySelectorAll('button')].find((b) => b.textContent === 'ログアウト')!);

    expect(onChangePassword).toHaveBeenCalledTimes(1);
    expect(onLogout).toHaveBeenCalledTimes(1);
  });

  it('メニューの外を押すか、Esc を押すと閉じる', () => {
    const { container } = render(
      <div>
        <AppHeader {...base} />
        <p id="outside">外</p>
      </div>,
    );

    click(menuButton(container));
    click(q(container, '#outside'));
    expect(container.querySelector('#main-menu')).toBeNull();

    click(menuButton(container));
    pressKey(q(container, '#main-menu'), 'Escape');
    expect(container.querySelector('#main-menu')).toBeNull();
  });
});
