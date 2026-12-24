import { act } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { click, render } from '../testing/render';
import { App as BusinessApp, type AppProps } from './App';
import { initialRoles } from '../features/auth/permissions';
import { createFakeLink } from '../testing/fakeLink';
import type { HostLinkSnapshot } from '../features/system/api/hostLinkSnapshot';
import type { WorksSnapshot } from '../features/work/api/worksSnapshot';
import type { ConfigurationSnapshot } from '../features/tool/api/configurationSnapshot';
import type { ContainersSnapshot } from '../features/tool/api/containers';
import { sampleEquipment, sampleLayout } from './demo/sampleLayout';
import { configurationRevisions } from '../testing/revisions';

// 画面は開いたときに読む（lazyPages）が、ここでは、すぐ読み込む画面に差し替えて、画面を開いた直後から確かめる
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
const App = (props: AppProps) => <BusinessApp {...props} fixtureAccount={admin} />;

const standard: HostLinkSnapshot = { version: 1, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none', workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true };
const integrated: HostLinkSnapshot = { version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'notLinked', workHost: 'none', stoppedBy: 'none', workLinked: false, consumableLinked: false, workCellLinked: false, sendsReports: false };
/** ワークのインテグレーテッドで、上位とつないでいる（1台の装置として、上位と通信する）。 */
const linked: HostLinkSnapshot = { version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'linked', stoppedBy: 'none', workLinked: false, consumableLinked: false, workCellLinked: true, sendsReports: true };
const entered = new Date('2026-12-14T09:00:00Z');

/** 上位と連携しているときのワーク（レシピを持たない。上位が、装置の上にあると知らせた）と、異常のワーク。 */
const works: WorksSnapshot = {
  version: 1,
  works: [
    { id: 'W-1', temporary: false, location: { kind: 'device', device: 'FR0001', phase: 'needsCheck' }, form: 'framed', entrySource: { kind: 'device', serialNumber: 'FR0001' }, designation: null, enteredAt: entered, waitingSince: entered },
  ],
  recipes: [],
  sizes: [],
  loaders: ['LD0001'],
  devices: ['FR0001'],
  designationSource: 'screen',
  screenDesignation: 'onScreen',
  contentsHeldByHost: false,
  pendingDesignations: [],
};

const configuration: ConfigurationSnapshot = {
  version: 1,
  revisions: configurationRevisions,
  processKinds: [{ name: 'drill' }],
  kinds: [],
  plateTypes: [],
  varieties: [],
  devices: [],
  stations: [],
  stationSelection: 'nearest',
  plateCarrier: null,
  workSizes: [],
  frameTypes: [],
  deviceWorkSettings: [],
  loaders: [],
  recipes: [],
  workCarriers: { framed: null, bare: null },
  workDesignationSource: 'screen',
  upstreamDesignation: 'selectable',
};

const serverMap = { version: 1, mapVersion: 3, layout: sampleLayout, equipment: sampleEquipment.map((e) => ({ ...e, attentions: [] })) };
const hostLinkOf = (c: HTMLElement) => c.querySelector('header [data-host-link]');
const buttons = (c: HTMLElement) => [...c.querySelectorAll('main button')].map((b) => b.textContent);
const tabs = (c: HTMLElement) => [...c.querySelectorAll('[role="tab"]')].map((t) => t.textContent);

afterEach(() => {
  window.location.hash = '';
});

describe('App（上位との連携。画面の頭）', () => {
  it('ワークも消耗品もインテグレーテッドのときは、頭にモードを出さない', () => {
    window.location.hash = '#/transports';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: integrated })} />);

    expect(hostLinkOf(container)).toBeNull();
  });

  it('上位と連携していれば、マップの画面でも、ほかの画面でも、頭に今のモードを出す', () => {
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'started' }, map: serverMap, hostLink: standard });
    const { container } = render(<App link={link} />);
    expect(container.querySelector('svg[aria-label="マップ"]')).not.toBeNull();
    expect(hostLinkOf(container)?.textContent).toContain('ワーク：スタンダード');

    click(container.querySelector('button[aria-controls="main-menu"]')!);
    click(container.querySelector('[data-screen="transports"]')!);
    expect(hostLinkOf(container)?.textContent).toContain('消耗品：インテグレーテッド');
  });

  it('上位との通信が切れたら頭に出し、戻ったら消す', () => {
    window.location.hash = '#/transports';
    const link = createFakeLink({ connection: 'connected', hostLink: standard });
    const { container } = render(<App link={link} />);
    expect(container.querySelector('[data-host-disconnected]')).toBeNull();

    act(() => link.emitHostLink({ ...standard, version: 2, hostConnection: 'disconnected' }));
    expect(container.querySelector('[data-host-disconnected]')?.textContent).toContain('上位システムとの通信が切れています。');

    act(() => link.emitHostLink({ ...standard, version: 3 }));
    expect(container.querySelector('[data-host-disconnected]')).toBeNull();
  });
});

