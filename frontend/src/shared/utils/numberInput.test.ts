import { describe, expect, it } from 'vitest';
import { isPositiveWholeNumber, isWholeNumber } from './numberInput';

describe('入力欄の整数の確かめ', () => {
  it.each([
    ['0', true, false],
    ['1', true, true],
    [' 12 ', true, true],
    ['007', true, true],
    ['', false, false],
    [' ', false, false],
    ['-1', false, false],
    ['+1', false, false],
    ['1.0', false, false],
    ['1e3', false, false],
    ['一', false, false],
  ])('「%s」は、0 以上の整数か：%s、1 以上の整数か：%s', (text, whole, positive) => {
    expect(isWholeNumber(text)).toBe(whole);
    expect(isPositiveWholeNumber(text)).toBe(positive);
  });
});
