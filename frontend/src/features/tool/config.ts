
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
    (draft.processKind === '' ? '加工の種類を選んでください。' : null) ??
    (kind.hasVarieties && kind.setup !== null && kind.setup.processKind !== draft.processKind
      ? `${kind.name} の品種があるので、加工の種類を変えられません。`
      : null) ??
    (kind.carriage === 'plate'
      ? draft.plate === ''
        ? 'プレートの種類を選んでください。'
        : null
      : (draft.carrier.trim() === '' ? 'キャリアの種類を入れてください。' : null) ??
        (positive(draft.capacity) ? null : 'キャリアに入る個数を、1 以上の整数で入れてください。'))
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
  return nameProblem(draft.id, 'プレートの種類の名前', existing, original?.id ?? null) ?? (positive(draft.capacity) ? null : '1枚に載る個数を、1 以上の整数で入れてください。');
}

/** プレートの種類を消すのを押せない理由。使っている消耗品の種類がなければ消せる。 */
export function plateTypeDeleteBlockedReason(plate: PlateTypeConfig, kinds: readonly ConsumableKindConfig[]): string | null {
  return plate.usedBy.length === 0 ? null : `${plate.usedBy.map((k) => kindName(k, kinds)).join('、')} が使っているので、消せません。`;
}

/** 届ける元のステーションの選び方（nearest：装置から近い順、oldest：古いものから）。 */
export type StationSelection = 'nearest' | 'oldest';

/** 選び方の名前と説明。 */
export const STATION_SELECTIONS: readonly (readonly [StationSelection, string])[] = [
  ['nearest', '装置から近い順（必要なものがそろうステーションのうち、装置までの経路が短いもの）'],
  ['oldest', '古いものから（品種ごとに、入庫した日時が一番古いものがあるステーション）'],
];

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
    positive(count)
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

const POSITIVE = /^\d+$/;
const positive = (text: string) => POSITIVE.test(text.trim()) && Number(text) >= 1;

function nameProblem(name: string, label: string, existing: readonly string[], original: string | null): string | null {
  const n = name.trim();
  if (n === '') {
    return `${label}を入れてください。`;
  }
  if (existing.includes(n) && n !== original) {
    return `${n} は、もう登録してあります。`;
  }
  return null;
}

/** 名前だけを登録するもの（ワークのサイズ、フレームの種類）を加えられない理由。 */
export function nameOnlyProblem(name: string, label: string, existing: readonly string[]): string | null {
  return nameProblem(name, label, existing, null);
}

/** 加工の種類を加えられない理由。 */
export function processKindProblem(name: string, existing: readonly string[]): string | null {
  return nameProblem(name, '加工の種類の名前', existing, null);
}

/** 加工の種類を消すのを押せない理由。その加工の種類に入れた消耗品の種類がなければ消せる（品種がなくても、入れていれば消せない）。 */
export function processKindDeleteBlockedReason(name: string, kinds: readonly ConsumableKindConfig[]): string | null {
  const users = kinds.filter((k) => k.setup?.processKind === name).map((k) => k.name);
  return users.length === 0 ? null : `${users.join('、')} を入れているので、消せません。`;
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
    nameProblem(draft.name, '品種の名前', existing, original?.name ?? null) ??
    (draft.kind === '' ? '消耗品の種類を選んでください。' : null) ??
    (original !== null && original.inUse && original.kind !== draft.kind ? `${original.name} は使われているので、消耗品の種類を変えられません。` : null)
  );
}

export function varietyDeleteBlockedReason(variety: Variety): string | null {
  return variety.inUse ? `${variety.name} は、消耗品の記録かストッカーの設定で使っているので、消せません。` : null;
}

/** ID を品種に加えられない理由。どの品種にもまだ対応させていない ID だけ加えられる。 */
export function idProblem(id: string, varieties: readonly Variety[]): string | null {
  const i = id.trim();
  if (i === '') {
    return 'ID を入れてください。';
  }
  const owner = varieties.find((v) => v.ids.includes(i));
  return owner ? `${i} は、もう ${owner.name} に対応させてあります。` : null;
}

