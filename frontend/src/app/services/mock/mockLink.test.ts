import { describe, expect, it, vi } from 'vitest';
import type { ServerHandlers } from '../../realtime/link';
import { agvId } from '../../../features/fleet/agv';
import { panelId } from '../../../features/routing/model';
import { createMockLink } from './mockLink';
import { createMockWorld, mockHostOf } from './mockWorld';

/** モックのつながりにつなぎ、届いた様子の最後を取り出せるようにする。 */
function connect(world = createMockWorld()) {
  const link = createMockLink(world);
  const handlers = {
    onConnection: vi.fn(),
    onSystemStatus: vi.fn(),
    onHostLink: vi.fn(),
    onAgvs: vi.fn(),
    onMessages: vi.fn(),
    onMap: vi.fn(),
    onEquipment: vi.fn(),
    onTransports: vi.fn(),
    onConsumables: vi.fn(),
    onFleet: vi.fn(),
    onConfiguration: vi.fn(),
    onWorks: vi.fn(),
    onWorkWatch: vi.fn(),
    onContainers: vi.fn(),
    onUnreadable: vi.fn(),
  } satisfies ServerHandlers;
  link.connect(handlers);
  const last = <K extends keyof typeof handlers>(key: K) => handlers[key].mock.calls.at(-1)![0] as Parameters<ServerHandlers[K]>[0];
  return { link, handlers, last };
}

