import { describe, expect, it } from 'vitest';
import type { ServerMessage } from './api/messages';
import { latestSequence, railMessages, type LocalMessage } from './messageList';

const at = (iso: string) => new Date(iso);
const server = (sequence: number, iso: string): ServerMessage => ({ sequence, at: at(iso), title: `知らせ${sequence}`, detail: `中身${sequence}` });

describe('railMessages（メッセージの列に出すもの）', () => {
  it('サーバーのメッセージは、見たところより新しい番号だけ「まだ見ていない」にする', () => {
    const list = railMessages([server(3, '2026-11-24T10:00:00'), server(2, '2026-11-24T09:00:00')], 2, []);

    expect(list.map((m) => [m.title, m.unread])).toEqual([
      ['知らせ3', true],
      ['知らせ2', false],
    ]);
  });

  it('初めて開いたブラウザー（見たところが 0）では、すべて「まだ見ていない」', () => {
    expect(railMessages([server(2, '2026-11-24T09:00:00'), server(1, '2026-11-24T08:00:00')], 0, []).every((m) => m.unread)).toBe(true);
  });

  it('その画面だけの知らせを、時刻の順に混ぜて並べる', () => {
    const local: LocalMessage = { id: 'run-1', at: at('2026-11-24T09:30:00'), title: '運転をスタートできませんでした', detail: '', unread: true };

    const list = railMessages([server(3, '2026-11-24T10:00:00'), server(2, '2026-11-24T09:00:00')], 3, [local]);

    expect(list.map((m) => m.title)).toEqual(['知らせ3', '運転をスタートできませんでした', '知らせ2']);
    expect(list[1]?.unread).toBe(true);
  });

  it('時刻は、今日のものでも日付つきで出す', () => {
    const local: LocalMessage = { id: 'run-1', at: at('2026-11-23T17:48:00'), title: '', detail: '', unread: false };
    expect(railMessages([server(1, '2026-11-24T09:05:00')], 0, [local]).map((m) => m.time)).toEqual(['11/24 09:05', '11/23 17:48']);
  });
});

describe('latestSequence', () => {
  it('いちばん新しい番号（なければ 0）', () => {
    expect(latestSequence([server(2, '2026-11-24T09:00:00'), server(5, '2026-11-24T10:00:00')])).toBe(5);
    expect(latestSequence([])).toBe(0);
  });
});
