import { deviceClock, type Clock } from '../../../shared/utils/clock';
import { panelId, type MapLayout } from '../../../features/routing/model';
import type { KindSetup } from '../../../features/tool/config';
import type { DeviceWorkSetting, LoaderConfig, RecipeConfig } from '../../../features/work/workConfig';
import type { PendingDesignation, WorkView } from '../../../features/work/api/worksSnapshot';
import { EMPTY_WORK_WATCH, type WorkWatch } from '../../../features/work/api/workWatch';
import type { HostConnection, HostLinkMode, StoppedBy, WorkHost } from '../../../features/system/api/hostLinkSnapshot';
import type { Rect } from '../../../features/routing/drawing';
import type { AgvWire } from '../../../features/fleet/api/agvSnapshots';
import type { AgvEntry, AgvType } from '../../../features/fleet/agvRegistration';
import type { TransportData } from '../../../features/dispatch/api/transportsSnapshot';
import type { ConsumableData } from '../../../features/tool/api/consumablesSnapshot';
import type { ServerMessage } from '../../../features/alarm/api/messages';
import type { ContainerData } from '../../../features/tool/api/containers';
import type { MapDraft } from '../../../features/routing/mapEdit';
import type { CarrierHeight } from '../../../features/routing/api/mapDraft';
import type { ConfigurationTab } from '../../../features/tool/api/configurationSnapshot';
import type { FleetTab } from '../../../features/fleet/api/fleetSnapshot';
import { sampleEquipment, sampleLayout } from '../../demo/sampleLayout';

/**
 * サーバーなしで画面を動かすときの、画面の中だけの世界（standalone）。
 * サーバーの判断（経路、割り当て、不足の判断など）は真似ず、画面の操作で変わるところだけを持つ。
 */
export interface MockWorld {
  running: boolean;
  /**
   * 上位システムとの連携（今のモードと、上位との通信の様子）。
   * 上位とつなぐインテグレーテッドの見本（cell）だけ、workHost を linked にし、運転を止めたのはだれか（stoppedBy）も持つ。ほかは、どちらも none。
   */
  hostLink: { workMode: HostLinkMode; consumableMode: HostLinkMode; hostConnection: HostConnection; workHost: WorkHost; stoppedBy: StoppedBy };
  /** 公開中のマップ。outlines は受け渡しパネルごとの外形。 */
  map: { version: number; layout: MapLayout; outlines: Record<string, Rect> };
  draft: { revision: number; savedAt: Date | null; draft: MapDraft | null };
  heights: Record<string, CarrierHeight>;
  agvs: AgvWire[];
  agvTypes: AgvType[];
  /** AGV の登録（コントロールステータスは agvs から入れる）。 */
  agvEntries: Omit<AgvEntry, 'control'>[];
  chargeDefaults: { chargeAt: number; resumeAt: number };
  processKinds: { name: string }[];
  /** ワークのサイズとフレームの種類の名前。 */
  workSizes: string[];
  frameTypes: string[];
  /** 装置のワークの設定。 */
  deviceWorkSettings: DeviceWorkSetting[];
  /** ローダー。 */
  loaders: LoaderConfig[];
  /** レシピ。 */
  recipes: RecipeConfig[];
  /** ワーク。 */
  works: WorkView[];
  /** ワークのコネクテッドの見える化（装置とローダーの様子、待たせている上位の頼み、先回りの AGV）。コネクテッドでなければ、どれも空。 */
  workWatch: WorkWatch;
  /** 消耗品の種類（サーバーのコードで決まる3つ）と、その設定。 */
  kinds: { id: string; name: string; carriage: 'plate' | 'carrier'; setup: KindSetup | null }[];
  plateTypes: { id: string; capacity: number }[];
  plateCarrier: string | null;
  workCarriers: { framed: string | null; bare: string | null };
  workDesignationSource: 'screen' | 'upstream';
  varieties: { name: string; kind: string; expected: string[] }[];
  devices: { id: string; panel: string; slots: number[]; setting: Record<string, number>; priorities?: Record<string, number>; ranks: { stocker: number; slot: number; rank: number }[]; platePlaces?: number; kind?: string }[];
  stations: { id: string; panel: string; kinds: string[] }[];
  stationSelection: 'nearest' | 'oldest';
  consumables: ConsumableData[];
  /** ステーションに入った日時（消耗品の ID ごと）。 */
  arrivedAt: Record<string, Date>;
  transports: TransportData[];
  messages: ServerMessage[];
  nextMessage: number;
  /** 消耗品の入れ物（消耗品のスタンダード）。スタンダードでなければ、空。 */
  containers: ContainerData[];
  /** 上位が入庫の前に指定して、覚えている指定。上位とつなぐインテグレーテッドのほかでは、空。 */
  pendingDesignations: PendingDesignation[];
  /** 設定のタブごとの版の数（変えるたびに進む。ないタブは 0。サーバーの SettingsRevisions と同じ決まり）。 */
  revisions: Partial<Record<SettingsTab, number>>;
  /** 世界の時計（操作した日時に使う）。 */
  clock: Clock;
}

