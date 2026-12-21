import { screenFetch } from './screenSession';
import type { ServerTarget } from './serverTarget';

/**
 * サーバーが中身を見て断ったわけ（何も変えていない）。届いたかわからない（failed）とは分けて知らせる。
 * - forbidden（403）：権限がない。invalid（400）：送った内容の誤り。
 * - notFound：知らない相手（搬送、AGV、装置など）。200 と `{ "result": "notFound" }`（上位の窓口と同じ形。2026-12-21）。404（窓口がない）も同じに扱う。
 */
export type Rejection = 'forbidden' | 'notFound' | 'invalid';

/**
 * 画面からの操作の結果。応答がない・思わない応答のときは failed（やり直さない）。断られたときは、そのわけ（Rejection）。
 * スタートは、わけを付けて断られることがある（マップを公開中、公開中のマップが今の検証の決まりに合わない、マップをまだ公開していない）。
 */
export type CommandResult = 'ok' | 'failed' | 'forbidden' | StartRefusal;

/** スタートを断られたわけ。 */
export type StartRefusal = 'mapPublishing' | 'mapNeedsRepublish' | 'mapNotPublished';

const START_REFUSALS: readonly StartRefusal[] = ['mapPublishing', 'mapNeedsRepublish', 'mapNotPublished'];

/** 断りの文の、ふつうの次にすること。 */
const CHECK_DISPLAY = '表示を確かめてください。';

/**
 * 操作を断ったときの文（docs/screens.md「断りの文の形」）：わけ ＋（何も変えていません）＋ 次にすること。
 * reason は、句点を付けずに渡す。next は、ふつうは「表示を確かめてください。」。わけだけで次にすることが明らかなもの
 * （入力の形の誤りなど）は、直し方を渡す。
 */
export function refusalNotice(reason: string, next = CHECK_DISPLAY): string {
  return `${reason}（何も変えていません）。${next}`;
}

/** 入力の誤り（400）で断られたときの知らせ。サーバーは何も変えていない。 */
export function invalidText(check = CHECK_DISPLAY): string {
  return refusalNotice('送った内容が正しくないので、サーバーが受け付けませんでした', check);
}

/** 知らない相手（404）で断られたときの知らせ。what は「その搬送」などの相手。guess は、なぜ見つからないかの見当。 */
export function notFoundText(what: string, guess = 'ほかの画面で変えられたかもしれません。', check = CHECK_DISPLAY): string {
  return refusalNotice(`${what}が見つかりませんでした`, `${guess}${check}`);
}

/** 権限がない（403）で断られたときの知らせ。action は「搬送を取りやめる」などの操作。 */
export function forbiddenText(action: string): string {
  return refusalNotice(`${action}権限がありません`);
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
  if (!session.ok) throw new Error(`ログイン状態を確認できませんでした（${session.status}）。`);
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
async function resultOf<T extends string>(response: Response, path: string, known: (result: string) => result is T): Promise<T | 'failed'> {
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

/** HTTP の窓口へ POST で送る（運転状態の切り替え）。応答がない・つながらないときは failed にして、やり直さない。 */
export async function postCommand(baseUrl: ServerTarget, path: string, timeoutMs: number): Promise<CommandResult> {
  const result = await sendPost<'ok' | StartRefusal>(baseUrl, path, timeoutMs, undefined, async (response) => {
    if (path === '/system/start' && response.ok) {
      // スタートは、200 と結果（started か、断ったわけ。上位の窓口と同じ形。2026-12-21）
      const result = await resultOf(response, path, (r): r is 'started' | StartRefusal => r === 'started' || (START_REFUSALS as readonly string[]).includes(r));
      return result === 'started' ? 'ok' : result;
    }
    return response.ok ? 'ok' : 'failed';
  });
  // 運転状態の切り替えは、知らない相手も入力の誤りもない。そう返ってきたら、思わない応答（届いたかわからない）
  return result === 'notFound' || result === 'invalid' ? 'failed' : result;
}

/**
 * HTTP の窓口へ JSON を POST で送り、返ってきた `{ "result": "…" }` を受け取る（応答を待つのは timeoutMs まで。やり直さない）。
 * - `notAllowed`（今の状態では受け付けられない。200 と result。2026-12-21）は refused。400・403・404 と notFound は、断ったわけ（Rejection）。
 * - results にない結果、ほかの応答、応答がない・つながらないときは failed（届いたかわからない）。
 */
export async function postOperation<T extends string>(
  baseUrl: ServerTarget,
  path: string,
  body: unknown,
  timeoutMs: number,
  results: ReadonlySet<T>,
): Promise<T | 'refused' | Rejection | 'failed'> {
  return sendPost<T | 'refused'>(baseUrl, path, timeoutMs, body, async (response) => {
    if (!response.ok) {
      console.warn(`${path} は受け付けられませんでした（${response.status}）。`);
      return 'failed';
    }
    const result = await resultOf(response, path, (r): r is T | 'notAllowed' => r === 'notAllowed' || (results as ReadonlySet<string>).has(r));
    return result === 'notAllowed' ? 'refused' : result;
  });
}
