import { say, sayEach } from '../../shared/i18n/language';
import { listSeparator } from '../../shared/i18n/language';
import { slotName } from './placeNames';
import { isPositiveWholeNumber, isWholeNumber } from '../../shared/utils/numberInput';


/** 加工の種類（名前だけ。消耗品の種類をどの加工の種類に入れるかは、消耗品の種類の設定で決める）。 */
export interface ProcessKind {
  readonly name: string;
}

/** 消耗品の種類（ダイシングブレード、プリカットボード、グラインダーホイール）。サーバーのコードで決まっていて、画面からは加えたり消したりしない。 */
export interface ConsumableKindConfig {
  readonly id: string;
  readonly name: string;
  /** 運び方（plate：プレート搬送、carrier：専用 AGV 搬送）。 */
  readonly carriage: 'plate' | 'carrier';
  /** 決めた設定。まだ決めていなければ null（その消耗品の種類の品種は加えられない）。 */
  readonly setup: KindSetup | null;
  /** 品種があるか（あれば、加工の種類を変えられない）。 */
  readonly hasVarieties: boolean;
}

/** 消耗品の種類の設定。プレート搬送ならプレートの種類、専用 AGV 搬送ならキャリアの種類と個数。 */
export type KindSetup =
  | { readonly carriage: 'plate'; readonly processKind: string; readonly plate: string }
  | { readonly carriage: 'carrier'; readonly processKind: string; readonly carrier: string; readonly capacity: number };

/** プレートの種類。 */
export interface PlateTypeConfig {
  readonly id: string;
  /** 1枚に載る個数。 */
  readonly capacity: number;
  /** 使っている消耗品の種類の ID（あれば消せない）。 */
  readonly usedBy: readonly string[];
  /** ステーションごとの空のプレートの枚数（知らせのあったステーションだけ）。 */
  readonly emptyPlates: readonly { readonly station: string; readonly count: number }[];
}

export interface Variety {
  readonly name: string;
  /** 消耗品の種類の ID。 */
  readonly kind: string;
  /** この品種に対応させた ID。 */
  readonly ids: readonly string[];
  /** そのうち、在庫にある ID（外せない）。 */
  readonly stockedIds: readonly string[];
  /** 消耗品の閲覧の権限がなくて、サーバーが在庫にある ID を隠したか（隠した印。ids には入庫の予定だけが入る）。 */
  readonly stockedHidden?: true;
  /** 消耗品の記録かストッカーの設定で使っているか。 */
  readonly inUse: boolean;
}

/** 装置の構成。今回はプレート搬送を使わないので、プレートに載せたまま置く装置は扱わない（使うときに足す）。 */
export interface DeviceConfig {
  readonly id: string;
  readonly panel: string;
  /** ストッカーごとのスロットの数。 */
  readonly slots: readonly number[];
  /** ストッカーごとの、ふさがっているスロットの番号（消耗品がある、届ける入れ先に決めた、加工中の消耗品の元のスロット）。 */
  readonly occupied: readonly (readonly number[])[];
  /** 中に消耗品があるか、かかわる搬送（届ける予約、指名、受け渡しの途中）がある。 */
  readonly busy: boolean;
  /** 入れるスロットの優先順位（1 が一番先）。設定したスロットだけ。 */
  readonly ranks: readonly SlotRank[];
  /** プレートの置き場所の枚数。 */
  readonly platePlaces: number;
  /** 装置の種類（どんな加工ができるか）。装置の登録にないときは空。 */
  readonly kind: string;
}

/** スロットに入れる優先順位。 */
export interface SlotRank {
  readonly stocker: number;
  readonly slot: number;
  readonly rank: number;
}

export interface StationConfig {
  readonly id: string;
  readonly panel: string;
  /** 中に消耗品があるか、かかわる搬送がある。 */
  readonly busy: boolean;
  /** 扱える消耗品の種類の ID（サーバーのコードで決めた順）。 */
  readonly kinds: readonly string[];
}

/** 消耗品の種類の設定の下書き（入れた文字のまま）。 */
export interface KindDraft {
  readonly processKind: string;
  readonly plate: string;
  readonly carrier: string;
  readonly capacity: string;
}

