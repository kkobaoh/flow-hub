import { useCallback, useContext, useEffect, useRef, useState } from 'react';
import type { ServerMessage } from '../../features/alarm/api/messages';
import { latestSequence, railMessages, type LocalMessage } from '../../features/alarm/messageList';
import { ClockContext } from '../../shared/utils/clock';
import type { ServerLink } from '../realtime/link';

/** メッセージの列に出すもの。サーバーに残しているものと、その画面だけの知らせ（操作が届かなかった、など）を混ぜて出す。 */
export function useMessages(link: ServerLink, connected: boolean, serverMessages: readonly ServerMessage[]) {
  const clock = useContext(ClockContext);
  const [localMessages, setLocalMessages] = useState<readonly LocalMessage[]>([]);
  const count = useRef(0);
  // どこまで見たか（メッセージの番号）は、ログインした人ごとにサーバーに残す（どの端末でも同じ）。
  // 読めるまでは 0（すべて「まだ見ていない」）。サーバーは戻さないので、画面でも大きいほうを使う
  const [seenUpTo, setSeenUpTo] = useState(0);
  const advanceSeen = useCallback((upTo: number | 'failed') => {
    if (upTo !== 'failed') {
      setSeenUpTo((seen) => Math.max(seen, upTo));
    }
  }, []);
  // つながったとき（つなぎ直したときも）に読む。ほかの端末で見たところも、ここで取り込む
  useEffect(() => {
    if (!connected) {
      return;
    }
    let live = true;
    void link.loadSeenMessages().then((upTo) => live && advanceSeen(upTo));
    return () => {
      live = false;
    };
  }, [link, connected, advanceSeen]);

  return {
    messages: railMessages(serverMessages, seenUpTo, localMessages, clock()),
    markAllSeen: () => {
      const latest = Math.max(seenUpTo, latestSequence(serverMessages));
      advanceSeen(latest); // 残せなくても、その画面の中では見たことにしておく（やり直さない）
      void link.markMessagesSeen(latest).then(advanceSeen);
      setLocalMessages((ms) => ms.map((m) => ({ ...m, unread: false })));
    },
    /** その画面だけの知らせを足す。 */
    tell: (message: { readonly title: string; readonly detail: string }) => {
      count.current += 1;
      const id = `run-${count.current}`;
      setLocalMessages((ms) => [...ms, { id, at: clock(), ...message, unread: true }]);
    },
  };
}
