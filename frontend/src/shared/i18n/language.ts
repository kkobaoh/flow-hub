import { useSyncExternalStore } from 'react';
import { assertRecord } from '../api/wire';

/** 画面の言語（docs/screens.md「言語」）。 */
export type Language = 'ja' | 'en';

/** 言語ごとの文。両方を必ず書く（片方がなければ、型の誤りになる）。 */
export type LocalizedText = Readonly<Record<Language, string>>;

let current: Language = 'ja';
const listeners = new Set<() => void>();

/** 今の画面の言語。 */
export function currentLanguage(): Language {
  return current;
}

/** 画面の言語を変える。 */
export function setLanguage(language: Language): void {
  document.documentElement.lang = language;
  if (language === current) {
    return;
  }
  current = language;
  listeners.forEach((changed) => changed());
}

/**
 * 今の言語の文を出す。使う所に、日本語と英語を並べて書く：`say({ ja: '停止中', en: 'Stopped' })`。
 * 呼んだときの言語で決まるので、描くときに呼ぶ（ファイルを読み込むときに呼ぶと、言語を変えても前の言語のまま残る。そこでは文の組のまま持つ）。
 */
export function say(text: LocalizedText): string {
  return text[current];
}

/** {@link sayEach} が返す形：言語ごとの文が、今の言語の文（文字）になる。 */
type Said<T> = T extends LocalizedText ? string : T extends object ? (T extends (...args: never[]) => unknown ? T : { readonly [K in keyof T]: Said<T[K]> }) : T;

/** sayEach が作った表（ほかの表に組み込んだときに、もう一度読んで文を決めてしまわないため）。 */
const tables = new WeakSet<object>();

const isText = (value: object): value is LocalizedText => 'ja' in value && 'en' in value;

/**
 * 言語ごとの文を並べた表（ファイルの先頭に置く定数）を、読むたびに、そのときの言語の文になる表にする。表の中の表と並びも、同じに扱う。
 * 文でないもの（数、関数など）は、そのまま。使う側は、ふつうの文字の表として読む：`const LABELS = sayEach({ stopped: { ja: '停止中', en: 'Stopped' } })`。
 * 読んだ文を別の定数に覚えると、前の言語のまま残るので、描くときに読む。
 */
export function sayEach<const T extends object>(table: T): Said<NoInfer<T>> {
  const said = Array.isArray(table) ? [] : {};
  for (const [key, { value, get }] of Object.entries<PropertyDescriptor>(Object.getOwnPropertyDescriptors(table))) {
    if (get !== undefined) {
      Object.defineProperty(said, key, { get, enumerable: true }); // 読むたびに文を作るもの
    } else if (Array.isArray(table) && key === 'length') {
      continue;
    } else if (typeof value !== 'object' || value === null || tables.has(value)) {
      Object.defineProperty(said, key, { value, enumerable: true });
    } else if (isText(value)) {
      Object.defineProperty(said, key, { get: () => say(value), enumerable: true });
    } else {
      Object.defineProperty(said, key, { value: sayEach(value), enumerable: true });
    }
  }
  tables.add(said);
  return said as Said<NoInfer<T>>;
}

/** 補足をかっこに入れて、名前などのうしろに付ける（日本語は「名前（補足）」、英語は「name (note)」）。 */
export function noted(text: string, note: string): string {
  return say({ ja: `${text}（${note}）`, en: `${text} (${note})` });
}

/** 名前と、その中身を書く（日本語は「名前：中身」、英語は「name: value」）。 */
export function labeled(label: string, value: string): string {
  return say({ ja: `${label}：${value}`, en: `${label}: ${value}` });
}

/** 1つのものについての、短い言葉を続けて書く（日本語は「・」で、英語はカンマで区切る）。 */
export function together(...words: readonly string[]): string {
  return words.join(say({ ja: '・', en: ', ' }));
}

/** 名前などを並べて書くときの区切り。 */
export function listSeparator(): string {
  return say({ ja: '、', en: ', ' });
}

function subscribe(changed: () => void) {
  listeners.add(changed);
  return () => listeners.delete(changed);
}

/** 今の画面の言語（変わったら、描き直す）。画面の一番上（App）で使い、中の部品は {@link say} だけを使う。 */
export function useLanguage(): Language {
  return useSyncExternalStore(subscribe, currentLanguage);
}

/** サーバーから届いた、言語ごとの文を読む。両方がそろっていなければ例外にする。 */
export function parseLocalizedText(value: unknown, what: string): LocalizedText {
  assertRecord(value, what);
  const { ja, en } = value;
  if (typeof ja !== 'string' || typeof en !== 'string') {
    throw new TypeError(`${what}が正しくありません。`);
  }
  return { ja, en };
}
