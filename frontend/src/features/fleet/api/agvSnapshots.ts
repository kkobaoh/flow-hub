import { say, sayEach } from '../../../shared/i18n/language';
import { assertRecord, flag, list, oneOf, optionalText, positive, text } from '../../../shared/api/wire';
import type { AgvDetail, AgvTransport } from '../AgvCard';
import { CONTROL_STATUSES, type AgvOperation, type ControlStatus } from '../controlStatus';
import type { ManualActivity } from '../manual';
import { agvId, type Activity, type AgvPosition, type Charging } from '../agv';
import { heading, panelId, type MapLayout, type PanelId } from '../../routing/model';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';

/** サーバーの AGV の状態（サーバーの AgvSnapshot.State と同じ言葉）。 */
export type AgvServerState = 'unregistered' | 'resettingPosition' | 'idle' | 'moving' | 'emergencyStopped' | 'error';

/** 割り当て済みの搬送の段階（サーバーの AgvTransportSnapshot.Stage と同じ言葉）。 */
export type TransportStageWire =
  | 'movingToSource'
  | 'loweringAtSource'
  | 'transferringAtSource'
  | 'raisingAtSource'
  | 'movingToDestination'
  | 'loweringAtDestination'
  | 'transferringAtDestination'
  | 'raisingAtDestination'
  | 'interrupted'
  | 'interruptedDuringTransfer'
  | 'raisingForRetry';

/** 段階を、画面に出す言葉にする（搬送の一覧の見本と同じ言い方）。 */
export const STAGE_LABELS: Record<TransportStageWire, string> = sayEach({
  movingToSource: { ja: '搬送元へ移動', en: 'Moving to the source' },
  loweringAtSource: { ja: '搬送元でキャリアを下げている', en: 'Lowering the carrier at the source' },
  transferringAtSource: { ja: '搬送元で受け渡し中', en: 'Transferring at the source' },
  raisingAtSource: { ja: '搬送元でキャリアを上げている', en: 'Raising the carrier at the source' },
  movingToDestination: { ja: '搬送先へ移動', en: 'Moving to the destination' },
  loweringAtDestination: { ja: '搬送先でキャリアを下げている', en: 'Lowering the carrier at the destination' },
  transferringAtDestination: { ja: '搬送先で受け渡し中', en: 'Transferring at the destination' },
  raisingAtDestination: { ja: '搬送先でキャリアを上げている', en: 'Raising the carrier at the destination' },
  interrupted: { ja: '中断', en: 'Interrupted' },
  interruptedDuringTransfer: { ja: '中断（受け渡しの途中）', en: 'Interrupted (during a transfer)' },
  raisingForRetry: { ja: 'やり直す前にキャリアを上げている', en: 'Raising the carrier before retrying' },
});

/** サーバーから届く、割り当て済みの搬送。 */
export interface TransportWire {
  readonly id: number;
  /** 搬送元の名前（受け渡しの相手か、ものを積んだまま止まっていた AGV）。 */
  readonly from: string;
  /** 搬送先の名前。 */
  readonly to: string;
  readonly stage: TransportStageWire;
  readonly paused: boolean;
  /** ワークの搬送なら、運んでいるワークの ID（ワークの搬送でなければ、項目を置かない）。 */
  readonly work?: string;
}

/** サーバーから届く、走る途中で待っているわけ（サーバーの AgvWaitingSnapshot と同じ形）。 */
export type AgvWaitingWire =
  | { readonly kind: 'none'; readonly agv: null; readonly panel: null }
  | { readonly kind: 'blocked'; readonly agv: null; readonly panel: null }
  | { readonly kind: 'turn'; readonly agv: string; readonly panel: string };

const NOT_WAITING: AgvWaitingWire = { kind: 'none', agv: null, panel: null };

