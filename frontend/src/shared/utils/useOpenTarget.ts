import { useEffect, useState } from 'react';

/** 開いている画面の相手。key は開いたときに覚えたもの（ID など）、target は今の様子から引き直した相手。 */
export interface OpenTarget<K, T> {
  readonly key: K;
  readonly target: T;
}

/**
 * 確かめる画面・入力の画面の相手を、ID など（key）だけで覚え、描くたびに今の様子から引き直す（開いた時点の写しで送らない）。
 * 相手がなくなったら（find が undefined）、閉じて onGone を1回呼ぶ（送らなかったことを知らせる）。
 * 返すのは、開いている相手（閉じていれば null）と、開く・閉じる（null）関数。
 */
export function useOpenTarget<K, T>(find: (key: K) => T | undefined, onGone: (key: K) => void): readonly [OpenTarget<K, T> | null, (key: K | null) => void] {
  const [open, setOpen] = useState<{ readonly key: K } | null>(null);
  const target = open === null ? undefined : find(open.key);
  // 知らせは親の部品が持つこともあるので、描いたあとに閉じて知らせる（ほかの部品を描いている途中で変えない）
  useEffect(() => {
    if (open !== null && target === undefined) {
      setOpen(null);
      onGone(open.key);
    }
  });
  const set = (key: K | null) => setOpen(key === null ? null : { key });
  return [open === null || target === undefined ? null : { key: open.key, target }, set];
}