/** 版を持つ設定のタブ（消耗品の構成の各タブ、AGV の登録、AGV の種類、ストッカーの設定）。 */
export type SettingsTab = ConfigurationTab | FleetTab | 'stocker';

/** そのタブの今の版（様子に添えて送り、保存のときに比べる）。 */
export function revisionOf(world: MockWorld, tab: SettingsTab): string {
  return `mock-${world.revisions[tab] ?? 0}`;
}

/** 今から何分前の日時（負なら、これから）を出す関数を作る。 */
const minutesAgoFrom = (clock: Clock) => (minutes: number) => new Date(clock().getTime() - minutes * 60_000);

/**
 * 見本の世界の、上位システムとの連携。
 * - integrated：ワークも消耗品もインテグレーテッド（ふだんの見本）。
 * - standard：ワークの搬送が上位と連携している（スタンダード）。ワークはレシピを持たず、上位の役割の操作は断る。
 *   中断した上位の頼みの搬送（#21）があり、やり直せず、取りやめだけできる。
 * - standardDisconnected：スタンダードで、上位との通信が切れている。
 * - connected：ワークの搬送がコネクテッド。スタンダードに、装置の様子、待たせている上位の頼み、先回りの AGV、待ち時間の実績を加える。
 * - consumableStandard：消耗品の搬送がスタンダード（ワークはインテグレーテッド）。入れ物（プレート）の ID と種類と所在だけを持つ。
 * - cell：ワークも消耗品もインテグレーテッドで、上位とつないでいる（1台の装置として、上位と通信する）。入庫の指定は上位がする。
 * - cellDisconnected：cell で、上位との通信が切れている（切れているあいだだけ、画面で指定できる）。
 */
export type MockHost = 'integrated' | 'standard' | 'standardDisconnected' | 'connected' | 'consumableStandard' | 'cell' | 'cellDisconnected';

const MOCK_HOSTS: readonly string[] = ['integrated', 'standard', 'standardDisconnected', 'connected', 'consumableStandard', 'cell', 'cellDisconnected'] satisfies readonly MockHost[];

/** 文字（URL の ?host= など）から、見本の世界の上位との連携を決める。知らない文字と、ないときは、インテグレーテッド。 */
export function mockHostOf(value: string | null): MockHost {
  return value !== null && MOCK_HOSTS.includes(value) ? (value as MockHost) : 'integrated';
}

