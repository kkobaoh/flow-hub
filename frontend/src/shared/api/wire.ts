/**
 * サーバーから届いた JSON の値の読み方（どの api でも同じもの）。形が正しくなければ、what（項目の名前）を添えた例外にする。
 * 例外の文は、画面ではなくコンソールに出る。
 */

/** JSON のオブジェクトか（並びも通す。並びなら、続けて読む項目の確かめで例外になる）。 */
export const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;

/** JSON のオブジェクトであることを確かめる（このあとは、項目を読める）。 */
export function assertRecord(value: unknown, what: string): asserts value is Record<string, unknown> {
  if (!isRecord(value)) {
    throw new TypeError(`${what}の形が正しくありません。`);
  }
}

/** JSON のオブジェクト（{@link assertRecord} と同じ確かめをして、値で返す）。 */
export function record(value: unknown, what: string): Record<string, unknown> {
  assertRecord(value, what);
  return value;
}

/** 並び（中身は、呼ぶ側が1つずつ確かめる）。 */
export function list(value: unknown, what: string): readonly unknown[] {
  if (!Array.isArray(value)) {
    throw new TypeError(`${what}の並びが正しくありません。`);
  }
  return value;
}

/** 空でない文字。 */
export function text(value: unknown, what: string): string {
  if (typeof value !== 'string' || value.trim() === '') {
    throw new TypeError(`${what}がありません。`);
  }
  return value;
}

/** 空でない文字か、null。 */
export function optionalText(value: unknown, what: string): string | null {
  return value === null ? null : text(value, what);
}

/** 空でない文字の並び。 */
export function texts(value: unknown, what: string): readonly string[] {
  if (!Array.isArray(value)) {
    throw new TypeError(`${what}の並びが正しくありません。`);
  }
  return value.map((v: unknown) => text(v, what));
}

/** オブジェクトの並び。 */
export function records(value: unknown, what: string): readonly Record<string, unknown>[] {
  if (!Array.isArray(value) || !value.every(isRecord)) {
    throw new TypeError(`${what}の並びが正しくありません。`);
  }
  return value;
}

/** 真偽。 */
export function flag(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

/** 整数（負も通す）。 */
export function int(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) {
    throw new TypeError(`${what}が整数ではありません（${String(value)}）。`);
  }
  return value;
}

/** min 以上の整数（省いたら 0 以上）。 */
export function count(value: unknown, what: string, min = 0): number {
  if (typeof value !== 'number' || !Number.isInteger(value) || value < min) {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

/** 1 以上の整数（番号など）。 */
export function positive(value: unknown, what: string): number {
  return count(value, what, 1);
}

/** 決まった文字のどれか。 */
export function oneOf<T extends string>(value: unknown, choices: readonly T[], what: string): T {
  if (typeof value !== 'string' || !(choices as readonly string[]).includes(value)) {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value as T;
}

/** 日時（ISO 8601 の文字）。 */
export function date(value: unknown, what: string): Date {
  const parsed = typeof value === 'string' ? new Date(value) : null;
  if (parsed === null || Number.isNaN(parsed.getTime())) {
    throw new TypeError(`${what}が読めません（${String(value)}）。`);
  }
  return parsed;
}

/**
 * 応答の中身（`{ "result": "…" }` と、添えた項目）を読む。result がないか、読めなければ、result は空の文字
 * （どの結果とも合わないので、呼ぶ側が「確かめられなかった」にする）。
 */
export async function readResult(response: Response): Promise<{ readonly result: string; readonly [key: string]: unknown }> {
  const body: unknown = await response.json().catch(() => null);
  const fields = isRecord(body) ? body : {};
  return { ...fields, result: typeof fields.result === 'string' ? fields.result : '' };
}
