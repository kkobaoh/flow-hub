import { useState } from 'react';

/**
 * 操作を送り、断られたら理由を出す。送って結果を待つあいだは sending（押せなくするため）。前の理由は、次に送ったら消す。
 * N は理由の形（ふつうは文。出す場所も持つなら、場所と文の組）。
 */
export function useCommand<N = string>() {
  const [sending, setSending] = useState(false);
  const [notice, setNotice] = useState<N | null>(null);
  /** operation は、受け付けられたら null、断られたら理由を返す。onAccepted は、受け付けられたときだけ呼ぶ。返すのは、受け付けられたか。 */
  const send = async (operation: () => Promise<N | null>, onAccepted?: () => void): Promise<boolean> => {
    setSending(true);
    setNotice(null);
    try {
      const refused = await operation();
      setNotice(refused);
      if (refused === null) {
        onAccepted?.();
      }
      return refused === null;
    } finally {
      setSending(false);
    }
  };
  return { sending, notice, setNotice, send };
}
