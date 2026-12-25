import { say } from '../../../shared/i18n/language';
import type { ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, noReplyText, notFoundText, postSessionOperation, sendPost, type Rejection } from '../../../shared/api/postCommand';
import { refusalText, retryBlockedText, type PermissionRetryReadiness, type TransferRefusalReason } from './transportsSnapshot';

/** 知らない搬送（200 と notFound）で断られたときの知らせ。 */
const UNKNOWN_TRANSPORT = () => notFoundText(say({ ja: 'その搬送', en: 'That transport' }), say({ ja: 'もう終わったか、ほかの画面で取りやめられたかもしれません。', en: 'It may have finished or been canceled on another screen. ' }));

/**
 * 搬送を取りやめた結果（サーバーの TransportEndpoints の言葉。上位の窓口の取りやめと同じ言葉。docs/host-protocol.md）。
 * - canceled：取りやめた。stoppingAfterTransfer：受け渡しの途中なので、受け渡しを終えてから（キャリアを上げたところで）止まる。
 * - completingTransport：搬送先で受け渡しを始めていたので、最後まで終えて完了にする。notCancelable：中断した、または終えた搬送。
 * - forbidden・notFound・invalid：断られた（権限がない、知らない搬送、送った内容の誤り）。
 * - failed：応答がない、または思わない応答（届いたかわからない。やり直さない）。
 */
export type TransportCancelResult = 'canceled' | 'stoppingAfterTransfer' | 'completingTransport' | 'notCancelable' | Rejection | 'failed';

