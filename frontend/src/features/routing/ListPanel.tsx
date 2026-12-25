import { say, sayEach, noted } from '../../shared/i18n/language';
import { listSeparator } from '../../shared/i18n/language';
import { useId, useState } from 'react';
import type { Permissions } from '../auth/permissions';
import { LIGHT_BACKGROUND, indicatorLight, lightLabel, type AgvId } from '../fleet/agv';
import { attentionTag, type EquipmentId } from '../tool/equipment';
import type { PanelId } from './model';
import type { AgvDetail } from '../fleet/AgvCard';
import { CardHeader } from '../../shared/components/CardHeader';
import { controlStatusLabel, needsAttention } from '../fleet/controlStatus';
import type { EquipmentDetail } from '../tool/EquipmentCard';
import { matchesQuery, sortById, sortForList } from '../../shared/utils/listing';

/** 一覧で選ぶもの。 */
export type ListItemRef =
  | { readonly kind: 'agv'; readonly id: AgvId }
  | { readonly kind: 'equipment'; readonly id: EquipmentId }
  | { readonly kind: 'consumable'; readonly id: string };

/** 探した消耗品。ある場所（AGV か、装置かステーション）をマップで示す。 */
export interface ConsumableHit {
  readonly id: string;
  readonly variety: string;
  readonly condition: string;
  /** 所在（画面に出す文）。 */
  readonly where: string;
  readonly status: string;
  /** マップで目立たせる場所。所在不明や、積んでいる AGV がわからなければ null。 */
  readonly at: { readonly kind: 'agv'; readonly id: AgvId } | { readonly kind: 'equipment'; readonly id: EquipmentId } | null;
}

export interface ListPanelProps {
  readonly visible?: Permissions | undefined;
  readonly agvs: readonly AgvDetail[];
  readonly equipment: readonly EquipmentDetail[];
  /** 消耗品を ID で探す。 */
  readonly searchConsumables: (query: string) => readonly ConsumableHit[];
  /** いるパネルに充電ピンがあるか（標示灯の色を決めるため）。 */
  readonly isChargingPanel?: (panel: PanelId) => boolean;
  readonly onSelect: (item: ListItemRef) => void;
  /** マウスを乗せた行を知らせる（外したら null）。 */
  readonly onHighlight: (item: ListItemRef | null) => void;
  readonly onClose: () => void;
}

type Tab = 'agv' | 'device' | 'station' | 'consumable';

const TABS: readonly (readonly [Tab, string, string])[] = sayEach([
  ['agv', 'AGV', { ja: 'AGV の番号で探す', en: 'Search by AGV number' }],
  ['device', { ja: '装置', en: 'Devices' }, { ja: '装置の名前で探す', en: 'Search by device name' }],
  ['station', { ja: 'ステーション', en: 'Stations' }, { ja: 'ステーションの名前で探す', en: 'Search by station name' }],
  ['consumable', { ja: '消耗品', en: 'Consumables' }, { ja: '消耗品の ID で探す', en: 'Search by consumable ID' }],
]);

interface Row {
  readonly key: string;
  readonly ref: ListItemRef;
  readonly title: string;
  readonly sub: string;
  readonly right: string;
  readonly dot: string;
}

