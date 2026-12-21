import { describe, expect, it } from 'vitest';
import { clockOf, dateTimeOf, fullDateTimeOf } from './dateTime';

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
