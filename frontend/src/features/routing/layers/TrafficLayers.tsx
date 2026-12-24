import { routeSegments, tileOf, type MapDrawing } from '../drawing';
import { FLOOR } from '../mapScale';
import type { MapLayout, PanelId } from '../model';
import { SegmentLine } from './FloorLayers';

/** 予約しているパネルの枠（パネルの内側に描く）。 */
export function ReservedLayer({ drawing, size, panels }: { readonly drawing: MapDrawing; readonly size: number; readonly panels: readonly PanelId[] }) {
  const edge = size * FLOOR.reservedEdge;
  return panels.map((id) => {
    const { rect } = tileOf(drawing, id);
    return (
      <rect key={id} data-reserved="" x={rect.x + edge / 2} y={rect.y + edge / 2} width={rect.width - edge} height={rect.height - edge} className="fill-none stroke-route" strokeWidth={edge} />
    );
  });
}

/** 走る予定の経路。 */
export function RouteLayer({ layout, routes }: { readonly layout: MapLayout; readonly routes: readonly (readonly PanelId[])[] }) {
  return (
    <g className="stroke-route" strokeLinecap="round">
      {routes
        .flatMap((r) => routeSegments(layout, r))
        .map((s, i) => (
          <SegmentLine key={i} segment={s} width={layout.panelSizeMm * FLOOR.line} data-route="" />
        ))}
    </g>
  );
}