/** 消耗品の種類の設定の下書きを作る（決めていなければ空）。 */
export function kindDraftOf(kind: ConsumableKindConfig): KindDraft {
  const setup = kind.setup;
  return {
    processKind: setup?.processKind ?? '',
    plate: setup?.carriage === 'plate' ? setup.plate : '',
    carrier: setup?.carriage === 'carrier' ? setup.carrier : '',
    capacity: setup?.carriage === 'carrier' ? String(setup.capacity) : '',
  };
}

/** 消耗品の種類の設定を保存できない理由。品種があるあいだは、加工の種類を変えられない。 */
export function kindProblem(draft: KindDraft, kind: ConsumableKindConfig): string | null {
  return (
    (draft.processKind === '' ? say({ ja: '加工の種類を選んでください。', en: 'Choose a processing type.' }) : null) ??
    (kind.hasVarieties && kind.setup !== null && kind.setup.processKind !== draft.processKind
      ? say({ ja: `${kind.name} の品種があるので、加工の種類を変えられません。`, en: `There are varieties of ${kind.name}, so its processing type cannot be changed.` })
      : null) ??
    (kind.carriage === 'plate'
      ? draft.plate === ''
        ? say({ ja: 'プレートの種類を選んでください。', en: 'Choose a plate type.' })
        : null
      : (draft.carrier.trim() === '' ? say({ ja: 'キャリアの種類を入れてください。', en: 'Enter the carrier type.' }) : null) ??
        (isPositiveWholeNumber(draft.capacity) ? null : say({ ja: 'キャリアに入る個数を、1 以上の整数で入れてください。', en: 'Enter a whole number of 1 or more for the count per carrier.' })))
  );
}

/** 下書きから、保存する消耗品の種類の設定を作る（保存できるときだけ呼ぶ）。 */
export function kindSetupOf(draft: KindDraft, kind: ConsumableKindConfig): KindSetup {
  return kind.carriage === 'plate'
    ? { carriage: 'plate', processKind: draft.processKind, plate: draft.plate }
    : { carriage: 'carrier', processKind: draft.processKind, carrier: draft.carrier.trim(), capacity: Number(draft.capacity) };
}

/** プレートの種類を保存できない理由。original は直す前のプレートの種類（加えるときは null）。 */
export function plateTypeProblem(draft: { readonly id: string; readonly capacity: string }, existing: readonly string[], original: PlateTypeConfig | null): string | null {
  return nameProblem(draft.id, say({ ja: 'プレートの種類の名前', en: 'plate type name' }), existing, original?.id ?? null) ?? (isPositiveWholeNumber(draft.capacity) ? null : say({ ja: '1枚に載る個数を、1 以上の整数で入れてください。', en: 'Enter a whole number of 1 or more for the count per plate.' }));
}

/** プレートの種類を消すのを押せない理由。使っている消耗品の種類がなければ消せる。 */
export function plateTypeDeleteBlockedReason(plate: PlateTypeConfig, kinds: readonly ConsumableKindConfig[]): string | null {
  return plate.usedBy.length === 0 ? null : say({ ja: `${plate.usedBy.map((k) => kindName(k, kinds)).join(listSeparator())} が使っているので、消せません。`, en: `It cannot be deleted because ${plate.usedBy.map((k) => kindName(k, kinds)).join(listSeparator())} use it.` });
}

/** 届ける元のステーションの選び方（nearest：装置から近い順、oldest：古いものから）。 */
export type StationSelection = 'nearest' | 'oldest';

/** 選び方の名前と説明。 */
export const STATION_SELECTIONS: readonly (readonly [StationSelection, string])[] = sayEach([
  ['nearest', { ja: '装置から近い順（必要なものがそろうステーションのうち、装置までの経路が短いもの）', en: 'Nearest to the device (of the stations that have everything needed, the one with the shortest route)' }],
  ['oldest', { ja: '古いものから（品種ごとに、入庫した日時が一番古いものがあるステーション）', en: 'Oldest first (for each variety, the station with the item received earliest)' }],
]);

/** 送るステーションの構成と、その下書き。 */
export interface StationDraft {
  readonly id: string;
  readonly panel: string;
  /** 扱える消耗品の種類の ID。 */
  readonly kinds: readonly string[];
}

export interface VarietyDraft {
  readonly name: string;
  /** 消耗品の種類の ID（選んでいなければ空）。 */
  readonly kind: string;
}

