import { getFrom, type ServerTarget } from '../../../shared/api/serverTarget';
import { postWithSession } from '../../../shared/api/postCommand';

/** 画面のメッセージを、どこまで見たか（メッセージの番号）を読む・進める窓口（サーバーの MessageEndpoints）。 */
const SEEN_PATH = '/messages/seen';

/** サーバーから届いた、どこまで見たか（0 以上の整数）。形が正しくなければ例外にする。 */
function parseSeen(value: unknown): number {
  const seen = typeof value === 'object' && value !== null ? (value as Record<string, unknown>).seenUpTo : undefined;
  if (typeof seen !== 'number' || !Number.isInteger(seen) || seen < 0) {
    throw new TypeError(`どこまで見たかが正しくありません（${String(seen)}）。`);
  }
  return seen;
}

/**
 * ログインした人が、どこまで見たかをサーバーから読む（まだ残していなければ 0。すべて「まだ見ていない」）。
 * 読めなければ failed（やり直さない。画面は、つなぎ直したときに読み直す）。
 */
export async function loadSeenMessages(baseUrl: ServerTarget, timeoutMs: number): Promise<number | 'failed'> {
  try {
    const response = await getFrom(baseUrl, `${SEEN_PATH}`, { cache: 'no-store', signal: AbortSignal.timeout(timeoutMs) });
    if (!response.ok) {
      console.warn(`どこまで見たかを読めませんでした（${response.status}）。`);
      return 'failed';
    }
    return parseSeen(await response.json());
  } catch (error) {
    console.warn('どこまで見たかを読めませんでした。', error);
    return 'failed';
  }
}

/**
 * どこまで見たかを、その番号まで進めてサーバーに残す。サーバーが残した番号を返す（前より小さければ、サーバーは戻さない）。
 * 残せなければ failed（やり直さない。その画面の中では見たことにしておく）。
 */
export async function markMessagesSeen(baseUrl: ServerTarget, upTo: number, timeoutMs: number): Promise<number | 'failed'> {
  try {
    const response = await postWithSession(baseUrl, SEEN_PATH, timeoutMs, { seenUpTo: upTo });
    if (!response.ok) {
      console.warn(`どこまで見たかを残せませんでした（${response.status}）。`);
      return 'failed';
    }
    const body: unknown = await response.json();
    if ((body as { result?: unknown } | null)?.result === 'notYetPosted') {
      // まだ知らせていない番号まで進めようとした（業務の断りは 200 と result。2026-12-21）
      console.warn('どこまで見たかを残せませんでした（まだ知らせていない番号です）。');
      return 'failed';
    }
    return parseSeen(body);
  } catch (error) {
    console.warn('どこまで見たかを残せませんでした。', error);
    return 'failed';
  }
}
