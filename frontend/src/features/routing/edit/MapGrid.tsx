import { equipmentId } from '../../tool/equipment';
import { crossPoint } from '../drawing';
import { MapCanvas } from '../MapCanvas';
import { editBounds, type MapDraft } from '../mapEdit';
import type { Connection, PanelId } from '../model';

/** 格子1つの、画面の上の大きさ（px）。 */
const CELL_PX = 72;

/** 編集中のマップ。絵の上に、押せる格子・つながり・パネルを重ねる（押したときにすることは、呼ぶ側が決める）。 */
export function MapGrid({
  draft,
  equipment,
  marked,
  erasing,
  onCell,
  onPanel,
  onConnection,
}: {
  readonly draft: MapDraft;
  /** 装置とステーションと、その受け渡しパネル（外形を描く）。 */
  readonly equipment: readonly { readonly id: string; readonly panel: string }[];
  /** 枠を付けて目立たせるパネル（選んでいるもの、つなぐ1枚目）。 */
  readonly marked: readonly (PanelId | null)[];
  /** 「消す」を選んでいる（つながりも押せるようにする）。 */
  readonly erasing: boolean;
  readonly onCell: (column: number, row: number) => void;
  readonly onPanel: (id: PanelId) => void;
  readonly onConnection: (connection: Connection) => void;
}) {
  const layout = draft.layout;
  const size = layout.panelSizeMm;
  const b = editBounds(layout.panels);
  const cols = b.maxColumn - b.minColumn + 1;
  const rows = b.maxRow - b.minRow + 1;
  const viewBox = { x: b.minColumn * size, y: b.minRow * size, width: cols * size, height: rows * size };
  const equipmentOnMap = equipment
    .filter((e) => draft.outlines[e.panel] !== undefined && layout.panels.some((p) => p.id === e.panel))
    .map((e) => ({ id: equipmentId(e.id), kind: 'device' as const, panel: e.panel as PanelId, outlineMm: draft.outlines[e.panel]!, attentions: [] }));

  return (
    <div className="overflow-auto rounded-lg bg-floor">
      <div className="relative" style={{ width: cols * CELL_PX, height: rows * CELL_PX }}>
        <MapCanvas layout={layout} viewBox={viewBox} equipment={equipmentOnMap} />
        <svg viewBox={`${viewBox.x} ${viewBox.y} ${viewBox.width} ${viewBox.height}`} className="absolute inset-0 block h-full w-full">
          {Array.from({ length: rows }, (_, r) =>
            Array.from({ length: cols }, (_, c) => {
              const column = b.minColumn + c;
              const row = b.minRow + r;
              if (layout.panels.some((p) => p.column === column && p.row === row)) {
                return null;
              }
              return (
                <rect
                  key={`${column},${row}`}
                  data-cell={`${column},${row}`}
                  x={column * size + size * 0.04}
                  y={row * size + size * 0.04}
                  width={size * 0.92}
                  height={size * 0.92}
                  onClick={() => onCell(column, row)}
                  className="fill-white/15 stroke-control-border hover:fill-white/40"
                  strokeDasharray={`${size * 0.06} ${size * 0.04}`}
                  strokeWidth={size * 0.015}
                />
              );
            }),
          )}
          {layout.connections.map((c) => {
            const from = layout.panels.find((p) => p.id === c.from);
            const to = layout.panels.find((p) => p.id === c.to);
            if (from === undefined || to === undefined) {
              return null;
            }
            const a = crossPoint(from, size);
            const z = crossPoint(to, size);
            return (
              <line
                key={`${c.from}-${c.to}`}
                data-connection={`${c.from}-${c.to}`}
                x1={a.x}
                y1={a.y}
                x2={z.x}
                y2={z.y}
                strokeWidth={size * 0.12}
                onClick={() => onConnection(c)}
                className={`stroke-transparent ${erasing ? 'cursor-pointer hover:stroke-attention/60' : 'pointer-events-none'}`}
              />
            );
          })}
          {layout.panels.map((p) => (
            <rect
              key={p.id}
              data-edit-panel={p.id}
              x={p.column * size}
              y={p.row * size}
              width={size}
              height={size}
              onClick={() => onPanel(p.id)}
              className={`cursor-pointer fill-transparent ${marked.includes(p.id) ? 'stroke-selection' : 'stroke-transparent hover:stroke-selection/60'}`}
              strokeWidth={size * 0.06}
            />
          ))}
        </svg>
      </div>
    </div>
  );
}
