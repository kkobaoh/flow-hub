import { say, noted, together } from '../../../shared/i18n/language';
import type { ReactNode, SVGProps } from 'react';
import { indicatorLight, lightLabel, type AgvId, type AgvOnMap, type IndicatorLight, type LightColor, type UnplacedAgv } from '../../fleet/agv';
import { textWidthMm } from '../../tool/equipment';
import { crossPoint, panelOf, type Point } from '../drawing';
import { AGV, dashOf } from '../mapScale';
import type { MapLayout } from '../model';
import { agvLabelFontRatio, type UnplacedRow } from '../unplaced';
import { emphasisOf, pressable, type Emphasis } from './pressable';

const LIGHT_FILL: Record<LightColor, string> = {
  moving: 'fill-light-moving',
  waiting: 'fill-light-waiting',
  charging: 'fill-light-charging',
  chargeFailed: 'fill-light-charge-failed',
};

interface AgvSelection {
  readonly selected: AgvId | null;
  readonly highlighted: AgvId | null;
  readonly onSelect: ((id: AgvId) => void) | undefined;
  readonly onHighlight: ((id: AgvId | null) => void) | undefined;
}

/** マップの上にいる AGV（十字の上に、向きを付けて描く）。 */
export function AgvLayer({ layout, agvs, selected, highlighted, onSelect, onHighlight }: AgvSelection & { readonly layout: MapLayout; readonly agvs: readonly AgvOnMap[] }) {
  const size = layout.panelSizeMm;
  return agvs.map((agv) => {
    const panel = panelOf(layout, agv.panel);
    const light = indicatorLight(agv.status, panel.hasChargingPin);
    const emphasis = emphasisOf(agv.id, selected, highlighted);
    const bound = agv.prepositionFor === undefined ? null : say({ ja: `${agv.prepositionFor} へ先回り`, en: `Pre-positioning to ${agv.prepositionFor}` });
    const name = noted(agv.id, bound === null ? lightLabel(light.color) : together(lightLabel(light.color), bound));
    return (
      <AgvMarker key={agv.id} data-agv={agv.id} label={agv.label} center={crossPoint(panel, size)} heading={agv.heading} light={light} emphasis={emphasis} size={size} {...pressable(agv.id, name, emphasis, onSelect, onHighlight)}>
        {bound !== null && <PrepositionTag text={bound} heading={agv.heading} size={size} />}
      </AgvMarker>
    );
  });
}

/** 位置がわからない AGV（マップにないパネルにいるものも含む）。マップの下の外に、見出しを付けて横一列に描く。 */
export function UnplacedAgvLayer({ row, size, agvs, selected, highlighted, onSelect, onHighlight }: AgvSelection & { readonly row: UnplacedRow; readonly size: number; readonly agvs: readonly UnplacedAgv[] }) {
  return agvs.length === 0 ? null : (
    <>
      <text data-unplaced-title="" x={row.title.x} y={row.title.y} dominantBaseline="hanging" fontSize={row.titleFontMm} className="fill-graphite font-sans font-bold">
        {say({ ja: '位置がわからない AGV', en: 'AGVs with unknown positions' })}
      </text>
      {agvs.map((agv, i) => {
        const light = indicatorLight(agv.status, false);
        const emphasis = emphasisOf(agv.id, selected, highlighted);
        const name = say({ ja: `${agv.id}（位置がわからない・${lightLabel(light.color)}）`, en: `${agv.id} (position unknown, ${lightLabel(light.color)})` });
        return (
          <AgvMarker key={agv.id} data-agv={agv.id} label={agv.label} center={row.slots[i]!} heading={null} light={light} emphasis={emphasis} size={size} {...pressable(agv.id, name, emphasis, onSelect, onHighlight)} />
        );
      })}
    </>
  );
}

/** AGV の印（丸、標示灯、番号）。選んでいる・マウスを乗せているなら、まわりに輪を描く。heading が null なら、位置がわからない AGV。 */
function AgvMarker({
  label,
  center,
  heading,
  light,
  emphasis,
  size,
  children,
  ...press
}: {
  /** 丸の中に出す番号。 */
  readonly label: string;
  readonly center: Point;
  readonly heading: number | null;
  readonly light: IndicatorLight;
  readonly emphasis: Emphasis;
  /** パネルの一辺（線の太さのもと）。 */
  readonly size: number;
  readonly children?: ReactNode;
} & SVGProps<SVGGElement>) {
  const radius = size * AGV.radius;
  const at = `translate(${center.x} ${center.y})`;
  return (
    <g {...press} data-unplaced={heading === null ? '' : undefined} transform={heading === null ? at : `${at} rotate(${heading})`}>
      {emphasis !== 'none' && (
        <circle
          r={radius * 1.35}
          className="fill-none stroke-selection"
          strokeWidth={size * AGV.ringEdge}
          strokeDasharray={emphasis === 'highlighted' ? dashOf(size, AGV.ringDash) : undefined}
        />
      )}
      {heading === null ? (
        // 位置がわからないので、点線の枠で描き、向きの印は描かない
        <circle r={radius} className="fill-agv-body/60 stroke-graphite" strokeWidth={size * AGV.edge} strokeDasharray={dashOf(size, AGV.unplacedDash)} />
      ) : (
        <>
          <circle r={radius} className="fill-agv-body stroke-panel-line" strokeWidth={size * AGV.edge} />
          {/* 向き（0度＝北を上にして描き、全体を向きの角度だけ回す） */}
          <path d={`M 0 ${-radius * 0.75} L ${radius * 0.32} ${-radius * 0.3} L ${-radius * 0.32} ${-radius * 0.3} Z`} className="fill-panel-line" />
        </>
      )}
      <circle
        data-light={light.color}
        cx={radius * 0.72}
        cy={-radius * 0.72}
        r={radius * 0.3}
        className={`${LIGHT_FILL[light.color]} stroke-panel-line${light.blinking ? ' animate-agv-blink' : ''}`}
        strokeWidth={size * AGV.lightEdge}
      />
      <text
        transform={heading === null ? undefined : `rotate(${-heading})`}
        textAnchor="middle"
        dominantBaseline="central"
        fontSize={size * agvLabelFontRatio(label)}
        className="fill-panel-line font-number font-bold"
      >
        {label}
      </text>
      {children}
    </g>
  );
}

/** 先回りで寄せている AGV の札（「AA0001 へ先回り」。ワークのコネクテッド）。AGV の印の中心を原点に、印の下へ、文字が水平になるように描く。 */
function PrepositionTag({ text, heading, size }: { readonly text: string; readonly heading: number; readonly size: number }) {
  const font = size * AGV.tagFont;
  const pad = size * AGV.tagPad;
  const top = size * AGV.radius * 1.2;
  const width = textWidthMm(text, font) + pad * 2;
  const height = font + pad * 2;
  return (
    <g data-preposition-tag="" transform={`rotate(${-heading})`}>
      <rect x={-width / 2} y={top} width={width} height={height} rx={size * AGV.tagCorner} className="fill-agv-body stroke-panel-line" strokeWidth={font * 0.08} />
      <text x={0} y={top + height / 2} textAnchor="middle" dominantBaseline="central" fontSize={font} className="fill-panel-line font-sans font-bold">
        {text}
      </text>
    </g>
  );
}
