import { act } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { click, render } from '../testing/render';
import { App as BusinessApp, type AppProps } from './App';
import { initialRoles } from '../features/auth/permissions';
import { createFakeLink } from '../testing/fakeLink';
import type { HostLinkSnapshot } from '../features/system/api/hostLinkSnapshot';
import type { WorksSnapshot } from '../features/work/api/worksSnapshot';
import type { WorkWatchSnapshot } from '../features/work/api/workWatch';
import type { AgvsSnapshot } from '../features/fleet/api/agvSnapshots';
import { sampleEquipment, sampleLayout } from './demo/sampleLayout';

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

const connected: HostLinkSnapshot = { version: 1, workMode: 'connected', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none', workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true };
const standard: HostLinkSnapshot = { ...connected, workMode: 'standard' };
const entered = new Date('2026-12-15T00:00:00Z');
const soon = () => new Date(Date.now() + 10 * 60_000);

const works: WorksSnapshot = {
  version: 1,
  works: [
    { id: 'W-0201', temporary: false, location: { kind: 'device', device: 'AA0001', phase: 'notTracked' }, form: 'framed', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: entered, waitingSince: entered },
    { id: 'W-0203', temporary: false, location: { kind: 'device', device: 'BB0001', phase: 'notTracked' }, form: 'framed', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: entered, waitingSince: entered },
  ],
  recipes: [],
  sizes: [],
  loaders: ['LD0001'],
  devices: ['AA0001', 'BB0001'],
  designationSource: 'heldByHost',
  screenDesignation: 'byHost',
  contentsHeldByHost: true,
  pendingDesignations: [],
};

const watch = (): WorkWatchSnapshot => ({
  version: 1,
  devices: [
    { serialNumber: 'AA0001', acceptSignals: 'heard', finishSignals: 'heard', accepting: false, processing: ['W-0201'], finished: [], expectedFinishAt: soon(), pickupWaits: { todayCount: 4, todayAverageSeconds: 95, latest: { seconds: 70, at: entered } } },
    { serialNumber: 'BB0001', acceptSignals: 'heard', finishSignals: 'heard', accepting: false, processing: [], finished: ['W-0203'], expectedFinishAt: null, pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: null } },
  ],
  loaders: [],
  waiting: [{ commandId: 'CMD-0031', workId: 'W-0204', source: { kind: 'loader', serialNumber: 'LD0001' }, destination: { kind: 'device', serialNumber: 'AA0001' }, reason: 'destinationNotAccepting' }],
  prepositions: [{ deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: soon() } }],
});

const serverMap = { version: 1, mapVersion: 3, layout: sampleLayout, equipment: sampleEquipment.map((e) => ({ ...e, attentions: [] })) };
const agvs: AgvsSnapshot = {
  version: 1,
  agvs: [
    { id: 'AG0002', panel: 'P6', heading: 180, state: 'idle', control: 'auto', carrierMoving: false, batteryPercent: 80, reservedPanels: ['P6'], route: [], transport: null, manual: 'none', waiting: { kind: 'none', agv: null, panel: null } },
    { id: 'AG0001', panel: 'P3', heading: 90, state: 'idle', control: 'auto', carrierMoving: false, batteryPercent: 70, reservedPanels: ['P3'], route: [], transport: null, manual: 'none', waiting: { kind: 'none', agv: null, panel: null } },
  ],
};

const tab = (c: HTMLElement, name: string) => [...c.querySelectorAll<HTMLButtonElement>('[role="tab"]')].find((t) => t.textContent?.startsWith(name))!;
const row = (c: HTMLElement, id: string) => [...c.querySelectorAll('main table tbody tr')].find((r) => r.textContent?.startsWith(id));

afterEach(() => {
  window.location.hash = '';
});

