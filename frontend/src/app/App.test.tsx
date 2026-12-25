import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { App as BusinessApp, type AppProps } from './App';
import { initialRoles } from '../features/auth/permissions';
import { ClockContext } from '../shared/utils/clock';
import { createFakeLink, type FakeLink } from '../testing/fakeLink';
import type { MapSnapshot } from '../features/routing/api/mapSnapshot';
import type { DeviceStatus, EquipmentStatusSnapshot } from '../features/tool/api/equipmentStatus';
import { sampleEquipment, sampleLayout } from './demo/sampleLayout';
import { configurationRevisions, equipmentRevisions, fleetRevisions } from '../testing/revisions';
import { byText, input } from '../testing/queries';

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

/** サーバーから届いたことにするマップ（見本と同じ並び。気をつけることは、まだ届かないので空）。 */
const serverMap: MapSnapshot = { version: 1, mapVersion: 3, layout: sampleLayout, equipment: sampleEquipment.map((e) => ({ ...e, attentions: [] })) };

/** サーバーから届いたことにする装置の様子。 */
const deviceStatus = (id: string, more: Partial<DeviceStatus> = {}): DeviceStatus => ({
  id,
  panel: 'D1',
  shortage: 0,
  collectWaiting: 0,
  mismatchedSlots: [],
  setupErrors: [],
  stocker: [{ variety: 'DR-5', target: 1, have: 1, priority: null }],
  slots: { total: 2, free: 1, delivering: 0 },
  processing: [],
  stockerSlots: [
    { stocker: 1, slot: 1, consumable: { id: 'T-1', variety: 'DR-5', condition: 'new', mismatched: false, discardRequested: false, recovery: { state: 'none' } } },
    { stocker: 1, slot: 2, consumable: null },
  ],
  handover: [],
  platePlaces: [],
  ...more,
});

/** サーバーから届いたことにする装置とステーションの様子。 */
const equipmentStatus: EquipmentStatusSnapshot = {
  version: 1,
  revisions: equipmentRevisions,
  devices: [deviceStatus('AA0001'), deviceStatus('BB0001', { panel: 'D2' })],
  stations: [
    {
      id: 'ST0001',
      panel: 'ST',
      needsCheck: 1,
      replenishWaiting: 0,
      stock: [{ variety: 'DR-5', available: 0, reserved: 1, replenishWaiting: 0 }],
      items: [
        { id: 'T-5', variety: 'DR-5', condition: 'new', arrivedAt: new Date('2026-11-25T09:30:00Z'), state: { kind: 'reserved', device: 'AA0001' } },
        { id: 'X-1', variety: null, condition: null, arrivedAt: new Date('2026-11-25T08:12:00Z'), state: { kind: 'needsCheck', reason: 'idMismatch', shipmentRequested: false } },
      ],
      emptyPlates: [],
      plateRequests: [],
    },
  ],
  varieties: ['DR-5', 'DR-6'],
};

/** つながって、運転中の様子が届いた偽物のつながり。 */
const connected = (): FakeLink =>
  createFakeLink({ connection: 'connected', status: { version: 1, state: 'started' }, map: serverMap, transports: { version: 1, transports: [] } });

const runSwitch = (c: HTMLElement) => c.querySelector<HTMLElement>('[role="group"][aria-label="運転状態"]')!;
const headerStatus = (c: HTMLElement) => c.querySelector('header [role="status"]')?.textContent;

/** 運転の切り替えで「停止」を押し、確かめる画面で「停止する」を押す。 */
async function stopFromSwitch(c: HTMLElement) {
  click(byText(runSwitch(c), '停止'));
  await act(async () => {
    click(byText(c.querySelector('[role="alertdialog"]')!, '停止する'));
    await Promise.resolve();
  });
}

