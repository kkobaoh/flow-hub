import { listSeparator, noted } from '../../../shared/i18n/language';
import type { EquipmentId, EquipmentOnMap } from '../../tool/equipment';
import { tileOf, type MapDrawing } from '../drawing';
import { placeChips, type Chip, type ChipKind } from '../equipmentShape';
import { dashOf, EQUIPMENT } from '../mapScale';
import { emphasisOf, pressable, type Emphasis } from './pressable';

/** 装置とステーション。受け渡しパネルの真下（床の下）にあるので、パネルに重ねて透かして描く。 */
export function EquipmentLayer({
  drawing,
  size,
  equipment,
  selected,
  highlighted,
  onSelect,
  onHighlight,
}: {
  readonly drawing: MapDrawing;
  readonly size: number;
  readonly equipment: readonly EquipmentOnMap[];
  readonly selected: EquipmentId | null;
  readonly highlighted: EquipmentId | null;
  readonly onSelect: ((id: EquipmentId) => void) | undefined;
  readonly onHighlight: ((id: EquipmentId | null) => void) | undefined;
}) {
  return equipment.map((e) => {
    const emphasis = emphasisOf(e.id, selected, highlighted);
    const chips = placeChips(e, tileOf(drawing, e.panel).rect, size);
    const tags = chips.filter((c) => c.kind !== 'name').map((c) => c.text);
    return (
      <g key={e.id} data-equipment={e.id} {...pressable(e.id, tags.length > 0 ? noted(e.id, tags.join(listSeparator())) : e.id, emphasis, onSelect, onHighlight)}>
        <Outline equipment={e} size={size} emphasis={emphasis} />
        {chips.map((c) => (
          <ChipMark key={`${c.kind}:${c.text}`} chip={c} size={size} />
        ))}
      </g>
    );
  });
}

/** 外形（濃い線の上に、明るい点線を重ねる）。 */
function Outline({ equipment: e, size, emphasis }: { readonly equipment: EquipmentOnMap; readonly size: number; readonly emphasis: Emphasis }) {
  const box = { ...e.outlineMm, rx: size * EQUIPMENT.corner };
  return (
    <>
      <rect {...box} className="fill-none stroke-graphite" strokeWidth={size * EQUIPMENT.backEdge} />
      <rect
        data-outline=""
        {...box}
        className={`fill-paper/5 ${emphasis === 'none' ? 'stroke-paper' : 'stroke-selection'}`}
        strokeWidth={size * (emphasis === 'selected' ? EQUIPMENT.selectedEdge : EQUIPMENT.edge)}
        strokeDasharray={dashOf(size, EQUIPMENT.dash)}
      />
    </>
  );
}

/** 札の見た目。装置の様子は、気をつけることとは別の色で出す。 */
const CHIP_LOOK: Readonly<Record<ChipKind, { readonly box: string; readonly text: string; readonly mark: Readonly<Record<string, string>> }>> = {
  name: { box: 'fill-paper', text: 'fill-graphite font-number font-bold', mark: {} },
  condition: { box: 'fill-graphite stroke-paper', text: 'fill-white font-sans font-bold', mark: { 'data-condition-tag': '' } },
  attention: { box: 'fill-attention', text: 'fill-white font-sans font-bold', mark: { 'data-tag': '' } },
};

function ChipMark({ chip: c, size }: { readonly chip: Chip; readonly size: number }) {
  const look = CHIP_LOOK[c.kind];
  return (
    <g {...look.mark}>
      <rect
        x={c.x}
        y={c.y}
        width={c.width}
        height={c.height}
        rx={size * EQUIPMENT.chipCorner}
        className={look.box}
        strokeWidth={c.kind === 'condition' ? size * EQUIPMENT.conditionEdge : undefined}
      />
      <text x={c.x + size * EQUIPMENT.chipPad} y={c.y + c.height / 2} dominantBaseline="central" fontSize={c.fontMm} className={look.text}>
        {c.text}
      </text>
    </g>
  );
}
