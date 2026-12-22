import { screenFetch } from './screenSession';

/** 見本のサーバー（モック）への頼み。本物のサーバーへ送るのと同じ道（窓口の道と、送る JSON）を渡す。 */
export interface LocalRequest {
  readonly method: 'GET' | 'POST';
  readonly path: string;
  readonly body?: unknown;
}

/**
 * 画面の中だけの見本のサーバー（モック）。頼みを受けて、本物のサーバーと同じ形の答え（HTTP の状態と JSON）を返す。
 * 本物と同じ送る関数・読み方に通すので、モックの答えも、本物と同じ決まりで確かめられる（R4。2026-12-21）。
 */
export type LocalServer = (request: LocalRequest) => Response | Promise<Response>;

/** 送り先：サーバーの URL（本物）か、見本のサーバー（モック）。 */
export type ServerTarget = string | LocalServer;

/** 送り先から GET で読む（本物なら、ログインの続きを確かめる screenFetch で）。 */
export async function getFrom(target: ServerTarget, path: string, init: RequestInit): Promise<Response> {
  return typeof target === 'string' ? screenFetch(`${target}${path}`, init) : target({ method: 'GET', path });
}

/**
 * GET で読み、parse で確かめる。timeoutMs を過ぎても応答がないか、断られたか、形が正しくなければ failed（やり直さない）。
 * what は、コンソールに出す、読むものの名前。
 */
export async function getParsed<T>(target: ServerTarget, path: string, timeoutMs: number, parse: (value: unknown) => T, what: string, init: RequestInit = {}): Promise<T | 'failed'> {
  try {
    const response = await getFrom(target, path, { ...init, signal: AbortSignal.timeout(timeoutMs) });
    if (!response.ok) {
      console.warn(`${what}を読めませんでした（${response.status}）。`);
      return 'failed';
    }
    return parse(await response.json());
  } catch (error) {
    console.warn(`${what}を読めませんでした。`, error);
    return 'failed';
  }
}

/** 本物のサーバーと同じ形の、JSON の答え。 */
export function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}