describe('App（インテグレーテッドで上位とつないでいる。画面の頭）', () => {
  const stoppedBy = (c: HTMLElement) => c.querySelector('header [data-stopped-by]');

  it('頭に「ワーク：インテグレーテッド（上位とつないでいる）」と出し、消耗品も並べる', () => {
    window.location.hash = '#/transports';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: linked })} />);

    expect([...hostLinkOf(container)!.children].map((e) => e.textContent)).toEqual(['ワーク：インテグレーテッド（上位とつないでいる）', '消耗品：インテグレーテッド']);
  });

  it('上位との通信が切れているあいだは、赤い帯を出し、戻ったら消す', () => {
    window.location.hash = '#/transports';
    const link = createFakeLink({ connection: 'connected', hostLink: { ...linked, hostConnection: 'disconnected' } });
    const { container } = render(<App link={link} />);
    expect(container.querySelector('[data-host-disconnected]')?.textContent).toContain('上位システムとの通信が切れています。');

    act(() => link.emitHostLink({ ...linked, version: 2 }));
    expect(container.querySelector('[data-host-disconnected]')).toBeNull();
  });

  it('停止中は、運転状態のそばに、だれが止めたかを出す。スタートしたら消す', () => {
    window.location.hash = '#/transports';
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'stopped' }, hostLink: { ...linked, stoppedBy: 'screen' } });
    const { container } = render(<App link={link} />);
    expect(stoppedBy(container)?.textContent).toBe('画面で停止（上位システムからは、スタートできません）');

    act(() => link.emitHostLink({ ...linked, version: 2, stoppedBy: 'host' }));
    expect(stoppedBy(container)?.textContent).toBe('上位システムが停止');

    act(() => {
      link.emitSystemStatus({ version: 2, state: 'started' });
      link.emitHostLink({ ...linked, version: 3 });
    });
    expect(stoppedBy(container)).toBeNull();
  });

  it('上位とつないでいなければ、停止中でも、だれが止めたかを出さない（今までの見た目のまま）', () => {
    window.location.hash = '#/transports';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', status: { version: 1, state: 'stopped' }, hostLink: integrated })} />);

    expect(container.querySelector('header [role="status"]')?.textContent).toBe('停止中');
    expect(stoppedBy(container)).toBeNull();
  });
});