export interface DeviceDraft {
  readonly id: string;
  readonly panel: string;
  /** 装置の種類（入れた文字のまま）。加えるときに空なら、シリアルナンバーの先頭の2文字になる。 */
  readonly kind: string;
  /** ストッカーごとのスロットの数。 */
  readonly slots: readonly string[];
  /** プレートの置き場所の枚数（入れた文字のまま）。 */
  readonly places: string;
  /** スロットに入れる優先順位（入れた文字のまま）。鍵は slotRankKey。空なら設定しない。 */
  readonly ranks: Readonly<Record<string, string>>;
}

/** 下書きの ranks の鍵。 */
export const slotRankKey = (stocker: number, slot: number) => `${stocker}-${slot}`;

/** 下書きのスロット（ストッカーの番号の順、スロットの番号の順）。スロットの数が整数でないストッカーは含めない。 */
function draftSlots(draft: DeviceDraft): { stocker: number; slot: number; text: string }[] {
  return draft.slots.flatMap((count, i) =>
    isPositiveWholeNumber(count)
      ? Array.from({ length: Number(count) }, (_, j) => ({ stocker: i + 1, slot: j + 1, text: (draft.ranks[slotRankKey(i + 1, j + 1)] ?? '').trim() }))
      : [],
  );
}

/** 送る順位：いまあるスロットのうち、順位を入れたものだけ。 */
export function draftSlotRanks(draft: DeviceDraft): SlotRank[] {
  return draftSlots(draft)
    .filter((s) => s.text !== '')
    .map((s) => ({ stocker: s.stocker, slot: s.slot, rank: Number(s.text) }));
}

/** 名前（か ID）を付けられない理由。空と、ほかと重なるものを断る（original は、変える前の名前。加えるときは null）。 */
export function nameProblem(name: string, label: string, existing: readonly string[], original: string | null): string | null {
  const n = name.trim();
  if (n === '') {
    return say({ ja: `${label}を入れてください。`, en: `Enter the ${label}.` });
  }
  if (existing.includes(n) && n !== original) {
    return say({ ja: `${n} は、もう登録してあります。`, en: `${n} is already registered.` });
  }
  return null;
}

/** 名前だけを登録するもの（ワークのサイズ、フレームの種類）を加えられない理由。 */
export function nameOnlyProblem(name: string, label: string, existing: readonly string[]): string | null {
  return nameProblem(name, label, existing, null);
}

/** 加工の種類を加えられない理由。 */
export function processKindProblem(name: string, existing: readonly string[]): string | null {
  return nameProblem(name, say({ ja: '加工の種類の名前', en: 'processing type name' }), existing, null);
}

/** 加工の種類を消すのを押せない理由。その加工の種類に入れた消耗品の種類がなければ消せる（品種がなくても、入れていれば消せない）。 */
export function processKindDeleteBlockedReason(name: string, kinds: readonly ConsumableKindConfig[]): string | null {
  const users = kinds.filter((k) => k.setup?.processKind === name).map((k) => k.name);
  return users.length === 0 ? null : say({ ja: `${users.join(listSeparator())} を入れているので、消せません。`, en: `It cannot be deleted because it includes ${users.join(listSeparator())}.` });
}

/** 品種を加えられる消耗品の種類（設定を決めたもの）。 */
export function varietyKindChoices(kinds: readonly ConsumableKindConfig[]): readonly (readonly [string, string])[] {
  return kinds.filter((k) => k.setup !== null).map((k) => [k.id, k.name] as const);
}

/** 消耗品の種類の ID を、画面に出す名前にする（知らない ID はそのまま）。 */
export function kindName(id: string, kinds: readonly ConsumableKindConfig[]): string {
  return kinds.find((k) => k.id === id)?.name ?? id;
}

/** 品種を保存できない理由。original は直す前の品種（加えるときは null）。消耗品の種類は、使われていないときだけ変えられる。 */
export function varietyProblem(draft: VarietyDraft, existing: readonly string[], original: Variety | null): string | null {
  return (
    nameProblem(draft.name, say({ ja: '品種の名前', en: 'variety name' }), existing, original?.name ?? null) ??
    (draft.kind === '' ? say({ ja: '消耗品の種類を選んでください。', en: 'Choose a consumable type.' }) : null) ??
    (original !== null && original.inUse && original.kind !== draft.kind ? say({ ja: `${original.name} は使われているので、消耗品の種類を変えられません。`, en: `${original.name} is in use, so its consumable type cannot be changed.` }) : null)
  );
}

