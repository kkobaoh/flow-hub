import { parseVersion, type SnapshotView, type Versioned } from '../../shared/realtime/versioned';

/** 上位システムとの連携のモード（ワークと消耗品それぞれ）。サーバーの <c>GET /system/host-link</c> と、ハブの <c>hostLink</c> と同じ言葉。 */
export type HostLinkMode = 'standard' | 'connected' | 'integrated';

/** 上位との通信の様子（連携していない、届いている、切れている）。 */
export type HostConnection = 'notLinked' | 'connected' | 'disconnected';

/** サーバーから届く、上位システムとの連携の様子。変わるたびに番号が進む。 */
export interface HostLinkSnapshot extends Versioned {
  readonly workMode: HostLinkMode;
  readonly consumableMode: HostLinkMode;
  readonly hostConnection: HostConnection;
}

/** 画面が持っている、上位システムとの連携の様子。 */
export type HostLinkView = SnapshotView<HostLinkSnapshot>;

/** 画面に出す、上位システムとの連携。届いていなければ、わからない。 */
export type HostLinkIndicator =
  | { readonly kind: 'unknown' }
  | { readonly kind: 'known'; readonly work: HostLinkMode; readonly consumable: HostLinkMode; readonly connection: HostConnection };

const MODE_TEXTS: Readonly<Record<HostLinkMode, string>> = { standard: 'スタンダード', connected: 'コネクテッド', integrated: 'インテグレーテッド' };
const CONNECTIONS: readonly unknown[] = ['notLinked', 'connected', 'disconnected'] satisfies readonly HostConnection[];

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
  const { version, workMode, consumableMode, hostConnection } = value as Record<string, unknown>;
  if (!CONNECTIONS.includes(hostConnection)) {
    throw new TypeError(`知らない、上位との通信の様子です（${String(hostConnection)}）。`);
  }
  return {
    version: parseVersion(version, '上位システムとの連携の様子'),
    workMode: mode(workMode, 'ワーク'),
    consumableMode: mode(consumableMode, '消耗品'),
    hostConnection: hostConnection as HostConnection,
  };
}

/** 画面に出す、上位システムとの連携。切れている間は、最後に受け取ったものを出す（古いことは、つながりの帯で知らせる）。 */
export function hostLinkIndicator(view: HostLinkView): HostLinkIndicator {
  switch (view.kind) {
    case 'waiting':
      return { kind: 'unknown' };
    case 'live':
    case 'stale':
      return { kind: 'known', work: view.snapshot.workMode, consumable: view.snapshot.consumableMode, connection: view.snapshot.hostConnection };
    default:
      throw new Error(`知らない様子です: ${JSON.stringify(view satisfies never)}`);
  }
}

/** モードの言葉（画面の頭に出す）。 */
export function hostLinkModeText(value: HostLinkMode): string {
  return MODE_TEXTS[value];
}

/**
 * 画面の頭に、今のモードを出すか。ワークか消耗品のどちらかが上位と連携しているとき（スタンダードかコネクテッド）だけ出す。
 * どちらもインテグレーテッドのときは、何も出さない。頭に出すのは、モードの名前だけ（{@link hostLinkModeText}）。
 * どちらも 2026-12-15 に決定済み（docs/domain/host-link.md「上位と連携するときの画面」）。
 * 上位と連携するときの画面で、確認待ちで残っているのは、docs/open-issues.md の C10-r・C10-t・C10-u。
 */
export function showsHostLink(indicator: HostLinkIndicator): boolean {
  return indicator.kind === 'known' && (indicator.work !== 'integrated' || indicator.consumable !== 'integrated');
}

/**
 * ワークの、上位の役割の画面と操作（レシピ、入庫の指定、優先度の変更、加工のリクエストの出し直し、入庫の指定をするもとの設定）を、
 * 上位に任せて出さないか（docs/domain/host-link.md「上位と連携するときの画面」）。届くまでは、わからない（null。出すとも出さないとも決めない）。
 */
export function workLeftToHost(indicator: HostLinkIndicator): boolean | null {
  return indicator.kind === 'unknown' ? null : indicator.work !== 'integrated';
}
