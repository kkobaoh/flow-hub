/** 時刻の書式（このブラウザーの時刻で。0時は 00、24時にはしない）。 */
const clockFormat = new Intl.DateTimeFormat('ja-JP', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });

/** 月日と時刻の書式（月日は 0 を埋めない）。 */
const shortFormat = new Intl.DateTimeFormat('ja-JP', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });

/** 年月日と時刻の書式（すべて 0 を埋める）。 */
const fullFormat = new Intl.DateTimeFormat('ja-JP', {
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});

/** 書式の部品を取り出す（区切りの文字は、ロケールのデータに頼らず、こちらで決める）。 */
function partsOf(format: Intl.DateTimeFormat, time: Date): Record<'year' | 'month' | 'day' | 'hour' | 'minute', string> {
  const parts = { year: '', month: '', day: '', hour: '', minute: '' };
  for (const part of format.formatToParts(time)) {
    if (part.type in parts) parts[part.type as keyof typeof parts] = part.value;
  }
  return parts;
}

/** 時刻を「10:02」の形にする。 */
export function clockOf(time: Date): string {
  const p = partsOf(clockFormat, time);
  return `${p.hour}:${p.minute}`;
}

/** 日時を「11/20 14:02」の形にする。 */
export function dateTimeOf(time: Date): string {
  const p = partsOf(shortFormat, time);
  return `${p.month}/${p.day} ${p.hour}:${p.minute}`;
}

/** 日時を「2026/11/18 09:05」の形にする。 */
export function fullDateTimeOf(time: Date): string {
  const p = partsOf(fullFormat, time);
  return `${p.year}/${p.month}/${p.day} ${p.hour}:${p.minute}`;
}

/** 同じ日か（このブラウザーの時刻で）。 */
export function isSameDay(a: Date, b: Date): boolean {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();
}
