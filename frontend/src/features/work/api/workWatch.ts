import { parseVersion, type SnapshotView, type Versioned } from '../../../shared/realtime/versioned';
import { clockOf, dateTimeOf } from '../../../shared/utils/dateTime';
import type { WorkLocation } from './worksSnapshot';

/**
 * ワークのコネクテッドの見える化（docs/domain/host-link.md「コネクテッドの中身」の「見える化」）。
 * サーバーのハブの `workWatch` と同じ言葉。コネクテッドでなければ、どれも空で届く。
 */

/** 知らせを、まだ一度も受けていない（neverHeard）か、受けたことがある（heard）。 */
export type WatchSignals = 'neverHeard' | 'heard';

/** 装置の待ち時間の実績：加工が終わってから、AGV が積み終えるまで待った時間。 */
export interface PickupWaits {
  /** 今日（サーバーの現地時刻の 0 時から）積み終えた回数。 */
  readonly todayCount: number;
  /** 今日の平均（秒）。今日の実績がなければ null。 */
  readonly todayAverageSeconds: number | null;
  /** 直近の値（今日でなくても）と、AGV が積み終えた時刻。まだ実績がなければ null。 */
  readonly latest: { readonly seconds: number; readonly at: Date } | null;
}

/** 装置の様子（装置の知らせから覚えたもの）。 */
export interface WatchedDevice {
  readonly serialNumber: string;
  /** 「受け入れできる」の知らせを、受けたことがあるか（まだなら、この装置へ運ぶ頼みは、待たせない）。 */
  readonly acceptSignals: WatchSignals;
  /** 「加工が終わった」の知らせを、受けたことがあるか（まだなら、この装置から積む頼みは、待たせない）。 */
  readonly finishSignals: WatchSignals;
  /** まだ使っていない「受け入れできる」の知らせがあるか。 */
  readonly accepting: boolean;
  /** 加工中のワークの ID。 */
  readonly processing: readonly string[];
  /** 加工が終わって、取りに来るのを待っているワークの ID。 */
  readonly finished: readonly string[];
  /** 加工が終わる見込みの時刻（見積もり。なければ null）。 */
  readonly expectedFinishAt: Date | null;
  readonly pickupWaits: PickupWaits;
}

/** ローダーの様子（ローダーの知らせから覚えたもの）。 */
export interface WatchedLoader {
  readonly serialNumber: string;
  readonly signals: WatchSignals;
  /** まだ使っていない「出庫を受け入れできる」の知らせがあるか。 */
  readonly accepting: boolean;
  /** 「入庫した」と知らせてきて、まだ運び出されていないワークの ID。 */
  readonly entered: readonly string[];
}

/** 搬送元か搬送先（ローダーか装置）。 */
export interface WatchedPlace {
  readonly kind: 'loader' | 'device';
  readonly serialNumber: string;
}

/** 上位の頼みを待たせているわけ（搬送先の装置が受け入れできない、搬送元の装置の加工が終わっていない）。 */
export type WaitingReason = 'destinationNotAccepting' | 'sourceNotFinished';

/** 待たせている上位の頼み（まだ配車へ頼んでいないので、搬送の番号はない）。 */
export interface WaitingRequest {
  readonly commandId: string;
  readonly workId: string;
  readonly source: WatchedPlace;
  readonly destination: WatchedPlace;
  readonly reason: WaitingReason;
}

/** 先回りのもと：見積もった見込みの時刻か、「加工が終わった」の知らせ。 */
export type PrepositionBasis =
  | { readonly kind: 'forecast'; readonly expectedFinishAt: Date }
  | { readonly kind: 'finished'; readonly finishedAt: Date };

/** 先回りで寄せている AGV（寄せている途中か、寄せ終えたもの。1つの装置に1台）。 */
export interface Preposition {
  /** どの装置のためか。 */
  readonly deviceSerialNumber: string;
  readonly agv: string;
  readonly workId: string;
  readonly basis: PrepositionBasis;
}

/** 画面に出す、コネクテッドの見える化（番号を除いたもの）。 */
export interface WorkWatch {
  readonly devices: readonly WatchedDevice[];
  readonly loaders: readonly WatchedLoader[];
  readonly waiting: readonly WaitingRequest[];
  readonly prepositions: readonly Preposition[];
}

/** サーバーから届く、コネクテッドの見える化。変わるたびに番号が進む。 */
export interface WorkWatchSnapshot extends Versioned, WorkWatch {}