describe('App（ワークのコネクテッドの見える化）', () => {
  it('ワークの画面に、装置の様子、加工が終わる見込み、先回りの AGV、待ち時間の実績を出し、一覧の所在を装置の知らせに合わせる', () => {
    window.location.hash = '#/works';
    const { container } = render(<App link={createFakeLink({ connection: 'connected', hostLink: connected, works, workWatch: watch() })} />);

    expect(container.querySelector('header [data-host-link]')?.textContent).toContain('ワーク：コネクテッド');
    const aa1 = container.querySelector('[data-device-watch="AA0001"]')!;
    expect(aa1.textContent).toContain('加工中');
    expect(aa1.textContent).toContain('あと 10 分');
    expect(aa1.textContent).toContain('AG0002 を近くへ寄せています');
    expect(aa1.textContent).toContain('今日 4 回（平均 1 分 35 秒）');
    expect(container.querySelector('[data-device-watch="BB0001"]')?.textContent).toContain('加工が終わって、取りに来るのを待っている');
    // コネクテッドでも、上位の役割の操作は出さない（スタンダードと同じ）
    expect([...container.querySelectorAll('main button')].map((b) => b.textContent)).toEqual(['取り除いた', '取り除いた']);
    // 装置の上のワークは、場所だけ。装置が「加工が終わった」と知らせたワークだけ、そう出す
    expect(row(container, 'W-0201')?.querySelectorAll('td')[1]?.textContent).toBe('装置 AA0001');
    expect(row(container, 'W-0203')?.querySelectorAll('td')[1]?.textContent).toBe('装置 BB0001（加工が終わった）');
  });

  it('見える化が届く前と、スタンダードのときは、ワークの画面に何も足さない', () => {
    window.location.hash = '#/works';
    const link = createFakeLink({ connection: 'connected', hostLink: standard, works });
    const { container } = render(<App link={link} />);

    expect(row(container, 'W-0201')).toBeDefined();
    expect(container.querySelector('[data-device-watch]')).toBeNull();

    act(() => link.emitWorkWatch({ version: 1, devices: [], loaders: [], waiting: [], prepositions: [] }));
    expect(container.querySelector('[data-device-watch]')).toBeNull();
    expect(container.textContent).not.toContain('装置の様子');
  });

  it('搬送の一覧の待ち行列に、待たせている上位の頼みと、待っているわけを出す', () => {
    window.location.hash = '#/transports';
    const link = createFakeLink({ connection: 'connected', hostLink: connected, transports: { version: 1, transports: [] }, workWatch: watch() });
    const { container } = render(<App link={link} />);

    expect(tab(container, '待ち行列').textContent).toBe('待ち行列1');
    click(tab(container, '待ち行列'));
    const held = container.querySelector('[data-host-waiting]')!;
    expect(held.textContent).toContain('上位の頼み（待っている）');
    expect(held.textContent).toContain('CMD-0031');
    expect(held.textContent).toContain('搬送先が受け入れできない');

    // 待ちが解けたら、消える
    act(() => link.emitWorkWatch({ ...watch(), version: 2, waiting: [] }));
    expect(container.querySelector('[data-host-waiting]')).toBeNull();
    expect(tab(container, '待ち行列').textContent).toBe('待ち行列0');
  });

  it('待たせている上位の頼みの「取りやめ」は、確かめてから、コマンド ID でサーバーへ送り、結果の知らせを出す', async () => {
    window.location.hash = '#/transports';
    const link = createFakeLink({ connection: 'connected', hostLink: connected, transports: { version: 1, transports: [] }, workWatch: watch() });
    const { container } = render(<App link={link} />);
    click(tab(container, '待ち行列'));
    const pressed = (root: Element, name: string) => click([...root.querySelectorAll('button')].find((b) => b.textContent === name)!);

    pressed(container.querySelector('[data-host-waiting]')!, '取りやめ');
    expect(link.canceledHeldRequests).toEqual([]);
    await act(async () => {
      pressed(container.querySelector('[role="alertdialog"]')!, '取りやめる');
      await Promise.resolve();
    });

    expect(link.canceledHeldRequests).toEqual(['CMD-0031']);
    expect(container.querySelector('main [role="status"]')?.textContent).toBe('上位の頼み CMD-0031 を取りやめました。上位システムへ報告します。');
  });

  it('地図に、装置の様子の札と、先回りの AGV の札を出し、カードに中身を出す', () => {
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'started' }, hostLink: connected, map: serverMap, agvs, workWatch: watch() });
    const { container } = render(<App link={link} />);

    const aa1 = container.querySelector('[data-equipment="AA0001"]')!;
    expect([...aa1.querySelectorAll('[data-condition-tag]')].map((t) => t.textContent)).toEqual(['加工中']);
    expect([...container.querySelectorAll('[data-equipment="BB0001"] [data-condition-tag]')].map((t) => t.textContent)).toEqual(['取り待ち 1']);
    expect(container.querySelector('[data-equipment="CC0001"] [data-condition-tag]')).toBeNull();
    const ag2 = container.querySelector('[data-agv="AG0002"]')!;
    expect(ag2.querySelector('[data-preposition-tag]')?.textContent).toBe('AA0001 へ先回り');
    expect(container.querySelector('[data-agv="AG0001"] [data-preposition-tag]')).toBeNull();

    click(ag2);
    expect(container.querySelector('[data-agv-preposition]')?.textContent).toContain('装置 AA0001 の近くへ寄せています');

    click(aa1);
    const section = container.querySelector('[data-work-watch]')!;
    expect(section.textContent).toContain('加工中');
    expect(section.textContent).toContain('AG0002 を近くへ寄せています');
  });

  it('コネクテッドでなければ、地図は今までの見た目のまま', () => {
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'started' }, hostLink: standard, map: serverMap, agvs });
    const { container } = render(<App link={link} />);

    expect(container.querySelector('[data-agv="AG0002"]')).not.toBeNull();
    expect(container.querySelector('[data-condition-tag]')).toBeNull();
    expect(container.querySelector('[data-preposition-tag]')).toBeNull();
  });
});
