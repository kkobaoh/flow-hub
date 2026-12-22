import { describe, expect, it } from 'vitest';
import { agvId } from './agv';
import { heading, panelId } from '../routing/model';
import type { AgvDetail } from './AgvCard';
import { placedAgvs, unplacedAgvs, withPrepositions } from './agvPlacement';
import type { Preposition } from '../work/api/workWatch';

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

describe('withPrepositions（先回りで寄せている AGV に、どの装置のためかを付ける）', () => {
  const forAa1: Preposition = { deviceSerialNumber: 'AA0001', agv: 'AG0001', workId: 'W-1', basis: { kind: 'finished', finishedAt: new Date('2026-12-15T01:00:00Z') } };

  it('AGV の ID で突き合わせて付ける。先回りでない AGV は、そのまま', () => {
    const [first, second] = withPrepositions([onMap, unknown], [forAa1]);

    expect(first).toEqual({ ...onMap, preposition: forAa1 });
    expect(second).toBe(unknown);
  });

  it('先回りがなければ（コネクテッドでない）、もとの並びをそのまま返す', () => {
    const agvs = [onMap, unknown];

    expect(withPrepositions(agvs, [])).toBe(agvs);
  });

  it('マップに描く印に、どの装置のための先回りかを付ける', () => {
    expect(placedAgvs(withPrepositions([onMap], [forAa1]))).toEqual([{ id: 'AG0001', label: 'AG0001', panel: 'P3', heading: 90, status: onMap.status, prepositionFor: 'AA0001' }]);
  });
});
