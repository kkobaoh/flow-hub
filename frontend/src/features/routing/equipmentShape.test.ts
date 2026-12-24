import { describe, expect, it } from 'vitest';
import { equipmentId, type EquipmentOnMap } from '../tool/equipment';
import { placeChips } from './equipmentShape';
import { panelId } from './model';

// 一辺 1000mm のパネルなら、名前の札は高さ 230、ほかの札は 190、間は 30、外形の端からは 60
const panel = { x: 0, y: 1000, width: 1000, height: 1000 };
const equipment = (y: number, more: Partial<EquipmentOnMap> = {}): EquipmentOnMap => ({
  id: equipmentId('AA0001'),
  kind: 'device',
  panel: panelId('D1'),
  outlineMm: { x: 0, y, width: 1000, height: 2000 },
  attentions: [],
  ...more,
});
const tagged = { conditionTags: ['加工中'], attentions: [{ kind: 'shortage' as const, count: 2 }] };

describe('placeChips（装置とステーションの札の置き方）', () => {
  it('パネルの上に広くはみ出していれば、上の端から、名前・装置の様子・気をつけることの順に積む', () => {
    const chips = placeChips(equipment(0, tagged), panel, 1000);
    expect(chips.map((c) => [c.kind, c.text, Math.round(c.y), Math.round(c.height)])).toEqual([
      ['name', 'AA0001', 60, 230],
      ['condition', '加工中', 320, 190],
      ['attention', '不足 2', 540, 190],
    ]);
  });

  it('下に広くはみ出していれば、下の端に寄せて積む。並びは同じ', () => {
    const chips = placeChips(equipment(1000, tagged), panel, 1000);
    expect(chips.map((c) => c.kind)).toEqual(['name', 'condition', 'attention']);
    expect(Math.round(chips[2]!.y + chips[2]!.height)).toBe(3000 - 60);
    expect(Math.round(chips[1]!.y + chips[1]!.height)).toBe(Math.round(chips[2]!.y) - 30);
    expect(Math.round(chips[0]!.y + chips[0]!.height)).toBe(Math.round(chips[1]!.y) - 30);
  });

  it('札がなければ、名前だけを置く。幅は字の数に合わせる', () => {
    const chips = placeChips(equipment(1000), panel, 1000);
    expect(chips).toHaveLength(1);
    expect(Math.round(chips[0]!.width)).toBe(Math.round(6 * 0.56 * 150 + 80));
  });
});
