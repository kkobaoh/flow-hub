import { say } from '../i18n/language';
import { screenFetch } from './screenSession';
import type { ServerTarget } from './serverTarget';

/**
 * サーバーが中身を見て断ったわけ（何も変えていない）。届いたかわからない（failed）とは分けて知らせる。
 * - forbidden（403）：権限がない。invalid（400）：送った内容の誤り。
 * - notFound：知らない相手（搬送、AGV、装置など）。200 と `{ "result": "notFound" }`（上位の窓口と同じ形。2026-12-21）。404（窓口がない）も同じに扱う。
 */
export type Rejection = 'forbidden' | 'notFound' | 'invalid';

/** 操作を送って、応答を待つ長さ（過ぎたら、やり直さない）。 */
export const COMMAND_TIMEOUT_MS = 10_000;

/** 断りの文の、ふつうの次にすること。 */
const checkDisplay = (): string => say({ ja: '表示を確かめてください。', en: 'Check the display.' });

/**
 * 操作を断ったときの文（docs/screens.md「断りの文の形」）：わけ ＋（何も変えていません）＋ 次にすること。
 * reason は、句点を付けずに渡す。next は、ふつうは「表示を確かめてください。」。わけだけで次にすることが明らかなもの
 * （入力の形の誤りなど）は、直し方を渡す。
 */
export function refusalNotice(reason: string, next = checkDisplay()): string {
  return say({ ja: `${reason}（何も変えていません）。${next}`, en: `${reason} (nothing was changed). ${next}` });
}

/** 入力の誤り（400）で断られたときの知らせ。サーバーは何も変えていない。 */
export function invalidText(check = checkDisplay()): string {
  return refusalNotice(say({ ja: '送った内容が正しくないので、サーバーが受け付けませんでした', en: 'The server did not accept the request because its contents were not valid' }), check);
}

/** 知らない相手（404）で断られたときの知らせ。what は「その搬送」などの相手。guess は、なぜ見つからないかの見当。 */
export function notFoundText(what: string, guess = say({ ja: 'ほかの画面で変えられたかもしれません。', en: 'It may have been changed on another screen. ' }), check = checkDisplay()): string {
  return refusalNotice(say({ ja: `${what}が見つかりませんでした`, en: `${what} was not found` }), `${guess}${check}`);
}

/** 権限がない（403）で断られたときの知らせ。action は「搬送を取りやめる」などの操作。 */
export function forbiddenText(action: string): string {
  return refusalNotice(say({ ja: `${action}権限がありません`, en: `You do not have permission to ${action}` }));
}

/** 応答がなく、届いたかわからない（failed）ときの知らせ。何も変えていないとは言えないので、断りの文（refusalNotice）にはしない。 */
export function noReplyText(check = checkDisplay()): string {
  return say({ ja: `サーバーから応答がなく、届いたかわかりません。${check}`, en: `The server did not respond, so it is unknown whether the request arrived. ${check}` });
}

/** 読んだあとに、ほかの人が同じ設定を保存していた（stale）ときの知らせ（docs/screens.md「設定の保存」）。what は「ストッカーの設定」など。 */
export function staleText(what: string): string {
  return refusalNotice(say({ ja: `読んだあとに、ほかの人が${what}を変えたので、保存しませんでした`, en: `It was not saved because someone else changed ${what} after you opened it` }), say({ ja: '表示は新しくなっています。確かめてから、もう一度直してください。', en: 'The display is up to date now. Check it and make your change again.' }));
}

/** HTTP の状態から、サーバーが断ったわけを引く（断りでなければ null）。 */
export function rejectionOf(status: number): Rejection | null {
  switch (status) {
    case 400:
      return 'invalid';
    case 403:
      return 'forbidden';
    case 404:
      return 'notFound';
    default:
      return null;
  }
}

/** 設定の保存に添える、読んだときのタブの版のヘッダー（サーバーの SettingsRevisions.Header）。 */
export const REVISION_HEADER = 'X-FlowHub-Revision';

/** 設定の保存に添えるヘッダー（読んだときのタブの版）。 */
export function revisionHeader(revision: string): Readonly<Record<string, string>> {
  return { [REVISION_HEADER]: revision };
}

