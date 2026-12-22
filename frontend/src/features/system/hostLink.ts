import { parseVersion, type SnapshotView, type Versioned } from '../../shared/realtime/versioned';

/** 上位システムとの連携のモード（ワークと消耗品それぞれ）。サーバーの <c>GET /system/host-link</c> と、ハブの <c>hostLink</c> と同じ言葉。 */
export type HostLinkMode = 'standard' | 'connected' | 'integrated';

/** 上位との通信の様子（連携していない、届いている、切れている）。 */
export type HostConnection = 'notLinked' | 'connected' | 'disconnected';

/**
 * ワークのインテグレーテッドで、上位とつないでいるか（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
 * none は、つないでいない（スタンダード・コネクテッドのときも）。linked は、つないでいる。
 */
export type WorkHost = 'none' | 'linked';

/**
 * 運転を止めたのは、だれか（上位とつなぐインテグレーテッドのときだけ届く）。
 * none は、スタートしている（または、上位とつなぐインテグレーテッドでない）。screen は、人が画面で止めた（起動のときの停止も。上位からはスタートできない）。host は、上位が止めた。
 */
export type StoppedBy = 'none' | 'screen' | 'host';

/**
 * サーバーが決めて送る、連携の判定（サーバーの HostLinkProfile。画面は、モードを自分で比べずに、これを使う）。
 * - workLinked：ワークの搬送が上位と連携している（スタンダードかコネクテッド。ワークの上位の役割の画面と操作を出さない）。
 * - consumableLinked：消耗品の搬送が上位と連携している（消耗品の上位の役割の画面と操作を出さない）。
 * - workCellLinked：ワークのインテグレーテッドで、上位とつないでいる（1台の装置として、上位と通信する）。
 * - sendsReports：上位とやり取りして報告を送る（どれかが連携しているか、つないでいる。頭に今のモードを出す）。
 */
export interface HostLinkJudgements {
  readonly workLinked: boolean;
  readonly consumableLinked: boolean;
  readonly workCellLinked: boolean;
  readonly sendsReports: boolean;
}

/** サーバーから届く、上位システムとの連携の様子。変わるたびに番号が進む。 */
export interface HostLinkSnapshot extends Versioned, HostLinkJudgements {
  readonly workMode: HostLinkMode;
  readonly consumableMode: HostLinkMode;
  readonly hostConnection: HostConnection;
  readonly workHost: WorkHost;
  readonly stoppedBy: StoppedBy;
}

/** 画面が持っている、上位システムとの連携の様子。 */
export type HostLinkView = SnapshotView<HostLinkSnapshot>;

/** 画面に出す、上位システムとの連携。届いていなければ、わからない。 */
export type HostLinkIndicator =
  | { readonly kind: 'unknown' }
  | ({
      readonly kind: 'known';
      readonly work: HostLinkMode;
      readonly consumable: HostLinkMode;
      readonly connection: HostConnection;
      readonly workHost: WorkHost;
      readonly stoppedBy: StoppedBy;
    } & HostLinkJudgements);

const MODE_TEXTS: Readonly<Record<HostLinkMode, string>> = { standard: 'スタンダード', connected: 'コネクテッド', integrated: 'インテグレーテッド' };
const CONNECTIONS: readonly unknown[] = ['notLinked', 'connected', 'disconnected'] satisfies readonly HostConnection[];
const WORK_HOSTS: readonly unknown[] = ['none', 'linked'] satisfies readonly WorkHost[];
const STOPPED_BYS: readonly unknown[] = ['none', 'screen', 'host'] satisfies readonly StoppedBy[];

/**
 * 足した項目（上位とつないでいるか、だれが止めたか）を読む。項目がなければ（足す前のサーバー）、none（つないでいない・だれも止めていない。今までの見た目のまま）とみなす。
 * 知らない値は、例外にする。
 */
function added<T extends string>(value: unknown, known: readonly unknown[], what: string): T | 'none' {
  if (value === undefined) {
    return 'none';
  }
  if (!known.includes(value)) {
    throw new TypeError(`知らない、${what}です（${String(value)}）。`);
  }
  return value as T;
}

