import { attentionTag, labelSide, textWidthMm, type EquipmentOnMap } from '../tool/equipment';
import type { Rect } from './drawing';
import { EQUIPMENT } from './mapScale';

/** 装置やステーションの上に出す札の種類：名前、装置の様子（ワークのコネクテッド）、気をつけること。 */
export type ChipKind = 'name' | 'condition' | 'attention';

/** 札（位置と大きさは mm）。 */
export interface Chip extends Rect {
  readonly kind: ChipKind;
  readonly text: string;
  readonly fontMm: number;
}

/**
 * 装置やステーションの札を置く。名前、装置の様子、気をつけることの順に上から並べる。
 * 外形のうち、受け渡しパネルからはみ出したところが広い側（labelSide）に寄せる：上の側なら上から、下の側なら下から積む。
 * @param panel 受け渡しパネルの四角（mm）。
 */
export function placeChips(e: EquipmentOnMap, panel: Rect, panelSizeMm: number): readonly Chip[] {
  const pad = panelSizeMm * EQUIPMENT.chipPad;
  const gap = panelSizeMm * EQUIPMENT.chipGap;
  const inset = panelSizeMm * EQUIPMENT.chipInset;
  const nameFont = panelSizeMm * EQUIPMENT.nameFont;
  const tagFont = panelSizeMm * EQUIPMENT.tagFont;
  const texts: readonly { readonly kind: ChipKind; readonly text: string; readonly fontMm: number }[] = [
    { kind: 'name', text: e.id, fontMm: nameFont },
    ...(e.conditionTags ?? []).map((text) => ({ kind: 'condition' as const, text, fontMm: tagFont })),
    ...e.attentions.map((a) => ({ kind: 'attention' as const, text: attentionTag(a), fontMm: tagFont })),
  ];
  const chipAt = (t: (typeof texts)[number], y: number): Chip => ({
    ...t,
    x: e.outlineMm.x + inset,
    y,
    width: textWidthMm(t.text, t.fontMm) + pad * 2,
    height: t.fontMm + pad * 2,
  });

  const chips: Chip[] = [];
  if (labelSide(e.outlineMm, panel) === 'top') {
    let top = e.outlineMm.y + inset;
    for (const t of texts) {
      const chip = chipAt(t, top);
      chips.push(chip);
      top += chip.height + gap;
    }
  } else {
    let bottom = e.outlineMm.y + e.outlineMm.height - inset;
    for (const t of [...texts].reverse()) {
      const height = t.fontMm + pad * 2;
      chips.unshift(chipAt(t, bottom - height));
      bottom -= height + gap;
    }
  }
  return chips;
}