/** サーバーから届く、1台の AGV の様子（届いた形のまま）。 */
export interface AgvWire {
  readonly id: string;
  /** いるパネル。位置がわからなければ null。 */
  readonly panel: string | null;
  /** 向き（0〜359）。位置がわからなければ null。 */
  readonly heading: number | null;
  readonly state: AgvServerState;
  readonly control: ControlStatus;
  readonly carrierMoving: boolean;
  /** 最後に届いた充電残量（%）。まだ届いていなければ null。 */
  readonly batteryPercent: number | null;
  /** 予約しているパネル（いるパネルも含む）。 */
  readonly reservedPanels: readonly string[];
  /** 走る予定の経路（今のパネルから行き先まで）。走る予定がなければ空。 */
  readonly route: readonly string[];
  /** 割り当て済みの搬送。なければ null（隠したときも null）。 */
  readonly transport: TransportWire | null;
  /** 搬送の閲覧の権限がなくて、サーバーが搬送を隠したか（隠した印。隠していなければ、項目を置かない）。 */
  readonly transportHidden?: true;
  /** マニュアルで、今走らせているもの（行き先へ、1つずつの動作、走らせていない）。 */
  readonly manual: ManualActivity;
  /** 走る途中で待っているわけ（届いていなければ、待っていない）。 */
  readonly waiting?: AgvWaitingWire;
  /** 充電しているか（届いていなければ、わからない。docs/screens.md「AGV の様子」）。 */
  readonly charging?: AgvChargingWire;
  /** 通信が切れているおそれがあるか（届いていなければ、おそれはない）。 */
  readonly contactMaybeLost?: boolean;
}

/** 充電しているか。充電している、充電できていない、わからない（充電していないときも）。 */
export type AgvChargingWire = 'charging' | 'failed' | 'unknown';

/** サーバーから届く、すべての AGV の様子。変わるたびに番号が進む。 */
export interface AgvsSnapshot extends Versioned {
  readonly agvs: readonly AgvWire[];
}

const STATES: readonly AgvServerState[] = ['unregistered', 'resettingPosition', 'idle', 'moving', 'emergencyStopped', 'error'];
const STAGES = Object.keys(STAGE_LABELS) as TransportStageWire[];
const MANUALS: readonly ManualActivity[] = ['none', 'destination', 'steps'];
const CHARGINGS: readonly AgvChargingWire[] = ['charging', 'failed', 'unknown'];

/** サーバーから届いた値を検証して、AGV の様子にする。形が正しくなければ例外にする。 */
export function parseAgvs(value: unknown): AgvsSnapshot {
  assertRecord(value, 'AGV の様子');
  return { version: parseVersion(value.version, 'AGV の様子'), agvs: list(value.agvs, 'AGV').map(parseAgv) };
}

function parseAgv(value: unknown): AgvWire {
  assertRecord(value, 'AGV ');
  const v = value;
  const id = agvId(text(v.serialNumber, 'AGV のシリアルナンバー'));
  const located = v.panel !== null && v.panel !== undefined;
  if (located !== (v.heading !== null && v.heading !== undefined)) {
    throw new TypeError(`${id} のパネルと向きは、両方あるか両方ないかのどちらかです。`);
  }
  if (located && (typeof v.panel !== 'string' || typeof v.heading !== 'number')) {
    throw new TypeError(`${id} の位置の形が正しくありません。`);
  }
  const hidden = flag(v.transportHidden ?? false, `${id} の搬送を隠した印`);
  if (hidden && v.transport !== null && v.transport !== undefined) {
    throw new TypeError(`${id} の搬送は、隠した印があるのに、中身があります。`);
  }
  const contactMaybeLost = flag(v.contactMaybeLost ?? false, `${id} の通信の様子`);
  const battery = v.batteryPercent ?? null;
  if (battery !== null && (typeof battery !== 'number' || !Number.isInteger(battery) || battery < 0 || battery > 100)) {
    throw new TypeError(`${id} の充電残量が正しくありません（${String(battery)}）。`);
  }
  return {
    id,
    reservedPanels: parsePanels(v.reservedPanels, `${id} の予約しているパネル`),
    route: parsePanels(v.route, `${id} の経路`),
    transport: parseTransport(v.transport ?? null, id),
    ...(hidden ? { transportHidden: true as const } : {}),
    panel: located ? panelId(v.panel as string) : null,
    heading: located ? heading(v.heading as number) : null,
    state: oneOf(v.state, STATES, `${id} の状態`),
    control: oneOf(v.control, CONTROL_STATUSES, `${id} のコントロールステータス`),
    carrierMoving: flag(v.carrierMoving, `${id} のキャリアの様子`),
    batteryPercent: battery,
    manual: oneOf(v.manual, MANUALS, `${id} のマニュアルの様子`),
    waiting: parseWaiting(v.waiting ?? NOT_WAITING, id),
    charging: oneOf(v.charging ?? 'unknown', CHARGINGS, `${id} の充電の様子`),
    ...(contactMaybeLost ? { contactMaybeLost } : {}),
  };
}