/** ID を外すのを押せない理由。在庫にある ID は外せない。 */
export function removeIdBlockedReason(variety: Variety, id: string): string | null {
  return variety.stockedIds.includes(id) ? `${id} は在庫にあるので、外せません。` : null;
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

/** シリアルナンバーが決まった形（大文字のアルファベット2文字と数字4桁）で、先頭の2文字を装置の種類の既定の値にできるか。 */
export function hasDefaultDeviceKind(serialNumber: string): boolean {
  return /^[A-Z]{2}[0-9]{4}$/.test(serialNumber.trim());
}

/** 装置を保存できない理由。original は直す前の装置（加えるときは null）。減らすのは、減るぶんが空のときだけ。 */
export function deviceProblem(draft: DeviceDraft, existing: readonly string[], original: DeviceConfig | null): string | null {
  const basic =
    nameProblem(draft.id, '装置のシリアルナンバー', existing, original?.id ?? null) ??
    (draft.panel === '' ? '受け渡しパネルを選んでください。' : null) ??
    (!/^\d+$/.test(draft.places.trim()) ? 'プレートの置き場所の枚数を、0 以上の整数で入れてください。' : null) ??
    (draft.kind.trim() === '' && !hasDefaultDeviceKind(draft.id)
      ? '装置の種類を入れてください（シリアルナンバーが、大文字のアルファベット2文字と数字4桁の形でないので、先頭の2文字を使えません）。'
      : null);
  if (basic !== null) {
    return basic;
  }
  const bad = draft.slots.findIndex((s) => !positive(s));
  if (bad >= 0) {
    return `ストッカー${bad + 1} のスロットの数を、1 以上の整数で入れてください。`;
  }
  const badRank = draftSlots(draft).find((s) => s.text !== '' && !positive(s.text));
  if (badRank !== undefined) {
    return `ストッカー${badRank.stocker} のスロット${badRank.slot} の順位は、1 以上の整数で入れてください（空なら設定しません）。`;
  }
  if (original === null) {
    return null;
  }
  if (original.busy && draft.panel !== original.panel) {
    return `${original.id} は使われているので、受け渡しパネルを変えられません。`;
  }
  const slots = draft.slots.map(Number);
  for (const [i, used] of original.occupied.entries()) {
    if (used.length === 0) {
      continue;
    }
    if (i >= slots.length) {
      return `ストッカー${i + 1} に消耗品があるので、減らせません。`;
    }
    const count = slots[i] ?? 0;
    const over = used.filter((n) => n > count).sort((a, b) => a - b)[0];
    if (over !== undefined) {
      return `ストッカー${i + 1} のスロット${over} に消耗品があるので、減らせません。`;
    }
  }
  return null;
}

/** 装置を消すのを押せない理由。hasWorkSetting は、ワークの設定があるか（あれば、先に装置のワークのタブで外す）。 */
export function deviceDeleteBlockedReason(device: DeviceConfig, hasWorkSetting: boolean): string | null {
  if (device.busy) {
    return `${device.id} は、中に消耗品があるか、かかわる搬送があるので、消せません。`;
  }
  return hasWorkSetting ? `${device.id} は、ワークの設定があるので、消せません。先に、装置のワークのタブで外してください。` : null;
}

/** ワークの形（framed：フレームに載っている、bare：そのまま）。 */
export type WorkForm = 'framed' | 'bare';

export const WORK_FORMS: readonly (readonly [WorkForm, string])[] = [
  ['framed', 'フレームに載っている'],
  ['bare', 'そのまま'],
];

/** 画面に出す、ワークの形の名前。 */
export function workFormName(form: WorkForm): string {
  return WORK_FORMS.find(([f]) => f === form)?.[1] ?? form;
}

/** 装置のワークの設定。これがある装置が、ワークを扱う装置。 */
export interface DeviceWorkSetting {
  readonly device: string;
  readonly input: WorkForm;
  readonly output: WorkForm;
  /** 同時に持てるワークの数（1 以上）。 */
  readonly capacity: number;
}

/** 入れている途中の、装置のワークの設定（形は、まだ選んでいなければ空）。 */
export interface DeviceWorkDraft {
  readonly input: WorkForm | '';
  readonly output: WorkForm | '';
  readonly capacity: string;
}

/** ローダー。setting が null なら、登録だけがあって設定がない（設定し直すか消す）。 */
export interface LoaderConfig {
  readonly id: string;
  readonly panel: string;
  readonly setting: { readonly input: WorkForm; readonly output: WorkForm; readonly capacity: number } | null;
}

/** 保存するローダー。 */
export interface LoaderToSave {
  readonly id: string;
  readonly panel: string;
  readonly input: WorkForm;
  readonly output: WorkForm;
  readonly capacity: number;
}

/** 入れている途中のローダー（形は、まだ選んでいなければ空）。 */
export interface LoaderDraft {
  readonly id: string;
  readonly panel: string;
  readonly input: WorkForm | '';
  readonly output: WorkForm | '';
  readonly capacity: string;
}

/** ローダーを保存できない理由。加えるときは、シリアルナンバーが空でなく、ほかと重ならないこと。 */
export function loaderProblem(draft: LoaderDraft, existing: readonly string[], adding: boolean): string | null {
  return (
    (adding ? nameProblem(draft.id, 'ローダーのシリアルナンバー', existing, null) : null) ??
    (draft.panel === '' ? '受け渡しパネルを選んでください。' : null) ??
    (draft.input === '' ? '入庫する形を選んでください。' : null) ??
    (draft.output === '' ? '出庫する形を選んでください。' : null) ??
    (/^\d+$/.test(draft.capacity.trim()) && Number(draft.capacity) >= 1 ? null : '置ける数を、1 以上の整数で入れてください。')
  );
}

/** レシピの工程に指定した装置と、デバイスデータの名前。 */
export interface RecipeStepDevice {
  readonly device: string;
  readonly data: string;
}

/** レシピ（工程の順。工程は、装置とデバイスデータの名前の組を1つ以上）。 */
export interface RecipeConfig {
  readonly id: string;
  readonly steps: readonly (readonly RecipeStepDevice[])[];
}

/**
 * レシピを保存できない理由（なければ空）。形の誤り（名前、工程、装置、デバイスデータの名前）を先に、
 * そのあと、サーバーと同じ決まり（ワークを扱わない装置、装置の種類のずれ、前後の工程の形のつながり）を、工程の順に出す。
 */
export function recipeProblems(
  draft: RecipeConfig,
  existing: readonly string[],
  adding: boolean,
  settings: readonly DeviceWorkSetting[],
  devices: readonly DeviceConfig[],
): readonly string[] {
  const named = adding ? nameProblem(draft.id, 'レシピの名前', existing, null) : null;
  if (named !== null) {
    return [named];
  }
  if (draft.steps.length === 0) {
    return ['工程を1つ以上入れてください。'];
  }
  const shape = draft.steps.flatMap((step, i) => {
    const n = i + 1;
    if (step.length === 0) {
      return [`工程${n}：装置を1台以上選んでください。`];
    }
    return [
      ...step.filter((d) => d.device === '').map(() => `工程${n}：装置を選んでください。`),
      ...step.filter((d) => d.device !== '' && d.data.trim() === '').map((d) => `工程${n}：${d.device} のデバイスデータの名前を入れてください。`),
      ...[...new Set(step.map((d) => d.device).filter((d, j, all) => d !== '' && all.indexOf(d) !== j))].map((d) => `工程${n}：${d} を2回並べています。`),
    ];
  });
  if (shape.length > 0) {
    return shape;
  }
  const settingOf = (device: string) => settings.find((s) => s.device === device);
  const kindOf = (device: string) => devices.find((d) => d.id === device)?.kind ?? '';
  return draft.steps.flatMap((step, i) => {
    const n = i + 1;
    const ids = step.map((d) => d.device);
    const kinds = [...new Set(ids.map(kindOf))];
    const disconnected =
      i === 0
        ? []
        : draft.steps[i - 1]!.flatMap((from) =>
            ids.flatMap((to) => {
              const before = settingOf(from.device);
              const after = settingOf(to);
              return before !== undefined && after !== undefined && before.output !== after.input
                ? [`工程${n}：${from.device} が出す形（${workFormName(before.output)}）と、${to} が受け取る形（${workFormName(after.input)}）が合いません。`]
                : [];
            }),
          );
    return [
      ...ids.filter((d) => settingOf(d) === undefined).map((d) => `工程${n}：${d} は、ワークを扱う装置ではありません（装置のワークのタブで決めてください）。`),
      ...(kinds.length > 1 ? [`工程${n}：装置の種類がそろっていません（${kinds.join('、')}）。`] : []),
      ...disconnected,
    ];
  });
}

/** 装置のワークの設定を保存できない理由（形は既定の値を置かず、必ず選ぶ）。 */
export function deviceWorkProblem(draft: DeviceWorkDraft): string | null {
  if (draft.input === '') {
    return '受け取る形を選んでください。';
  }
  if (draft.output === '') {
    return '出す形を選んでください。';
  }
  return /^\d+$/.test(draft.capacity.trim()) && Number(draft.capacity) >= 1 ? null : '持てる数を、1 以上の整数で入れてください。';
}

export function stationDeleteBlockedReason(station: StationConfig): string | null {
  return station.busy ? `${station.id} は、中に消耗品があるか、かかわる搬送があるので、消せません。` : null;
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
    nameProblem(draft.id, 'ステーションのシリアルナンバー', existing, original?.id ?? null) ??
    (draft.panel === '' ? '受け渡しパネルを選んでください。' : null) ??
    (draft.kinds.length === 0 ? '扱える消耗品の種類を、1つ以上選んでください。' : null) ??
    (carriages.size > 1 ? '運び方の違う消耗品の種類（プレートで運ぶダイシングブレード・プリカットボードと、グラインダーホイール）は、一緒に選べません。' : null) ??
    (original !== null && original.busy && draft.panel !== original.panel ? `${original.id} は使われているので、受け渡しパネルを変えられません。` : null)
  );
}
