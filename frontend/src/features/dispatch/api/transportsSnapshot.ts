import { agvId } from '../../fleet/agv';
import { STAGE_LABELS, type TransportStageWire } from '../../fleet/api/agvSnapshots';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import type { SuspensionNotReady, Transport, TransportStatus } from '../transports';

/** 搬送の目的（頼んだ側から聞いたもの）。ワークの搬送は work、消耗品の入れ物の搬送（消耗品のスタンダード）は container。 */
export type TransportPurpose = 'delivery' | 'recovery' | 'deliveryFromAgv' | 'returnFromAgv' | 'work' | 'container';

/** 搬送で運んでいる、消耗品の入れ物（消耗品のスタンダード。種類は、記録から外した入れ物ならわからない）。 */
export interface TransportContainer {
  readonly id: string;
  readonly kind: string | null;
}

/** 搬送で運んでいるワーク（レシピは、指定を待っているワークなら null）。 */
export interface TransportWork {
  readonly id: string;
  readonly recipe: string | null;
  readonly completedSteps: number;
  readonly totalSteps: number;
  /**
   * ワークの中身（レシピ、工程の数）を上位が持っていて、サーバーが送っていないか（ワークの搬送が上位と連携しているとき）。
   * true なら、ID だけを出す（レシピを指定していないワークとは、この印で見分ける）。
   */
  readonly contentsHeldByHost: boolean;
}

/** 消耗品の搬送の方式（カンバン、1回きりのカンバン、異常の復旧）。 */
export type TransportMethodWire = 'kanban' | 'oneTimeKanban' | 'abnormalRecovery';

/** 搬送の段階。waiting は AGV の割り当て待ち、ほかは AGV の様子の搬送と同じ。 */
export type TransportListStage = 'waiting' | TransportStageWire;

/** 受け渡しの許可を断ったわけ（サーバーの TransportRefusalView と同じ言葉）。 */
export type TransferRefusalReason = 'notEnoughFreeSlots' | 'notInStocker';

/** いま許可を頼み直せるか（サーバーの TransportRefusalView.Retry と同じ言葉）。 */
export type PermissionRetryReadiness = 'ready' | 'systemStopped' | 'paused' | 'interrupted' | 'notTransferring';

/** 受け渡しの許可を断ったわけと、わけにかかわる消耗品と、いま頼み直せるか。 */
export interface TransferRefusal {
  readonly reason: TransferRefusalReason;
  readonly consumables: readonly string[];
  readonly retry: PermissionRetryReadiness;
}

const READINESS: readonly unknown[] = ['ready', 'systemStopped', 'paused', 'interrupted', 'notTransferring'];

const NOT_READY_TEXT: Record<Exclude<PermissionRetryReadiness, 'ready'>, string> = {
  systemStopped: '停止中は受け渡しの許可を出しません。スタートしてから頼み直してください。',
  paused: '搬送が一時停止しています（AGV が緊急停止）。アラームクリアのあとに頼み直してください。',
  interrupted: '搬送が中断しています。中断した搬送として、やり直すか取りやめてください。',
  notTransferring: '受け渡しを待っている搬送ではないので、頼み直せません。',
};

/** いま許可を頼み直せない理由の文（頼み直せるなら null）。 */
export function retryBlockedText(readiness: PermissionRetryReadiness): string | null {
  return readiness === 'ready' ? null : NOT_READY_TEXT[readiness];
}

const REFUSAL_LABELS: Record<TransferRefusalReason, string> = {
  notEnoughFreeSlots: 'ストッカーに空いているスロットが足りません',
  notInStocker: '回収する消耗品が記録上ストッカーにありません',
};

/** 断ったわけを、画面に出す文にする（消耗品があれば添える）。 */
export function refusalText(reason: TransferRefusalReason, consumables: readonly string[]): string {
  return consumables.length === 0 ? REFUSAL_LABELS[reason] : `${REFUSAL_LABELS[reason]}：${consumables.join('、')}`;
}

