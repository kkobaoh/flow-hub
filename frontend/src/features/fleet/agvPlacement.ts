import type { AgvOnMap, UnplacedAgv } from './agv';
import type { AgvDetail } from './AgvCard';
import type { Preposition } from '../work/api/workWatch';

/** マップの上（描いているマップのパネル）にいる AGV を、マップに描く印にする。 */
export function placedAgvs(agvs: readonly AgvDetail[]): AgvOnMap[] {
  return agvs.flatMap((a) =>
    a.position.kind === 'onMap'
      ? [
          {
            id: a.id,
            label: a.label,
            panel: a.position.panel,
            heading: a.position.heading,
            status: a.status,
            ...(a.preposition ? { prepositionFor: a.preposition.deviceSerialNumber } : {}),
          },
        ]
      : [],
  );
}

/** 位置がわからない AGV と、描いているマップにないパネルにいる AGV を、マップの下の列に描く印にする。 */
export function unplacedAgvs(agvs: readonly AgvDetail[]): UnplacedAgv[] {
  return agvs.flatMap((a) => (a.position.kind === 'onMap' ? [] : [{ id: a.id, label: a.label, status: a.status }]));
}

/**
 * 先回りで寄せている AGV（ワークのコネクテッド）に、どの装置のためかを付ける。AGV の様子には入っていないので、AGV の ID で突き合わせる。
 * 先回りがなければ、もとの並びをそのまま返す（今の見た目を変えない）。
 */
export function withPrepositions(agvs: readonly AgvDetail[], prepositions: readonly Preposition[]): readonly AgvDetail[] {
  if (prepositions.length === 0) {
    return agvs;
  }
  return agvs.map((a) => {
    const preposition = prepositions.find((p) => p.agv === a.id);
    return preposition ? { ...a, preposition } : a;
  });
}
