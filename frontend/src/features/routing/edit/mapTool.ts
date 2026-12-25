import { connect, panelTypeLabel, placePanel, removePanel, type MapDraft } from '../mapEdit';
import type { PanelId, PanelType } from '../model';

/** マップの編集で、押したときにすること（選ぶ、その種類のパネルを置く、つなぐ、消す）。 */
export type Tool = 'select' | PanelType | 'connect' | 'erase';

/** 「置くもの」に並べる順と名前。 */
export const TOOLS: readonly (readonly [Tool, string])[] = [
  ['select', '選ぶ'],
  ['Normal', panelTypeLabel.Normal],
  ['Transfer', panelTypeLabel.Transfer],
  ['Standby', panelTypeLabel.Standby],
  ['SpecialTransfer', panelTypeLabel.SpecialTransfer],
  ['connect', 'つなぐ'],
  ['erase', '消す'],
];

export const TOOL_HINT: Readonly<Record<Tool, string>> = {
  select: 'パネルを押すと、右の欄で直せます。',
  Normal: '空いた格子を押すと、通常パネルを置きます。',
  Transfer: '空いた格子を押すと、受け渡しパネルを置きます。',
  Standby: '空いた格子を押すと、待機パネルを置きます。',
  SpecialTransfer: '空いた格子を押すと、特殊消耗品受け渡しパネルを置きます。',
  connect: 'つなぐ2枚のパネルを、順に押します（上下左右の隣だけ）。',
  erase: 'パネルかつながりを押すと、消します。',
};

/** 編集中のマップと、選んでいるもの。 */
export interface EditState {
  readonly draft: MapDraft;
  /** 右の欄で直しているパネル。 */
  readonly selected: PanelId | null;
  /** つなぐ2枚のうち、先に押したパネル。 */
  readonly pending: PanelId | null;
}

/** 空いた格子を押した。パネルを置く道具なら置いて、それを選ぶ。ほかの道具なら、選ぶのをやめる。 */
export function pressCell(state: EditState, tool: Tool, column: number, row: number): EditState {
  switch (tool) {
    case 'select':
    case 'connect':
    case 'erase':
      return { ...state, selected: null };
    default: {
      const draft = placePanel(state.draft, tool, column, row);
      return { ...state, draft, selected: draft.layout.panels.at(-1)?.id ?? null };
    }
  }
}

/** パネルを押した。refused は、つなげなかったわけ（ほかは null）。 */
export function pressPanel(state: EditState, tool: Tool, id: PanelId): { readonly state: EditState; readonly refused: string | null } {
  switch (tool) {
    case 'erase':
      return { state: { ...state, draft: removePanel(state.draft, id), selected: state.selected === id ? null : state.selected }, refused: null };
    case 'connect': {
      if (state.pending === null) {
        return { state: { ...state, pending: id }, refused: null };
      }
      const result = connect(state.draft, state.pending, id);
      return result.kind === 'refused'
        ? { state: { ...state, pending: null }, refused: result.reason }
        : { state: { ...state, draft: result.draft, pending: null }, refused: null };
    }
    default:
      return { state: { ...state, selected: id }, refused: null };
  }
}
