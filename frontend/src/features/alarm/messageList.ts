import { clockOf, dateTimeOf, isSameDay } from '../../shared/utils/dateTime';
import { say } from '../../shared/i18n/language';
import type { ServerMessage } from './api/messages';
import type { Message } from './MessageRail';

/** その画面だけの知らせ（操作がサーバーに届かなかった、など）。サーバーには残せないので、読み込み直すと消える。 */
export interface LocalMessage {
  readonly id: string;
  readonly at: Date;
  readonly title: string;
  readonly detail: string;
  readonly unread: boolean;
}

/** メッセージの時刻：今日なら「09:05」、ほかの日なら「11/23 17:48」。 */
export function formatMessageTime(at: Date, now: Date): string {
  return isSameDay(at, now) ? clockOf(at) : dateTimeOf(at);
}

/** いちばん新しいメッセージの番号（なければ 0）。「すべて見たことにする」で、ここまで見たことにする。 */
export function latestSequence(messages: readonly ServerMessage[]): number {
  return messages.reduce((max, m) => Math.max(max, m.sequence), 0);
}

/**
 * メッセージの列に出すもの（新しい順）。サーバーのメッセージは、今の画面の言語の文で出す。サーバーのメッセージは、見たところ（seenUpTo）より新しい番号だけ「まだ見ていない」にする。
 * その画面だけの知らせは、時刻の順に混ぜて並べる（docs/screens.md「メッセージの列」）。
 */
export function railMessages(server: readonly ServerMessage[], seenUpTo: number, local: readonly LocalMessage[], now: Date): Message[] {
  const rows = [
    ...server.map((m) => ({ at: m.at, order: m.sequence, message: { id: `server-${m.sequence}`, time: formatMessageTime(m.at, now), title: say(m.title), detail: say(m.detail), unread: m.sequence > seenUpTo } })),
    ...local.map((m) => ({ at: m.at, order: 0, message: { id: `local-${m.id}`, time: formatMessageTime(m.at, now), title: m.title, detail: m.detail, unread: m.unread } })),
  ];
  return rows.sort((a, b) => b.at.getTime() - a.at.getTime() || b.order - a.order).map((r) => r.message);
}