describe('createMockLink（サーバーなしの見本のつながり）', () => {
  it('見本の日時と、保存した日時は、渡した時計で決める', async () => {
    const clock = vi.fn(() => new Date('2026-12-15T10:00:00Z'));
    const { link, last } = connect(createMockWorld('integrated', clock));
    expect(last('onMessages').messages[0]?.at).toEqual(new Date('2026-12-15T09:55:00Z'));

    clock.mockReturnValue(new Date('2026-12-15T10:30:00Z'));
    const loaded = await link.loadMapDraft();
    if (loaded === 'failed' || loaded.draft === null) throw new Error('下書きを読めない');
    await link.saveMapDraft(loaded.revision, loaded.draft);
    expect(await link.loadMapDraft()).toMatchObject({ savedAt: new Date('2026-12-15T10:30:00Z') });
  });

  it('つなぐと、つながったことと、すべての様子を送る', () => {
    const { handlers, last } = connect();

    expect(handlers.onConnection).toHaveBeenCalledWith('connected');
    expect(last('onSystemStatus').state).toBe('stopped');
    expect(last('onHostLink')).toEqual({ version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'notLinked', workHost: 'none', stoppedBy: 'none', workLinked: false, consumableLinked: false, workCellLinked: false, sendsReports: false }); // 見本は、インテグレーテッド（上位とつないでいない）
    expect(last('onMap').layout.panels.length).toBeGreaterThan(0);
    expect(last('onMap').equipment.map((e) => e.id)).toEqual(['ST0001', 'AA0001', 'BB0001', 'CC0001']);
    expect(last('onFleet').entries.map((e) => e.id)).toEqual(['AG0001', 'AG0002', 'AG0003']);
    expect(last('onConfiguration').processKinds).toEqual([{ name: 'drill' }]);
    expect(last('onConfiguration').kinds.find((k) => k.id === 'grinderWheel')?.setup).toEqual({ carriage: 'carrier', processKind: 'drill', carrier: 'tool-carrier', capacity: 4 });
  });

  it('消耗品のスタンダードの見本は、入れ物の一覧と入れ物の搬送を送り、所在の手直しと取り除いたを受ける', async () => {
    const { link, last } = connect(createMockWorld(mockHostOf('consumableStandard')));
    expect(last('onHostLink')).toEqual({ version: 1, workMode: 'integrated', consumableMode: 'standard', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none', workLinked: false, consumableLinked: true, workCellLinked: false, sendsReports: true });
    expect(last('onContainers').containers.map((c) => [c.id, c.kind, c.place.kind])).toEqual([
      ['P-0001', 'BLADE-PLATE', 'station'],
      ['P-0002', 'BLADE-PLATE', 'agv'],
      ['P-0003', 'BLADE-PLATE', 'lost'],
    ]);
    expect(last('onTransports').transports.map((t) => [t.purpose, t.container])).toEqual([['container', { id: 'P-0002', kind: 'BLADE-PLATE' }]]);

    expect(await link.operateContainers({ kind: 'place', container: 'P-0001', place: { kind: 'device', serialNumber: 'AA0001' } })).toBe('notCorrectable');
    expect(await link.operateContainers({ kind: 'place', container: 'P-0003', place: { kind: 'device', serialNumber: 'XX9999' } })).toBe('placeNotRegistered');
    expect(await link.operateContainers({ kind: 'place', container: 'P-0003', place: { kind: 'device', serialNumber: 'AA0001' } })).toBe('corrected');
    expect(last('onContainers').containers.find((c) => c.id === 'P-0003')?.place).toEqual({ kind: 'device', serialNumber: 'AA0001' });

    expect(await link.operateContainers({ kind: 'remove', container: 'P-0001' })).toBe('saved');
    expect(await link.operateContainers({ kind: 'remove', container: 'P-0001' })).toBe('notFound');
    expect(last('onContainers').containers.map((c) => c.id)).toEqual(['P-0002', 'P-0003']);
  });

  it('消耗品のスタンダードでない見本は、入れ物を持たない', () => {
    const { last } = connect();

    expect(last('onContainers').containers).toEqual([]);
  });

  it('ワークの加工のリクエストの出し直しと、所在を直したことは、ワークの一覧に出る', async () => {
    const { link, last } = connect();

    expect(await link.operateWorks({ kind: 'retryProcessing', work: 'W-0103' })).toBe('accepted');
    expect(last('onWorks').works.find((w) => w.id === 'W-0103')?.location).toEqual({ kind: 'device', device: 'BB0001', phase: 'processing' });

    expect(await link.operateWorks({ kind: 'location', work: 'W-0098', place: { kind: 'device', device: 'BB0001', phase: 'finished' }, completedSteps: 2 })).toBe('corrected');
    expect(last('onWorks').works.find((w) => w.id === 'W-0098')?.location).toEqual({ kind: 'device', device: 'BB0001', phase: 'finished' });
  });

  it('スタンダードの見本（ワークの搬送が上位と連携している）は、上位の役割の操作を断り、所在だけの手直しは受ける', async () => {
    const { link, last } = connect(createMockWorld('standard'));
    expect(last('onHostLink')).toEqual({ version: 1, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none', workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true });
    // スタンダードのワークは、レシピを持たない
    expect(last('onWorks').works.map((w) => [w.id, w.designation])).toEqual([
      ['W-0201', null],
      ['W-0202', null],
    ]);
    expect(last('onWorks').loaders).toEqual(['LD0001']);

    expect(await link.operateWorks({ kind: 'designate', work: 'W-0201', recipe: 'R-STD', size: '12インチ', priority: null })).toBe('hostRole');
    expect(await link.operateWorks({ kind: 'priority', work: 'W-0201', priority: 1 })).toBe('hostRole');
    expect(await link.operateWorks({ kind: 'retryProcessing', work: 'W-0201' })).toBe('hostRole');
    expect(await link.operateConfiguration({ kind: 'deleteRecipe', id: 'R-STD' }, last('onConfiguration').revisions.recipe)).toBe('hostRole');
    expect(await link.operateConfiguration({ kind: 'setDesignationSource', source: 'upstream' }, last('onConfiguration').revisions.recipe)).toBe('hostRole');

    expect(await link.operateWorks({ kind: 'place', work: 'W-0201', place: { kind: 'loader', serialNumber: 'LD0001' } })).toBe('notAbnormal');
    expect(await link.operateWorks({ kind: 'place', work: 'W-0202', place: { kind: 'device', serialNumber: 'BB0001' } })).toBe('corrected');
    expect(last('onWorks').works.find((w) => w.id === 'W-0202')?.location).toEqual({ kind: 'device', device: 'BB0001', phase: 'notTracked' }); // 装置の上は、場所だけを送る（加工の段階は送らない）
  });

  it('上位とつながないインテグレーテッドの見本は、入庫の指定をするもとを「上位」にするのを断り、「画面」にはできる', async () => {
    const { link, last } = connect(createMockWorld());

    expect(await link.operateConfiguration({ kind: 'setDesignationSource', source: 'upstream' }, last('onConfiguration').revisions.recipe)).toBe('noHostLink');
    expect(await link.operateConfiguration({ kind: 'setDesignationSource', source: 'screen' }, last('onConfiguration').revisions.recipe)).toBe('saved');
  });

  it('スタンダードの見本の、中断した上位の頼みの搬送は、やり直しを断り（hostRequested）、取りやめは受ける', async () => {
    const { link, last } = connect(createMockWorld('standard'));
    const interrupted = () => last('onTransports').transports.filter((t) => t.stage === 'interrupted');
    expect(interrupted().map((t) => [t.id, t.hostRequested])).toEqual([[21, true]]);
    // 上位の頼みでない搬送（消耗品）は、今までどおり
    expect(last('onTransports').transports.filter((t) => t.id !== 21).every((t) => !t.hostRequested)).toBe(true);

    expect(await link.retryTransport(21)).toBe('hostRequested');
    expect(interrupted()).toHaveLength(1); // 何も変えていない

    expect(await link.cancelInterruptedTransport(21)).toBe('canceled');
    expect(interrupted()).toHaveLength(0);
  });

  it('上位との通信が切れている見本は、そのことを様子に出す', () => {
    const { last } = connect(createMockWorld('standardDisconnected'));

    expect(last('onHostLink').hostConnection).toBe('disconnected');
  });

  it('コネクテッドの見本は、装置の様子、待たせている上位の頼み、先回りの AGV、待ち時間の実績を送る', async () => {
    const { link, last } = connect(createMockWorld('connected'));

    expect(last('onHostLink')).toEqual({ version: 1, workMode: 'connected', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none', workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true });
    const watch = last('onWorkWatch');
    // 加工中で見込みのある装置と、加工が終わって取りに来るのを待っている装置。どちらにも、待ち時間の実績がある
    expect(watch.devices.map((d) => [d.serialNumber, d.acceptSignals, d.finishSignals, d.processing, d.finished])).toEqual([
      ['AA0001', 'heard', 'heard', ['W-0201'], []],
      ['BB0001', 'heard', 'heard', ['W-0206'], ['W-0203']],
    ]);
    expect(watch.devices.every((d) => d.expectedFinishAt !== null && d.pickupWaits.todayCount > 0 && d.pickupWaits.latest !== null)).toBe(true);
    expect(watch.loaders.map((l) => [l.serialNumber, l.entered])).toEqual([['LD0001', ['W-0204']]]);
    // 待たせている頼み（搬送先が受け入れできない、搬送元の加工が終わっていない）
    expect(watch.waiting.map((w) => [w.commandId, w.workId, w.reason])).toEqual([
      ['CMD-0031', 'W-0204', 'destinationNotAccepting'],
      ['CMD-0032', 'W-0206', 'sourceNotFinished'],
    ]);
    // 先回りの AGV は、装置の受け渡しパネルの手前のパネルにいる
    expect(watch.prepositions.map((p) => [p.deviceSerialNumber, p.agv, p.workId, p.basis.kind])).toEqual([['AA0001', 'AG0002', 'W-0201', 'forecast']]);
    expect(last('onAgvs').agvs.find((a) => a.id === 'AG0002')).toMatchObject({ panel: 'P6', control: 'auto' });
    // 上位の役割の操作は、スタンダードと同じく断る
    expect(await link.operateWorks({ kind: 'priority', work: 'W-0201', priority: 1 })).toBe('hostRole');
  });

  it('コネクテッドの見本は、待たせている上位の頼みを取りやめられる（取りやめたら、待っている一覧から消え、メッセージに残る）', async () => {
    const { link, last } = connect(createMockWorld('connected'));

    expect(await link.cancelHeldRequest('CMD-0031')).toBe('canceled');
    expect(last('onWorkWatch').waiting.map((w) => w.commandId)).toEqual(['CMD-0032']);
    expect(last('onMessages').messages[0]?.title.ja).toBe('上位の頼み CMD-0031 を取りやめました');
    // もう待っていない頼みと、受けていない頼みは、見つからない（何も変えない）
    expect(await link.cancelHeldRequest('CMD-0031')).toBe('unknownCommand');
    expect(await link.cancelHeldRequest('CMD-9999')).toBe('unknownCommand');
    expect(last('onWorkWatch').waiting.map((w) => w.commandId)).toEqual(['CMD-0032']);
  });

  it('コネクテッドでない見本は、待たせている頼みがないので、取りやめは見つからないと答える', async () => {
    const { link } = connect(createMockWorld('standard'));

    expect(await link.cancelHeldRequest('CMD-0031')).toBe('unknownCommand');
  });

  it('コネクテッドでない見本は、見える化が、どれも空', () => {
    for (const host of ['integrated', 'standard'] as const) {
      expect(connect(createMockWorld(host)).last('onWorkWatch')).toMatchObject({ devices: [], loaders: [], waiting: [], prepositions: [] });
    }
  });

  it('見本の世界の上位との連携は、URL の ?host= の文字で選ぶ（知らない文字と、ないときは、インテグレーテッド）', () => {
    expect(mockHostOf('connected')).toBe('connected');
    expect(mockHostOf('standard')).toBe('standard');
    expect(mockHostOf('standardDisconnected')).toBe('standardDisconnected');
    expect(mockHostOf('cell')).toBe('cell');
    expect(mockHostOf('cellDisconnected')).toBe('cellDisconnected');
    expect(mockHostOf('standard9')).toBe('integrated');
    expect(mockHostOf(null)).toBe('integrated');
  });

  it('運転のスタートと停止は、番号を進めて様子に出る', async () => {
    const { link, last } = connect();
    const before = last('onSystemStatus').version;

    await link.startSystem();

    expect(last('onSystemStatus')).toEqual({ version: before + 1, state: 'started' });
  });

  it('消耗品を手入力で登録すると、記録とステーションの在庫に出る。同じ ID は断る', async () => {
    const { link, last } = connect();
    const record = { id: 'NEW-1', variety: 'DR-5', condition: 'new' as const, location: { kind: 'station' as const, station: 'ST0001' } };

    expect(await link.operateConsumables({ kind: 'register', record })).toBe('saved');
    expect(await link.operateConsumables({ kind: 'register', record })).toBe('alreadyRegistered');

    expect(last('onConsumables').consumables.some((c) => c.id === 'NEW-1')).toBe(true);
    expect(last('onEquipment').stations[0]!.items.some((i) => i.id === 'NEW-1')).toBe(true);
  });

  it('AGV を加えると切り離しから始まり、種類を消すのは使う AGV があれば断る', async () => {
    const { link, last } = connect();

    expect(await link.operateAgvRegistrations({ kind: 'add', id: 'AG0009', type: 'standard', carrier: 'tool-carrier' }, last('onFleet').revisions.agv)).toBe('saved');
    expect(last('onFleet').entries.find((e) => e.id === 'AG0009')?.control).toBe('detached');
    expect(await link.operateAgvTypes({ kind: 'delete', id: 'standard' }, last('onFleet').revisions.agvType)).toBe('inUse');
  });

  it('切り離しから位置を指定して戻すと、そのパネルに出る', async () => {
    const { link, last } = connect();

    expect(await link.operateAgv(agvId('AG0003'), { kind: 'control', status: 'auto', position: { panel: panelId('P1'), heading: 90 as never } })).toBe('accepted');

    expect(last('onAgvs').agvs.find((a) => a.id === 'AG0003')).toMatchObject({ panel: 'P1', control: 'auto', state: 'idle' });
  });

  it('キャリアの高さは、受け渡しパネルと特殊消耗品受け渡しパネルに入れられ、ほかのパネルには入れられない', async () => {
    const { link } = connect();

    expect(await link.saveCarrierHeight('SP', 280)).toMatchObject({ result: 'saved', height: { heightMm: 280 } });
    expect(await link.saveCarrierHeight('P1', 280)).toEqual({ result: 'notTransferPanel' });
  });

  it('マップの下書きを保存して公開すると、版が進み、下書きは消える。運転中は断る', async () => {
    const { link, last } = connect();
    const loaded = await link.loadMapDraft();
    if (loaded === 'failed' || loaded.draft === null) {
      throw new Error('下書きを読めない');
    }

    expect(await link.saveMapDraft(0, loaded.draft)).toEqual({ result: 'saved', revision: 1 });
    await link.startSystem();
    expect(await link.publishMapDraft(1, loaded.draft)).toEqual({ result: 'running' });
    await link.stopSystem();
    expect(await link.publishMapDraft(1, loaded.draft)).toMatchObject({ result: 'published', version: 2 });

    expect(last('onMap').mapVersion).toBe(2);
    expect((await link.loadMapDraft()) as { savedAt: Date | null }).toMatchObject({ savedAt: null, publishedVersion: 2 });
  });

  it('消耗品の構成で、品種を加えて、使われている品種は消せない', async () => {
    const { link, last } = connect();

    expect(await link.operateConfiguration({ kind: 'addVariety', name: 'DR-9', consumableKind: 'grinderWheel' }, last('onConfiguration').revisions.variety)).toBe('saved');
    expect(await link.operateConfiguration({ kind: 'addVariety', name: 'DR-10', consumableKind: 'dicingBlade' }, last('onConfiguration').revisions.variety)).toBe('notFound');
    expect(await link.operateConfiguration({ kind: 'deleteVariety', name: 'DR-5' }, last('onConfiguration').revisions.variety)).toBe('inUse');

    expect(last('onConfiguration').varieties.map((v) => v.name)).toContain('DR-9');
  });

  it('設定は、読んだときの版を添えて保存する。変えたらそのタブの版が進み、古い版での保存は何も変えずに stale で断る', async () => {
    const { link, last } = connect();
    const read = last('onConfiguration').revisions;

    expect(await link.operateConfiguration({ kind: 'addVariety', name: 'DR-9', consumableKind: 'grinderWheel' }, read.variety)).toBe('saved');
    expect(last('onConfiguration').revisions.variety).not.toBe(read.variety);
    // ほかのタブの版は進まない（タブごとに1つ）
    expect(last('onConfiguration').revisions.device).toBe(read.device);
    expect(await link.operateConfiguration({ kind: 'addVariety', name: 'DR-10', consumableKind: 'grinderWheel' }, read.variety)).toBe('stale');
    expect(last('onConfiguration').varieties.map((v) => v.name)).not.toContain('DR-10');
    // 断った保存では、版は進まない
    const now = last('onConfiguration').revisions.variety;
    expect(await link.operateConfiguration({ kind: 'deleteVariety', name: 'DR-5' }, now)).toBe('inUse');
    expect(last('onConfiguration').revisions.variety).toBe(now);

    const fleet = last('onFleet').revisions;
    expect(await link.operateAgvRegistrations({ kind: 'add', id: 'AG0009', type: 'standard', carrier: 'tool-carrier' }, fleet.agv)).toBe('saved');
    expect(await link.operateAgvRegistrations({ kind: 'delete', id: 'AG0009' }, fleet.agv)).toBe('stale');
    expect(last('onFleet').revisions.agvType).toBe(fleet.agvType);

    const stocker = last('onEquipment').revisions.stocker;
    expect(await link.operateConsumables({ kind: 'stockerSetting', device: 'AA0001', counts: [{ variety: 'DR-5', count: 1, priority: null }], revision: stocker })).toBe('saved');
    expect(await link.operateConsumables({ kind: 'stockerSetting', device: 'AA0001', counts: [{ variety: 'DR-5', count: 2, priority: null }], revision: stocker })).toBe('stale');
  });

  it('装置の入れるスロットの優先順位を変えられる', async () => {
    const { link, last } = connect();

    const slotRanks = [{ stocker: 1, slot: 2, rank: 1 }];
    expect(await link.operateConfiguration({ kind: 'editDevice', device: { id: 'CC0001', panel: 'SP', slots: [2], slotRanks, platePlaces: 0, kind: '' } }, last('onConfiguration').revisions.device)).toBe('saved');

    expect(last('onConfiguration').devices.find((d) => d.id === 'CC0001')?.ranks).toEqual(slotRanks);
  });

  it('搬送を取りやめると一覧から消え、メッセージで知らせる', async () => {
    const { link, last } = connect();

    expect(await link.cancelTransport(12)).toBe('canceled');

    expect(last('onTransports').transports.map((t) => t.id)).not.toContain(12);
    expect(last('onMessages').messages[0]!.title.ja).toBe('搬送 12 を取りやめました');
  });

  it('中断した搬送は、AGV が動かせればやり直すと走り出し、取りやめると一覧から消える', async () => {
    const world = createMockWorld();
    const base = world.transports[0]!;
    world.transports = [
      { ...base, id: 20, stage: 'interrupted', agv: 'AG0001', notReady: null },
      { ...base, id: 21, stage: 'interruptedDuringTransfer', agv: 'AG0002', notReady: null },
      { ...base, id: 22, stage: 'interrupted', agv: 'AG0003', notReady: 'positionReset' },
    ];
    const link = createMockLink(world);

    expect(await link.retryTransport(22)).toBe('agvNotReady');
    expect(await link.retryTransport(21)).toBe('cannotRetryDuringTransfer');
    expect(await link.retryTransport(20)).toBe('resumed');
    expect(await link.cancelInterruptedTransport(21)).toBe('canceled');
    expect(await link.retryTransport(12)).toBe('notInterrupted');

    expect(world.transports.map((t) => [t.id, t.stage])).toEqual([
      [20, 'movingToSource'],
      [22, 'interrupted'],
    ]);
  });

  it('許可を断った搬送は、許可を頼み直すと断ったわけが消える。断っていなければ頼み直せない', async () => {
    const { link, last } = connect();
    expect(last('onTransports').transports.find((t) => t.id === 13)?.refusal?.retry).toBe('systemStopped');
    expect(await link.retryTransferPermission(13)).toEqual({ kind: 'notNow', reason: 'systemStopped' }); // 停止中は頼み直さない

    await link.startSystem();
    expect(last('onTransports').transports.find((t) => t.id === 13)?.refusal?.retry).toBe('ready');
    expect(await link.retryTransferPermission(13)).toEqual({ kind: 'granted' });
    expect(await link.retryTransferPermission(13)).toEqual({ kind: 'notRefused' });

    // 断っていないことは、本物と同じく項目がないことで表す（parseTransports）
    expect(last('onTransports').transports.find((t) => t.id === 13)?.refusal).toBeUndefined();
  });
});