export function varietyDeleteBlockedReason(variety: Variety): string | null {
  return variety.inUse ? say({ ja: `${variety.name} は、消耗品の記録かストッカーの設定で使っているので、消せません。`, en: `${variety.name} is used in the consumable records or stocker settings, so it cannot be deleted.` }) : null;
}

/** ID を品種に加えられない理由。どの品種にもまだ対応させていない ID だけ加えられる。 */
export function idProblem(id: string, varieties: readonly Variety[]): string | null {
  const i = id.trim();
  if (i === '') {
    return say({ ja: 'ID を入れてください。', en: 'Enter an ID.' });
  }
  const owner = varieties.find((v) => v.ids.includes(i));
  return owner ? say({ ja: `${i} は、もう ${owner.name} に対応させてあります。`, en: `${i} is already assigned to ${owner.name}.` }) : null;
}

/** ID を外すのを押せない理由。在庫にある ID は外せない。 */
export function removeIdBlockedReason(variety: Variety, id: string): string | null {
  return variety.stockedIds.includes(id) ? say({ ja: `${id} は在庫にあるので、外せません。`, en: `${id} is in stock, so it cannot be removed.` }) : null;
}

/** ストッカーを外した下書き（index は 0 から）。外したストッカーの順位は捨て、あとのストッカーの順位は番号を詰める。 */
export function withoutStocker(draft: DeviceDraft, index: number): DeviceDraft {
  const removed = index + 1;
  const ranks: Record<string, string> = {};
  for (const [key, rank] of Object.entries(draft.ranks)) {
    const [stocker, slot] = key.split('-').map(Number) as [number, number];
    if (stocker !== removed) {
      ranks[slotRankKey(stocker > removed ? stocker - 1 : stocker, slot)] = rank;
    }
  }
  return { ...draft, slots: draft.slots.filter((_, j) => j !== index), ranks };
}

export function deviceDraftOf(device: DeviceConfig): DeviceDraft {
  return {
    id: device.id,
    panel: device.panel,
    kind: device.kind,
    slots: device.slots.map(String),
    places: String(device.platePlaces),
    ranks: Object.fromEntries(device.ranks.map((r) => [slotRankKey(r.stocker, r.slot), String(r.rank)])),
  };
}

/** シリアルナンバーが決まった形（大文字のアルファベット2文字と数字4桁）で、先頭の2文字を種類（装置、ローダー）の既定の値にできるか。 */
function hasDefaultKind(serialNumber: string): boolean {
  return /^[A-Z]{2}[0-9]{4}$/.test(serialNumber.trim());
}

/** 種類（装置、ローダー）を入れないと保存できない理由（空でも、シリアルナンバーの先頭の2文字を使えるなら null）。 */
export function kindMissingProblem(what: string, kind: string, serialNumber: string): string | null {
  return kind.trim() === '' && !hasDefaultKind(serialNumber)
    ? say({ ja: `${what}を入れてください（シリアルナンバーが、大文字のアルファベット2文字と数字4桁の形でないので、先頭の2文字を使えません）。`, en: `Enter the ${what} (the serial number is not two uppercase letters and four digits, so its first two letters cannot be used).` })
    : null;
}