/** 見本の世界を作る（マップは sampleLayout、装置とステーションは sampleEquipment にそろえる）。 */
export function createMockWorld(host: MockHost = 'integrated', clock: Clock = deviceClock): MockWorld {
  const world = createIntegratedWorld(clock);
  if (host === 'integrated') {
    return world;
  }
  if (host === 'connected') {
    return createConnectedWorld(world);
  }
  if (host === 'consumableStandard') {
    return createConsumableStandardWorld(world);
  }
  if (host === 'cell' || host === 'cellDisconnected') {
    return createCellWorld(world, host === 'cell' ? 'connected' : 'disconnected');
  }
  const at = minutesAgoFrom(clock);
  // ワークの搬送が上位と連携している現場：レシピは持たず、ワークは上位の頼みで知ったもの（指定がない）。ローダーを1台置く
  return {
    ...world,
    hostLink: { workMode: 'standard', consumableMode: 'integrated', hostConnection: host === 'standardDisconnected' ? 'disconnected' : 'connected', workHost: 'none', stoppedBy: 'none' },
    devices: world.devices.filter((d) => d.id !== 'CC0001'),
    loaders: [{ id: 'LD0001', panel: 'SP', kind: 'LD', setting: { input: 'bare', output: 'framed', capacity: 2 } }],
    recipes: [],
    works: [
      // 上位が、装置の上にあると知らせたワーク（加工中のまま持つ）と、受け渡しの途中で所在がわからなくなったワーク
      { id: 'W-0201', temporary: false, location: { kind: 'device', device: 'AA0001', phase: 'processing' }, form: 'framed', entrySource: { kind: 'device', serialNumber: 'AA0001' }, designation: null, enteredAt: at(40), waitingSince: at(40) },
      { id: 'W-0202', temporary: false, location: { kind: 'unknown', reason: 'transferInterrupted' }, form: 'bare', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: at(70), waitingSince: at(15) },
    ],
    transports: [
      ...world.transports,
      // 中断した上位の頼みの搬送（搬送元へ向かう途中で、経路が見つからずに止まった）。やり直せず、取りやめだけ
      {
        id: 21,
        source: 'AA0001',
        destination: 'LD0001',
        neededBy: at(-20),
        purpose: 'work',
        method: null,
        cargo: [],
        stage: 'interrupted',
        agv: 'AG0001',
        paused: false,
        notReady: null,
        plate: null,
        hostRequested: true,
        work: { id: 'W-0201', recipe: null, completedSteps: 0, totalSteps: 0, contentsHeldByHost: true },
      },
    ],
  };
}

/**
 * 消耗品の搬送がスタンダードの現場：上位が入れ物（プレート）の搬送を頼む。このシステムは、入れ物の ID と種類と所在だけを持つ
 * （消耗品の記録と、このシステムが頼む消耗品の搬送はない）。
 * - P-0001：ステーション ST0001 にある。P-0002：AA0001 へ運んでいる途中（AG0001 の中。搬送 31）。P-0003：受け渡しで ID が食い違い、所在不明。
 */
