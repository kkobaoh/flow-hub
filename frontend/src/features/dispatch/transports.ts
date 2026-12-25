import { say, sayEach } from '../../shared/i18n/language';
import { needsPermission, offlineText } from '../../shared/utils/sendBlocked';
import type { AgvId } from '../fleet/agv';
import type { Permissions } from '../auth/permissions';

/** 中断した搬送の AGV が、まだ動かせない理由（やり直す・取りやめるを選べない）。動かせれば null。 */
export type SuspensionNotReady = 'positionReset' | 'notAuto' | null;

/**
 * 中断した搬送をやり直せるか。
 * - allowed：やり直せる。duringTransfer：受け渡しの途中で中断したので、取りやめだけ。
 * - hostRequested：上位の頼みの搬送なので、やり直さず、取りやめだけ（中断は上位へ報告してあり、上位の次の頼みを待つ。
 *   docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。「やり直す」は出さない。受け渡しの途中で中断していても、こちらにする。
 */
export type SuspensionRetry = 'allowed' | 'duringTransfer' | 'hostRequested';

/**
 * 搬送の段階（タブ）。中断した搬送は、やり直せるか（受け渡しの途中で中断したか、上位の頼みなら取りやめだけ）と、AGV がまだ動かせない理由を持つ。
 */
export type TransportStatus =
  | { readonly stage: 'queued' }
  | { readonly stage: 'running' }
  | { readonly stage: 'suspended'; readonly retry: SuspensionRetry; readonly notReady: SuspensionNotReady };

export type TransportStage = TransportStatus['stage'];

/** 搬送の一覧の1行。 */
export interface Transport {
  /** 搬送の番号（#12 の 12）。番号は、頼まれた順に付く。 */
  readonly number: number;
  readonly status: TransportStatus;
  /** 頼んだ側から聞いた搬送の種類（届ける、回収する など）。 */
  readonly kind: string;
  /** 方式の札（カンバン、1回きり、異常の復旧）。わからなければ null。 */
  readonly method: string | null;
  readonly from: string;
  readonly to: string;
  /** 運ぶもの（画面に出す文）。 */
  readonly cargo: string;
  readonly neededBy: Date;
  readonly agv: AgvId | null;
  /** いまの段階（割り当て待ち、搬送先へ移動 など）と、その補足。 */
  readonly step: string;
  readonly stepNote: string;
  /** 受け渡しの許可を断ったまま止まっていれば、そのわけの文（「許可を頼み直す」を出す）。なければ null。 */
  readonly refusal?: string | null;
  /** 許可をいま頼み直せない理由（頼み直せるか、断っていなければ null）。 */
  readonly refusalBlocked?: string | null;
}

/**
 * 選んだタブの搬送を、必要時刻が早い順に並べる。同じなら、搬送の番号の順（docs/screens.md）。
 * 番号は頼まれた順に付くので、待ち行列では頼まれた順（割り当てる順）と同じになる。
 */
export function transportsOf(transports: readonly Transport[], stage: TransportStage): Transport[] {
  return transports.filter((t) => t.status.stage === stage).sort((a, b) => a.neededBy.getTime() - b.neededBy.getTime() || a.number - b.number);
}

/** 開いたときのタブ：中断した搬送があればそれを、なければ走っている搬送を出す。 */
export function initialTransportTab(transports: readonly Transport[]): TransportStage {
  return transports.some((t) => t.status.stage === 'suspended') ? 'suspended' : 'running';
}

const noPermission = () => needsPermission(say({ ja: '搬送の取りやめとやり直し', en: 'Canceling and retrying transports' }));
const offlineNote = () => offlineText(say({ ja: '送れません', en: 'transports cannot be changed' }));
const NOT_READY: Record<'positionReset' | 'notAuto', string> = sayEach({
  positionReset: { ja: '位置リセットのあとに選べます。', en: 'Available after the position is reset.' },
  notAuto: { ja: 'コントロールステータスをオートにすると選べます。', en: 'Available when the control status is set to Automatic.' },
});
const DURING_TRANSFER = { ja: '受け渡しの途中で中断したので、やり直せません（取りやめだけ）。', en: 'Interrupted during a transfer, so it cannot be retried (only canceled).' };
const HOST_REQUESTED = { ja: '上位システムの頼みなので、やり直せません（取りやめだけ）。', en: 'Requested by the host system, so it cannot be retried (only canceled).' };

/** 取りやめを押せない理由（押せるなら null）。中断した搬送は、AGV が動かせるようになってから取りやめられる。 */
export function cancelBlockedReason(transport: Transport, permissions: Permissions, offline: boolean): string | null {
  if (!permissions.has('transportCancel')) {
    return noPermission();
  }
  if (transport.status.stage === 'suspended' && transport.status.notReady !== null) {
    return NOT_READY[transport.status.notReady];
  }
  return offline ? offlineNote() : null;
}

/**
 * 待たせている上位の頼み（まだ搬送になっていない）の「取りやめ」を押せない理由（押せるなら null）。
 * パーミッションは、搬送の取りやめと同じ。
 */
export function heldCancelBlockedReason(permissions: Permissions, offline: boolean): string | null {
  if (!permissions.has('transportCancel')) {
    return noPermission();
  }
  return offline ? offlineNote() : null;
}

/** 中断した搬送の「やり直す」を押せない理由（押せるなら null）。受け渡しの途中で中断した搬送は、やり直せない。 */
export function retryBlockedReason(transport: Transport, permissions: Permissions, offline: boolean): string | null {
  if (transport.status.stage !== 'suspended') {
    throw new Error(`中断した搬送ではありません: #${transport.number}`);
  }
  switch (transport.status.retry) {
    case 'duringTransfer':
      return permissions.has('transportCancel') ? say(DURING_TRANSFER) : noPermission();
    case 'hostRequested':
      return permissions.has('transportCancel') ? say(HOST_REQUESTED) : noPermission();
    case 'allowed':
      return cancelBlockedReason(transport, permissions, offline);
    default:
      throw new Error(`知らない、やり直せるかです: ${JSON.stringify(transport.status.retry satisfies never)}`);
  }
}

/** 中断した上位の頼みの搬送か（「やり直す」を出さず、取りやめだけにする）。 */
export function hostRequestedSuspension(transport: Transport): boolean {
  return transport.status.stage === 'suspended' && transport.status.retry === 'hostRequested';
}

/** 権限がないことの理由（画面の上に1つだけ出す）。権限があれば null。 */
export function permissionNote(permissions: Permissions): string | null {
  return permissions.has('transportCancel') ? null : noPermission();
}
