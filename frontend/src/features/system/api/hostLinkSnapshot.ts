import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import { flag } from '../../../shared/api/wire';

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

const MODES: readonly unknown[] = ['standard', 'connected', 'integrated'] satisfies readonly HostLinkMode[];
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

function mode(value: unknown, what: string): HostLinkMode {
  if (!MODES.includes(value)) {
    throw new TypeError(`知らない${what}のモードです（${String(value)}）。`);
  }
  return value as HostLinkMode;
}

/** サーバーから届いた値を検証して、上位システムとの連携の様子にする。形が正しくなければ例外にする（連携の判定がなければ、モードから決め直さない）。 */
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
    workLinked: flag(workLinked, 'ワークが上位と連携しているか'),
    consumableLinked: flag(consumableLinked, '消耗品が上位と連携しているか'),
    workCellLinked: flag(workCellLinked, 'ワークのインテグレーテッドで上位とつないでいるか'),
    sendsReports: flag(sendsReports, '上位へ報告を送るか'),
  };
}
