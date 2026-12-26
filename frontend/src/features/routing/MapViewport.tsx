import { say } from '../../shared/i18n/language';
import { useRef, type ReactNode } from 'react';
import { MapLayers, NO_EQUIPMENT, type MapCanvasProps } from './MapCanvas';
import { useMapGeometry } from './mapGeometry';
import { useMeasuredSize } from '../../shared/utils/useMeasuredSize';
import { useMapGestures } from './useMapGestures';
import { useMapView } from './useMapView';
import { fitView, viewBoxOf, zoomAt, zoomLimits, type Obstruction, type Size } from './viewport';

const NOT_COVERED: Obstruction = { left: 0, bottom: 0 };

const BUTTON_ZOOM = 1.25;

export interface MapViewportProps extends Omit<MapCanvasProps, 'viewBox'> {
  /** 画面の大きさ（px）。なければ、置かれた場所の大きさを測る。 */
  readonly size?: Size;
  /**
   * 隠したくないマップの点（mm）。カードを開いた AGV など。覆われていれば、見えるところまで動かす。
   * null に戻ったら、最初に動かす前の位置に戻す（そのあいだに、自分でマップを動かしていなければ）。
   */
  readonly focus?: { readonly x: number; readonly y: number } | null;
  /** 画面のうち、カードなどに覆われているところ。 */
  readonly covered?: Obstruction;
  /** 右端のボタンの列の一番上に足すボタン（一覧のボタンなど）。 */
  readonly controls?: ReactNode;
}

/**
 * マップを、ドラッグで動かし、ホイール・つまむ操作・ボタンで拡大・縮小して見せる。
 * 見え方の計算は viewport.ts、見え方の状態は useMapView、指とホイールの操作は useMapGestures が受け持つ。
 */
export function MapViewport({ size: fixedSize, focus = null, covered = NOT_COVERED, controls, ...canvas }: MapViewportProps) {
  const surfaceRef = useRef<HTMLDivElement>(null);
  const size = useMeasuredSize(surfaceRef, fixedSize);
  const geometry = useMapGeometry(canvas.layout, canvas.equipment ?? NO_EQUIPMENT, canvas.unplacedAgvs?.length ?? 0);
  const fit = size ? fitView(geometry.unplaced.bounds, size) : null;
  const limits = fit ? zoomLimits(fit.scale, canvas.layout.panelSizeMm) : null;
  const view = useMapView(fit, size, limits, focus, covered);
  const gestures = useMapGestures(surfaceRef, view);

  const zoomFromCenter = (factor: number) =>
    view.update((v, s, l) => zoomAt(v, s, { x: s.width / 2, y: s.height / 2 }, factor, l));

  return (
    <div className="relative h-full w-full overflow-hidden">
      <div
        ref={surfaceRef}
        data-map-surface=""
        className="h-full w-full cursor-grab touch-none select-none active:cursor-grabbing"
        {...gestures}
      >
        {view.current && size && <MapLayers {...canvas} geometry={geometry} viewBox={viewBoxOf(view.current, size)} />}
      </div>
      <div data-map-controls="" className="absolute top-1/2 right-3 flex -translate-y-1/2 flex-col items-center gap-2">
        {controls}
        {controls && <div aria-hidden="true" className="h-px w-7 bg-control-border" />}
        <ZoomButton label={say({ ja: '拡大する', en: 'Zoom in' })} onClick={() => zoomFromCenter(BUTTON_ZOOM)}>
          <path d="M12 5v14" />
          <path d="M5 12h14" />
        </ZoomButton>
        <ZoomButton label={say({ ja: '縮小する', en: 'Zoom out' })} onClick={() => zoomFromCenter(1 / BUTTON_ZOOM)}>
          <path d="M5 12h14" />
        </ZoomButton>
        <ZoomButton label={say({ ja: '表示の位置を戻す', en: 'Reset view' })} onClick={view.reset}>
          <circle cx="12" cy="12" r="7" />
          <circle cx="12" cy="12" r="2" />
          <path d="M12 2v3" />
          <path d="M12 19v3" />
          <path d="M2 12h3" />
          <path d="M19 12h3" />
        </ZoomButton>
      </div>
    </div>
  );
}

function ZoomButton({ label, onClick, children }: { label: string; onClick: () => void; children: ReactNode }) {
  return (
    <button
      type="button"
      aria-label={label}
      title={label}
      onClick={onClick}
      className="flex size-11 items-center justify-center rounded-lg border border-control-border bg-white text-graphite focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus"
    >
      <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden="true">
        {children}
      </svg>
    </button>
  );
}