function createConsumableStandardWorld(world: MockWorld): MockWorld {
  const at = minutesAgoFrom(world.clock);
  const plate = 'BLADE-PLATE';
  return {
    ...world,
    hostLink: { workMode: 'integrated', consumableMode: 'standard', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none' },
    kinds: world.kinds.map((k) => (k.id === 'dicingBlade' ? { ...k, setup: { carriage: 'plate', processKind: 'drill', plate } } : k)),
    plateTypes: [{ id: plate, capacity: 4 }],
    plateCarrier: 'plate-carrier',
    varieties: [],
    devices: world.devices.map((d) => ({ ...d, slots: [], setting: {}, platePlaces: 2 })),
    stations: world.stations.map((s) => ({ ...s, kinds: ['dicingBlade'] })),
    consumables: [],
    arrivedAt: {},
    transports: [
      {
        id: 31,
        source: 'ST0001',
        destination: 'AA0001',
        neededBy: at(-15),
        purpose: 'container',
        method: null,
        cargo: [],
        stage: 'movingToDestination',
        agv: 'AG0001',
        paused: false,
        notReady: null,
        plate: null,
        hostRequested: true,
        container: { id: 'P-0002', kind: plate },
      },
    ],
    containers: [
      { id: 'P-0001', kind: plate, place: { kind: 'station', serialNumber: 'ST0001' } },
      { id: 'P-0002', kind: plate, place: { kind: 'agv', transportId: 31 } },
      { id: 'P-0003', kind: plate, place: { kind: 'lost', lostReason: 'idMismatch' } },
    ],
  };
}

/**
 * 上位とつなぐインテグレーテッドの現場：セルの中はこのシステムが回し、上位には1台の装置に見える。入庫の指定は上位がする。
 * - 運転は、画面で止めてある（起動したときの停止も、これに当たる）。
 * - W-0301：ローダー LD0001 に入庫して、指定を待っている。W-0302：上位が、入庫の前に指定した（まだ入庫していない）。
 */
function createCellWorld(world: MockWorld, hostConnection: HostConnection): MockWorld {
  const at = minutesAgoFrom(world.clock);
  return {
    ...world,
    hostLink: { workMode: 'integrated', consumableMode: 'integrated', hostConnection, workHost: 'linked', stoppedBy: 'screen' },
    devices: world.devices.filter((d) => d.id !== 'CC0001'),
    loaders: [{ id: 'LD0001', panel: 'SP', kind: 'LD', setting: { input: 'bare', output: 'framed', capacity: 2 } }],
    workDesignationSource: 'upstream',
    works: [
      ...world.works,
      { id: 'W-0301', temporary: false, location: { kind: 'loader', loader: 'LD0001' }, form: 'bare', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: at(5), waitingSince: at(5) },
    ],
    pendingDesignations: [{ work: 'W-0302', recipe: 'R-STD', size: '12インチ', priority: 1, receivedAt: at(15) }],
  };
}

/**
 * ワークの搬送がコネクテッドの現場：スタンダードと同じく、上位の頼みで運ぶ。装置とローダーの知らせを受けて、見える化と先回りをする。
 * - AA0001：加工中（あと 3 分あまりで終わる見込み）。先回りの AG0002 が、受け渡しパネル D1 の手前の P6 にいる。
 * - BB0001（持てる数 2）：1個は加工中、1個は加工が終わって取りに来るのを待っている。
 * - 待たせている頼み：AA0001 へ運ぶ頼み（搬送先が受け入れできない）と、BB0001 から運ぶ頼み（搬送元の加工が終わっていない）。
 */
function createConnectedWorld(world: MockWorld): MockWorld {
  const at = minutesAgoFrom(world.clock);
  const onDevice = (id: string, device: string, minutesAgo: number): WorkView => ({
    id,
    temporary: false,
    location: { kind: 'device', device, phase: 'processing' },
    form: 'framed',
    entrySource: { kind: 'loader', serialNumber: 'LD0001' },
    designation: null,
    enteredAt: at(minutesAgo + 20),
    waitingSince: at(minutesAgo),
  });
  const expectedAtAa1 = at(-3.5);
  return {
    ...world,
    running: true,
    hostLink: { workMode: 'connected', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none' },
    devices: world.devices.filter((d) => d.id !== 'CC0001'),
    deviceWorkSettings: [
      { device: 'AA0001', input: 'bare', output: 'framed', capacity: 1 },
      { device: 'BB0001', input: 'framed', output: 'framed', capacity: 2 },
    ],
    loaders: [{ id: 'LD0001', panel: 'SP', kind: 'LD', setting: { input: 'bare', output: 'framed', capacity: 2 } }],
    recipes: [],
    // 先回りの AG0002 は、オートで、AA0001 の受け渡しパネル D1 の手前の P6 に寄せてある
    agvs: world.agvs.map((a) => (a.id === 'AG0002' ? { ...a, panel: 'P6', heading: 180, control: 'auto', reservedPanels: ['P6'] } : a)),
    works: [
      onDevice('W-0201', 'AA0001', 12),
      onDevice('W-0203', 'BB0001', 30),
      onDevice('W-0206', 'BB0001', 6),
      { id: 'W-0204', temporary: false, location: { kind: 'loader', loader: 'LD0001' }, form: 'bare', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: at(4), waitingSince: at(4) },
    ],
    workWatch: {
      devices: [
        {
          serialNumber: 'AA0001',
          acceptSignals: 'heard',
          finishSignals: 'heard',
          accepting: false,
          processing: ['W-0201'],
          finished: [],
          expectedFinishAt: expectedAtAa1,
          pickupWaits: { todayCount: 4, todayAverageSeconds: 95, latest: { seconds: 70, at: at(25) } },
        },
        {
          serialNumber: 'BB0001',
          acceptSignals: 'heard',
          finishSignals: 'heard',
          accepting: false,
          processing: ['W-0206'],
          finished: ['W-0203'],
          expectedFinishAt: at(-12),
          pickupWaits: { todayCount: 2, todayAverageSeconds: 210, latest: { seconds: 260, at: at(50) } },
        },
      ],
      loaders: [{ serialNumber: 'LD0001', signals: 'heard', accepting: true, entered: ['W-0204'] }],
      waiting: [
        { commandId: 'CMD-0031', workId: 'W-0204', source: { kind: 'loader', serialNumber: 'LD0001' }, destination: { kind: 'device', serialNumber: 'AA0001' }, reason: 'destinationNotAccepting' },
        { commandId: 'CMD-0032', workId: 'W-0206', source: { kind: 'device', serialNumber: 'BB0001' }, destination: { kind: 'loader', serialNumber: 'LD0001' }, reason: 'sourceNotFinished' },
      ],
      prepositions: [{ deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: expectedAtAa1 } }],
    },
  };
}

function createIntegratedWorld(clock: Clock): MockWorld {
  const at = minutesAgoFrom(clock);
  const outlines = Object.fromEntries(sampleEquipment.map((e) => [e.panel, e.outlineMm]));
  const consumables: ConsumableData[] = [
    station('T-0101', 'DR-5'),
    station('T-0102', 'DR-5'),
    station('T-0103', 'DR-8'),
    { ...station('X-0001', null), condition: null, processType: null, checkReason: 'unregisteredId' },
    slot('T-0201', 'DR-5', 'AA0001', 1, 1),
    slot('T-0202', 'DR-8', 'AA0001', 1, 2),
    { ...slot('T-0203', 'DR-5', 'AA0001', 1, 3), condition: 'used', reservation: { kind: 'recovery', device: 'AA0001', transport: null, assigned: false } },
    slot('T-0301', 'DR-5', 'BB0001', 1, 1),
    { ...base('T-0401', 'DR-5'), location: { kind: 'processing', device: 'BB0001' }, condition: 'used' },
  ];
  return {
    clock,
    running: false,
    hostLink: { workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'notLinked', workHost: 'none', stoppedBy: 'none' },
    map: { version: 1, layout: sampleLayout, outlines },
    draft: { revision: 0, savedAt: null, draft: null },
    heights: { D1: { heightMm: 320, source: 'measured', at: at(60 * 24) } },
    agvs: [
      // 順番待ちの見本（AG0002 が P4 を通るのを待っている）
      { ...agv('AG0001', 'P3', 90, 'idle', 'auto', 72), waiting: { kind: 'turn', agv: 'AG0002', panel: 'P4' } },
      agv('AG0002', 'SB2', 90, 'idle', 'assignmentPaused', 35),
      agv('AG0003', null, null, 'unregistered', 'detached', null),
    ],
    agvTypes: [{ id: 'standard', name: '標準の AGV', forward: 500, backward: 250, rotation: 90, chargeAt: 20, resumeAt: 80, special: false }],
    agvEntries: [
      { id: 'AG0001' as AgvEntry['id'], type: 'standard', carrier: 'tool-carrier', registration: 'both' },
      { id: 'AG0002' as AgvEntry['id'], type: 'standard', carrier: 'tool-carrier', registration: 'both' },
      { id: 'AG0003' as AgvEntry['id'], type: 'standard', carrier: 'tool-carrier', registration: 'both' },
    ],
    chargeDefaults: { chargeAt: 20, resumeAt: 80 },
    processKinds: [{ name: 'drill' }],
    workSizes: ['12インチ', '8インチ'],
    frameTypes: ['標準フレーム'],
    deviceWorkSettings: [
      { device: 'AA0001', input: 'bare', output: 'framed', capacity: 1 },
      { device: 'BB0001', input: 'framed', output: 'framed', capacity: 1 },
    ],
    loaders: [],
    recipes: [{ id: 'R-STD', steps: [[{ device: 'AA0001', data: 'AA-STD' }], [{ device: 'BB0001', data: 'BB-STD' }]] }],
    works: [
      // 加工のリクエストを出せなかったワーク（要確認）と、受け渡しの途中で所在がわからなくなったワーク
      { id: 'W-0103', temporary: false, location: { kind: 'device', device: 'BB0001', phase: 'needsCheck' }, form: 'framed', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: { recipe: 'R-STD', size: '12インチ', priority: 1, completedSteps: 1, totalSteps: 2 }, enteredAt: at(90), waitingSince: at(10) },
      { id: 'W-0098', temporary: false, location: { kind: 'unknown', reason: 'transferInterrupted' }, form: 'framed', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: { recipe: 'R-STD', size: '8インチ', priority: null, completedSteps: 1, totalSteps: 2 }, enteredAt: at(120), waitingSince: at(20) },
    ],
    workWatch: EMPTY_WORK_WATCH,
    kinds: [
      { id: 'dicingBlade', name: 'ダイシングブレード', carriage: 'plate', setup: null },
      { id: 'precutBoard', name: 'プリカットボード', carriage: 'plate', setup: null },
      { id: 'grinderWheel', name: 'グラインダーホイール', carriage: 'carrier', setup: { carriage: 'carrier', processKind: 'drill', carrier: 'tool-carrier', capacity: 4 } },
    ],
    plateTypes: [],
    plateCarrier: null,
    workCarriers: { framed: null, bare: null },
    workDesignationSource: 'screen',
    varieties: [
      { name: 'DR-5', kind: 'grinderWheel', expected: ['T-0901', 'T-0902']},
      { name: 'DR-8', kind: 'grinderWheel', expected: []},
    ],
    devices: [
      { id: 'AA0001', panel: 'D1', slots: [6], setting: { 'DR-5': 3, 'DR-8': 2 }, ranks: [] },
      { id: 'BB0001', panel: 'D2', slots: [4], setting: { 'DR-5': 2 }, ranks: [] },
      { id: 'CC0001', panel: 'SP', slots: [2], setting: {}, ranks: [] },
    ],
    stations: [{ id: 'ST0001', panel: 'ST', kinds: ['grinderWheel'] }],
    stationSelection: 'nearest',
    consumables,
    arrivedAt: Object.fromEntries(consumables.filter((c) => c.location.kind === 'station').map((c, i) => [c.id, at(120 - i * 10)])),
    transports: [
      {
        id: 12,
        source: 'ST0001',
        destination: 'AA0001',
        neededBy: at(-30),
        purpose: 'delivery',
        method: 'kanban',
        cargo: [{ variety: 'DR-8', count: 1 }],
        stage: 'waiting',
        agv: null,
        paused: false,
        notReady: null,
        plate: null,
        hostRequested: false,
      },
      {
        // 受け渡しの許可を断った見本（ストッカーに空きが足りない。「許可を頼み直す」で許可する）
        id: 13,
        source: 'ST0001',
        destination: 'BB0001',
        neededBy: at(-10),
        purpose: 'delivery',
        method: 'kanban',
        cargo: [{ variety: 'DR-5', count: 1 }],
        stage: 'transferringAtDestination',
        agv: 'AG0002',
        paused: false,
        notReady: null,
        plate: null,
        hostRequested: false,
        refusal: { reason: 'notEnoughFreeSlots', consumables: ['T-0903'], retry: 'ready' },
      },
    ],
    messages: [
      { sequence: 1, at: at(5), title: { ja: 'サーバーなしで動かしています', en: 'Running without a server' }, detail: { ja: '表示と操作は、画面の中だけの見本のデータです。読み込み直すと元に戻ります。', en: 'What you see and do is sample data kept only in this screen. Reload to reset it.' } },
    ],
    nextMessage: 2,
    containers: [],
    pendingDesignations: [],
    revisions: {},
  };

  function base(id: string, variety: string | null): ConsumableData {
    return {
      id,
      variety,
      processType: variety === null ? null : 'drill',
      condition: 'new',
      location: { kind: 'unknown' },
      checkReason: null,
      reservation: null,
      designation: null,
      shipping: false,
    };
  }

  function station(id: string, variety: string | null): ConsumableData {
    return { ...base(id, variety), location: { kind: 'station', station: 'ST0001' } };
  }

  function slot(id: string, variety: string, device: string, stocker: number, slotNumber: number): ConsumableData {
    return { ...base(id, variety), location: { kind: 'slot', device, stocker, slot: slotNumber } };
  }

  function agv(id: string, panel: string | null, heading: number | null, state: AgvWire['state'], control: AgvWire['control'], battery: number | null): AgvWire {
    return {
      id,
      panel,
      heading,
      state,
      control,
      carrierMoving: false,
      batteryPercent: battery,
      reservedPanels: panel === null ? [] : [panel],
      route: [],
      transport: null,
      manual: 'none',
      waiting: { kind: 'none', agv: null, panel: null },
    };
  }
}

/** マップのパネル（ID が公開中の版にあるか確かめるため）。 */
export function hasPanel(world: MockWorld, id: string): boolean {
  return world.map.layout.panels.some((p) => p.id === panelId(id));
}
