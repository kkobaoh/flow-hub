import { postSessionOperation, postWithSession } from '../../../shared/api/postCommand';
import { refusalText, retryBlockedText, type PermissionRetryReadiness, type TransferRefusalReason } from './transportsSnapshot';

/**
 * 搬送を取りやめた結果（サーバーの TransportCancelResult と同じ言葉）。
 * - canceled：取りやめた。canceling：受け渡しの途中なので、キャリアを上げたところで止まる。
 * - completing：搬送先で受け渡しを始めていたので、最後まで終えて完了にする。notCancelable：中断した、または終えた搬送。
 * - failed：応答がない、知らない搬送、または思わない応答（届いたかわからない。やり直さない）。
 */
export type TransportCancelResult = 'canceled' | 'canceling' | 'completing' | 'notCancelable' | 'forbidden' | 'failed';

/** 搬送の取りやめを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendCancelTransport(baseUrl: string, number: number, timeoutMs: number): Promise<TransportCancelResult> {
  return postSessionOperation(baseUrl, `/transports/${number}/cancel`, timeoutMs, {}, ['canceled', 'canceling', 'completing', 'notCancelable']);
}

/** 画面に出す、取りやめの結果の知らせ（取りやめたときは null）。 */
export function cancelNotice(result: TransportCancelResult): string | null {
  switch (result) {
    case 'canceled':
      return null;
    case 'canceling':
      return '取りやめを受け付けました。受け渡しの途中なので、キャリアを上げたところで止まります。';
    case 'completing':
      return '搬送先で受け渡しを始めていたので、取りやめずに最後まで終えて完了にします。';
    case 'notCancelable':
      return '中断したか、もう終わった搬送なので、取りやめられませんでした。';
    case 'forbidden':
      return '搬送を取りやめる権限がありません。';
    case 'failed':
      return 'サーバーから応答がなく、届いたかわかりません。表示を確かめてください。';
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}

/**
 * 中断した搬送をやり直した・取りやめた結果（サーバーの InterruptedTransportResult と同じ言葉）。
 * - resumed：やり直した。canceled：取りやめた。completed：搬送先で降ろし終えていたので完了にした。
 * - notInterrupted：中断した搬送ではない（ほかの人が先に選んだ、など）。cannotRetryDuringTransfer：受け渡しの途中で中断したので、やり直せない。
 * - agvNotReady：AGV がまだ動かせない（位置リセットの前、コントロールステータスがオートでない）。
 * - failed：応答がない、知らない搬送、または思わない応答（届いたかわからない。やり直さない）。
 */
export type InterruptedTransportResult =
  | 'resumed'
  | 'canceled'
  | 'completed'
  | 'notInterrupted'
  | 'cannotRetryDuringTransfer'
  | 'agvNotReady'
  | 'forbidden'
  | 'failed';

const INTERRUPTED_RESULTS = ['resumed', 'canceled', 'completed', 'notInterrupted', 'cannotRetryDuringTransfer', 'agvNotReady'] as const;

/** 中断した搬送のやり直しを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendRetryTransport(baseUrl: string, number: number, timeoutMs: number): Promise<InterruptedTransportResult> {
  return postSessionOperation(baseUrl, `/transports/${number}/retry`, timeoutMs, {}, INTERRUPTED_RESULTS);
}

/** 中断した搬送の取りやめを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendCancelInterruptedTransport(baseUrl: string, number: number, timeoutMs: number): Promise<InterruptedTransportResult> {
  return postSessionOperation(baseUrl, `/transports/${number}/cancel-interrupted`, timeoutMs, {}, INTERRUPTED_RESULTS);
}

/** 画面に出す、中断した搬送のやり直し・取りやめの結果の知らせ（思ったとおりに進んだときは null）。 */
export function interruptedNotice(result: InterruptedTransportResult): string | null {
  switch (result) {
    case 'resumed':
    case 'canceled':
      return null;
    case 'completed':
      return '搬送先で降ろし終えていたので、完了にしました。';
    case 'notInterrupted':
      return '中断した搬送ではなくなっていました（ほかの人が先に選んだかもしれません）。';
    case 'cannotRetryDuringTransfer':
      return '受け渡しの途中で中断したので、やり直せません。取りやめてください。';
    case 'agvNotReady':
      return 'AGV がまだ動かせません。位置リセットのあと、コントロールステータスをオートにしてから選んでください。';
    case 'forbidden':
      return '中断した搬送をやり直す・取りやめる権限がありません。';
    case 'failed':
      return 'サーバーから応答がなく、届いたかわかりません。表示を確かめてください。';
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}

/**
 * 受け渡しの許可を頼み直した結果（サーバーの「許可を頼み直す」の窓口と同じ言葉）。
 * - granted：許可した。notRefused：許可を断った搬送ではなくなっていた（ほかの人が先に頼み直した、取りやめた、など）。
 * - refusedAgain：また断った（わけと、わけにかかわる消耗品）。
 * - failed：応答がない、または思わない応答（届いたかわからない。やり直さない）。
 */
export type PermissionRetryResult =
  | { readonly kind: 'granted' }
  | { readonly kind: 'notRefused' }
  | { readonly kind: 'refusedAgain'; readonly reason: TransferRefusalReason; readonly consumables: readonly string[] }
  | { readonly kind: 'notNow'; readonly reason: Exclude<PermissionRetryReadiness, 'ready' | 'notTransferring'> }
  | { readonly kind: 'forbidden' }
  | { readonly kind: 'failed' };

const REFUSAL_REASONS: readonly unknown[] = ['notEnoughFreeSlots', 'notInStocker'];

/** 受け渡しの許可の頼み直しを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendRetryTransferPermission(baseUrl: string, number: number, timeoutMs: number): Promise<PermissionRetryResult> {
  const path = `/transports/${number}/retry-permission`;
  try {
    const response = await postWithSession(baseUrl, path, timeoutMs, {});
    if (response.status === 403) return { kind: 'forbidden' };
    if (!response.ok) return { kind: 'failed' };
    const body: unknown = await response.json();
    if (typeof body !== 'object' || body === null) return { kind: 'failed' };
    const { result, reason, consumables } = body as Record<string, unknown>;
    switch (result) {
      case 'granted':
      case 'notRefused':
        return { kind: result };
      case 'notNow':
        if (reason !== 'systemStopped' && reason !== 'paused' && reason !== 'interrupted') {
          return { kind: 'failed' };
        }
        return { kind: 'notNow', reason };
      case 'refusedAgain':
        if (!REFUSAL_REASONS.includes(reason) || !Array.isArray(consumables) || !consumables.every((id) => typeof id === 'string')) {
          return { kind: 'failed' };
        }
        return { kind: 'refusedAgain', reason: reason as TransferRefusalReason, consumables: consumables as string[] };
      default:
        return { kind: 'failed' };
    }
  } catch (error) {
    console.warn(`${path} の結果を確認できませんでした。`, error);
    return { kind: 'failed' };
  }
}

/** 画面に出す、許可の頼み直しの結果の知らせ。 */
export function permissionRetryNotice(result: PermissionRetryResult): string {
  switch (result.kind) {
    case 'granted':
      return '許可を出しました。受け渡しを進めます。';
    case 'notRefused':
      return '許可を断った搬送ではなくなっていました（ほかの人が先に頼み直したか、取りやめたかもしれません）。';
    case 'notNow':
      return `頼み直しませんでした。${retryBlockedText(result.reason) ?? ''}`;
    case 'refusedAgain':
      return `また許可を断りました（${refusalText(result.reason, result.consumables)}）。ストッカーを確かめてください。`;
    case 'forbidden':
      return '許可を頼み直す権限がありません。';
    case 'failed':
      return 'サーバーから応答がなく、届いたかわかりません。表示を確かめてください。';
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}
