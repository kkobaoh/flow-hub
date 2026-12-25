import { useEffect, useRef, type MouseEvent as ReactMouseEvent, type PointerEvent as ReactPointerEvent, type RefObject } from 'react';
import type { MapView } from './useMapView';
import { panBy, pinchView, zoomAt, type PinchPoint, type ScreenPoint, type View } from './viewport';

/** ここまでの動きは、ドラッグではなく押したことにする（px）。 */
const DRAG_THRESHOLD_PX = 4;
const WHEEL_ZOOM = 1.1;

interface Gesture {
  readonly pointers: Map<number, ScreenPoint>;
  /** ドラッグかつまむ操作をしたか（したら、指を離したところを押したことにしない）。 */
  dragged: boolean;
  drag: { readonly start: ScreenPoint; readonly view: View } | null;
  pinch: { readonly from: PinchPoint; readonly view: View } | null;
}

/** ドラッグ、つまむ操作、ホイールで、マップの見え方を変える。返すのは、マップを描く面（surfaceRef の要素）に付ける受け手。 */
export function useMapGestures(surfaceRef: RefObject<HTMLDivElement | null>, { latest, update }: MapView) {
  const gesture = useRef<Gesture>({ pointers: new Map(), dragged: false, drag: null, pinch: null });

  useEffect(() => {
    const el = surfaceRef.current;
    if (!el) {
      return undefined;
    }
    // ホイールでページがスクロールしないように、受け身でない受け取り方にする
    const onWheel = (e: WheelEvent) => {
      e.preventDefault();
      const at = relative(el, e.clientX, e.clientY);
      update((v, s, l) => zoomAt(v, s, at, e.deltaY < 0 ? WHEEL_ZOOM : 1 / WHEEL_ZOOM, l));
    };
    el.addEventListener('wheel', onWheel, { passive: false });
    return () => el.removeEventListener('wheel', onWheel);
  });

  const onPointerDown = (e: ReactPointerEvent<HTMLDivElement>) => {
    const g = gesture.current;
    const at = relative(e.currentTarget, e.clientX, e.clientY);
    g.pointers.set(e.pointerId, at);
    const v = latest();
    if (!v) {
      return;
    }
    if (g.pointers.size === 1) {
      g.dragged = false;
      g.drag = { start: at, view: v };
      g.pinch = null;
    } else if (g.pointers.size === 2) {
      g.dragged = true;
      g.drag = null;
      g.pinch = { from: pinchPoint(g.pointers), view: v };
    }
  };

  const onPointerMove = (e: ReactPointerEvent<HTMLDivElement>) => {
    const g = gesture.current;
    if (!g.pointers.has(e.pointerId)) {
      return;
    }
    const at = relative(e.currentTarget, e.clientX, e.clientY);
    g.pointers.set(e.pointerId, at);
    const { pinch, drag } = g;
    if (pinch && g.pointers.size >= 2) {
      update((_, s, l) => pinchView(pinch.view, s, pinch.from, pinchPoint(g.pointers), l));
      return;
    }
    if (drag) {
      const delta = { x: at.x - drag.start.x, y: at.y - drag.start.y };
      if (!g.dragged && Math.hypot(delta.x, delta.y) > DRAG_THRESHOLD_PX) {
        g.dragged = true;
      }
      if (g.dragged) {
        update(() => panBy(drag.view, delta));
      }
    }
  };

  const onPointerEnd = (e: ReactPointerEvent<HTMLDivElement>) => {
    const g = gesture.current;
    if (!g.pointers.delete(e.pointerId)) {
      return;
    }
    if (g.pointers.size < 2) {
      g.pinch = null;
    }
    const rest = [...g.pointers.values()][0];
    const v = latest();
    g.drag = rest && v ? { start: rest, view: v } : null;
  };

  // ドラッグやつまむ操作のあとは、指を離したところ（AGV など）を押したことにしない
  const onClickCapture = (e: ReactMouseEvent<HTMLDivElement>) => {
    if (gesture.current.dragged) {
      e.stopPropagation();
      e.preventDefault();
    }
  };

  return { onPointerDown, onPointerMove, onPointerUp: onPointerEnd, onPointerCancel: onPointerEnd, onPointerLeave: onPointerEnd, onClickCapture };
}

function relative(el: Element, clientX: number, clientY: number): ScreenPoint {
  const rect = el.getBoundingClientRect();
  return { x: clientX - rect.left, y: clientY - rect.top };
}

function pinchPoint(pointers: ReadonlyMap<number, ScreenPoint>): PinchPoint {
  const [a, b] = [...pointers.values()];
  if (!a || !b) {
    throw new Error('つまむ操作には、2本の指が要ります。');
  }
  return { mid: { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 }, distance: Math.hypot(a.x - b.x, a.y - b.y) };
}
