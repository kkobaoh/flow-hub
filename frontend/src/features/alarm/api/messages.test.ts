import { describe, expect, it } from 'vitest';
import { parseMessages } from './messages';

describe('parseMessages', () => {
  it('サーバーから届いたメッセージの様子を、型にする（時刻は Date にする）', () => {
    const value = {
      version: 3,
      messages: [
        { sequence: 2, at: '2026-11-24T01:05:00+00:00', title: { ja: '行ける充電ポートがありません', en: 'No charging port can be reached' }, detail: { ja: 'AG0002 は、充電ポートが空いたら向かいます。', en: 'AG0002 will go when one is free.' } },
        { sequence: 1, at: '2026-11-24T01:00:00Z', title: { ja: '搬送を中断しました', en: 'Transport interrupted' }, detail: { ja: '', en: '' } },
      ],
    };

    const parsed = parseMessages(value);

    expect(parsed.version).toBe(3);
    expect(parsed.messages.map((m) => m.sequence)).toEqual([2, 1]);
    expect(parsed.messages[0]?.at.toISOString()).toBe('2026-11-24T01:05:00.000Z');
    expect(parsed.messages[1]?.title).toEqual({ ja: '搬送を中断しました', en: 'Transport interrupted' });
  });

  it.each([
    ['並びがない', { version: 1 }],
    ['番号が正しくない', { version: 0, messages: [] }],
    ['メッセージの番号が正しくない', { version: 1, messages: [{ sequence: 0, at: '2026-11-24T01:00:00Z', title: { ja: 'あ', en: 'a' }, detail: { ja: '', en: '' } }] }],
    ['時刻が読めない', { version: 1, messages: [{ sequence: 1, at: 'きのう', title: { ja: 'あ', en: 'a' }, detail: { ja: '', en: '' } }] }],
    ['見出しが空', { version: 1, messages: [{ sequence: 1, at: '2026-11-24T01:00:00Z', title: { ja: 'あ', en: '' }, detail: { ja: '', en: '' } }] }],
    ['見出しが1つの言語だけ', { version: 1, messages: [{ sequence: 1, at: '2026-11-24T01:00:00Z', title: 'あ', detail: { ja: '', en: '' } }] }],
    ['中身が文字でない', { version: 1, messages: [{ sequence: 1, at: '2026-11-24T01:00:00Z', title: { ja: 'あ', en: 'a' }, detail: null }] }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseMessages(value)).toThrow();
  });
});
