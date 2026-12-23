/** 時差を決めた書式。時差を渡さなければ、見ている端末の時差。 */
function formatsIn(timeZone: string | undefined) {
  const clock = { hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone } as const;
  return {
    /** 時刻（0時は 00、24時にはしない）。 */
    clock: new Intl.DateTimeFormat('ja-JP', clock),
    /** 月日と時刻（月日は 0 を埋めない）。 */
    short: new Intl.DateTimeFormat('ja-JP', { ...clock, month: 'numeric', day: 'numeric' }),
    /** 年月日と時刻（すべて 0 を埋める）。 */
    full: new Intl.DateTimeFormat('ja-JP', { ...clock, year: 'numeric', month: '2-digit', day: '2-digit', second: '2-digit' }),
  };
}

let formats = formatsIn(undefined);

/**
 * 画面に出す時刻の時差を、サーバーの地域にそろえる（どの端末で見ても、現場の時刻で同じに出す。docs/screens.md「時刻の出し方」）。
 * サーバーの地域がわからないか、このブラウザーが知らない地域なら、見ている端末の時差で出す。
 * @param timeZone IANA の名前（例：Asia/Tokyo）。わからなければ null。
 */
export function showTimesIn(timeZone: string | null): void {
  try {
    formats = formatsIn(timeZone ?? undefined);
  } catch (error) {
    if (!(error instanceof RangeError)) throw error;
    console.warn(`サーバーの地域（${timeZone}）を知らないので、この端末の時差で時刻を出します。`);
    formats = formatsIn(undefined);
  }
}

type Part = 'year' | 'month' | 'day' | 'hour' | 'minute' | 'second';

/** 書式の部品を取り出す（区切りの文字は、ロケールのデータに頼らず、こちらで決める）。 */
function partsOf(format: Intl.DateTimeFormat, time: Date): Record<Part, string> {
  const parts = { year: '', month: '', day: '', hour: '', minute: '', second: '' };
  for (const part of format.formatToParts(time)) {
    if (part.type in parts) parts[part.type as keyof typeof parts] = part.value;
  }
  return parts;
}

/** 時刻を「10:02」の形にする。 */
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

/** 同じ日か（画面に出す時差で）。 */
export function isSameDay(a: Date, b: Date): boolean {
  const day = (time: Date) => {
    const p = partsOf(formats.full, time);
    return `${p.year}/${p.month}/${p.day}`;
  };
  return day(a) === day(b);
}

/** 日付（「2026-12-22」）の 0 時（画面に出す時差で）。days を足すと、その日数だけあと。 */
export function startOfDay(day: string, days = 0): Date {
  const [year = 0, month = 1, date = 1] = day.split('-').map(Number);
  const wanted = Date.UTC(year, month - 1, date + days);
  /** その瞬間の、画面に出す時差（ミリ秒）。 */
  const offsetAt = (time: number) => {
    const p = partsOf(formats.full, new Date(time));
    return Date.UTC(Number(p.year), Number(p.month) - 1, Number(p.day), Number(p.hour), Number(p.minute), Number(p.second)) - time;
  };
  const guess = wanted - offsetAt(wanted);
  return new Date(wanted - offsetAt(guess)); // 夏時間の切り替わりの日は、見込んだ時刻の時差で求め直す
}