describe('App（インテグレーテッドで上位とつないでいる。入庫の指定）', () => {
  /** 上位が指定する現場の、指定を待っているワーク。 */
  const awaiting: WorksSnapshot = {
    ...works,
    works: [{ id: 'W-2', temporary: false, location: { kind: 'loader', loader: 'LD0001' }, form: 'bare', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: entered, waitingSince: entered }],
    designationSource: 'upstream',
    screenDesignation: 'byHost',
  };
  const standingIn = (c: HTMLElement) => c.querySelector('main [data-standing-in]');

  it('上位とつながっているあいだは「指定する」を出さず、通信が切れたら出して、わけを添える。つながり直したら引っ込める', () => {
    window.location.hash = '#/works';
    const link = createFakeLink({ connection: 'connected', hostLink: linked, works: awaiting });
    const { container } = render(<App link={link} />);
    expect(buttons(container)).toEqual(['取り除いた']);
    expect(container.textContent).toContain('この現場では、入庫したワークへの指定は上位システムが行います。');

    act(() => {
      link.emitHostLink({ ...linked, version: 2, hostConnection: 'disconnected' });
      link.emitWorks({ ...awaiting, version: 2, screenDesignation: 'standingIn' });
    });
    expect(buttons(container)).toEqual(['指定する', '取り除いた']);
    expect(standingIn(container)?.textContent).toBe('上位システムとの通信が切れているので、画面で指定できます。指定したことは、つながったときに上位システムへ報告します。');

    act(() => {
      link.emitHostLink({ ...linked, version: 3 });
      link.emitWorks({ ...awaiting, version: 3 });
    });
    expect(buttons(container)).toEqual(['取り除いた']);
    expect(standingIn(container)).toBeNull();
  });

  it('上位とつないでいない設定で、入庫の指定をするもとが上位なら、「指定する」を出して、そのわけを添える', () => {
    window.location.hash = '#/works';
    const link = createFakeLink({ connection: 'connected', hostLink: integrated, works: { ...awaiting, screenDesignation: 'standingIn' } });
    const { container } = render(<App link={link} />);

    expect(buttons(container)).toEqual(['指定する', '取り除いた']);
    expect(standingIn(container)?.textContent).toBe('入庫の指定をするもとが「上位システム」ですが、上位システムとつないでいないので、画面で指定できます。');
  });

  it('上位の代わりに指定したのを、サーバーが断ったら（つながり直した直後）、そのわけを出す', async () => {
    window.location.hash = '#/works';
    const link = createFakeLink({ connection: 'connected', hostLink: { ...linked, hostConnection: 'disconnected' }, works: { ...awaiting, recipes: ['R1'], sizes: ['12インチ'], screenDesignation: 'standingIn' } });
    link.respondToWorks('hostRole');
    const { container } = render(<App link={link} />);
    click([...container.querySelectorAll('main button')].find((b) => b.textContent === '指定する')!);
    const dialog = container.querySelector('[role="dialog"]')!;
    const choose = (label: string, value: string) =>
      act(() => {
        const select = dialog.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`)!;
        Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')?.set?.call(select, value);
        select.dispatchEvent(new Event('change', { bubbles: true }));
      });
    choose('レシピ', 'R1');
    choose('サイズ', '12インチ');
    await act(async () => {
      click([...dialog.querySelectorAll('button')].find((b) => b.textContent === '指定する')!);
      await Promise.resolve();
    });

    expect(link.workCommands).toEqual([{ kind: 'designate', work: 'W-2', recipe: 'R1', size: '12インチ', priority: null }]);
    expect(container.querySelector('main [role="alert"]')?.textContent).toBe('この現場では、入庫したワークへの指定は上位システムが行います。画面からは指定できません（何も変えていません）。表示を確かめてください。');
  });
});

describe('App（上位との連携。ワークの、上位の役割の画面と操作）', () => {
  it('今のモードが届くまでは、ワークの画面を出さない（出す操作を、推測で決めない）', () => {
    window.location.hash = '#/works';
    const link = createFakeLink();
    const { container } = render(<App link={link} />);
    act(() => {
      link.emitConnection('connected');
      link.emitWorks(works);
    });
    expect(container.textContent).toContain('ワークの一覧を読み込んでいます。');

    act(() => link.emitHostLink(standard));
    expect(container.querySelector('tbody tr')?.textContent).toContain('W-1');
  });

  it('ワークがスタンダードなら、ワークの画面に上位の役割の操作を出さず、所在の手直しは所在だけを送る', async () => {
    window.location.hash = '#/works';
    const link = createFakeLink({ connection: 'connected', hostLink: standard, works });
    link.respondToWorks('corrected');
    const { container } = render(<App link={link} />);

    expect(buttons(container)).toEqual(['所在を直す', '取り除いた']);
    click([...container.querySelectorAll('main button')].find((b) => b.textContent === '所在を直す')!);
    const dialog = container.querySelector('[role="dialog"]')!;
    const select = (label: string) => dialog.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`)!;
    const choose = (label: string, value: string) =>
      act(() => {
        Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')?.set?.call(select(label), value);
        select(label).dispatchEvent(new Event('change', { bubbles: true }));
      });
    choose('所在の種類', 'ローダーの上');
    choose('ローダー', 'LD0001');
    await act(async () => {
      click([...dialog.querySelectorAll('button')].find((b) => b.textContent === '所在を保存する')!);
      await Promise.resolve();
    });

    expect(link.workCommands).toEqual([{ kind: 'place', work: 'W-1', place: { kind: 'loader', serialNumber: 'LD0001' } }]);
  });

  it('ワークがインテグレーテッドなら、今までどおり、指定と加工のリクエストの出し直しを出す', () => {
    window.location.hash = '#/works';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: integrated, works })} />);

    expect(buttons(container)).toEqual(['指定する', '所在を直す', '加工のリクエストを出し直す', '取り除いた']);
  });

  it('届いているモードがまだインテグレーテッドでも、サーバーがワークの中身を送っていなければ（様子が入れ違いに届いた）、上位の役割の操作を出さない', () => {
    window.location.hash = '#/works';
    const left: WorksSnapshot = { ...works, designationSource: 'heldByHost', screenDesignation: 'byHost', contentsHeldByHost: true };
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: integrated, works: left })} />);

    expect(buttons(container)).toEqual(['所在を直す', '取り除いた']);
    expect([...container.querySelectorAll('th')].map((h) => h.textContent)).not.toContain('レシピ');
  });

  it('届いているモードがまだインテグレーテッドでも、サーバーが入庫の指定をするもとを「上位に任せている」と送っていれば、レシピのタブを出さない', () => {
    window.location.hash = '#/consumableConfig';
    const left: ConfigurationSnapshot = { ...configuration, workDesignationSource: 'heldByHost' };
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: integrated, configuration: left })} />);

    expect(tabs(container)).toContain('ローダー');
    expect(tabs(container)).not.toContain('レシピ');
  });

  it('今のモードが届くまでは、消耗品の構成の画面を出さず、ワークがスタンダードなら、レシピのタブを出さない', () => {
    window.location.hash = '#/consumableConfig';
    const link = createFakeLink();
    const { container } = render(<App link={link} />);
    act(() => {
      link.emitConnection('connected');
      link.emitConfiguration(configuration);
    });
    expect(container.textContent).toContain('消耗品の構成を読み込んでいます。');

    act(() => link.emitHostLink(standard));
    expect(tabs(container)).toContain('ローダー');
    expect(tabs(container)).not.toContain('レシピ');
  });

  it('ワークがインテグレーテッドなら、レシピのタブを出す', () => {
    window.location.hash = '#/consumableConfig';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: integrated, configuration })} />);

    expect(tabs(container)).toContain('レシピ');
  });
});

