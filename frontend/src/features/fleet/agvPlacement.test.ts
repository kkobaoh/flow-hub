import { describe, expect, it } from 'vitest';
import { agvId } from './agv';
import { heading, panelId } from '../routing/model';
import type { AgvDetail } from './AgvCard';
import { placedAgvs, unplacedAgvs } from './agvPlacement';

const base: Omit<AgvDetail, 'id' | 'label' | 'position'> = {
  status: { activity: 'idle', charging: 'unknown', carrierMoving: false },
  control: 'auto',
  operation: 'idle',
  transport: null,
  batteryPercent: null,
};
const onMap: AgvDetail = { ...base, id: agvId('AG0001'), label: 'AG0001', position: { kind: 'onMap', panel: panelId('P3'), heading: heading(90) } };
const unknown: AgvDetail = { ...base, id: agvId('AG0002'), label: 'AG0002', position: { kind: 'unknown' } };
const offMap: AgvDetail = { ...base, id: agvId('AG0003'), label: 'AG0003', position: { kind: 'offMap', panel: panelId('P99'), heading: heading(0) } };

describe('placedAgvs と unplacedAgvs', () => {
  it('マップの上にいる AGV だけを、マップに描く印にする', () => {
    expect(placedAgvs([onMap, unknown, offMap])).toEqual([{ id: 'AG0001', label: 'AG0001', panel: 'P3', heading: 90, status: onMap.status }]);
  });

  it('位置がわからない AGV と、マップにないパネルにいる AGV を、下の列の印にする（並びはそのまま）', () => {
    expect(unplacedAgvs([onMap, unknown, offMap]).map((a) => a.id)).toEqual(['AG0002', 'AG0003']);
  });
});
