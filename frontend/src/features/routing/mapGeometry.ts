import { useMemo } from 'react';
import { contentBounds, type EquipmentOnMap } from '../tool/equipment';
import { drawMap, type MapDrawing } from './drawing';
import type { MapLayout } from './model';
import { unplacedRow, type UnplacedRow } from './unplaced';

/** マップを描くための形と、描くもの全部を囲む範囲（unplaced.bounds）。 */
export interface MapGeometry {
  readonly drawing: MapDrawing;
  /** 位置がわからない AGV の列。 */
  readonly unplaced: UnplacedRow;
}

/** マップの形を求める。床の形は、マップが変わるまで同じものを使い回す（床を描き直さないため）。 */
export function useMapGeometry(layout: MapLayout, equipment: readonly EquipmentOnMap[], unplacedCount: number): MapGeometry {
  const drawing = useMemo(() => drawMap(layout), [layout]);
  const unplaced = useMemo(() => unplacedRow(contentBounds(drawing, equipment), layout.panelSizeMm, unplacedCount), [drawing, equipment, layout.panelSizeMm, unplacedCount]);
  return useMemo(() => ({ drawing, unplaced }), [drawing, unplaced]);
}
