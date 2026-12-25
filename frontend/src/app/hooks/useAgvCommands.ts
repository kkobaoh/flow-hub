import { useState } from 'react';
import type { AgvId } from '../../features/fleet/agv';
import { commandNotice, type AgvCommand, type AgvCommandResult } from '../../features/fleet/api/agvCommands';
import type { ServerLink } from '../realtime/link';

/** AGV への操作。AGV ごとに、送って結果を待っている操作の数と、受け付けられなかったときの知らせを持つ。 */
export function useAgvCommands(link: ServerLink) {
  const [sending, setSending] = useState<ReadonlyMap<AgvId, number>>(new Map());
  const [notices, setNotices] = useState<ReadonlyMap<AgvId, string>>(new Map());

  const count = (id: AgvId, delta: number) =>
    setSending((m) => {
      const next = new Map(m);
      const n = (next.get(id) ?? 0) + delta;
      if (n > 0) {
        next.set(id, n);
      } else {
        next.delete(id);
      }
      return next;
    });

  /** AGV へ操作を送る。結果が返るまでは、その AGV の操作を押せなくする（緊急停止のほかは）。 */
  const operate = async (id: AgvId, command: AgvCommand): Promise<AgvCommandResult> => {
    count(id, 1);
    setNotices((m) => {
      const next = new Map(m);
      next.delete(id);
      return next;
    });
    try {
      return await link.operateAgv(id, command);
    } finally {
      count(id, -1);
    }
  };

  return {
    operate,
    /** AGV へ操作を送り、受け付けられなかったら、カードの中に知らせる（やり直さない）。 */
    operateWithNotice: (id: AgvId, command: AgvCommand) => {
      void operate(id, command).then((result) => {
        const notice = commandNotice(result, command.kind);
        if (notice !== null) {
          setNotices((m) => new Map(m).set(id, notice));
        }
      });
    },
    isSending: (id: AgvId) => (sending.get(id) ?? 0) > 0,
    noticeOf: (id: AgvId) => notices.get(id) ?? null,
  };
}