/** 搬送の取りやめを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendCancelTransport(baseUrl: ServerTarget, number: number, timeoutMs: number): Promise<TransportCancelResult> {
  return postSessionOperation(baseUrl, `/transports/${number}/cancel`, timeoutMs, {}, ['canceled', 'stoppingAfterTransfer', 'completingTransport', 'notCancelable']);
}

/** 画面に出す、取りやめの結果の知らせ（取りやめたときは null）。 */
export function cancelNotice(result: TransportCancelResult): string | null {
  switch (result) {
    case 'canceled':
      return null;
    case 'stoppingAfterTransfer':
      return say({ ja: '取りやめを受け付けました。受け渡しの途中なので、キャリアを上げたところで止まります。', en: 'The cancellation was accepted. A transfer is in progress, so the AGV will stop after raising the carrier.' });
    case 'completingTransport':
      return say({ ja: '搬送先で受け渡しを始めていたので、取りやめずに最後まで終えて完了にします。', en: 'The transfer at the destination had started, so it will be finished instead of canceled.' });
    case 'notCancelable':
      return say({ ja: '中断したか、もう終わった搬送なので、取りやめられませんでした（何も変えていません）。表示を確かめてください。', en: 'The transport is interrupted or already finished, so it could not be canceled (nothing was changed). Check the display.' });
    case 'forbidden':
      return forbiddenText(say({ ja: '搬送を取りやめる', en: 'cancel transports' }));
    case 'notFound':
      return UNKNOWN_TRANSPORT();
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}

/**
 * 中断した搬送をやり直した・取りやめた結果（サーバーの InterruptedTransportResult と同じ言葉）。
 * - resumed：やり直した。canceled：取りやめた。completed：搬送先で降ろし終えていたので完了にした。
 * - notInterrupted：中断した搬送ではない（ほかの人が先に選んだ、など）。cannotRetryDuringTransfer：受け渡しの途中で中断したので、やり直せない。
 * - agvNotReady：AGV がまだ動かせない（位置リセットの前、コントロールステータスがオートでない）。
 * - hostRequested：上位の頼みの搬送なので、やり直しを断った（何も変えていない。画面は「やり直す」を出さないので、古い画面か競合のとき）。
 * - forbidden・notFound・invalid：断られた（権限がない、知らない搬送、送った内容の誤り）。
 * - failed：応答がない、または思わない応答（届いたかわからない。やり直さない）。
 */
export type InterruptedTransportResult =
  | 'resumed'
  | 'canceled'
  | 'completed'
  | 'notInterrupted'
  | 'cannotRetryDuringTransfer'
  | 'agvNotReady'
  | 'hostRequested'
  | Rejection
  | 'failed';

const INTERRUPTED_RESULTS = ['resumed', 'canceled', 'completed', 'notInterrupted', 'cannotRetryDuringTransfer', 'agvNotReady', 'hostRequested'] as const;

/** 中断した搬送のやり直しを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendRetryTransport(baseUrl: ServerTarget, number: number, timeoutMs: number): Promise<InterruptedTransportResult> {
  return postSessionOperation(baseUrl, `/transports/${number}/retry`, timeoutMs, {}, INTERRUPTED_RESULTS);
}

/** 中断した搬送の取りやめを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendCancelInterruptedTransport(baseUrl: ServerTarget, number: number, timeoutMs: number): Promise<InterruptedTransportResult> {
  return postSessionOperation(baseUrl, `/transports/${number}/cancel-interrupted`, timeoutMs, {}, INTERRUPTED_RESULTS);
}

/** 画面に出す、中断した搬送のやり直し・取りやめの結果の知らせ（思ったとおりに進んだときは null）。 */
export function interruptedNotice(result: InterruptedTransportResult): string | null {
  switch (result) {
    case 'resumed':
    case 'canceled':
      return null;
    case 'completed':
      return say({ ja: '搬送先で降ろし終えていたので、完了にしました。', en: 'Unloading at the destination had finished, so the transport was marked as completed.' });
    case 'notInterrupted':
      return say({ ja: '中断した搬送ではなくなっていました（何も変えていません）。ほかの人が先に選んだかもしれません。表示を確かめてください。', en: 'The transport was no longer interrupted (nothing was changed). Someone else may have chosen first. Check the display.' });
    case 'cannotRetryDuringTransfer':
      return say({ ja: '受け渡しの途中で中断したので、やり直せません（何も変えていません）。取りやめてください。', en: 'The transport was interrupted during a transfer, so it cannot be retried (nothing was changed). Cancel it.' });
    case 'agvNotReady':
      return say({ ja: 'AGV がまだ動かせないので、やり直せません（何も変えていません）。位置リセットのあと、コントロールステータスをオートにしてから選んでください。', en: 'The AGV cannot be moved yet, so the transport cannot be retried (nothing was changed). Reset the position, set the control status to Automatic, then choose.' });
    case 'hostRequested':
      return say({ ja: 'この搬送は、上位システムの頼みなので、やり直せません（何も変えていません）。取りやめて、上位システムの次の頼みを待ってください。', en: 'This transport was requested by the host system, so it cannot be retried (nothing was changed). Cancel it and wait for the next host request.' });
    case 'forbidden':
      return forbiddenText(say({ ja: '中断した搬送をやり直す・取りやめる', en: 'retry or cancel interrupted transports' }));
    case 'notFound':
      return UNKNOWN_TRANSPORT();
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}

/**
 * 待たせている上位の頼み（コネクテッド。まだ配車へ頼んでいないので、搬送の番号がない）を取りやめた結果
 * （サーバーの POST /transports/held/cancel と同じ言葉。docs/domain/host-link.md「上位の頼みの取りやめ」）。
 * - canceled：取りやめた（上位へ「取りやめた」と報告する）。
 * - notHeld：もう待っていない（配車へ頼んだか、終わった）。unknownCommand：その頼みを受けていない。どちらも、何も変えていない。
 * - forbidden・notFound・invalid：断られた（権限がない、窓口がない、コマンド ID がないか読めない）。
 * - failed：応答がない、または思わない応答（届いたかわからない。やり直さない）。
 */
export type HeldCancelResult = 'canceled' | 'notHeld' | 'unknownCommand' | Rejection | 'failed';

/** 待たせている上位の頼みの取りやめを、コマンド ID で送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendCancelHeldRequest(baseUrl: ServerTarget, commandId: string, timeoutMs: number): Promise<HeldCancelResult> {
  return postSessionOperation(baseUrl, '/transports/held/cancel', timeoutMs, { commandId }, ['canceled', 'notHeld', 'unknownCommand']);
}

/** 画面に出す、待たせている上位の頼みの取りやめの結果の知らせ（取りやめたときも、上位へ報告することを出す）。 */
export function heldCancelNotice(result: HeldCancelResult, commandId: string): string {
  switch (result) {
    case 'canceled':
      return say({ ja: `上位の頼み ${commandId} を取りやめました。上位システムへ報告します。`, en: `Host request ${commandId} was canceled. This will be reported to the host system.` });
    case 'notHeld':
      return say({ ja: `上位の頼み ${commandId} は、運び始めたか終わったので、もう待っていません（何も変えていません）。表示を確かめてください。運び始めた搬送は、搬送の行から取りやめてください。`, en: `Host request ${commandId} has started or finished, so it is no longer waiting (nothing was changed). Check the display. To cancel a transport that has started, use its row in the transport list.` });
    case 'unknownCommand':
    case 'notFound':
      return say({ ja: `上位の頼み ${commandId} が見つかりません（何も変えていません）。表示を確かめてください。`, en: `Host request ${commandId} was not found (nothing was changed). Check the display.` });
    case 'forbidden':
      return forbiddenText(say({ ja: '搬送を取りやめる', en: 'cancel transports' }));
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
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
  | { readonly kind: Rejection }
  | { readonly kind: 'failed' };

const REFUSAL_REASONS: readonly unknown[] = ['notEnoughFreeSlots', 'notInStocker'];

type PermissionRetryAnswer = Exclude<PermissionRetryResult, { readonly kind: Rejection | 'failed' }>;

/** 許可の頼み直しの応答を読む（思わない応答は failed）。 */
async function readPermissionRetry(response: Response): Promise<PermissionRetryAnswer | 'failed'> {
  if (!response.ok) return 'failed';
  const body: unknown = await response.json();
  if (typeof body !== 'object' || body === null) return 'failed';
  const { result, reason, consumables } = body as Record<string, unknown>;
  switch (result) {
    case 'granted':
    case 'notRefused':
      return { kind: result };
    case 'notNow':
      if (reason !== 'systemStopped' && reason !== 'paused' && reason !== 'interrupted') {
        return 'failed';
      }
      return { kind: 'notNow', reason };
    case 'refusedAgain':
      if (!REFUSAL_REASONS.includes(reason) || !Array.isArray(consumables) || !consumables.every((id) => typeof id === 'string')) {
        return 'failed';
      }
      return { kind: 'refusedAgain', reason: reason as TransferRefusalReason, consumables: consumables as string[] };
    default:
      return 'failed';
  }
}

/** 受け渡しの許可の頼み直しを送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendRetryTransferPermission(baseUrl: ServerTarget, number: number, timeoutMs: number): Promise<PermissionRetryResult> {
  const result = await sendPost(baseUrl, `/transports/${number}/retry-permission`, timeoutMs, {}, readPermissionRetry);
  return typeof result === 'string' ? { kind: result } : result;
}

/** 画面に出す、許可の頼み直しの結果の知らせ。 */
export function permissionRetryNotice(result: PermissionRetryResult): string {
  switch (result.kind) {
    case 'granted':
      return say({ ja: '許可を出しました。受け渡しを進めます。', en: 'The transfer was permitted and will proceed.' });
    case 'notRefused':
      return say({ ja: '許可を断った搬送ではなくなっていました（何も変えていません）。ほかの人が先に頼み直したか、取りやめたかもしれません。表示を確かめてください。', en: 'The transport was no longer waiting after a refused transfer (nothing was changed). Someone else may have requested it again or canceled it. Check the display.' });
    case 'notNow':
      return say({ ja: `頼み直しませんでした（何も変えていません）。${retryBlockedText(result.reason) ?? ''}`, en: `The transfer was not requested again (nothing was changed). ${retryBlockedText(result.reason) ?? ''}` });
    case 'refusedAgain':
      return say({ ja: `また許可を断りました（${refusalText(result.reason, result.consumables)}）。ストッカーを確かめてください。`, en: `The transfer was refused again (${refusalText(result.reason, result.consumables)}). Check the stocker.` });
    case 'forbidden':
      return forbiddenText(say({ ja: '許可を頼み直す', en: 'request transfer permission again' }));
    case 'notFound':
      return UNKNOWN_TRANSPORT();
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}
