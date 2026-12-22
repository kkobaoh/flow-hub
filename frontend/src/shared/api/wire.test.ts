import { describe, expect, it } from 'vitest';
import { count, date, flag, int, isRecord, oneOf, optionalText, positive, records, text, texts } from './wire';

describe('届いた JSON の値の読み方', () => {
  it('正しい値は、そのまま返す', () => {
    expect(text('A', 'ID')).toBe('A');
    expect(optionalText(null, 'ID')).toBeNull();
    expect(texts(['A', 'B'], 'ID')).toEqual(['A', 'B']);
    expect(records([{ a: 1 }], '一覧')).toEqual([{ a: 1 }]);
    expect(flag(false, '印')).toBe(false);
    expect(int(-1, '差')).toBe(-1);
    expect(count(0, '個数')).toBe(0);
    expect(positive(1, '番号')).toBe(1);
    expect(oneOf('new', ['new', 'used'], '状態')).toBe('new');
    expect(date('2026-12-22T00:00:00Z', '日時').toISOString()).toBe('2026-12-22T00:00:00.000Z');
  });

  it.each([
    ['空の文字', () => text(' ', 'X')],
    ['文字でない', () => text(1, 'X')],
    ['ない（undefined）', () => optionalText(undefined, 'X')],
    ['並びに空の文字', () => texts(['A', ''], 'X')],
    ['並びにオブジェクトでないもの', () => records([null], 'X')],
    ['真偽でない', () => flag('true', 'X')],
    ['整数でない', () => int(1.5, 'X')],
    ['負の個数', () => count(-1, 'X')],
    ['0 の番号', () => positive(0, 'X')],
    ['知らない文字', () => oneOf('old', ['new', 'used'], 'X')],
    ['日時でない文字', () => date('いつか', 'X')],
    ['日時が数', () => date(0, 'X')],
  ])('%s は、項目の名前を添えた例外にする', (_, read) => {
    expect(read).toThrow(/^X/);
  });

  it('null は、オブジェクトではない', () => {
    expect(isRecord(null)).toBe(false);
    expect(isRecord({})).toBe(true);
  });
});
