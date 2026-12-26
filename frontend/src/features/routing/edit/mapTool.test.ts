import { describe, expect, it } from 'vitest';
import type { MapDraft } from '../mapEdit';
import { panelId, type Panel } from '../model';
import { pressCell, pressPanel, type EditState } from './mapTool';

const panel = (id: string, column: number, row: number): Panel => ({ id: panelId(id), type: 'Normal', hasChargingPin: false, column, row, crossOffsetMm: { x: 0, y: 0 } });
const draft: MapDraft = { layout: { panelSizeMm: 1000, panels: [panel('P1', 0, 0), panel('P2', 1, 0), panel('P3', 3, 0)], connections: [] }, outlines: {} };
const state: EditState = { draft, selected: panelId('P1'), pending: null };
const ids = (s: EditState) => s.draft.layout.panels.map((p) => p.id);

describe('pressCell（空いた格子を押した）', () => {
  it('パネルを置く道具なら、その種類のパネルを置いて選ぶ', () => {
    const next = pressCell(state, 'Transfer', 2, 0);
    const placed = next.draft.layout.panels.at(-1)!;
    expect(placed).toMatchObject({ type: 'Transfer', column: 2, row: 0 });
    expect(next.selected).toBe(placed.id);
  });

  it.each(['select', 'connect', 'erase'] as const)('%s なら、選ぶのをやめるだけ', (tool) => {
    expect(pressCell(state, tool, 2, 0)).toEqual({ ...state, selected: null });
  });
});

describe('pressPanel（パネルを押した）', () => {
  it.each(['select', 'Normal'] as const)('%s なら、押したパネルを選ぶ', (tool) => {
    expect(pressPanel(state, tool, panelId('P2'))).toEqual({ state: { ...state, selected: 'P2' }, refused: null });
  });

  it('「消す」なら消す。選んでいたパネルを消したら、選ぶのをやめる', () => {
    const gone = pressPanel(state, 'erase', panelId('P1')).state;
    expect(ids(gone)).toEqual(['P2', 'P3']);
    expect(gone.selected).toBeNull();
    expect(pressPanel(state, 'erase', panelId('P2')).state.selected).toBe('P1');
  });

  it('「つなぐ」なら、1枚目を覚え、2枚目でつなぐ', () => {
    const first = pressPanel(state, 'connect', panelId('P1')).state;
    expect(first.pending).toBe('P1');
    const { state: next, refused } = pressPanel(first, 'connect', panelId('P2'));
    expect(next.draft.layout.connections).toHaveLength(1);
    expect(next.pending).toBeNull();
    expect(refused).toBeNull();
  });

  it('つなげなければ、わけを返して、マップは変えない。1枚目から選び直す', () => {
    const first = pressPanel(state, 'connect', panelId('P1')).state;
    const { state: next, refused } = pressPanel(first, 'connect', panelId('P3'));
    expect(refused).not.toBeNull();
    expect(next).toEqual({ ...state, pending: null });
  });
});