function parseWaiting(value: unknown, id: string): AgvWaitingWire {
  assertRecord(value, `${id} の待っているわけ`);
  const w = value;
  switch (w.kind) {
    case 'none':
    case 'blocked':
      return { kind: w.kind, agv: null, panel: null };
    case 'turn':
      if (typeof w.agvSerialNumber !== 'string' || w.agvSerialNumber === '' || typeof w.panel !== 'string') {
        throw new TypeError(`${id} の順番待ちに、待っている相手かパネルがありません。`);
      }
      return { kind: 'turn', agv: agvId(w.agvSerialNumber), panel: panelId(w.panel) };
    default:
      throw new TypeError(`${id} の待っているわけがわかりません（${String(w.kind)}）。`);
  }
}

/** 待っているわけを、カードに出す言葉にする（docs/screens.md「AGV の様子」）。待っていなければ null。 */
function waitingText(w: AgvWaitingWire): string | null {
  switch (w.kind) {
    case 'none':
      return null;
    case 'blocked':
      return say({ ja: '塞がれて行けません', en: 'Blocked' });
    case 'turn':
      return say({ ja: `順番待ち（${w.agv} が ${w.panel} を通るのを待っています）`, en: `Waiting its turn (for ${w.agv} to pass ${w.panel})` });
    default:
      throw new Error(`知らない待ち方です: ${JSON.stringify(w satisfies never)}`);
  }
}

function parsePanels(value: unknown, what: string): string[] {
  if (!Array.isArray(value)) {
    throw new TypeError(`${what}が並びではありません。`);
  }
  return value.map((p: unknown) => {
    if (typeof p !== 'string') {
      throw new TypeError(`${what}に、パネルでないものがあります。`);
    }
    return panelId(p);
  });
}

function parseTransport(value: unknown, id: string): TransportWire | null {
  if (value === null) {
    return null;
  }
  assertRecord(value, `${id} の搬送`);
  const t = value;
  const work = optionalText(t.work ?? null, `${id} の搬送のワーク`);
  return {
    id: positive(t.id, `${id} の搬送の番号`),
    from: text(t.from, `${id} の搬送の搬送元`),
    to: text(t.to, `${id} の搬送の搬送先`),
    stage: oneOf(t.stage, STAGES, `${id} の搬送の段階`),
    paused: flag(t.paused, `${id} の搬送が、一時停止しているか`),
    ...(work === null ? {} : { work }),
  };
}

function transportOf(t: TransportWire | null): AgvTransport | null {
  if (t === null) {
    return null;
  }
  const step = STAGE_LABELS[t.stage];
  const label = t.work === undefined ? say({ ja: `#${t.id} ${t.from} から ${t.to} へ`, en: `#${t.id} ${t.from} to ${t.to}` }) : say({ ja: `#${t.id} ワーク ${t.work} を ${t.from} から ${t.to} へ`, en: `#${t.id} workpiece ${t.work}, ${t.from} to ${t.to}` });
  return { label, step: t.paused ? say({ ja: `${step}（一時停止中）`, en: `${step} (paused)` }) : step };
}