/** 一覧（左に出す）。AGV・装置・ステーション・消耗品を探して選ぶ。 */
export function ListPanel({ agvs, equipment, visible, searchConsumables, isChargingPanel = () => false, onSelect, onHighlight, onClose }: ListPanelProps) {
  const searchId = useId();
  const [tab, setTab] = useState<Tab>('agv');
  const [queries, setQueries] = useState<Readonly<Record<Tab, string>>>({ agv: '', device: '', station: '', consumable: '' });
  const query = queries[tab];
  const label = TABS.find((t) => t[0] === tab)?.[2] ?? '';

  const rows: Row[] = (() => {
    switch (tab) {
      case 'agv':
        return sortForList(agvs, (a) => needsAttention(a.operation) || a.contactMaybeLost === true)
          .filter((a) => matchesQuery(a.id, query))
          .map((a) => {
            const light = indicatorLight(a.status, a.position.kind === 'onMap' && isChargingPanel(a.position.panel));
            return {
              key: a.id,
              ref: { kind: 'agv', id: a.id },
              title: a.id,
              sub: `${noted(lightLabel(light.color), controlStatusLabel[a.control])}${a.contactMaybeLost ? say({ ja: '・通信が切れているおそれ', en: ', may be offline' }) : ''}`,
              right: a.batteryPercent === null ? say({ ja: '不明', en: 'unknown' }) : `${a.batteryPercent}%`,
              dot: `ring-1 ring-graphite ${LIGHT_BACKGROUND[light.color]}`,
            };
          });
      case 'device':
      case 'station':
        return sortForList(
          equipment.filter((e) => e.kind === tab),
          (e) => e.attentions.length > 0,
        )
          .filter((e) => matchesQuery(e.id, query))
          .map((e) => ({
            key: e.id,
            ref: { kind: 'equipment', id: e.id },
            title: e.id,
            sub: e.attentions.length > 0 ? e.attentions.map(attentionTag).join(listSeparator()) : say({ ja: '気をつけることはありません', en: 'Nothing needs attention' }),
            right: say({ ja: `パネル ${e.panel}`, en: `Panel ${e.panel}` }),
            dot: e.attentions.length > 0 ? 'bg-attention' : 'ring-1 ring-control-border ring-inset',
          }));
      case 'consumable':
        return query.trim() === ''
          ? []
          : sortById(searchConsumables(query.trim())).map((c) => ({
                key: c.id,
                ref: { kind: 'consumable', id: c.id },
                title: c.id,
                sub: noted(c.variety, c.where),
                right: c.condition,
                dot: 'invisible',
              }));
    }
  })();

  const emptyText =
    tab === 'consumable' && query.trim() === ''
      ? say({ ja: '消耗品の ID を入れると、ある場所をマップで示します。', en: 'Enter a consumable ID to show where it is on the map.' })
      : say({ ja: `「${query}」に合うものはありません。${tab === 'consumable' ? 'ID' : tab === 'agv' ? say({ ja: '番号', en: 'number' }) : say({ ja: '名前', en: 'name' })}を確かめてください。`, en: `Nothing matches "${query}". Check the ${tab === 'consumable' ? 'ID' : tab === 'agv' ? say({ ja: '番号', en: 'number' }) : say({ ja: '名前', en: 'name' })}.` });

  return (
    <section aria-labelledby="list-title" className="flex flex-col bg-paper text-graphite">
      <div className="sticky top-0 z-1 bg-paper">
        <CardHeader titleId="list-title" title={say({ ja: '一覧', en: 'List' })} numeric={false} onClose={onClose} />
        <div role="tablist" aria-label={say({ ja: '一覧の種類', en: 'List type' })} className="grid grid-cols-4 border-b border-line">
          {TABS.filter(([key]) => !visible || key === 'agv' || visible.has(({ device: 'viewDevices', station: 'viewStation', consumable: 'viewConsumables' } as const)[key])).map(([key, name]) => (
            <button
              key={key}
              type="button"
              role="tab"
              aria-selected={tab === key}
              onClick={() => {
                setTab(key);
                onHighlight(null);
              }}
              className={`min-h-12 border-b-3 px-1 text-[13px] font-bold focus-visible:outline-3 focus-visible:outline-focus ${tab === key ? 'border-graphite text-graphite' : 'border-transparent text-ink-muted'}`}
            >
              {name}
            </button>
          ))}
        </div>
        <div className="border-b border-line px-5 py-3">
          <label htmlFor={searchId} className="sr-only">
            {label}
          </label>
          <input
            id={searchId}
            type="search"
            value={query}
            placeholder={label}
            onChange={(e) => setQueries((q) => ({ ...q, [tab]: e.target.value }))}
            className="min-h-11 w-full rounded-lg border border-control-border bg-white px-3 text-[15px] text-graphite focus-visible:outline-3 focus-visible:outline-focus"
          />
        </div>
      </div>
      <ul className="m-0 flex list-none flex-col gap-1.5 px-3 pt-2.5 pb-5">
        {rows.map((r) => (
          <li key={r.key}>
            <button
              type="button"
              data-row={r.key}
              onClick={() => onSelect(r.ref)}
              onMouseEnter={() => onHighlight(r.ref)}
              onMouseLeave={() => onHighlight(null)}
              onFocus={() => onHighlight(r.ref)}
              onBlur={() => onHighlight(null)}
              className="grid min-h-15 w-full grid-cols-[auto_minmax(0,1fr)_auto] items-center gap-x-2.5 rounded-lg border border-line bg-white px-3 py-2 text-left text-graphite hover:border-selection hover:ring-2 hover:ring-selection focus-visible:border-selection focus-visible:ring-2 focus-visible:ring-selection focus-visible:outline-none"
            >
              <span aria-hidden="true" className={`row-span-2 size-3.5 rounded-full ${r.dot}`} />
              <span className="font-number text-[19px] leading-tight font-bold">{r.title}</span>
              <span className="row-span-2 font-number text-[15px] font-semibold">{r.right}</span>
              <span className="text-[13px] text-ink-muted">{r.sub}</span>
            </button>
          </li>
        ))}
      </ul>
      {rows.length === 0 && <p className="m-0 px-5 pt-1 pb-5 text-sm text-ink-muted">{emptyText}</p>}
    </section>
  );
}
