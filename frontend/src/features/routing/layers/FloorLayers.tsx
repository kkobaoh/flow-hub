import { memo } from 'react';
import type { Hole, MapDrawing, Segment } from '../drawing';
import { FLOOR } from '../mapScale';

/**
 * 床の層。マップが変わるまで変わらないので、AGV が動いたり、マップを動かしたりしても描き直さない（memo）。
 * あいだに予約と経路を挟むので、3つに分ける：パネル → （予約）→ ライン → （経路）→ 充電ピン・穴・番号。
 */
interface FloorProps {
  readonly drawing: MapDrawing;
  /** パネルの一辺（mm）。 */
  readonly size: number;
}

/** 黒いパネル。 */
export const FloorTiles = memo(function FloorTiles({ drawing, size }: FloorProps) {
  return drawing.tiles.map((t) => (
    <rect key={t.id} data-panel={t.id} x={t.rect.x} y={t.rect.y} width={t.rect.width} height={t.rect.height} className="fill-panel stroke-panel-edge" strokeWidth={size * FLOOR.tileEdge} />
  ));
});

/** 白いラインと、待機パネルの停止ライン。 */
export const FloorLines = memo(function FloorLines({ drawing, size }: FloorProps) {
  return (
    <g className="stroke-panel-line" strokeLinecap="square">
      {drawing.lines.map((s, i) => (
        <SegmentLine key={`l${i}`} segment={s} width={size * FLOOR.line} />
      ))}
      {drawing.stopBars.map((s, i) => (
        <SegmentLine key={`s${i}`} segment={s} width={size * FLOOR.stopBar} data-stop-bar="" />
      ))}
    </g>
  );
});

/** 充電ピン、受け渡しの穴、キャリアを下ろす向き、パネルの番号。 */
export const FloorFixtures = memo(function FloorFixtures({ drawing, size }: FloorProps) {
  const arrow = size * FLOOR.loweringArrow;
  const head = arrow * 0.35;
  return (
    <>
      {drawing.pins.map((pin, i) => (
        <rect
          key={`p${i}`}
          data-pin=""
          x={pin.center.x - pin.sizeMm / 2}
          y={pin.center.y - pin.sizeMm / 2}
          width={pin.sizeMm}
          height={pin.sizeMm}
          rx={pin.sizeMm * 0.15}
          className="fill-pin stroke-panel-line"
          strokeWidth={size * FLOOR.pinEdge}
        />
      ))}
      {drawing.holes.map((h) => (
        <HoleMark key={`h${h.panel}`} hole={h} edge={size * FLOOR.holeEdge} />
      ))}
      {drawing.loweringArrows.map((a) => (
        <g
          key={`a${a.panel}`}
          data-lowering-arrow=""
          transform={`rotate(${a.heading} ${a.center.x} ${a.center.y})`}
          className="fill-none stroke-lowering"
          strokeWidth={size * FLOOR.line * 0.7}
          strokeLinecap="round"
          strokeLinejoin="round"
        >
          <path d={`M ${a.center.x} ${a.center.y} V ${a.center.y - arrow}`} />
          <path d={`M ${a.center.x - head} ${a.center.y - arrow + head} L ${a.center.x} ${a.center.y - arrow} L ${a.center.x + head} ${a.center.y - arrow + head}`} />
        </g>
      ))}
      {drawing.tiles.map((t) => (
        <text
          key={`t${t.id}`}
          x={t.rect.x + size * FLOOR.labelInset}
          y={t.rect.y + size * FLOOR.labelInset + size * FLOOR.labelFont * 0.8}
          fontSize={size * FLOOR.labelFont}
          className="fill-panel-line font-number font-semibold"
        >
          {t.id}
        </text>
      ))}
    </>
  );
});

/** 受け渡しの穴。受け渡しパネルは四角、特殊消耗品受け渡しパネルは丸。 */
function HoleMark({ hole: h, edge }: { readonly hole: Hole; readonly edge: number }) {
  const look = { 'data-hole': h.shape, className: 'fill-hole stroke-panel-line', strokeWidth: edge };
  return h.shape === 'square' ? (
    <rect {...look} x={h.center.x - h.sizeMm / 2} y={h.center.y - h.sizeMm / 2} width={h.sizeMm} height={h.sizeMm} />
  ) : (
    <circle {...look} cx={h.center.x} cy={h.center.y} r={h.sizeMm / 2} />
  );
}

/** 2点を結ぶ線（床のラインと経路）。 */
export function SegmentLine({ segment: s, width, ...rest }: { readonly segment: Segment; readonly width: number; readonly 'data-stop-bar'?: ''; readonly 'data-route'?: '' }) {
  return <line {...rest} x1={s.from.x} y1={s.from.y} x2={s.to.x} y2={s.to.y} strokeWidth={width} />;
}