/** 何も見ていない（コネクテッドでない。まだ届いていない）。 */
export const EMPTY_WORK_WATCH: WorkWatch = { devices: [], loaders: [], waiting: [], prepositions: [] };

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;

function record(value: unknown, what: string): Record<string, unknown> {
  if (!isRecord(value)) {
    throw new TypeError(`${what}の形が正しくありません。`);
  }
  return value;
}

function list(value: unknown, what: string): readonly unknown[] {
  if (!Array.isArray(value)) {
    throw new TypeError(`${what}がありません。`);
  }
  return value;
}

function text(value: unknown, what: string): string {
  if (typeof value !== 'string' || value.trim() === '') {
    throw new TypeError(`${what}がありません。`);
  }
  return value;
}

function flag(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

function date(value: unknown, what: string): Date {
  const parsed = typeof value === 'string' ? new Date(value) : null;
  if (parsed === null || Number.isNaN(parsed.getTime())) {
    throw new TypeError(`${what}が読めません（${String(value)}）。`);
  }
  return parsed;
}

function seconds(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

function signals(value: unknown, what: string): WatchSignals {
  if (value !== 'neverHeard' && value !== 'heard') {
    throw new TypeError(`知らない、${what}の知らせの様子です（${String(value)}）。`);
  }
  return value;
}

function pickupWaits(value: unknown): PickupWaits {
  const { todayCount, todayAverageSeconds, latestSeconds, latestAt } = record(value, '装置の待ち時間の実績');
  if (typeof todayCount !== 'number' || !Number.isInteger(todayCount) || todayCount < 0) {
    throw new TypeError(`今日の回数が正しくありません（${String(todayCount)}）。`);
  }
  // 直近の値と、その時刻は、そろって届く（片方だけなら、形が正しくない）
  if ((latestSeconds === null) !== (latestAt === null)) {
    throw new TypeError('直近の待ち時間と、その時刻が、そろっていません。');
  }
  return {
    todayCount,
    todayAverageSeconds: todayAverageSeconds === null ? null : seconds(todayAverageSeconds, '今日の平均'),
    latest: latestSeconds === null ? null : { seconds: seconds(latestSeconds, '直近の待ち時間'), at: date(latestAt, '直近の時刻') },
  };
}

function device(value: unknown): WatchedDevice {
  const d = record(value, '装置の様子');
  const acceptSignals = signals(d.acceptSignals, '装置の「受け入れできる」');
  const finishSignals = signals(d.finishSignals, '装置の「加工が終わった」');
  const accepting = flag(d.accepting, '受け入れできるか');
  const finished = list(d.finished, '加工が終わったワーク').map((w) => text(w, 'ワークの ID'));
  // 受けたことのない種類の知らせを、覚えていることはない
  if (accepting && acceptSignals === 'neverHeard') {
    throw new TypeError('「受け入れできる」を受けたことのない装置が、受け入れできる、になっています。');
  }
  if (finished.length > 0 && finishSignals === 'neverHeard') {
    throw new TypeError('「加工が終わった」を受けたことのない装置に、加工が終わったワークがあります。');
  }
  return {
    serialNumber: text(d.serialNumber, '装置のシリアルナンバー'),
    acceptSignals,
    finishSignals,
    accepting,
    processing: list(d.processing, '加工中のワーク').map((w) => text(w, 'ワークの ID')),
    finished,
    expectedFinishAt: d.expectedFinishAt === null ? null : date(d.expectedFinishAt, '加工が終わる見込みの時刻'),
    pickupWaits: pickupWaits(d.pickupWaits),
  };
}

function loader(value: unknown): WatchedLoader {
  const l = record(value, 'ローダーの様子');
  return {
    serialNumber: text(l.serialNumber, 'ローダーのシリアルナンバー'),
    signals: signals(l.signals, 'ローダー'),
    accepting: flag(l.accepting, '出庫を受け入れできるか'),
    entered: list(l.entered, '入庫したワーク').map((w) => text(w, 'ワークの ID')),
  };
}

function place(value: unknown, what: string): WatchedPlace {
  const p = record(value, what);
  if (p.kind !== 'loader' && p.kind !== 'device') {
    throw new TypeError(`${what}は、ローダーか装置です（${String(p.kind)}）。`);
  }
  return { kind: p.kind, serialNumber: text(p.serialNumber, `${what}のシリアルナンバー`) };
}

function waitingRequest(value: unknown): WaitingRequest {
  const w = record(value, '待たせている頼み');
  if (w.reason !== 'destinationNotAccepting' && w.reason !== 'sourceNotFinished') {
    throw new TypeError(`知らない、待っているわけです（${String(w.reason)}）。`);
  }
  return {
    commandId: text(w.commandId, 'コマンド ID'),
    workId: text(w.workId, 'ワークの ID'),
    source: place(w.source, '搬送元'),
    destination: place(w.destination, '搬送先'),
    reason: w.reason,
  };
}

function preposition(value: unknown): Preposition {
  const p = record(value, '先回りの AGV');
  // 先回りのもとは、見込みの時刻か、加工が終わった時刻の、どちらか1つ
  if ((p.expectedFinishAt === null) === (p.finishedAt === null)) {
    throw new TypeError('先回りのもと（見込みの時刻か、加工が終わった時刻）が、どちらか1つではありません。');
  }
  return {
    deviceSerialNumber: text(p.deviceSerialNumber, '先回りの装置'),
    agv: text(p.agv, '先回りの AGV'),
    workId: text(p.workId, 'ワークの ID'),
    basis:
      p.finishedAt === null
        ? { kind: 'forecast', expectedFinishAt: date(p.expectedFinishAt, '加工が終わる見込みの時刻') }
        : { kind: 'finished', finishedAt: date(p.finishedAt, '加工が終わった時刻') },
  };
}

/** サーバーから届いた値を検証して、コネクテッドの見える化にする。形が正しくなければ例外にする。 */
export function parseWorkWatch(value: unknown): WorkWatchSnapshot {
  const v = record(value, 'ワークの見える化の様子');
  return {
    version: parseVersion(v.version, 'ワークの見える化の様子'),
    devices: list(v.devices, '装置の様子').map(device),
    loaders: list(v.loaders, 'ローダーの様子').map(loader),
    waiting: list(v.waiting, '待たせている頼み').map(waitingRequest),
    prepositions: list(v.prepositions, '先回りの AGV').map(preposition),
  };
}

/**
 * 画面に出す、コネクテッドの見える化。まだ届いていなければ、何もないものとする（コネクテッドでないときと同じく、何も足さない）。
 * 切れている間は、最後に受け取ったものを出す（古いことは、つながりの帯で知らせる）。
 */
export function workWatchOf(view: SnapshotView<WorkWatchSnapshot>): WorkWatch {
  switch (view.kind) {
    case 'waiting':
      return EMPTY_WORK_WATCH;
    case 'live':
    case 'stale':
      return view.snapshot;
    default:
      throw new Error(`知らない様子です: ${JSON.stringify(view satisfies never)}`);
  }
}

/**
 * 装置の様子1つ。知らせをまだ受けていない、受け入れできる、加工中、加工が終わって取りに来るのを待っている、
 * 受け入れできない（「受け入れできる」を受けたことがあって、ほかのどれでもない）。
 * 知らせをまだ受けていないことは、知らせの種類ごとに出す（待たせるかを、種類ごとに見るため）：
 * 受け入れの知らせをまだ受けていない（acceptNeverHeard）、加工の知らせをまだ受けていない（finishNeverHeard）。どちらもなら、neverHeard の1つ。
 */
export type DeviceCondition =
  | { readonly kind: 'neverHeard' }
  | { readonly kind: 'acceptNeverHeard' }
  | { readonly kind: 'finishNeverHeard' }
  | { readonly kind: 'accepting' }
  | { readonly kind: 'notAccepting' }
  | { readonly kind: 'processing'; readonly works: readonly string[] }
  | { readonly kind: 'finished'; readonly works: readonly string[] };

/**
 * 装置の様子を、出す順に並べる。持てる数が 2 以上の装置では、受け入れできる・加工中・加工が終わった、が同時に成り立つので、それぞれ出す。
 */
export function deviceConditions(d: WatchedDevice): readonly DeviceCondition[] {
  if (d.acceptSignals === 'neverHeard' && d.finishSignals === 'neverHeard') {
    return [{ kind: 'neverHeard' }];
  }
  const conditions: DeviceCondition[] = [
    ...(d.accepting ? [{ kind: 'accepting' } as const] : []),
    ...(d.processing.length > 0 ? [{ kind: 'processing', works: d.processing } as const] : []),
    ...(d.finished.length > 0 ? [{ kind: 'finished', works: d.finished } as const] : []),
  ];
  return [
    // 「受け入れできない」と言えるのは、「受け入れできる」を受けたことのある装置だけ
    ...(conditions.length === 0 && d.acceptSignals === 'heard' ? [{ kind: 'notAccepting' } as const] : conditions),
    ...(d.acceptSignals === 'neverHeard' ? [{ kind: 'acceptNeverHeard' } as const] : []),
    ...(d.finishSignals === 'neverHeard' ? [{ kind: 'finishNeverHeard' } as const] : []),
  ];
}

/**
 * 知らせをまだ受けていないことの説明（どの知らせがまだで、搬送をどうするか）。知らせの種類ごとに1文。どちらも受けていれば、空。
 */
export function neverHeardNotes(d: WatchedDevice): readonly string[] {
  if (d.acceptSignals === 'neverHeard' && d.finishSignals === 'neverHeard') {
    return ['装置からの知らせが、まだ届いていません。この装置へは、待たせずに運びます。'];
  }
  return [
    ...(d.acceptSignals === 'neverHeard' ? ['「受け入れできる」の知らせが、まだ届いていません。この装置へ運ぶ頼みは、待たせずに運びます。'] : []),
    ...(d.finishSignals === 'neverHeard' ? ['「加工が終わった」の知らせが、まだ届いていません。この装置から積む頼みは、待たせずに運びます。'] : []),
  ];
}

/** 装置の様子の文（ワークの画面と、地図の装置のカード）。 */
export function conditionText(condition: DeviceCondition): string {
  switch (condition.kind) {
    case 'neverHeard':
      return '知らせをまだ受けていない';
    case 'acceptNeverHeard':
      return '受け入れの知らせをまだ受けていない';
    case 'finishNeverHeard':
      return '加工の知らせをまだ受けていない';
    case 'accepting':
      return '受け入れできる';
    case 'notAccepting':
      return '受け入れできない';
    case 'processing':
      return '加工中';
    case 'finished':
      return '加工が終わって、取りに来るのを待っている';
    default:
      throw new Error(`知らない装置の様子です: ${JSON.stringify(condition satisfies never)}`);
  }
}

/** 地図に出す、装置の様子の短い札。 */
export function conditionTag(condition: DeviceCondition): string {
  switch (condition.kind) {
    case 'neverHeard':
      return '知らせなし';
    case 'acceptNeverHeard':
      return '受け入れの知らせなし';
    case 'finishNeverHeard':
      return '加工の知らせなし';
    case 'accepting':
    case 'notAccepting':
    case 'processing':
      return conditionText(condition);
    case 'finished':
      return `取り待ち ${condition.works.length}`;
    default:
      throw new Error(`知らない装置の様子です: ${JSON.stringify(condition satisfies never)}`);
  }
}

/**
 * ローダーの様子1つ。知らせをまだ受けていない、出庫を受け入れできる・できない、入庫して運ばれるのを待っている。
 * ローダーの知らせは、見える化に使うだけ（搬送は待たせない）。
 */
export type LoaderCondition =
  | { readonly kind: 'neverHeard' }
  | { readonly kind: 'accepting' }
  | { readonly kind: 'notAccepting' }
  | { readonly kind: 'entered'; readonly works: readonly string[] };

/**
 * ローダーの様子を、出す順に並べる。出庫を受け入れできるかは、いつも出す。入庫して運ばれるのを待っているワークがあれば、それも出す。
 */
export function loaderConditions(l: WatchedLoader): readonly LoaderCondition[] {
  if (l.signals === 'neverHeard') {
    return [{ kind: 'neverHeard' }];
  }
  return [l.accepting ? { kind: 'accepting' } : { kind: 'notAccepting' }, ...(l.entered.length > 0 ? [{ kind: 'entered', works: l.entered } as const] : [])];
}

/** ローダーの様子の文（ワークの画面）。 */
export function loaderConditionText(condition: LoaderCondition): string {
  switch (condition.kind) {
    case 'neverHeard':
      return '知らせをまだ受けていない';
    case 'accepting':
      return '出庫を受け入れできる';
    case 'notAccepting':
      return '出庫を受け入れできない';
    case 'entered':
      return '入庫して、運ばれるのを待っている';
    default:
      throw new Error(`知らないローダーの様子です: ${JSON.stringify(condition satisfies never)}`);
  }
}

/**
 * ワークの一覧に出す所在を、装置の知らせに合わせる。上位と連携しているときは、サーバーが装置の上の加工の段階を送らず、
 * 場所だけ（notTracked）が届く（加工の段階を知るのは上位。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 2）。
 * コネクテッドの例外として、装置が「加工が終わった」と知らせたワークは、「加工が終わった」として出す
 * （装置の知らせで知ったことは見せる。装置の様子と、食い違って見えないように）。知らせていないワークは、場所だけのまま。記録は変えない。
 * 「加工中」で届いたもの（加工の段階を送っていたころのサーバー）も、同じに合わせる。
 */
export function watchedLocation(location: WorkLocation, workId: string, watch: WorkWatch): WorkLocation {
  if (location.kind !== 'device' || (location.phase !== 'notTracked' && location.phase !== 'processing')) {
    return location;
  }
  const finished = watch.devices.some((d) => d.serialNumber === location.device && d.finished.includes(workId));
  return finished ? { ...location, phase: 'finished' } : location;
}

/** 加工が終わる見込みの出し方。 */
export interface Forecast {
  /** 見込みの時刻を過ぎているか（ちょうどから、過ぎている）。 */
  readonly overdue: boolean;
  /** 「あと 3 分」か、「見込みを 2 分過ぎています」。 */
  readonly text: string;
  /** 見込みの時刻（「10:30」）。 */
  readonly clock: string;
}

const MINUTE_MS = 60_000;

/**
 * 加工が終わる見込みを、今の時刻から「あと何分」にする（残りは、分に切り上げる）。
 * 見込みの時刻ちょうどからは、過ぎていることがわかるように出す（見積もりなので、外れることがある）。
 */
export function forecastOf(expectedFinishAt: Date, now: Date): Forecast {
  const remainingMs = expectedFinishAt.getTime() - now.getTime();
  const clock = clockOf(expectedFinishAt);
  if (remainingMs > 0) {
    return { overdue: false, text: `あと ${Math.ceil(remainingMs / MINUTE_MS)} 分`, clock };
  }
  const overMinutes = Math.floor(-remainingMs / MINUTE_MS);
  return { overdue: true, text: overMinutes === 0 ? '見込みの時刻を過ぎています' : `見込みを ${overMinutes} 分過ぎています`, clock };
}

/** 時間（秒）を「2 分 5 秒」の形にする（秒は四捨五入）。 */
export function durationText(value: number): string {
  const total = Math.round(value);
  const minutes = Math.floor(total / 60);
  const rest = total % 60;
  if (minutes === 0) {
    return `${rest} 秒`;
  }
  return rest === 0 ? `${minutes} 分` : `${minutes} 分 ${rest} 秒`;
}

/** 装置の待ち時間の実績の文（今日の回数と平均、直近の値）。 */
export function pickupWaitTexts(waits: PickupWaits): { readonly today: string; readonly latest: string } {
  return {
    today: waits.todayAverageSeconds === null ? `今日 ${waits.todayCount} 回` : `今日 ${waits.todayCount} 回（平均 ${durationText(waits.todayAverageSeconds)}）`,
    latest: waits.latest === null ? '直近 まだない' : `直近 ${durationText(waits.latest.seconds)}（${dateTimeOf(waits.latest.at)}）`,
  };
}

/** 上位の頼みを待たせているわけの文。 */
export function waitingReasonText(reason: WaitingReason): string {
  switch (reason) {
    case 'destinationNotAccepting':
      return '搬送先が受け入れできない';
    case 'sourceNotFinished':
      return '搬送元の加工が終わっていない';
    default:
      throw new Error(`知らない、待っているわけです: ${JSON.stringify(reason satisfies never)}`);
  }
}

/** 搬送元と搬送先の文。 */
export function placeText(p: WatchedPlace): string {
  switch (p.kind) {
    case 'loader':
      return `ローダー ${p.serialNumber}`;
    case 'device':
      return `装置 ${p.serialNumber}`;
    default:
      throw new Error(`知らない場所です: ${JSON.stringify(p.kind satisfies never)}`);
  }
}

/** 先回りで寄せているわけの文（どのワークのためか。見込みを待っているか、もう加工が終わっているか）。 */
export function prepositionNote(p: Preposition): string {
  switch (p.basis.kind) {
    case 'forecast':
      return `${p.workId} の加工が終わるのを待っています。`;
    case 'finished':
      return `${p.workId} の加工は終わっています。上位システムからの、積む頼みを待っています。`;
    default:
      throw new Error(`知らない、先回りのもとです: ${JSON.stringify(p.basis satisfies never)}`);
  }
}