/** CSRF トークン付きで POST する。extraHeaders は、添えるヘッダー（設定の保存の版など）。 */
export async function postWithSession(
  baseUrl: ServerTarget, path: string, timeoutMs: number, body?: unknown, extraHeaders: Readonly<Record<string, string>> = {},
): Promise<Response> {
  if (typeof baseUrl !== 'string') {
    return baseUrl({ method: 'POST', path, body }); // 見本のサーバー（モック）。ログインの確かめはない
  }
  const signal = AbortSignal.timeout(timeoutMs);
  const session = await screenFetch(`${baseUrl}/identity/user/session`, { cache: 'no-store', signal });
  if (!session.ok) throw new Error(say({ ja: `ログイン状態を確認できませんでした（${session.status}）。`, en: `Your login status could not be confirmed (${session.status}).` }));
  const { requestToken } = await session.json();
  const headers: Record<string, string> = { ...extraHeaders, 'X-FlowHub-CSRF': requestToken };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  return screenFetch(`${baseUrl}${path}`, { method: 'POST', headers, signal, body: JSON.stringify(body) });
}

/**
 * 画面からの POST の、ただ1つの送り口（timeoutMs まで待つ。やり直さない）。
 * - 400・403・404 と、200 の `{ "result": "notFound" }` は、断ったわけ（Rejection）にする。
 * - ほかの応答は read で読む。応答がない・つながらない・読めないときは failed（届いたかわからない）。
 */
export async function sendPost<T>(
  baseUrl: ServerTarget,
  path: string,
  timeoutMs: number,
  body: unknown,
  read: (response: Response) => Promise<T | 'failed'>,
  extraHeaders?: Readonly<Record<string, string>>,
): Promise<T | Rejection | 'failed'> {
  try {
    const response = await postWithSession(baseUrl, path, timeoutMs, body, extraHeaders);
    const rejection = rejectionOf(response.status) ?? (await notFoundIn(response) ? 'notFound' : null);
    if (rejection !== null) {
      if (rejection !== 'forbidden') console.warn(`${path} は断られました（${response.status}）。`);
      return rejection;
    }
    return await read(response);
  } catch (error) {
    console.warn(`${path} を送れませんでした。`, error);
    return 'failed';
  }
}

/** 200 の応答が、知らない相手の断り（`{ "result": "notFound" }`）か。中身は写しから読む（read がもう一度読めるように）。 */
async function notFoundIn(response: Response): Promise<boolean> {
  if (!response.ok || !(response.headers.get('Content-Type') ?? '').includes('json')) {
    return false;
  }
  const body: unknown = await response.clone().json().catch(() => null);
  return (body as { result?: unknown } | null)?.result === 'notFound';
}

/** 応答の `{ "result": "…" }` から、知っている結果を引く（知らなければ failed）。 */
export async function resultOf<T extends string>(response: Response, path: string, known: (result: string) => result is T): Promise<T | 'failed'> {
  const result: unknown = ((await response.json()) as { result?: unknown } | null)?.result;
  if (typeof result === 'string' && known(result)) {
    return result;
  }
  console.warn(`${path} の結果がわかりません（${String(result)}）。`);
  return 'failed';
}

/**
 * CSRF トークン付きで操作を送り、業務上の結果を返す。断られたときは、そのわけ（Rejection）。
 * extraHeaders は、添えるヘッダー（設定の保存では revisionHeader で、読んだときの版）。
 */
export async function postSessionOperation<T extends string>(
  baseUrl: ServerTarget, path: string, timeoutMs: number, body: unknown, results: readonly T[], extraHeaders?: Readonly<Record<string, string>>,
): Promise<T | Rejection | 'failed'> {
  return sendPost(baseUrl, path, timeoutMs, body, async (response) => {
    if (!response.ok) {
      console.warn(`${path} は受け付けられませんでした（${response.status}）。`);
      return 'failed';
    }
    return resultOf(response, path, (result): result is T => (results as readonly string[]).includes(result));
  }, extraHeaders);
}