/** サーバーから届く、1つの搬送。 */
export interface TransportData {
  readonly id: number;
  /** 搬送元の名前（受け渡しの相手か、ものを積んだまま止まっていた AGV）。 */
  readonly source: string;
  /** 搬送先の名前。 */
  readonly destination: string;
  readonly neededBy: Date;
  /** 目的。頼んだ側から聞けなければ null。 */
  readonly purpose: TransportPurpose | null;
  /** 方式。頼んだ側から聞けなければ null。 */
  readonly method: TransportMethodWire | null;
  /** 運ぶものの、品種ごとの数（品種がわからないものは null）。 */
  readonly cargo: readonly { readonly variety: string | null; readonly count: number }[];
  readonly stage: TransportListStage;
  /** 割り当てた AGV（割り当て待ちなら null）。 */
  readonly agv: string | null;
  readonly paused: boolean;
  /** 中断した搬送の AGV が、まだ動かせない理由（やり直す・取りやめるを選べない）。選べるか、中断していなければ null。 */
  readonly notReady: SuspensionNotReady;
  /** プレートごと運ぶなら、プレートの種類と置き場所（届けるなら届ける先、回収するなら回収する元）。プレートで運ばなければ null。 */
  readonly plate: TransportPlate | null;
  /**
   * 上位の頼みの搬送か（要求元が上位との連携）。中断しても、やり直さず、取りやめだけにする
   * （docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。
   */
  readonly hostRequested: boolean;
  /** 搬送元か搬送先の受け渡しパネルが混んでいるので、AGV を割り当てずに待たせている（待たせていなければ、項目を置かない）。 */
  readonly panelCrowded?: boolean;
  /** 受け渡しの許可を断ったまま止まっていれば、そのわけ。なければ null（項目がなければ、断っていない）。 */
  readonly refusal?: TransferRefusal | null;
  /** ワークの搬送なら、運んでいるワーク（ワークの搬送でなければ、項目を置かない）。 */
  readonly work?: TransportWork;
  /** 消耗品の入れ物の搬送なら、運んでいる入れ物（でなければ、項目を置かない）。 */
  readonly container?: TransportContainer;
}

/** プレートごと運ぶ搬送のプレート。 */
export interface TransportPlate {
  readonly plateType: string;
  readonly device: string;
  readonly place: number;
}

/** サーバーから届く搬送の一覧。変わるたびに番号が進む。 */
export interface TransportsSnapshot extends Versioned {
  readonly transports: readonly TransportData[];
}

const PURPOSES: readonly TransportPurpose[] = ['delivery', 'recovery', 'deliveryFromAgv', 'returnFromAgv', 'work', 'container'];
const METHODS: readonly TransportMethodWire[] = ['kanban', 'oneTimeKanban', 'abnormalRecovery'];
const STAGES: ReadonlySet<string> = new Set(['waiting', ...Object.keys(STAGE_LABELS)]);

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;

function text(value: unknown, what: string): string {
  if (typeof value !== 'string' || value.trim() === '') {
    throw new TypeError(`${what}がありません。`);
  }
  return value;
}

