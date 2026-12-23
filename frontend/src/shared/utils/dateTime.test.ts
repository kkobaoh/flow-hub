import { afterEach, describe, expect, it, vi } from 'vitest';
import { clockOf, dateTimeOf, fullDateTimeOf, isSameDay, showTimesIn, startOfDay } from './dateTime';

afterEach(() => showTimesIn(null));

describe('clockOf', () => {
  it('「09:05」の形にする（0時は 00、24時にはしない）', () => {
    expect(clockOf(new Date('2026-11-20T09:05:00'))).toBe('09:05');
    expect(clockOf(new Date('2026-11-20T00:00:00'))).toBe('00:00');
    expect(clockOf(new Date('2026-11-20T23:59:00'))).toBe('23:59');
  });
});

describe('dateTimeOf', () => {
  it('「11/20 14:02」の形にする', () => {
    expect(dateTimeOf(new Date('2026-11-20T14:02:00'))).toBe('11/20 14:02');
    expect(dateTimeOf(new Date('2026-01-05T00:07:00'))).toBe('1/5 00:07');
  });
});

describe('fullDateTimeOf', () => {
  it('「2026/11/18 09:05」の形にする', () => {
    expect(fullDateTimeOf(new Date('2026-11-18T09:05:00'))).toBe('2026/11/18 09:05');
    expect(fullDateTimeOf(new Date('2027-01-02T00:00:00'))).toBe('2027/01/02 00:00');
  });
});

describe('showTimesIn', () => {
  const time = new Date('2026-12-31T15:30:00Z');

  it('どの端末でも、サーバーの地域の時刻で出す', () => {
    showTimesIn('Asia/Tokyo');
    expect([clockOf(time), dateTimeOf(time), fullDateTimeOf(time)]).toEqual(['00:30', '1/1 00:30', '2027/01/01 00:30']);
    showTimesIn('America/New_York');
    expect([clockOf(time), dateTimeOf(time), fullDateTimeOf(time)]).toEqual(['10:30', '12/31 10:30', '2026/12/31 10:30']);
  });

  it('同じ日かも、サーバーの地域の日付で決める', () => {
    const before = new Date('2026-12-31T14:30:00Z');
    showTimesIn('Asia/Tokyo');
    expect(isSameDay(before, time)).toBe(false);
    showTimesIn('UTC');
    expect(isSameDay(before, time)).toBe(true);
  });

  it('知らない地域なら、端末の時差で出し、記録に残す', () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    const inBrowser = fullDateTimeOf(time);
    showTimesIn('Factory/Unknown');
    expect(fullDateTimeOf(time)).toBe(inBrowser);
    expect(warn).toHaveBeenCalledOnce();
    warn.mockRestore();
  });
});

describe('startOfDay', () => {
  it('サーバーの地域の 0 時にする（日をまたいで足せる）', () => {
    showTimesIn('Asia/Tokyo');
    expect(startOfDay('2026-12-31')).toEqual(new Date('2026-12-30T15:00:00Z'));
    expect(startOfDay('2026-12-31', 1)).toEqual(new Date('2026-12-31T15:00:00Z'));
  });

  it('夏時間の切り替わりの日も、その日の 0 時にする', () => {
    showTimesIn('America/New_York');
    expect(startOfDay('2026-03-08')).toEqual(new Date('2026-03-08T05:00:00Z'));
    expect(startOfDay('2026-03-09')).toEqual(new Date('2026-03-09T04:00:00Z'));
    expect(startOfDay('2026-11-02')).toEqual(new Date('2026-11-02T05:00:00Z'));
  });
});
