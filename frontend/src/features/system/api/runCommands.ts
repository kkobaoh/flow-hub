import { resultOf, sendPost } from '../../../shared/api/postCommand';
import type { ServerTarget } from '../../../shared/api/serverTarget';

/**
 * 運転のスタートと停止の結果。応答がない・思わない応答のときは failed（やり直さない）。断られたときは、そのわけ（Rejection）。
 * スタートは、わけを付けて断られることがある（マップを公開中、公開中のマップが今の検証の決まりに合わない、マップをまだ公開していない）。
 */
export type RunCommandResult = 'ok' | 'failed' | 'forbidden' | StartRefusal;

/** スタートを断られたわけ。 */
export type StartRefusal = 'mapPublishing' | 'mapNeedsRepublish' | 'mapNotPublished';

const START_REFUSALS: readonly StartRefusal[] = ['mapPublishing', 'mapNeedsRepublish', 'mapNotPublished'];

/** 運転のスタートか停止を送る。応答がない・つながらないときは failed にして、やり直さない。 */
export async function sendRunCommand(baseUrl: ServerTarget, command: 'start' | 'stop', timeoutMs: number): Promise<RunCommandResult> {
  const path = `/system/${command}`;
  const result = await sendPost<'ok' | StartRefusal>(baseUrl, path, timeoutMs, undefined, async (response) => {
    if (command === 'start' && response.ok) {
      // スタートは、200 と結果（started か、断ったわけ。上位の窓口と同じ形。2026-12-21）
      const started = await resultOf(response, path, (r): r is 'started' | StartRefusal => r === 'started' || (START_REFUSALS as readonly string[]).includes(r));
      return started === 'started' ? 'ok' : started;
    }
    return response.ok ? 'ok' : 'failed';
  });
  // 運転状態の切り替えは、知らない相手も入力の誤りもない。そう返ってきたら、思わない応答（届いたかわからない）
  return result === 'notFound' || result === 'invalid' ? 'failed' : result;
}