function positive(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 1) {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

function parseTransport(value: unknown): TransportData {
  if (!isRecord(value)) {
    throw new TypeError('搬送の形が正しくありません。');
  }
  const id = positive(value.id, '搬送の番号');
  const what = `搬送 #${id} の`;
  const neededBy = typeof value.neededBy === 'string' ? new Date(value.neededBy) : new Date(Number.NaN);
  if (Number.isNaN(neededBy.getTime())) {
    throw new TypeError(`${what}必要時刻が正しくありません（${String(value.neededBy)}）。`);
  }
  if (value.purpose !== null && !(PURPOSES as readonly unknown[]).includes(value.purpose)) {
    throw new TypeError(`${what}目的がわかりません（${String(value.purpose)}）。`);
  }
  if (value.method !== null && !(METHODS as readonly unknown[]).includes(value.method)) {
    throw new TypeError(`${what}方式がわかりません（${String(value.method)}）。`);
  }
  if (typeof value.stage !== 'string' || !STAGES.has(value.stage)) {
    throw new TypeError(`${what}段階がわかりません（${String(value.stage)}）。`);
  }
  const stage = value.stage as TransportListStage;
  const agv = value.agvSerialNumber === null ? null : text(value.agvSerialNumber, `${what}AGV`);
  if ((stage === 'waiting') !== (agv === null)) {
    throw new TypeError(`${what}AGV と段階が合いません。`);
  }
  if (!Array.isArray(value.cargo) || typeof value.paused !== 'boolean') {
    throw new TypeError(`${what}形が正しくありません。`);
  }
  return {
    id,
    source: text(value.source, `${what}搬送元`),
    destination: text(value.destination, `${what}搬送先`),
    neededBy,
    purpose: value.purpose as TransportPurpose | null,
    method: value.method as TransportMethodWire | null,
    cargo: value.cargo.map((c: unknown) => {
      if (!isRecord(c)) {
        throw new TypeError(`${what}運ぶものの形が正しくありません。`);
      }
      return { variety: c.variety === null ? null : text(c.variety, `${what}品種`), count: positive(c.count, `${what}運ぶものの数`) };
    }),
    stage,
    agv,
    paused: value.paused,
    notReady: parseNotReady(value.notReady, what),
    plate: parsePlate(value.plate, what),
    hostRequested: parseHostRequested(value.hostRequested, what),
    ...(value.panelCrowded === true ? { panelCrowded: true } : {}),
    ...workOf(parseWork(value.work, what)),
    ...containerOf(parseContainer(value.container, what)),
    // 断っていなければ、項目を置かない（断っていないことは、項目がないことで表す）
    ...refusalOf(parseRefusal(value.refusal, what)),
  };
}

const refusalOf = (refusal: TransferRefusal | null) => (refusal === null ? {} : { refusal });

const workOf = (work: TransportWork | null) => (work === null ? {} : { work });

const containerOf = (container: TransportContainer | null) => (container === null ? {} : { container });

/** 入れ物の項目がなければ（消耗品のスタンダードでない。項目を足す前のサーバー）、入れ物の搬送でないものとみなす。 */
function parseContainer(value: unknown, what: string): TransportContainer | null {
  if (value === undefined || value === null) {
    return null;
  }
  if (!isRecord(value)) {
    throw new TypeError(`${what}入れ物の形が正しくありません。`);
  }
  return { id: text(value.id, `${what}入れ物`), kind: value.kind === null || value.kind === undefined ? null : text(value.kind, `${what}入れ物の種類`) };
}

/** 断ったわけの項目がなければ（頼み直しを扱う前のサーバー）、断っていないものとみなす。 */
function parseRefusal(value: unknown, what: string): TransferRefusal | null {
  if (value === undefined || value === null) {
    return null;
  }
  if (!isRecord(value) || !(value.reason === 'notEnoughFreeSlots' || value.reason === 'notInStocker') || !Array.isArray(value.consumables)) {
    throw new TypeError(`${what}許可を断ったわけの形が正しくありません。`);
  }
  // 頼み直せるかの項目がなければ（項目を足す前のサーバー）、頼み直せるものとみなす（押せばサーバーが判断する）
  const retry = value.retry ?? 'ready';
  if (!READINESS.includes(retry)) {
    throw new TypeError(`${what}許可を頼み直せるかがわかりません（${String(retry)}）。`);
  }
  return { reason: value.reason, consumables: value.consumables.map((id: unknown) => text(id, `${what}断ったわけの消耗品`)), retry: retry as PermissionRetryReadiness };
}

/** 上位の頼みの搬送かの項目がなければ（項目を足す前のサーバー）、上位の頼みでないものとみなす（やり直しは、押せばサーバーが判断する）。 */
function parseHostRequested(value: unknown, what: string): boolean {
  if (value === undefined) {
    return false;
  }
  if (typeof value !== 'boolean') {
    throw new TypeError(`${what}上位の頼みの搬送かが正しくありません（${String(value)}）。`);
  }
  return value;
}

/** ワークの項目がなければ（ワークを扱う前のサーバー）、ワークの搬送でないものとみなす。 */
function parseWork(value: unknown, what: string): TransportWork | null {
  if (value === undefined || value === null) {
    return null;
  }
  if (!isRecord(value) || typeof value.completedSteps !== 'number' || typeof value.totalSteps !== 'number') {
    throw new TypeError(`${what}ワークの形が正しくありません。`);
  }
  // 中身を上位が持つかの印がなければ（印を足す前のサーバー）、持たない（今までどおり、中身が届く）ものとみなす
  const contentsHeldByHost = value.contentsHeldByHost ?? false;
  if (typeof contentsHeldByHost !== 'boolean') {
    throw new TypeError(`${what}ワークの中身を上位が持つかの印が正しくありません（${String(contentsHeldByHost)}）。`);
  }
  return {
    id: text(value.id, `${what}ワーク`),
    recipe: value.recipe === null ? null : text(value.recipe, `${what}ワークのレシピ`),
    completedSteps: value.completedSteps,
    totalSteps: value.totalSteps,
    contentsHeldByHost,
  };
}

/** プレートの項目がなければ（プレートを扱う前のサーバー）、プレートで運ばないものとみなす。 */
function parsePlate(value: unknown, what: string): TransportPlate | null {
  if (value === undefined || value === null) {
    return null;
  }
  if (!isRecord(value)) {
    throw new TypeError(`${what}プレートの形が正しくありません。`);
  }
  return { plateType: text(value.plateType, `${what}プレートの種類`), device: text(value.deviceSerialNumber, `${what}プレートの装置`), place: positive(value.place, `${what}プレートの置き場所`) };
}

/** サーバーから届いた値を検証して、搬送の一覧にする。形が正しくなければ例外にする。 */
export function parseTransports(value: unknown): TransportsSnapshot {
  if (!isRecord(value) || !Array.isArray(value.transports)) {
    throw new TypeError('搬送の一覧の形が正しくありません。');
  }
  return { version: parseVersion(value.version, '搬送の一覧'), transports: value.transports.map(parseTransport) };
}

const KIND_LABELS: Record<TransportPurpose, string> = {
  delivery: '届ける',
  recovery: '回収する',
  deliveryFromAgv: '届ける（AGV から）',
  returnFromAgv: '返す（AGV から）',
  work: 'ワーク',
  container: '入れ物',
};

const METHOD_LABELS: Record<TransportMethodWire, string> = {
  kanban: 'カンバン',
  oneTimeKanban: '1回きり',
  abnormalRecovery: '異常の復旧',
};

function statusOf(stage: TransportListStage, notReady: SuspensionNotReady, hostRequested: boolean): TransportStatus {
  switch (stage) {
    case 'waiting':
      return { stage: 'queued' };
    // 上位の頼みの搬送は、受け渡しの途中で中断したかによらず、やり直さない（取りやめて、上位の次の頼みを待つ）
    case 'interrupted':
      return { stage: 'suspended', retry: hostRequested ? 'hostRequested' : 'allowed', notReady };
    case 'interruptedDuringTransfer':
      return { stage: 'suspended', retry: hostRequested ? 'hostRequested' : 'duringTransfer', notReady };
    default:
      return { stage: 'running' };
  }
}

/** 運ぶものの文。目的がわからない（頼んだ側から聞けなかった）ものは、数だけ。 */
function cargoText(t: TransportData): string {
  // 入れ物は、ID と種類だけ（載っている消耗品は、このシステムは知らない）
  if (t.container !== undefined) {
    return t.container.kind === null ? `入れ物 ${t.container.id}` : `入れ物 ${t.container.id}（${t.container.kind}）`;
  }
  if (t.work !== undefined) {
    const w = t.work;
    // 中身を上位が持つワークは、ID だけ（レシピや工程にあたる言葉を出さない）。レシピを指定していないワークも、ID だけ
    if (w.contentsHeldByHost || w.recipe === null) {
      return `ワーク ${w.id}`;
    }
    return w.completedSteps >= w.totalSteps
      ? `ワーク ${w.id}（レシピ ${w.recipe}、全 ${w.totalSteps} 工程が終わった）`
      : `ワーク ${w.id}（レシピ ${w.recipe}、工程 ${w.completedSteps + 1}/${w.totalSteps}）`;
  }
  if (t.purpose === null) {
    return `${t.cargo.reduce((sum, c) => sum + c.count, 0)}個`;
  }
  const items = t.cargo.map((c) => `${c.variety ?? '不明な消耗品'} ${c.count}個`).join('、');
  if (t.plate === null) {
    return items;
  }
  // 届けるなら届ける先、回収するなら回収する元の置き場所
  const where = `置き場所${t.plate.place} ${t.purpose === 'recovery' ? 'から' : 'へ'}`;
  return `${t.plate.plateType} 1枚（${items === '' ? where : `${items}。${where}`}）`;
}

/** サーバーから届いた搬送を、搬送の一覧の画面に出す形にする。 */
export function toTransports(transports: readonly TransportData[]): Transport[] {
  return transports.map((t) => ({
    number: t.id,
    status: statusOf(t.stage, t.notReady, t.hostRequested),
    kind: t.purpose === null ? '－' : KIND_LABELS[t.purpose],
    method: t.method === null ? null : METHOD_LABELS[t.method],
    from: t.source,
    to: t.destination,
    cargo: cargoText(t),
    neededBy: t.neededBy,
    agv: t.agv === null ? null : agvId(t.agv),
    step: t.stage === 'waiting' ? '割り当て待ち' : STAGE_LABELS[t.stage],
    stepNote: t.paused ? '一時停止中' : t.panelCrowded === true ? '受け渡しパネルが混んでいます' : '',
    refusal: t.refusal == null ? null : `受け渡しの許可を断りました（${refusalText(t.refusal.reason, t.refusal.consumables)}）`,
    refusalBlocked: t.refusal == null ? null : retryBlockedText(t.refusal.retry),
  }));
}

/** 中断した搬送の AGV が、まだ動かせない理由。古いサーバーで項目がなければ null とみなす。 */
function parseNotReady(value: unknown, what: string): SuspensionNotReady {
  if (value === undefined || value === null) {
    return null;
  }
  if (value === 'positionReset' || value === 'notAuto') {
    return value;
  }
  throw new TypeError(`${what}AGV が動かせない理由がわかりません（${String(value)}）。`);
}
