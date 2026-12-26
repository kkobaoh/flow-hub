import { say, type LocalizedText } from '../../shared/i18n/language';
import type { SnapshotView } from '../../shared/realtime/versioned';
import type { HostConnection, HostLinkJudgements, HostLinkMode, HostLinkSnapshot, StoppedBy, WorkHost } from './api/hostLinkSnapshot';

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

const MODE_TEXTS: Readonly<Record<HostLinkMode, LocalizedText>> = { standard: { ja: 'スタンダード', en: 'Standard' }, connected: { ja: 'コネクテッド', en: 'Connected' }, integrated: { ja: 'インテグレーテッド', en: 'Integrated' } };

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
  return say(MODE_TEXTS[value]);
}

/** ワークのインテグレーテッドで、上位とつないでいるか（1台の装置として、上位と通信している。サーバーの判定 workCellLinked）。 */
export function workHostLinked(indicator: HostLinkIndicator): boolean {
  return indicator.kind === 'known' && indicator.workCellLinked;
}

/** 画面の頭に出す、ワークのモードの言葉。インテグレーテッドで上位とつないでいれば、そのことを添える。 */
export function hostLinkWorkText(indicator: Extract<HostLinkIndicator, { kind: 'known' }>): string {
  const mode = say(MODE_TEXTS[indicator.work]);
  return workHostLinked(indicator) ? say({ ja: `${mode}（上位とつないでいる）`, en: `${mode} (connected to the host system)` }) : mode;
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
      return say({ ja: '画面で停止（上位システムからは、スタートできません）', en: 'Stopped from the screen (the host system cannot start it)' });
    case 'host':
      return say({ ja: '上位システムが停止', en: 'Stopped by the host system' });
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
