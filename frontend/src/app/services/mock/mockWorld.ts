import { panelId, type MapLayout } from '../../../features/routing/model';
import type { DeviceWorkSetting, KindSetup, LoaderConfig, RecipeConfig } from '../../../features/tool/config';
import type { WorkView } from '../../../features/work/api/worksSnapshot';
import type { HostConnection, HostLinkMode } from '../../../features/system/hostLink';
import type { Rect } from '../../../features/routing/drawing';
import type { AgvWire } from '../../../features/fleet/api/agvSnapshots';
import type { AgvEntry, AgvType } from '../../../features/fleet/agvs';
import type { TransportData } from '../../../features/dispatch/api/transportsSnapshot';
import type { ConsumableData } from '../../../features/tool/api/consumablesSnapshot';
import type { ServerMessage } from '../../../features/alarm/api/messages';
import type { MapDraft } from '../../../features/routing/mapEdit';
import type { CarrierHeight } from '../../../features/routing/api/mapDraft';
import { sampleEquipment, sampleLayout } from '../../demo/sampleLayout';

/**
 * サーバーなしで画面を動かすときの、画面の中だけの世界（standalone）。
 * サーバーの判断（経路、割り当て、不足の判断など）は真似ず、画面の操作で変わるところだけを持つ。
 */
export interface MockWorld {
  running: boolean;
  /** 上位システムとの連携（今のモードと、上位との通信の様子）。 */
  hostLink: { workMode: HostLinkMode; consumableMode: HostLinkMode; hostConnection: HostConnection };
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
}

const at = (minutesAgo: number) => new Date(Date.now() - minutesAgo * 60_000);

/**
 * 見本の世界の、上位システムとの連携。
 * - integrated：ワークも消耗品もインテグレーテッド（ふだんの見本）。
 * - standard：ワークの搬送が上位と連携している（スタンダード）。ワークはレシピを持たず、上位の役割の操作は断る。
 * - standardDisconnected：スタンダードで、上位との通信が切れている。
 */
export type MockHost = 'integrated' | 'standard' | 'standardDisconnected';

/** 文字（URL の ?host= など）から、見本の世界の上位との連携を決める。知らない文字と、ないときは、インテグレーテッド。 */
export function mockHostOf(value: string | null): MockHost {
  return value === 'standard' || value === 'standardDisconnected' ? value : 'integrated';
}

/** 見本の世界を作る（マップは sampleLayout、装置とステーションは sampleEquipment にそろえる）。 */
export function createMockWorld(host: MockHost = 'integrated'): MockWorld {
  const world = createIntegratedWorld();
  if (host === 'integrated') {
    return world;
  }
  // ワークの搬送が上位と連携している現場：レシピは持たず、ワークは上位の頼みで知ったもの（指定がない）。ローダーを1台置く
  return {
    ...world,
    hostLink: { workMode: 'standard', consumableMode: 'integrated', hostConnection: host === 'standardDisconnected' ? 'disconnected' : 'connected' },
    devices: world.devices.filter((d) => d.id !== 'CC0001'),
    loaders: [{ id: 'LD0001', panel: 'SP', setting: { input: 'bare', output: 'framed', capacity: 2 } }],
    recipes: [],
    works: [
      // 上位が、装置の上にあると知らせたワーク（加工中のまま持つ）と、受け渡しの途中で所在がわからなくなったワーク
      { id: 'W-0201', temporary: false, location: { kind: 'device', device: 'AA0001', phase: 'processing' }, form: 'framed', entrySource: { kind: 'device', serialNumber: 'AA0001' }, designation: null, enteredAt: at(40), waitingSince: at(40) },
      { id: 'W-0202', temporary: false, location: { kind: 'unknown', reason: 'transferInterrupted' }, form: 'bare', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: at(70), waitingSince: at(15) },
    ],
  };
}

function createIntegratedWorld(): MockWorld {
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
    running: false,
    hostLink: { workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'notLinked' },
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
        refusal: { reason: 'notEnoughFreeSlots', consumables: ['T-0903'], retry: 'ready' },
      },
    ],
    messages: [
      { sequence: 1, at: at(5), title: 'サーバーなしで動かしています', detail: '表示と操作は、画面の中だけの見本のデータです。読み込み直すと元に戻ります。' },
    ],
    nextMessage: 2,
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
