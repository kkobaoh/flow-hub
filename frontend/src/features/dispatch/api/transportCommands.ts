import { postSessionOperation } from '../../../shared/api/postCommand';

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