describe('App', () => {
  it('入り口は、全体の様子（マップ）の画面にする', () => {
    const { container } = render(<App link={connected()} />);

    expect(container.querySelector('header')?.textContent).toContain('FlowHub');
    expect(container.querySelector('svg[aria-label="マップ"]')).not.toBeNull();
  });

  it('メニューで選んだ画面に切り替え、URL の # のあとに覚える', () => {
    window.location.hash = '';
    const { container } = render(<App link={connected()} />);

    click(container.querySelector('button[aria-controls="main-menu"]')!);
    click(container.querySelector('[data-screen="transports"]')!);

    expect(container.querySelector('h1')?.textContent).toBe('搬送の一覧');
    expect(container.querySelector('[role="tablist"][aria-label="搬送の段階"]')).not.toBeNull();
    expect(window.location.hash).toBe('#/transports');

    click(container.querySelector('button[aria-controls="main-menu"]')!);
    click(container.querySelector('[data-screen="map"]')!);
    expect(container.querySelector('svg[aria-label="マップ"]')).not.toBeNull();
  });

  it('搬送の一覧は、届いた搬送で出し、取りやめをサーバーへ送って、結果の知らせを出す', async () => {
    window.location.hash = '#/transports';
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'started' }, map: serverMap });
    const { container } = render(<App link={link} />);
    expect(container.textContent).toContain('搬送の一覧を読み込んでいます。');

    act(() =>
      link.emitTransports({
        version: 1,
        transports: [
          {
            id: 12,
            source: 'ST0001',
            destination: 'AA0001',
            neededBy: new Date('2026-11-25T10:00:00Z'),
            purpose: 'delivery',
            method: 'kanban',
            cargo: [{ variety: 'DR-5', count: 2 }],
            stage: 'movingToSource',
            agv: 'AG0001',
            hostRequested: false,
            paused: false,
            notReady: null,
            plate: null,
          },
        ],
      }),
    );
    const row = container.querySelector('tbody tr')!;
    expect(row.textContent).toContain('ST0001 から AA0001');
    expect(row.textContent).toContain('DR-5 2個');
    expect(row.textContent).toContain('搬送元へ移動');

    link.respondToCancel('stoppingAfterTransfer');
    click(byText(row, '取りやめる'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '取りやめる'));
      await Promise.resolve();
    });

    expect(link.canceledTransports).toEqual([12]);
    expect(container.querySelector('main [role="status"]')?.textContent).toContain('キャリアを上げたところで止まります');
    window.location.hash = '';
  });

  it('消耗品の検索は、届いた消耗品の記録で開き、指名をサーバーへ送る', async () => {
    window.location.hash = '#/consumables/T-5';
    const link = connected();
    const { container } = render(<App link={link} />);
    expect(container.textContent).toContain('消耗品の記録を読み込んでいます。');

    act(() => {
      link.emitEquipment(equipmentStatus);
      link.emitConsumables({
        version: 1,
        consumables: [
          {
            id: 'T-5',
            variety: 'DR-5',
            processType: 'drill',
            condition: 'new',
            location: { kind: 'station', station: 'ST0001' },
            checkReason: null,
            reservation: null,
            designation: null,
            shipping: false,
          },
        ],
      });
    });
    const item = container.querySelector('[aria-labelledby="item-title"]')!;
    expect(item.textContent).toContain('ST0001');
    expect(byText(container, '手入力で登録する').disabled).toBe(false);

    const select = item.querySelector<HTMLSelectElement>('select[aria-label="届ける装置"]')!;
    act(() => {
      select.value = 'BB0001';
      select.dispatchEvent(new Event('change', { bubbles: true }));
    });
    await act(async () => {
      click(byText(item, '指名する'));
      await Promise.resolve();
    });

    expect(link.consumableCommands).toEqual([{ kind: 'designate', consumable: 'T-5', device: 'BB0001' }]);
    window.location.hash = '';
  });

  it('在庫の手入力で消したら、サーバーへ送り、開いていた消耗品を閉じる', async () => {
    window.location.hash = '#/consumables/T-5';
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() => {
      link.emitEquipment(equipmentStatus);
      link.emitConsumables({
        version: 1,
        consumables: [
          { id: 'T-5', variety: 'DR-5', processType: 'drill', condition: 'new', location: { kind: 'station', station: 'ST0001' }, checkReason: null, reservation: null, designation: null, shipping: false },
        ],
      });
    });

    click(byText(container, '記録を消す'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '記録を消す'));
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(link.consumableCommands).toEqual([{ kind: 'delete', consumable: 'T-5' }]);
    expect(window.location.hash).toBe('#/consumables');
    window.location.hash = '';
  });

  it('AGV と AGV の種類の登録は、届いた登録で出し、種類を消すのをサーバーへ送って、断られたら理由を出す', async () => {
    window.location.hash = '#/agvs';
    const link = connected();
    const { container } = render(<App link={link} />);
    expect(container.textContent).toContain('AGV と AGV の種類の登録を読み込んでいます。');

    act(() =>
      link.emitFleet({
        version: 1,
        revisions: fleetRevisions,
        types: [{ id: 'small', name: '小さい AGV', forward: 500, backward: 250, rotation: 90, chargeAt: 20, resumeAt: 80, special: false }],
        entries: [],
        defaults: { chargeAt: 20, resumeAt: 80 },
        carriers: ['X'],
      }),
    );
    expect(byText(container, 'AGV を加える').disabled).toBe(false);

    link.respondToAgvTypes('inUse');
    const row = [...container.querySelectorAll('[aria-labelledby="type-title"] tbody tr')].find((r) => r.textContent?.includes('小さい AGV'))!;
    click(byText(row, '消す'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '種類を消す'));
      await Promise.resolve();
    });

    expect(link.agvTypeCommands).toEqual([{ kind: 'delete', id: 'small' }]);
    expect(link.settingRevisions).toEqual([fleetRevisions.agvType]);
    expect(container.querySelector('[aria-labelledby="type-title"] [role="alert"]')?.textContent).toBe('その種類を使う AGV があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
    window.location.hash = '';
  });

  it('AGV を加えるのをサーバーへ送る', async () => {
    window.location.hash = '#/agvs';
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() =>
      link.emitFleet({
        version: 1,
        revisions: fleetRevisions,
        types: [{ id: 'small', name: '小さい AGV', forward: 500, backward: 250, rotation: 90, chargeAt: 20, resumeAt: 80, special: false }],
        entries: [],
        defaults: { chargeAt: 20, resumeAt: 80 },
        carriers: ['X'],
      }),
    );

    click(byText(container, 'AGV を加える'));
    const d = container.querySelector('[role="dialog"]')!;
    change(d.querySelector<HTMLInputElement>('input[aria-label="AGV の番号"]')!, 'AG0005');
    change(d.querySelector<HTMLSelectElement>('select[aria-label="AGV の種類"]')!, 'small');
    change(d.querySelector<HTMLSelectElement>('select[aria-label="キャリアの種類"]')!, 'X');
    await act(async () => {
      click(byText(d, 'AGV を保存する'));
      await Promise.resolve();
    });

    expect(link.agvRegistrationCommands).toEqual([{ kind: 'add', id: 'AG0005', type: 'small', carrier: 'X' }]);
    expect(link.settingRevisions).toEqual([fleetRevisions.agv]);
    window.location.hash = '';
  });

  it('URL で指定した装置を、装置とストッカーの画面で開く', () => {
    window.location.hash = '#/devices/BB0001';
    const link = connected();
    const { container } = render(<App link={link} />);
    expect(container.textContent).toContain('装置とステーションの様子を読み込んでいます。');

    act(() => link.emitEquipment(equipmentStatus));

    expect(container.querySelector<HTMLSelectElement>('select[aria-label="装置"]')?.value).toBe('BB0001');
    expect(container.textContent).toContain('BB0001（受け渡しパネル D2）');
    window.location.hash = '';
  });

  it('装置とストッカーの画面で、届いた装置の中を出し、設定の保存をサーバーへ送って、断られたら理由を出す', async () => {
    window.location.hash = '#/devices/AA0001';
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() => link.emitEquipment(equipmentStatus));
    expect(container.querySelector('[aria-labelledby="inside-title"]')?.textContent).toContain('T-1');

    link.respondToConsumables('exceedsSlots');
    click(byText(container, '設定を変える（段取り替え）'));
    await act(async () => {
      click(byText(container, '設定を保存する'));
      await Promise.resolve();
    });

    expect(link.consumableCommands).toEqual([{ kind: 'stockerSetting', device: 'AA0001', counts: [{ variety: 'DR-5', count: 1, priority: null }], revision: 'r-stocker' }]);
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('個数の合計がスロットの数を超えているので、保存できませんでした（何も変えていません）。スロットの数までで入れてください。');
    window.location.hash = '';
  });

  it('ステーションの在庫の画面で、届いた消耗品を出し、出庫をサーバーへ送る', async () => {
    window.location.hash = '#/station';
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() => link.emitEquipment(equipmentStatus));
    expect(container.textContent).toContain('届ける予約あり（AA0001 へ）');

    link.respondToConsumables('inAssignedTransport');
    const row = [...container.querySelectorAll('[aria-labelledby="items-title"] tbody tr')].find((r) => r.textContent?.includes('T-5'))!;
    click(byText(row, '出庫する'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '出庫する'));
      await Promise.resolve();
    });

    expect(link.consumableCommands).toEqual([{ kind: 'ship', consumable: 'T-5' }]);
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('届ける搬送に AGV を割り当て済みなので、出庫できませんでした（何も変えていません）。表示を確かめてください。');
    window.location.hash = '';
  });

  it('要確認の消耗品を直すときは、要確認になったわけを出し、直した内容をサーバーへ送る', async () => {
    window.location.hash = '#/station';
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() => link.emitEquipment(equipmentStatus));

    click(byText(container, '確かめて直す'));
    const dialog = container.querySelector('[role="dialog"]')!;
    expect(dialog.textContent).toContain('装置で ID が食い違ったので、回収しました。');
    const select = dialog.querySelector<HTMLSelectElement>('select')!;
    expect([...select.options].map((o) => o.value)).toEqual(['', 'DR-5', 'DR-6']);
    act(() => {
      select.value = 'DR-6';
      select.dispatchEvent(new Event('change', { bubbles: true }));
    });
    click(dialog.querySelector<HTMLInputElement>('input[value="used"]')!);
    await act(async () => {
      click(byText(dialog, '直して、要確認を外す'));
      await Promise.resolve();
    });

    expect(link.consumableCommands).toEqual([{ kind: 'correct', consumable: 'X-1', variety: 'DR-6', condition: 'used' }]);
    window.location.hash = '';
  });

  it('マップの編集で保存していない変更があれば、ほかの画面へ移る前に確かめる', async () => {
    window.location.hash = '#/mapEdit';
    const { container } = render(<App link={connected()} />);
    await act(() => Promise.resolve()); // 下書きが届くのを待つ

    click(container.querySelector('[aria-label="置くもの"] button[data-tool="Normal"]')!);
    click(container.querySelector('[data-cell]')!);
    click(container.querySelector('button[aria-controls="main-menu"]')!);
    click(container.querySelector('[data-screen="transports"]')!);

    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('保存していない変更を捨てて移りますか？');
    click([...dialog.querySelectorAll('button')].find((b) => b.textContent === '変更を捨てて移る')!);
    expect(container.querySelector('h1')?.textContent).toBe('搬送の一覧');
    window.location.hash = '';
  });

  it('公開中のマップも下書きもなければ、パネルの一辺を入れて空のマップから編集を始め、置いたパネルを保存できる', async () => {
    window.location.hash = '#/mapEdit';
    const link = connected();
    link.respondToMapDraftLoad({ revision: 0, savedAt: null, publishedVersion: 0, draft: null, heights: {} });
    const { container } = render(<App link={link} />);
    await act(() => Promise.resolve());

    change(input(container, 'パネルの一辺'), '900');
    click(byText(container, '空のマップから始める'));
    expect(container.textContent).toContain('下書き：版1（まだ保存していません）');

    click(container.querySelector('[aria-label="置くもの"] button[data-tool="Normal"]')!);
    click(container.querySelector('[data-cell]')!);
    await act(async () => {
      click(byText(container, '下書きを保存する'));
      await Promise.resolve();
    });

    const sent = link.savedMapDrafts;
    expect(sent.map((d) => d.revision)).toEqual([0]);
    expect(sent[0]!.draft.layout.panelSizeMm).toBe(900);
    expect(sent[0]!.draft.layout.panels.map((p) => p.id)).toEqual(['P1']);
    window.location.hash = '';
  });

  it('マップの編集は、サーバーの下書きを読み、読んだときの番号で保存する。古い番号なら理由を出す', async () => {
    window.location.hash = '#/mapEdit';
    const link = connected();
    link.respondToMapDraftLoad({ revision: 7, savedAt: null, publishedVersion: 2, draft: { layout: serverMap.layout, outlines: {} }, heights: {} });
    const { container } = render(<App link={link} />);
    expect(container.textContent).toContain('マップの下書きを読み込んでいます');
    await act(() => Promise.resolve());
    expect(container.textContent).toContain('公開中：版2');

    click(container.querySelector('[aria-label="置くもの"] button[data-tool="Normal"]')!);
    click(container.querySelector('[data-cell]')!);
    await act(async () => {
      click(byText(container, '下書きを保存する'));
      await Promise.resolve();
    });
    expect(link.savedMapDrafts.map((d) => d.revision)).toEqual([7]);

    link.respondToMapDraftSave({ result: 'stale', revision: 9 });
    click(container.querySelector('[aria-label="置くもの"] button[data-tool="Normal"]')!);
    click(container.querySelectorAll('[data-cell]')[1]!);
    await act(async () => {
      click(byText(container, '下書きを保存する'));
      await Promise.resolve();
    });
    expect(link.savedMapDrafts.map((d) => d.revision)).toEqual([7, 8]);
    expect(container.querySelector('[role="alert"]')?.textContent).toContain('ほかの人が下書きを保存したか公開したので、保存しませんでした');

    // 検証は、サーバーが確かめた問題を出す
    link.respondToMapDraftValidation(['P9 がどこにもつながっていません。']);
    await act(async () => {
      click(byText(container, '確かめる（検証）'));
      await Promise.resolve();
    });
    expect(link.validatedMapDrafts).toHaveLength(1);
    expect(container.textContent).toContain('P9 がどこにもつながっていません。');
    window.location.hash = '';
  });

  it('マップの編集で、検証のあとに公開を送り、公開したら公開した版から始め直す', async () => {
    window.location.hash = '#/mapEdit';
    // 走っている AGV がないことを確かめられるよう、AGV の様子（0台）も届いている形にする（RX-5）
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'stopped' }, map: serverMap, transports: { version: 1, transports: [] }, agvs: { version: 1, agvs: [] } });
    link.respondToMapDraftLoad({ revision: 3, savedAt: null, publishedVersion: 1, draft: { layout: serverMap.layout, outlines: {} }, heights: {} });
    const { container } = render(<App link={link} />);
    await act(() => Promise.resolve());
    await act(async () => {
      click(byText(container, '確かめる（検証）'));
      await Promise.resolve();
    });
    link.respondToMapDraftLoad({ revision: 4, savedAt: null, publishedVersion: 2, draft: { layout: serverMap.layout, outlines: {} }, heights: {} });
    click(byText(container, '版2を公開する'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '版2を公開する'));
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(link.publishedMapDrafts.map((p) => p.revision)).toEqual([3]);
    expect(container.textContent).toContain('公開中：版2');
    window.location.hash = '';
  });

  it('マップの編集で、AGV の様子が届いていなければ、走っている AGV がないとみなさず、公開を押せない', async () => {
    window.location.hash = '#/mapEdit';
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'stopped' }, map: serverMap, transports: { version: 1, transports: [] } });
    link.respondToMapDraftLoad({ revision: 3, savedAt: null, publishedVersion: 1, draft: { layout: serverMap.layout, outlines: {} }, heights: {} });
    const { container } = render(<App link={link} />);
    await act(() => Promise.resolve());
    await act(async () => {
      click(byText(container, '確かめる（検証）'));
      await Promise.resolve();
    });

    expect(byText(container, '版2を公開する').disabled).toBe(true);
    expect(container.textContent).toContain('走っている AGV がないかを確かめられません');
    window.location.hash = '';
  });


  it('消耗品の構成は、届くまで読み込み中を出し、届いた加工の種類と品種を出して、操作をサーバーへ送る', async () => {
    window.location.hash = '#/consumableConfig';
    const link = connected();
    const { container } = render(<App link={link} />);
    expect(container.textContent).toContain('消耗品の構成を読み込んでいます');

    act(() =>
      link.emitConfiguration({
        version: 1,
        revisions: configurationRevisions,
        processKinds: [{ name: 'drill' }, { name: 'mill' }],
        kinds: [],
        plateTypes: [],
        varieties: [{ name: 'DR-5', kind: 'grinderWheel', ids: [], stockedIds: [], inUse: false}],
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
      }),
    );
    expect(container.querySelector('tbody')?.textContent).toContain('drill');
    link.respondToConfiguration('inUse');
    click([...container.querySelectorAll('tbody tr')].find((r) => r.textContent?.includes('mill'))!.querySelectorAll('button')[0]!);
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '加工の種類を消す'));
      await Promise.resolve();
    });

    expect(link.configurationCommands).toEqual([{ kind: 'deleteProcessKind', name: 'mill' }]);
    expect(link.settingRevisions).toEqual([configurationRevisions.process]);
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('その加工の種類に入れた消耗品の種類があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
    window.location.hash = '';
  });

  it('サーバーから届いた装置とステーションの様子で、マップの札とカードを出す', () => {
    window.location.hash = '';
    const link = connected();
    const { container } = render(<App link={link} />);
    const dev1 = () => container.querySelector('[data-equipment="AA0001"]');
    expect(dev1()?.getAttribute('aria-label')).toBe('AA0001'); // 様子が届くまでは、札がない

    act(() =>
      link.emitEquipment({
        version: 1,
        revisions: equipmentRevisions,
        devices: [
          {
            id: 'AA0001',
            panel: 'D1',
            shortage: 2,
            collectWaiting: 0,
            mismatchedSlots: [],
            setupErrors: [],
            stocker: [{ variety: 'DR-5', target: 3, have: 1, priority: null }],
            slots: { total: 10, free: 8, delivering: 0 },
            processing: [],
            stockerSlots: [],
            handover: [],
            platePlaces: [],
          },
        ],
        stations: [],
        varieties: ['DR-5'],
      }),
    );

    expect(dev1()?.getAttribute('aria-label')).toBe('AA0001（不足 2）');
    click(dev1()!);
    const card = container.querySelector('[data-agv-card]');
    expect(card?.textContent).toContain('まだ 2個足りません');
    expect(card?.textContent).toContain('DR-5');
  });

  it('マップが届くまでは、読み込んでいることを出す。届いたら、サーバーのマップと装置とステーションを描き、版を出す', () => {
    window.location.hash = '';
    const link = createFakeLink({ connection: 'connected', status: { version: 1, state: 'started' } });
    const { container } = render(<App link={link} />);
    expect(container.textContent).toContain('マップを読み込んでいます');
    expect(container.querySelector('svg[aria-label="マップ"]')).toBeNull();

    act(() =>
      link.emitMap({
        version: 1,
        mapVersion: 7,
        layout: { panelSizeMm: 1000, panels: sampleLayout.panels.filter((p) => p.id !== 'SP'), connections: sampleLayout.connections.filter((c) => c.to !== 'SP') },
        equipment: [{ id: sampleEquipment[2]!.id, kind: 'device', panel: sampleEquipment[2]!.panel, outlineMm: sampleEquipment[2]!.outlineMm, attentions: [] }],
      }),
    );

    expect(container.querySelector('svg[aria-label="マップ"]')).not.toBeNull();
    expect(container.querySelectorAll('[data-equipment]')).toHaveLength(1);
    expect(container.querySelector('[data-panel="SP"]')).toBeNull();
    click(container.querySelector('button[aria-controls="main-menu"]')!);
    expect(container.textContent).toContain('マップ 版7');
  });

  // ---- AGV の様子 ----

  it('サーバーから届いた AGV を、マップの上と、位置がわからない列に描き、変わったら描き直す', () => {
    const link = connected();
    const { container } = render(<App link={link} />);
    expect(container.querySelector('[data-agv]')).toBeNull(); // 届くまでは、いない

    act(() =>
      link.emitAgvs({
        version: 1,
        agvs: [
          { id: 'AG0001', panel: 'P3', heading: 90, state: 'moving', control: 'auto', carrierMoving: false, batteryPercent: 72, reservedPanels: [], route: [], transport: null, manual: 'none' },
          { id: 'AG0002', panel: null, heading: null, state: 'unregistered', control: 'detached', carrierMoving: false, batteryPercent: null, reservedPanels: [], route: [], transport: null, manual: 'none' },
        ],
      }),
    );
    const agv1 = container.querySelector('[data-agv="AG0001"]');
    expect(agv1?.hasAttribute('data-unplaced')).toBe(false);
    expect(agv1?.textContent).toBe('AG0001'); // 印の名前は ID そのまま
    expect(container.querySelector('[data-agv="AG0002"]')?.hasAttribute('data-unplaced')).toBe(true);

    act(() =>
      link.emitAgvs({
        version: 2,
        agvs: [{ id: 'AG0001', panel: 'P4', heading: 90, state: 'idle', control: 'auto', carrierMoving: false, batteryPercent: 71, reservedPanels: [], route: [], transport: null, manual: 'none' }],
      }),
    );
    expect(container.querySelector('[data-agv="AG0001"]')?.getAttribute('transform')).toContain('translate(4500 1500)'); // P4 の十字
    expect(container.querySelector('[data-agv="AG0002"]')).toBeNull();
  });

  it('予約しているパネルと走る予定の経路、割り当て済みの搬送を、サーバーから届いた様子で出す', () => {
    const link = createFakeLink({
      connection: 'connected',
      map: serverMap,
      status: { version: 1, state: 'started' },
      agvs: {
        version: 1,
        agvs: [
          {
            id: 'AG0001', panel: 'P3', heading: 90, state: 'moving', control: 'auto', carrierMoving: false, batteryPercent: 72,
            reservedPanels: ['P3', 'P4'], route: ['P3', 'P4', 'P5'],
            transport: { id: 12, from: 'ST0001', to: 'AA0001', stage: 'movingToDestination', paused: false },
            manual: 'none',
          },
        ],
      },
    });
    const { container } = render(<App link={link} />);

    expect(container.querySelectorAll('[data-reserved]')).toHaveLength(2);
    expect(container.querySelectorAll('[data-route]')).toHaveLength(2); // P3→P4、P4→P5
    click(container.querySelector('[data-agv="AG0001"]')!);
    const card = container.querySelector('[data-agv-card]');
    expect(card?.textContent).toContain('#12 ST0001 から AA0001 へ');
    expect(card?.textContent).toContain('搬送先へ移動');
  });

  it('位置がわからない AGV を押すと、カードを開き、位置を「わからない」と出す', () => {
    const link = createFakeLink({
      connection: 'connected',
      map: serverMap,
      status: { version: 1, state: 'started' },
      agvs: { version: 1, agvs: [{ id: 'AG0002', panel: null, heading: null, state: 'unregistered', control: 'detached', carrierMoving: false, batteryPercent: null, reservedPanels: [], route: [], transport: null, manual: 'none' }] },
    });
    const { container } = render(<App link={link} />);

    click(container.querySelector('[data-agv="AG0002"]')!);

    const card = container.querySelector('[data-agv-card]');
    expect(card?.textContent).toContain('位置がわからない');
    expect(card?.textContent).toContain('わからない');
  });

  // ---- サーバーとのつながり ----

  it('サーバーから届いた運転状態を出し、変わったら差し替える', () => {
    const link = connected();
    const { container } = render(<App link={link} />);
    expect(headerStatus(container)).toBe('運転中');

    act(() => link.emitSystemStatus({ version: 2, state: 'stopped' }));

    expect(headerStatus(container)).toBe('停止中');
  });

  it('運転状態が届くまでは、確かめていることを出し、切り替えを押せない', () => {
    const { container } = render(<App link={createFakeLink({ connection: 'connected', map: serverMap })} />);

    expect(headerStatus(container)).toBe('運転状態を確かめています');
    expect(byText(runSwitch(container), '停止').disabled).toBe(true);
  });

  it('つながりが切れたら、帯で知らせ、運転の切り替えを押せなくする。つながったら戻す', () => {
    const link = connected();
    const { container } = render(<App link={link} />);

    act(() => link.emitConnection('reconnecting'));
    expect(container.querySelector('[role="alert"]')?.textContent).toContain('サーバーとつながっていません');
    expect(headerStatus(container)).toBe('運転中'); // 切れる前の様子を出したまま
    expect(byText(runSwitch(container), '停止').disabled).toBe(true);

    act(() => {
      link.emitConnection('connected');
      link.emitSystemStatus({ version: 1, state: 'started' });
    });
    expect(container.textContent).not.toContain('サーバーとつながっていません');
    expect(byText(runSwitch(container), '停止').disabled).toBe(false);
  });

  it('運転の切り替えはサーバーへ送り、表示は届いた様子で変える', async () => {
    const link = connected();
    const { container } = render(<App link={link} />);

    await stopFromSwitch(container);

    expect(link.sent).toEqual(['stop']);
    expect(headerStatus(container)).toBe('運転中'); // 送っただけでは変えない
    act(() => link.emitSystemStatus({ version: 2, state: 'stopped' }));
    expect(headerStatus(container)).toBe('停止中');
  });

  it('送って結果が返るまでは、切り替えを押せない（連打を防ぐ）', async () => {
    const link = connected();
    link.holdResponses();
    const { container } = render(<App link={link} />);

    await stopFromSwitch(container);
    expect(byText(runSwitch(container), 'スタート').disabled).toBe(true);

    await act(async () => {
      link.release();
      await Promise.resolve();
    });
    expect(byText(runSwitch(container), 'スタート').disabled).toBe(false);
  });

  it('マップ公開中にスタートを断られたら公開後の再操作を案内する', async () => {
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() => link.emitSystemStatus({ version: 2, state: 'stopped' }));
    link.respondWith('mapPublishing');
    click(byText(runSwitch(container), 'スタート'));
    await act(async () => click(byText(container.querySelector('[role="alertdialog"]')!, 'スタートする')));
    expect(container.textContent).toContain('マップを公開中です。');
    expect(container.textContent).toContain('公開後にもう一度スタートしてください。');
    expect(link.sent).toEqual(['start']);
  });

  it('マップが今の決まりに合わずスタートを断られたら直して公開し直すよう案内する', async () => {
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() => link.emitSystemStatus({ version: 2, state: 'stopped' }));
    link.respondWith('mapNeedsRepublish');
    click(byText(runSwitch(container), 'スタート'));
    await act(async () => click(byText(container.querySelector('[role="alertdialog"]')!, 'スタートする')));
    expect(container.textContent).toContain('公開中のマップが、今の決まりに合いません。');
    expect(container.textContent).toContain('マップの編集で直して、公開し直してからスタートしてください。');
  });

  it('マップを公開する前でスタートを断られたらマップを公開するよう案内する', async () => {
    const link = connected();
    const { container } = render(<App link={link} />);
    act(() => link.emitSystemStatus({ version: 2, state: 'stopped' }));
    link.respondWith('mapNotPublished');
    click(byText(runSwitch(container), 'スタート'));
    await act(async () => click(byText(container.querySelector('[role="alertdialog"]')!, 'スタートする')));
    expect(container.textContent).toContain('マップを公開してください。');
    expect(container.textContent).toContain('マップがまだ公開されていないので、スタートしていません。マップの編集で公開してからスタートしてください。');
    expect(link.sent).toEqual(['start']);
  });

  it('送れなかったら（応答がない・断られた）、メッセージで知らせる', async () => {
    const link = connected();
    link.respondWith('failed');
    const { container } = render(<App link={link} />);

    await stopFromSwitch(container);

    expect(container.textContent).toContain('停止できたかわかりません');
    expect(link.sent).toEqual(['stop']); // やり直さない
  });

  it('その画面だけの知らせの時刻は、画面の時計で出す', async () => {
    const link = connected();
    link.respondWith('failed');
    const { container } = render(
      <ClockContext.Provider value={() => new Date(2026, 11, 15, 10, 27)}>
        <App link={link} />
      </ClockContext.Provider>,
    );

    await stopFromSwitch(container);

    expect(container.textContent).toContain('10:27'); // 同じ日なので、時刻だけ
  });

  it('権限がなくて断られたら（403）、届いたかわからないとせず、権限がないことを知らせる', async () => {
    const link = connected();
    link.respondWith('forbidden');
    const { container } = render(<App link={link} />);

    await stopFromSwitch(container);

    expect(container.textContent).toContain('運転を停止する権限がありません');
    expect(container.textContent).not.toContain('停止できたかわかりません');
  });

  it('サーバーから届いたメッセージを出し、まだ見ていない件数をタブに出す。見たことにすると、サーバーに残す', async () => {
    window.localStorage.clear();
    window.location.hash = '#/transports';
    const link = connected();
    const { container, rerender } = render(<App link={link} />);
    await act(async () => {}); // どこまで見たかを、サーバーから読み終える
    const tab = () => container.querySelector('button[aria-controls="message-rail"]')!;

    act(() =>
      link.emitMessages({
        version: 1,
        messages: [
          { sequence: 2, at: new Date(), title: { ja: '行ける充電ポートがありません', en: '行ける充電ポートがありません' }, detail: { ja: 'AG0002 は、充電ポートが空いたら向かいます。', en: 'AG0002 は、充電ポートが空いたら向かいます。' } },
          { sequence: 1, at: new Date(), title: { ja: '搬送を中断しました', en: '搬送を中断しました' }, detail: { ja: '搬送 #11', en: '搬送 #11' } },
        ],
      }),
    );
    expect(tab().textContent).toContain('2'); // まだサーバーに残していなければ、すべて「まだ見ていない」

    click(tab());
    expect(container.querySelector('#message-rail')?.textContent).toContain('行ける充電ポートがありません');
    click(byText(container.querySelector('#message-rail')!, 'すべて見たことにする'));
    await act(async () => {});
    click(tab());
    expect(tab().getAttribute('aria-label')).toContain('0件');
    expect(link.seenMarks).toEqual([2]);
    expect(window.localStorage.length).toBe(0); // ブラウザーには覚えない

    // 開き直しても（ほかの端末でも）、サーバーに残した見たところを読む。新しく届いたものだけ「まだ見ていない」
    rerender(<App key="again" link={link} />);
    await act(async () => {});
    act(() =>
      link.emitMessages({
        version: 2,
        messages: [{ sequence: 3, at: new Date(), title: { ja: '予約が取れずに止まっています', en: '予約が取れずに止まっています' }, detail: { ja: '', en: '' } }, { sequence: 2, at: new Date(), title: { ja: '行ける充電ポートがありません', en: '行ける充電ポートがありません' }, detail: { ja: '', en: '' } }],
      }),
    );
    expect(container.querySelector('button[aria-controls="message-rail"]')!.getAttribute('aria-label')).toContain('1件');
    window.location.hash = '';
  });

  it('ほかの端末で見たところをサーバーから読み、つなぎ直したときも読み直す', async () => {
    window.location.hash = '#/transports';
    const link = connected();
    link.respondToSeen(1);
    const { container } = render(<App link={link} />);
    await act(async () => {});
    const label = () => container.querySelector('button[aria-controls="message-rail"]')!.getAttribute('aria-label');
    act(() =>
      link.emitMessages({
        version: 1,
        messages: [{ sequence: 2, at: new Date(), title: { ja: '知らせ2', en: '知らせ2' }, detail: { ja: '', en: '' } }, { sequence: 1, at: new Date(), title: { ja: '知らせ1', en: '知らせ1' }, detail: { ja: '', en: '' } }],
      }),
    );
    expect(label()).toContain('1件');

    link.respondToSeen(2); // ほかの端末で、すべて見たことにした
    act(() => link.emitConnection('reconnecting'));
    act(() => link.emitConnection('connected'));
    await act(async () => {});
    expect(label()).toContain('0件');
    window.location.hash = '';
  });

  it('画面を閉じたら、サーバーとのつながりを切る', () => {
    const link = connected();
    const { rerender } = render(<App link={link} />);

    rerender(null);

    expect(link.connected).toBe(false);
  });

  // ---- AGV への操作 ----

  /** AG0001 が P3 にいて、AG0001 のカードを開いた形。 */
  function openAgv1(control: 'auto' | 'manual' = 'auto', manual: 'none' | 'destination' | 'steps' = 'none') {
    const link = createFakeLink({
      connection: 'connected',
      map: serverMap,
      status: { version: 1, state: 'started' },
      agvs: { version: 1, agvs: [{ id: 'AG0001', panel: 'P3', heading: 90, state: 'idle', control, carrierMoving: false, batteryPercent: 72, reservedPanels: [], route: [], transport: null, manual }] },
    });
    const rendered = render(<App link={link} />);
    click(rendered.container.querySelector('[data-agv="AG0001"]')!);
    const card = () => rendered.container.querySelector<HTMLElement>('[data-agv-card]')!;
    return { link, card, ...rendered };
  }

  const flush = () => act(async () => { await Promise.resolve(); await Promise.resolve(); });

  it('緊急停止は、確かめずにすぐサーバーへ送る', async () => {
    const { link, card } = openAgv1();

    click(byText(card(), '緊急停止'));
    await flush();

    expect(link.agvCommands).toEqual([{ id: 'AG0001', command: { kind: 'emergencyStop' } }]);
  });

  it('アラームクリアは、確かめてから送る', async () => {
    const { link, card, container } = openAgv1();

    click(byText(card(), 'アラームクリア'));
    expect(link.agvCommands).toEqual([]);
    click(byText(container.querySelector('[role="alertdialog"]')!, 'アラームクリアする'));
    await flush();

    expect(link.agvCommands).toEqual([{ id: 'AG0001', command: { kind: 'alarmClear' } }]);
  });

  it('受け付けられなかったときは、カードの中に理由を出す', async () => {
    const { link, card } = openAgv1();
    link.respondToAgv('refused');

    click(byText(card(), '緊急停止'));
    await flush();

    expect(card().querySelector('[data-agv-notice]')?.textContent).toContain('今の AGV の状態では、受け付けられませんでした');
  });

  it('送って結果が返るまでは、緊急停止のほかの操作を押せない', async () => {
    const { link, card } = openAgv1();
    link.holdResponses();

    click(byText(card(), '割り当て停止'));
    await flush();
    expect(byText(card(), 'アラームクリア').disabled).toBe(true);
    expect(byText(card(), '緊急停止').disabled).toBe(false);

    await act(async () => {
      link.release();
      await Promise.resolve();
    });
    await flush();
    expect(byText(card(), 'アラームクリア').disabled).toBe(false);
  });

  it('つながりが切れたら、緊急停止も押せない', () => {
    const { link, card } = openAgv1();

    act(() => link.emitConnection('reconnecting'));

    expect(byText(card(), '緊急停止').disabled).toBe(true);
  });

  it('マニュアルの行き先を、マップのパネルから選んで送る', async () => {
    const { link, card } = openAgv1('manual');

    await act(async () => {
      click(byText(card(), 'この行き先へ動かす'));
      await Promise.resolve();
    });

    expect(link.agvCommands).toEqual([{ id: 'AG0001', command: { kind: 'manualMove', destination: 'D1', arrival: null } }]); // ID の順で最初のパネル
  });

  it('マニュアルで行き先へ走っている途中は、サーバーから届いた様子で、ほかの指示を押せなくする', () => {
    const { card } = openAgv1('manual', 'destination');

    expect(byText(card(), 'この行き先へ動かす').disabled).toBe(true);
    expect(card().textContent).toContain('行き先へ走っている途中は、ほかの指示を送れません。');
  });
});