/** サーバーが送った連携の判定を読む。ないか、真偽でなければ、例外にする（モードから決め直さない）。 */
function judgement(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

function mode(value: unknown, what: string): HostLinkMode {
  if (typeof value !== 'string' || !Object.hasOwn(MODE_TEXTS, value)) {
    throw new TypeError(`知らない${what}のモードです（${String(value)}）。`);
  }
  return value as HostLinkMode;
}

/** サーバーから届いた値を検証して、上位システムとの連携の様子にする。形が正しくなければ例外にする。 */
export function parseHostLink(value: unknown): HostLinkSnapshot {
  if (typeof value !== 'object' || value === null) {
    throw new TypeError('上位システムとの連携の様子の形が正しくありません。');
  }
  const { version, workMode, consumableMode, hostConnection, workHost, stoppedBy, workLinked, consumableLinked, workCellLinked, sendsReports } = value as Record<string, unknown>;
  if (!CONNECTIONS.includes(hostConnection)) {
    throw new TypeError(`知らない、上位との通信の様子です（${String(hostConnection)}）。`);
  }
  return {
    version: parseVersion(version, '上位システムとの連携の様子'),
    workMode: mode(workMode, 'ワーク'),
    consumableMode: mode(consumableMode, '消耗品'),
    hostConnection: hostConnection as HostConnection,
    workHost: added<WorkHost>(workHost, WORK_HOSTS, '上位とつないでいるか'),
    stoppedBy: added<StoppedBy>(stoppedBy, STOPPED_BYS, '運転を止めたのはだれか'),
    workLinked: judgement(workLinked, 'ワークが上位と連携しているか'),
    consumableLinked: judgement(consumableLinked, '消耗品が上位と連携しているか'),
    workCellLinked: judgement(workCellLinked, 'ワークのインテグレーテッドで上位とつないでいるか'),
    sendsReports: judgement(sendsReports, '上位へ報告を送るか'),
  };
}

/** 画面に出す、上位システムとの連携。切れている間は、最後に受け取ったものを出す（古いことは、つながりの帯で知らせる）。 */
export function hostLinkIndicator(view: HostLinkView): HostLinkIndicator {
  switch (view.kind) {
    case 'waiting':
      return { kind: 'unknown' };
    case 'live':
    case 'stale':
      return {
        kind: 'known',
        work: view.snapshot.workMode,
        consumable: view.snapshot.consumableMode,
        connection: view.snapshot.hostConnection,
        workHost: view.snapshot.workHost,
        stoppedBy: view.snapshot.stoppedBy,
        workLinked: view.snapshot.workLinked,
        consumableLinked: view.snapshot.consumableLinked,
        workCellLinked: view.snapshot.workCellLinked,
        sendsReports: view.snapshot.sendsReports,
      };
    default:
      throw new Error(`知らない様子です: ${JSON.stringify(view satisfies never)}`);
  }
}

/** モードの言葉（画面の頭に出す）。 */
export function hostLinkModeText(value: HostLinkMode): string {
  return MODE_TEXTS[value];
}

/** ワークのインテグレーテッドで、上位とつないでいるか（1台の装置として、上位と通信している。サーバーの判定 workCellLinked）。 */
export function workHostLinked(indicator: HostLinkIndicator): boolean {
  return indicator.kind === 'known' && indicator.workCellLinked;
}

/** 画面の頭に出す、ワークのモードの言葉。インテグレーテッドで上位とつないでいれば、そのことを添える。 */
export function hostLinkWorkText(indicator: Extract<HostLinkIndicator, { kind: 'known' }>): string {
  return workHostLinked(indicator) ? `${MODE_TEXTS[indicator.work]}（上位とつないでいる）` : MODE_TEXTS[indicator.work];
}

/**
 * 画面の頭に、今のモードを出すか。ワークか消耗品のどちらかが上位と連携しているとき（スタンダードかコネクテッド）と、
 * ワークのインテグレーテッドで上位とつないでいるときに出す（サーバーの判定 sendsReports）。
 * どちらも、上位とつながないインテグレーテッドのときは、何も出さない。頭に出すのは、モードの名前（{@link hostLinkModeText}、{@link hostLinkWorkText}）。
 * 2026-12-15 に決定済み（docs/domain/host-link.md「上位と連携するときの画面」。文言と出す場所は docs/screens.md「どの画面にも出すもの」）。
 */
export function showsHostLink(indicator: HostLinkIndicator): boolean {
  return indicator.kind === 'known' && indicator.sendsReports;
}

/**
 * 頭の運転状態のそばに出す、だれが運転を止めたか。上位とつなぐインテグレーテッドで、停止中のときだけ出す（ほかは null：何も足さない）。
 * 運転状態と、上位との連携の様子は、別々に届くので、運転状態が停止でなければ（入れ違いのあいだも）出さない。
 */
export function stoppedByText(indicator: HostLinkIndicator, run: 'running' | 'stopped' | 'unknown'): string | null {
  if (run !== 'stopped' || indicator.kind !== 'known' || !workHostLinked(indicator)) {
    return null;
  }
  switch (indicator.stoppedBy) {
    case 'screen':
      return '画面で停止（上位システムからは、スタートできません）';
    case 'host':
      return '上位システムが停止';
    case 'none':
      return null;
    default:
      throw new Error(`知らない、運転を止めたのはだれかです: ${JSON.stringify(indicator.stoppedBy satisfies never)}`);
  }
}

/**
 * ワークの、上位の役割の画面と操作（レシピ、入庫の指定、優先度の変更、加工のリクエストの出し直し、入庫の指定をするもとの設定）を、
 * 上位に任せて出さないか（docs/domain/host-link.md「上位と連携するときの画面」。サーバーの判定 workLinked）。届くまでは、わからない（null。出すとも出さないとも決めない）。
 */
export function workHostRole(indicator: HostLinkIndicator): boolean | null {
  return indicator.kind === 'unknown' ? null : indicator.workLinked;
}

/**
 * 消耗品の、上位の役割の画面と操作（品種と入庫の予定、ストッカーの設定、ステーションの在庫、ステーションの選び方）を、上位に任せて出さないか
 * （消耗品のスタンダード。docs/domain/host-link.md「消耗品のスタンダード」。サーバーの判定 consumableLinked）。届くまでは、わからない（null）。
 */
export function consumableHostRole(indicator: HostLinkIndicator): boolean | null {
  return indicator.kind === 'unknown' ? null : indicator.consumableLinked;
}
