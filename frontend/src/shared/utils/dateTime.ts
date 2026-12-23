/** 画面の時刻は、サーバーの地域の時刻で出す（docs/screens.md「時刻」）。どの端末で見ても、同じ時刻になる。 */
interface Formats {
  readonly clock: Intl.DateTimeFormat;
  readonly short: Intl.DateTimeFormat;
  readonly full: Intl.DateTimeFormat;
}

/** 時間帯を決めて、書式を作る（0時は 00、24時にはしない）。時間帯を渡さなければ、このブラウザーの時間帯。 */
function formatsOf(timeZone: string | undefined): Formats {
  const time = { hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone } as const;
  return {
    clock: new Intl.DateTimeFormat('ja-JP', time),
    short: new Intl.DateTimeFormat('ja-JP', { month: 'numeric', day: 'numeric', ...time }),
    full: new Intl.DateTimeFormat('ja-JP', { year: 'numeric', month: '2-digit', day: '2-digit', ...time }),
  };
}

let formats = formatsOf(undefined);

/**
 * サーバーの時間帯（Asia/Tokyo、+09:00 など）を決める。本人情報を読んだときに、画面を出す前に呼ぶ。null なら、このブラウザーの時間帯に戻す。
 * @throws RangeError ブラウザーが読めない名前のとき（前の時間帯のままにする）。
 */
export function setServerTimeZone(timeZone: string | null): void {
  formats = formatsOf(timeZone ?? undefined);
}

/** 書式の部品を取り出す（区切りの文字は、ロケールのデータに頼らず、こちらで決める）。 */
function partsOf(format: Intl.DateTimeFormat, time: Date): Record<'year' | 'month' | 'day' | 'hour' | 'minute', string> {
  const parts = { year: '', month: '', day: '', hour: '', minute: '' };
  for (const part of format.formatToParts(time)) {
    if (part.type in parts) parts[part.type as keyof typeof parts] = part.value;
  }
  return parts;
}

/** 時刻を「10:02」の形にする（「あと 3 分」のように、近い時刻だとわかる所だけで使う）。 */
export function clockOf(time: Date): string {
  const p = partsOf(formats.clock, time);
  return `${p.hour}:${p.minute}`;
}

/** 日時を「11/20 14:02」の形にする。 */
export function dateTimeOf(time: Date): string {
  const p = partsOf(formats.short, time);
  return `${p.month}/${p.day} ${p.hour}:${p.minute}`;
}

/** 日時を「2026/11/18 09:05」の形にする。 */
export function fullDateTimeOf(time: Date): string {
  const p = partsOf(formats.full, time);
  return `${p.year}/${p.month}/${p.day} ${p.hour}:${p.minute}`;
}
