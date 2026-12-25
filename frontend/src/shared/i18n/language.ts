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