/** サーバーの状態を、画面の動き（標示灯）と状態の言葉にする（docs/screens.md「画面とサーバーの通信」）。 */
function operationOf(state: AgvServerState): { readonly activity: Activity; readonly operation: AgvOperation } {
  switch (state) {
    case 'idle':
      return { activity: 'idle', operation: 'idle' };
    case 'moving':
      return { activity: 'moving', operation: 'traveling' };
    case 'emergencyStopped':
      return { activity: 'idle', operation: 'emergencyStopped' };
    case 'error':
      return { activity: 'idle', operation: 'fault' };
    case 'resettingPosition':
      return { activity: 'idle', operation: 'awaitingPositionReset' };
    case 'unregistered':
      return { activity: 'idle', operation: 'positionUnknown' };
    default:
      throw new Error(`知らない AGV の状態です: ${JSON.stringify(state satisfies never)}`);
  }
}

function positionOf(agv: AgvWire, layout: MapLayout): AgvPosition {
  if (agv.panel === null || agv.heading === null) {
    return { kind: 'unknown' };
  }
  const panel = panelId(agv.panel);
  const h = heading(agv.heading);
  return layout.panels.some((p) => p.id === panel) ? { kind: 'onMap', panel, heading: h } : { kind: 'offMap', panel, heading: h };
}

/**
 * サーバーから届いた AGV の様子を、カードと一覧とマップで使う形にする。
 * - 印の名前は、ID そのまま。
 * - 描いているマップにないパネルにいれば、マップの外（offMap）にする。
 * - 充電しているかは、サーバーが決めたもの（充電できていないは、標示灯の紫）。
 * - 割り当て済みの搬送は、番号と搬送元から搬送先（「#12 ST0001 から AA0001 へ」）と、今の段階にする。
 * - 搬送を隠した印は、そのまま渡す（カードは「（閲覧の権限がありません）」と出し、搬送で決まる操作を押せなくする）。
 */
const CHARGING_OF: Readonly<Record<AgvChargingWire, Charging>> = { charging: 'charging', failed: 'notCharging', unknown: 'unknown' };

export function toAgvDetails(agvs: readonly AgvWire[], layout: MapLayout): AgvDetail[] {
  return agvs.map((agv) => {
    const { activity, operation } = operationOf(agv.state);
    return {
      id: agvId(agv.id),
      label: agv.id,
      position: positionOf(agv, layout),
      status: { activity, charging: CHARGING_OF[agv.charging ?? 'unknown'], carrierMoving: agv.carrierMoving },
      control: agv.control,
      operation,
      transport: transportOf(agv.transport),
      ...(agv.transportHidden ? { transportHidden: true as const } : {}),
      batteryPercent: agv.batteryPercent,
      manualActivity: agv.manual,
      waiting: waitingText(agv.waiting ?? NOT_WAITING),
      contactMaybeLost: agv.contactMaybeLost ?? false,
    };
  });
}

/** マップに重ねて描く、予約しているパネルと走る予定の経路。 */
export interface MapOverlays {
  readonly reservedPanels: readonly PanelId[];
  readonly routes: readonly (readonly PanelId[])[];
}

/**
 * すべての AGV の予約しているパネル（いるパネルも含む。重ねずに集める）と、AGV ごとの走る予定の経路を、マップに描く形にする。
 * 描いているマップにないパネルは予約から外し、そのパネルを通る経路は描かない（マップが見本の配置のあいだ、食い違いうるため）。
 */
export function mapOverlays(agvs: readonly AgvWire[], layout: MapLayout): MapOverlays {
  const onMap = new Set<string>(layout.panels.map((p) => p.id));
  const reserved = new Set<PanelId>();
  for (const agv of agvs) {
    for (const p of agv.reservedPanels) {
      if (onMap.has(p)) {
        reserved.add(panelId(p));
      }
    }
  }
  const routes = agvs.filter((a) => a.route.length >= 2 && a.route.every((p) => onMap.has(p))).map((a) => a.route.map(panelId));
  return { reservedPanels: [...reserved], routes };
}
