import { say } from '../../shared/i18n/language';
import type { AgvId, AgvOnMap, UnplacedAgv } from '../fleet/agv';
import type { EquipmentId, EquipmentOnMap } from '../tool/equipment';
import { AgvLayer, UnplacedAgvLayer } from './layers/AgvLayers';
import { EquipmentLayer } from './layers/EquipmentLayer';
import { FloorFixtures, FloorLines, FloorTiles } from './layers/FloorLayers';
import { ReservedLayer, RouteLayer } from './layers/TrafficLayers';
import { useMapGeometry, type MapGeometry } from './mapGeometry';
import type { MapLayout, PanelId } from './model';
import type { ViewBox } from './viewport';

export interface MapCanvasProps {
  readonly layout: MapLayout;
  readonly agvs?: readonly AgvOnMap[];
  /** 位置がわからない AGV（マップにないパネルにいるものも含む）。マップの下の外に、横一列に描く。 */
  readonly unplacedAgvs?: readonly UnplacedAgv[];
  /** 予約しているパネル。 */
  readonly reservedPanels?: readonly PanelId[];
  /** 走る予定の経路（通るパネルの順）。AGV ごとに1つ。 */
  readonly routes?: readonly (readonly PanelId[])[];
  /** 選んでいる AGV（カードを開いている AGV）。 */
  readonly selectedAgv?: AgvId | null;
  /** 一覧などでマウスを乗せている AGV。 */
  readonly highlightedAgv?: AgvId | null;
  readonly onSelectAgv?: (id: AgvId) => void;
  /** マウスを乗せた AGV を知らせる（外したら null）。 */
  readonly onHighlightAgv?: (id: AgvId | null) => void;
  /** 見えている範囲（mm）。なければ、マップの全体。 */
  readonly viewBox?: ViewBox | undefined;
  /** 装置とステーション（受け渡しパネルの真下にあるので、パネルに重ねて透かして描く）。 */
  readonly equipment?: readonly EquipmentOnMap[];
  readonly selectedEquipment?: EquipmentId | null;
  readonly highlightedEquipment?: EquipmentId | null;
  readonly onSelectEquipment?: (id: EquipmentId) => void;
  readonly onHighlightEquipment?: (id: EquipmentId | null) => void;
}

/** 装置を渡さないときの並び（描くたびに新しい並びを作らない。作ると、描く範囲を求め直す）。 */
export const NO_EQUIPMENT: readonly EquipmentOnMap[] = [];

/** マップを描く。形（床の形と描く範囲）も、ここで求める。形をもう求めてあるなら、MapLayers を使う。 */
export function MapCanvas(props: MapCanvasProps) {
  const geometry = useMapGeometry(props.layout, props.equipment ?? NO_EQUIPMENT, props.unplacedAgvs?.length ?? 0);
  return <MapLayers {...props} geometry={geometry} />;
}

/**
 * マップを、実物と同じ見た目（黒いパネルに白いライン）と縮尺で、層を下から順に重ねて描く。
 * 位置の計算は drawing・equipmentShape・unplaced が、1つの層の描き方は layers/ の部品が受け持つ。
 */
export function MapLayers({
  geometry: { drawing, unplaced },
  layout,
  viewBox = unplaced.bounds,
  agvs = [],
  unplacedAgvs = [],
  reservedPanels = [],
  routes = [],
  selectedAgv = null,
  highlightedAgv = null,
  onSelectAgv,
  onHighlightAgv,
  equipment = NO_EQUIPMENT,
  selectedEquipment = null,
  highlightedEquipment = null,
  onSelectEquipment,
  onHighlightEquipment,
}: MapCanvasProps & { readonly geometry: MapGeometry }) {
  const size = layout.panelSizeMm;
  const agvSelection = { selected: selectedAgv, highlighted: highlightedAgv, onSelect: onSelectAgv, onHighlight: onHighlightAgv };
  return (
    <svg role="img" aria-label={say({ ja: 'マップ', en: 'Map' })} viewBox={`${viewBox.x} ${viewBox.y} ${viewBox.width} ${viewBox.height}`} className="block h-full w-full">
      <FloorTiles drawing={drawing} size={size} />
      <ReservedLayer drawing={drawing} size={size} panels={reservedPanels} />
      <FloorLines drawing={drawing} size={size} />
      <RouteLayer layout={layout} routes={routes} />
      <FloorFixtures drawing={drawing} size={size} />
      <EquipmentLayer
        drawing={drawing}
        size={size}
        equipment={equipment}
        selected={selectedEquipment}
        highlighted={highlightedEquipment}
        onSelect={onSelectEquipment}
        onHighlight={onHighlightEquipment}
      />
      <AgvLayer layout={layout} agvs={agvs} {...agvSelection} />
      <UnplacedAgvLayer row={unplaced} size={size} agvs={unplacedAgvs} {...agvSelection} />
    </svg>
  );
}
