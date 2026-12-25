import { useEffect, useRef, useState } from 'react';
import { reveal, type Obstruction, type Size, type View, type ZoomLimits } from './viewport';

interface RevealMemory {
  /** 最初に動かす前の見え方（null は「全体が収まる大きさ」）。 */
  readonly before: View | null;
  /** 動かしたあとに、自分でマップを動かしたか（そうなら戻さない）。 */
  moved: boolean;
}

/** マップの見え方と、その変え方。 */
export interface MapView {
  /** 今の見え方。大きさがまだわからなければ null。 */
  readonly current: View | null;
  /** 描き直す前でも、最後に変えた見え方を読む。 */
  readonly latest: () => View | null;
  /** ユーザーの操作で見え方を変える（動かしたあとなら、focus がなくなっても戻さない）。 */
  readonly update: (next: (view: View, size: Size, limits: ZoomLimits) => View) => void;
  /** 全体が収まる大きさに戻す。 */
  readonly reset: () => void;
}

/**
 * マップの見え方を持つ。ユーザーが動かすまでは、全体が収まる大きさ（fit）。
 * focus の点が covered に覆われていれば見えるところまで動かし、focus がなくなったら、最初に動かす前の位置に戻す（そのあいだに自分で動かしていなければ）。
 */
export function useMapView(
  fit: View | null,
  size: Size | null,
  limits: ZoomLimits | null,
  focus: { readonly x: number; readonly y: number } | null,
  covered: Obstruction,
): MapView {
  // null のあいだは「全体が収まる大きさ」。画面の大きさが変わっても、合わせて収め直す。
  const [view, setView] = useState<View | null>(null);
  const current = view ?? fit;

  // 続けて届く操作（ホイールなど）が、描き直す前の見え方を使わないように、最新の見え方を持っておく
  const live = useRef({ view: current, size, limits });
  live.current = { view: current, size, limits };
  const revealed = useRef<RevealMemory | null>(null);

  const update = (next: (view: View, size: Size, limits: ZoomLimits) => View) => {
    const { view: v, size: s, limits: l } = live.current;
    if (!v || !s || !l) {
      return;
    }
    const nextView = next(v, s, l);
    live.current = { ...live.current, view: nextView };
    if (revealed.current) {
      revealed.current.moved = true;
    }
    setView(nextView);
  };

  const focusX = focus?.x;
  const focusY = focus?.y;
  useEffect(() => {
    const { view: v, size: s } = live.current;
    if (focusX === undefined || focusY === undefined) {
      const memory = revealed.current;
      revealed.current = null;
      if (memory && !memory.moved) {
        setView(memory.before);
      }
      return;
    }
    if (!v || !s) {
      return;
    }
    const next = reveal(v, s, { x: focusX, y: focusY }, covered);
    if (!revealed.current) {
      revealed.current = { before: view, moved: false };
    }
    if (next) {
      live.current = { ...live.current, view: next };
      setView(next);
    }
    // 点が変わったときだけ動かす（覆われ方や見え方が変わっただけでは動かさない）
  }, [focusX, focusY]);

  const reset = () => {
    live.current = { ...live.current, view: fit };
    if (revealed.current) {
      revealed.current.moved = true;
    }
    setView(null);
  };

  return { current, latest: () => live.current.view, update, reset };
}
