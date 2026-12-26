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

/** 画面の中の1つの欄の、操作の送り方と知らせ。 */
export interface AreaCommand {
  /** 送って結果を待っている（ほかの欄で送っているときも true）。 */
  readonly sending: boolean;
  /** この欄に出す知らせ。 */
  readonly notice: string | null;
  readonly setNotice: (text: string) => void;
  /** 送って、断られたら、この欄に理由を出す。 */
  readonly send: (operation: () => Promise<string | null>) => void;
}

/**
 * 欄が複数ある画面で、操作を1つずつ送る。どこかの欄で送っているあいだは、どの欄でも押せなくする。
 * 知らせは、操作した欄にだけ出し、どの欄でも次に送ったら消す。
 */
export function useAreaCommands<A extends string>(): (area: A) => AreaCommand {
  const { sending, notice, setNotice, send } = useCommand<{ readonly area: A; readonly text: string }>();
  return (area) => ({
    sending,
    notice: notice?.area === area ? notice.text : null,
    setNotice: (text) => setNotice({ area, text }),
    send: (operation) =>
      void send(async () => {
        const text = await operation();
        return text === null ? null : { area, text };
      }),
  });
}