/** 装置を保存できない理由。original は直す前の装置（加えるときは null）。減らすのは、減るぶんが空のときだけ。 */
export function deviceProblem(draft: DeviceDraft, existing: readonly string[], original: DeviceConfig | null): string | null {
  const basic =
    nameProblem(draft.id, say({ ja: '装置のシリアルナンバー', en: 'device serial number' }), existing, original?.id ?? null) ??
    (draft.panel === '' ? say({ ja: '受け渡しパネルを選んでください。', en: 'Choose a transfer panel.' }) : null) ??
    (!isWholeNumber(draft.places) ? say({ ja: 'プレートの置き場所の枚数を、0 以上の整数で入れてください。', en: 'Enter a whole number of 0 or more for the number of plate places.' }) : null) ??
    kindMissingProblem(say({ ja: '装置の種類', en: 'device type' }), draft.kind, draft.id);
  if (basic !== null) {
    return basic;
  }
  const bad = draft.slots.findIndex((s) => !isPositiveWholeNumber(s));
  if (bad >= 0) {
    return say({ ja: `ストッカー${bad + 1} のスロットの数を、1 以上の整数で入れてください。`, en: `Enter a whole number of 1 or more for the number of slots in stocker ${bad + 1}.` });
  }
  const badRank = draftSlots(draft).find((s) => s.text !== '' && !isPositiveWholeNumber(s.text));
  if (badRank !== undefined) {
    return say({ ja: `${slotName(badRank.stocker, badRank.slot)} の順位は、1 以上の整数で入れてください（空なら設定しません）。`, en: `Enter a whole number of 1 or more for the rank of ${slotName(badRank.stocker, badRank.slot)} (leave empty for none).` });
  }
  if (original === null) {
    return null;
  }
  if (original.busy && draft.panel !== original.panel) {
    return say({ ja: `${original.id} は使われているので、受け渡しパネルを変えられません。`, en: `${original.id} is in use, so its transfer panel cannot be changed.` });
  }
  const slots = draft.slots.map(Number);
  for (const [i, used] of original.occupied.entries()) {
    if (used.length === 0) {
      continue;
    }
    if (i >= slots.length) {
      return say({ ja: `ストッカー${i + 1} に消耗品があるので、減らせません。`, en: `Stocker ${i + 1} holds consumables, so it cannot be removed.` });
    }
    const count = slots[i] ?? 0;
    const over = used.filter((n) => n > count).sort((a, b) => a - b)[0];
    if (over !== undefined) {
      return say({ ja: `ストッカー${i + 1} のスロット${over} に消耗品があるので、減らせません。`, en: `Slot ${over} of stocker ${i + 1} holds a consumable, so it cannot be reduced.` });
    }
  }
  return null;
}

/** 装置を消すのを押せない理由。hasWorkSetting は、ワークの設定があるか（あれば、先に装置のワークのタブで外す）。 */
export function deviceDeleteBlockedReason(device: DeviceConfig, hasWorkSetting: boolean): string | null {
  if (device.busy) {
    return say({ ja: `${device.id} は、中に消耗品があるか、かかわる搬送があるので、消せません。`, en: `${device.id} holds consumables or has related transports, so it cannot be deleted.` });
  }
  return hasWorkSetting ? say({ ja: `${device.id} は、ワークの設定があるので、消せません。先に、装置のワークのタブで外してください。`, en: `${device.id} has workpiece settings, so it cannot be deleted. Remove them first on the device workpieces tab.` }) : null;
}

export function stationDeleteBlockedReason(station: StationConfig): string | null {
  return station.busy ? say({ ja: `${station.id} は、中に消耗品があるか、かかわる搬送があるので、消せません。`, en: `${station.id} holds consumables or has related transports, so it cannot be deleted.` }) : null;
}

/** 選べる受け渡しパネル：まだどこにも使われていないもの。直すときは、いまのパネルも。 */
export function panelChoices(transferPanels: readonly string[], used: readonly string[], current: string | null): string[] {
  return transferPanels.filter((p) => p === current || !used.includes(p));
}

/** ステーションを保存できない理由。受け渡しパネルは、使われていないときだけ変えられる。 */
/**
 * ステーションを保存できない理由。扱える消耗品の種類は1つ以上で、運び方が同じものだけ（ダイシングブレード・プリカットボードとグラインダーホイールは一緒に選べない）。
 * kinds は、消耗品の種類（運び方を知るため）。
 */
export function stationProblem(draft: StationDraft, existing: readonly string[], original: StationConfig | null, kinds: readonly ConsumableKindConfig[]): string | null {
  const carriages = new Set(draft.kinds.map((id) => kinds.find((k) => k.id === id)?.carriage));
  return (
    nameProblem(draft.id, say({ ja: 'ステーションのシリアルナンバー', en: 'station serial number' }), existing, original?.id ?? null) ??
    (draft.panel === '' ? say({ ja: '受け渡しパネルを選んでください。', en: 'Choose a transfer panel.' }) : null) ??
    (draft.kinds.length === 0 ? say({ ja: '扱える消耗品の種類を、1つ以上選んでください。', en: 'Choose at least one consumable type it handles.' }) : null) ??
    (carriages.size > 1 ? say({ ja: '運び方の違う消耗品の種類（プレートで運ぶダイシングブレード・プリカットボードと、グラインダーホイール）は、一緒に選べません。', en: 'Consumable types carried in different ways (dicing blades and precut boards on plates, and grinder wheels) cannot be chosen together.' }) : null) ??
    (original !== null && original.busy && draft.panel !== original.panel ? say({ ja: `${original.id} は使われているので、受け渡しパネルを変えられません。`, en: `${original.id} is in use, so its transfer panel cannot be changed.` }) : null)
  );
}