describe('App（消耗品のスタンダード。入れ物の一覧と、上位の役割の画面）', () => {
  const consumableStandard: HostLinkSnapshot = { ...integrated, consumableMode: 'standard', hostConnection: 'connected', consumableLinked: true, sendsReports: true };
  const containers: ContainersSnapshot = {
    version: 1,
    containers: [
      { id: 'P-1', kind: 'BLADE', place: { kind: 'station', serialNumber: 'ST0001' } },
      { id: 'P-2', kind: 'BLADE', place: { kind: 'lost', lostReason: 'idMismatch' } },
    ],
  };

  it('消耗品の検索の画面に、消耗品の記録の代わりに、入れ物の ID・種類・所在を出し、取り除いたを送る', async () => {
    window.location.hash = '#/consumables';
    const link = createFakeLink({ connection: 'connected', hostLink: consumableStandard, containers, configuration });
    const { container } = render(<App link={link} />);

    expect([...container.querySelectorAll('main th')].map((h) => h.textContent)).toEqual(['ID', '種類', '所在', '操作']);
    expect(container.querySelector('main tbody')?.textContent).toContain('所在不明（受け渡しで、約束と違う入れ物の ID が届きました）');
    expect(buttons(container)).toEqual(['取り除いた', '所在を直す', '取り除いた']);

    click(container.querySelector('main tbody tr button')!);
    await act(async () => {
      click([...container.querySelectorAll('[role="alertdialog"] button')].find((b) => b.textContent === '取り除いたにする')!);
      await Promise.resolve();
    });
    expect(link.containerCommands).toEqual([{ kind: 'remove', container: 'P-1' }]);
  });

  it('装置とストッカー、ステーションの在庫の画面は、上位システムが受け持つことを出す', () => {
    window.location.hash = '#/devices';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: consumableStandard })} />);

    expect(container.querySelector('main')?.textContent).toContain(
      'この現場では、装置のストッカーの設定とステーションの在庫は、上位システムが受け持ちます（消耗品のスタンダード）。入れ物の所在は「消耗品の検索と手入力」の画面で見られます。',
    );
  });

  it('消耗品の構成の画面は、品種のタブを出さない', () => {
    window.location.hash = '#/consumableConfig';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: consumableStandard, configuration })} />);

    expect(tabs(container)).not.toContain('品種');
    expect(tabs(container)).toContain('レシピ');
  });
});
