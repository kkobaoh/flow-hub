import { say } from '../../../shared/i18n/language';
import { slotName } from '../placeNames';
import type { ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, notFoundText, postSessionOperation, refusalNotice, revisionHeader, staleText, type Rejection } from '../../../shared/api/postCommand';
import { parseRevisions, type Revisions } from '../../../shared/realtime/revisions';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import type { ConsumableKindConfig, DeviceConfig, KindSetup, PlateTypeConfig, ProcessKind, SlotRank, StationConfig, StationDraft, StationSelection, Variety } from '../config';
import { readWorkForm, type DeviceWorkSetting, type LoaderConfig, type LoaderToSave, type RecipeConfig, type WorkForm } from '../../work/workConfig';
import { assertRecord, count, flag, oneOf, positive, records, text, texts } from '../../../shared/api/wire';

/** サーバーから届く、消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、装置、ステーション）。変わるたびに番号が進む。 */
export interface ConfigurationSnapshot extends Versioned {
  /** 加工の種類（ID の順）。 */
  readonly processKinds: readonly ProcessKind[];
  /** 消耗品の種類（サーバーのコードで決めた順）。 */
  readonly kinds: readonly ConsumableKindConfig[];
  /** プレートの種類（ID の順）。 */
  readonly plateTypes: readonly PlateTypeConfig[];
  /** 品種（ID の順）。 */
  readonly varieties: readonly Variety[];
  /** 装置（ID の順）。 */
  readonly devices: readonly DeviceConfig[];
  /** ステーション（ID の順）。 */
  readonly stations: readonly StationConfig[];
  /** 届ける元のステーションの選び方。 */
  readonly stationSelection: StationSelection;
  /** プレートを運ぶキャリアの種類（まだ決めていなければ null）。 */
  readonly plateCarrier: string | null;
  /** ワークのサイズ（名前の順）。 */
  readonly workSizes: readonly string[];
  /** フレームの種類（名前の順）。 */
  readonly frameTypes: readonly string[];
  /** 装置のワークの設定（装置のシリアルナンバーの順）。 */
  readonly deviceWorkSettings: readonly DeviceWorkSetting[];
  /** ローダー（シリアルナンバーの順）。 */
  readonly loaders: readonly LoaderConfig[];
  /** レシピ（名前の順）。 */
  readonly recipes: readonly RecipeConfig[];
  /** ワークの形ごとの、運ぶキャリアの種類（まだ決めていなければ null）。 */
  readonly workCarriers: WorkCarriers;
  /**
   * 入庫したワークに指定するのはだれか（screen：画面、upstream：上位システム）。
   * heldByHost は、ワークの搬送が上位と連携していて、この設定そのものを上位に任せている（サーバーが送らない。レシピも空で届く）。
   */
  readonly workDesignationSource: DesignationSource | 'heldByHost';
  /** 入庫したワークに指定するのを「上位システム」にできるか（noHostLink：上位システムとつながないインテグレーテッドなので、できない）。 */
  readonly upstreamDesignation: UpstreamDesignation;
  /** タブごとの版（保存するときに、読んだときの版を添える。docs/domain/system.md「設定を2人が同時に保存したとき」）。 */
  readonly revisions: Revisions<ConfigurationTab>;
}

/** 消耗品の構成の画面のタブ（版を持つ単位。サーバーの SettingsRevisions.ConfigurationTabs と同じ名前）。 */
export const CONFIGURATION_TABS = ['process', 'kind', 'plate', 'variety', 'device', 'station', 'deviceWork', 'loader', 'recipe', 'workSize', 'frameType'] as const;

/** 消耗品の構成の画面のタブ。 */
export type ConfigurationTab = (typeof CONFIGURATION_TABS)[number];

/** 入庫したワークに指定するのはだれか（画面から選べるもの）。 */
export type DesignationSource = 'screen' | 'upstream';

/** 入庫したワークに指定するのを「上位システム」にできるか。 */
export type UpstreamDesignation = 'selectable' | 'noHostLink';

/** ワークの形ごとの、運ぶキャリアの種類（まだ決めていなければ null。決めていない形のワークは運ばない）。 */
export interface WorkCarriers {
  readonly framed: string | null;
  readonly bare: string | null;
}

/** 消耗品の種類の英語の名前。消耗品の種類は、サーバーのコードで決まっている（人が付けた名前ではない）ので、画面で訳す。 */
const ENGLISH_KIND_NAMES: Readonly<Record<string, string>> = { dicingBlade: 'Dicing blade', precutBoard: 'Precut board', grinderWheel: 'Grinder wheel' };

/** 消耗品の種類の設定を読む。決めていなければ（加工の種類が null）、null。 */
function kindSetup(k: Record<string, unknown>, id: string, carriage: 'plate' | 'carrier'): KindSetup | null {
  if (k.processType === null) {
    return null;
  }
  const processKind = text(k.processType, `消耗品の種類 ${id} の加工の種類`);
  return carriage === 'plate'
    ? { carriage, processKind, plate: text(k.plate, `消耗品の種類 ${id} のプレートの種類`) }
    : {
        carriage,
        processKind,
        carrier: text(k.carrier, `消耗品の種類 ${id} のキャリアの種類`),
        capacity: positive(k.capacity, `消耗品の種類 ${id} のキャリアに入る個数`),
      };
}

function selectionOf(value: unknown): StationSelection {
  return oneOf(value, ['nearest', 'oldest'] as const, 'ステーションの選び方');
}

/** サーバーから届いた値を検証して、消耗品の構成にする。形が正しくなければ例外にする。 */
export function parseConfiguration(value: unknown): ConfigurationSnapshot {
  assertRecord(value, '消耗品の構成');
  return {
    version: parseVersion(value.version, '消耗品の構成'),
    processKinds: texts(value.processTypes, '加工の種類').map((name) => ({ name })),
    kinds: records(value.kinds, '消耗品の種類').map((k) => {
      const id = text(k.id, '消耗品の種類の ID');
      const carriage = k.carriage;
      if (carriage !== 'plate' && carriage !== 'carrier') {
        throw new TypeError(`消耗品の種類 ${id} の運び方が正しくありません（${String(carriage)}）。`);
      }
      return {
        id,
        name: say({ ja: text(k.name, `消耗品の種類 ${id} の名前`), en: ENGLISH_KIND_NAMES[id] ?? String(k.name) }),
        carriage,
        setup: kindSetup(k, id, carriage),
        hasVarieties: flag(k.hasVarieties, `消耗品の種類 ${id} の、品種があるか`),
      };
    }),
    plateTypes: records(value.plateTypes, 'プレートの種類').map((p) => {
      const id = text(p.id, 'プレートの種類の ID');
      return {
        id,
        capacity: positive(p.capacity, `プレートの種類 ${id} の1枚に載る個数`),
        usedBy: texts(p.usedBy, `プレートの種類 ${id} を使っている消耗品の種類`),
        emptyPlates: records(p.emptyPlates, `プレートの種類 ${id} の空のプレート`).map((e) => ({
          station: text(e.stationSerialNumber, `プレートの種類 ${id} の空のプレートのステーション`),
          count: count(e.count, `プレートの種類 ${id} の空のプレートの枚数`),
        })),
      };
    }),
    varieties: records(value.varieties, '品種').map((v) => {
      const name = text(v.id, '品種の名前');
      if (typeof v.inUse !== 'boolean') {
        throw new TypeError(`品種 ${name} の、使われているかが正しくありません。`);
      }
      const expected = texts(v.expected, `品種 ${name} の入庫の予定`);
      const stocked = texts(v.stocked, `品種 ${name} の在庫にある ID`);
      const hidden = v.stockedHidden ?? false;
      if (typeof hidden !== 'boolean' || (hidden && stocked.length > 0)) {
        throw new TypeError(`品種 ${name} の、在庫にある ID を隠した印が正しくありません。`);
      }
      // 画面では、入庫の予定と在庫にある ID をまとめて「対応させた ID」として出す（在庫にある ID は外せない）
      return {
        name,
        kind: text(v.kind, `品種 ${name} の消耗品の種類`),
        ids: [...expected, ...stocked],
        stockedIds: stocked,
        ...(hidden ? { stockedHidden: true as const } : {}),
        inUse: v.inUse,
      };
    }),
    devices: records(value.devices, '装置').map((d) => {
      const id = text(d.serialNumber, '装置のシリアルナンバー');
      // ストッカーのない装置もある（プレートを置くだけの装置、ワークだけの装置）
      if (!Array.isArray(d.slots)) {
        throw new TypeError(`装置 ${id} のストッカーが正しくありません。`);
      }
      const slots = d.slots.map((n: unknown) => positive(n, `装置 ${id} のスロットの数`));
      // ふさがっているスロットを、ストッカーごとの番号の並びにする
      const occupied: number[][] = slots.map(() => []);
      for (const slot of records(d.occupied, `装置 ${id} のふさがっているスロット`)) {
        const stocker = positive(slot.stocker, `装置 ${id} のストッカーの番号`);
        const number = positive(slot.slot, `装置 ${id} のスロットの番号`);
        if (stocker > slots.length) {
          throw new TypeError(`装置 ${id} に、ストッカー${stocker} はありません。`);
        }
        occupied[stocker - 1]!.push(number);
      }
      // 入れるスロットの優先順位。古いサーバーで項目がなければ、設定していないとみなす
      const ranks = (d.ranks === undefined ? [] : records(d.ranks, `装置 ${id} のスロットの順位`)).map((r) => {
        const stocker = positive(r.stocker, `装置 ${id} のストッカーの番号`);
        const slot = positive(r.slot, `装置 ${id} のスロットの番号`);
        if (slot > (slots[stocker - 1] ?? 0)) {
          throw new TypeError(`装置 ${id} に、${slotName(stocker, slot)} はありません。`);
        }
        return { stocker, slot, rank: positive(r.rank, `装置 ${id} のスロットの順位`) };
      });
      const platePlaces = d.platePlaces;
      if (typeof platePlaces !== 'number' || !Number.isInteger(platePlaces) || platePlaces < 0) {
        throw new TypeError(`装置 ${id} のプレートの置き場所の枚数が正しくありません（${String(platePlaces)}）。`);
      }
      // 装置の種類。古いサーバーで項目がなければ、空にする
      const kind = typeof d.kind === 'string' ? d.kind : '';
      return { id, panel: text(d.panel, `装置 ${id} の受け渡しパネル`), slots, occupied, busy: flag(d.inUse, `装置 ${id} の、使われているか`), ranks, platePlaces, kind };
    }),
    stations: records(value.stations, 'ステーション').map((s) => {
      const id = text(s.serialNumber, 'ステーションのシリアルナンバー');
      return {
        id,
        panel: text(s.panel, `ステーション ${id} の受け渡しパネル`),
        busy: flag(s.inUse, `ステーション ${id} の、使われているか`),
        kinds: texts(s.kinds, `ステーション ${id} の扱える消耗品の種類`),
      };
    }),
    stationSelection: selectionOf(value.stationSelection),
    plateCarrier: value.plateCarrier === null ? null : text(value.plateCarrier, 'プレートを運ぶキャリアの種類'),
    workSizes: texts(value.workSizes, 'ワークのサイズ'),
    frameTypes: texts(value.frameTypes, 'フレームの種類'),
    deviceWorkSettings: records(value.deviceWorkSettings, '装置のワークの設定').map((w) => {
      const device = text(w.serialNumber, '装置のワークの設定の装置');
      return {
        device,
        input: readWorkForm(w.input, `装置 ${device} の受け取る形`),
        output: readWorkForm(w.output, `装置 ${device} の出す形`),
        capacity: positive(w.capacity, `装置 ${device} の持てる数`),
      };
    }),
    loaders: records(value.loaders, 'ローダー').map((l) => {
      const id = text(l.serialNumber, 'ローダーのシリアルナンバー');
      const panel = text(l.panel, `ローダー ${id} の受け渡しパネル`);
      const kind = text(l.kind, `ローダー ${id} の種類`);
      // 形と置ける数がすべて null なら、登録だけがあって設定がない
      if (l.input === null && l.output === null && l.capacity === null) {
        return { id, panel, kind, setting: null };
      }
      return {
        id,
        panel,
        kind,
        setting: {
          input: readWorkForm(l.input, `ローダー ${id} の入庫する形`),
          output: readWorkForm(l.output, `ローダー ${id} の出庫する形`),
          capacity: positive(l.capacity, `ローダー ${id} の置ける数`),
        },
      };
    }),
    recipes: records(value.recipes, 'レシピ').map((r) => {
      const id = text(r.id, 'レシピの名前');
      if (!Array.isArray(r.steps) || r.steps.length === 0) {
        throw new TypeError(`レシピ ${id} の工程がありません。`);
      }
      return {
        id,
        steps: r.steps.map((step: unknown, i: number) => {
          const devices = records(step, `レシピ ${id} の工程${i + 1}`);
          if (devices.length === 0) {
            throw new TypeError(`レシピ ${id} の工程${i + 1} に装置がありません。`);
          }
          return devices.map((d) => ({
            device: text(d.serialNumber, `レシピ ${id} の工程${i + 1} の装置`),
            data: text(d.deviceData, `レシピ ${id} の工程${i + 1} のデバイスデータの名前`),
          }));
        }),
      };
    }),
    workDesignationSource: designationSource(value.workDesignationSource),
    upstreamDesignation: upstreamDesignation(value.upstreamDesignation),
    workCarriers: {
      framed: value.framedWorkCarrier === null ? null : text(value.framedWorkCarrier, 'フレームに載っているワークを運ぶキャリアの種類'),
      bare: value.bareWorkCarrier === null ? null : text(value.bareWorkCarrier, 'そのまま搬送するワークを運ぶキャリアの種類'),
    },
    revisions: parseRevisions(value.revisions, CONFIGURATION_TABS, '消耗品の構成'),
  };
}

function designationSource(value: unknown): DesignationSource | 'heldByHost' {
  return oneOf(value, ['screen', 'upstream', 'heldByHost'] as const, '入庫の指定をするもと');
}

/** 古い形（項目がない）は、選べるとして読む（サーバーが、選べない場合を送る前の形）。 */
function upstreamDesignation(value: unknown): UpstreamDesignation {
  return value === undefined ? 'selectable' : oneOf(value, ['selectable', 'noHostLink'] as const, '入庫の指定をするもとに「上位」を選べるか');
}

/** 画面から送る、消耗品の構成の操作。 */
export type ConfigurationCommand =
  | { readonly kind: 'addProcessKind' | 'deleteProcessKind'; readonly name: string }
  | { readonly kind: 'editKind'; readonly consumableKind: string; readonly setup: KindSetup }
  | { readonly kind: 'addPlateType' | 'editPlateType'; readonly id: string; readonly capacity: number }
  | { readonly kind: 'deletePlateType'; readonly id: string }
  | { readonly kind: 'setPlateCarrier'; readonly carrier: string }
  | { readonly kind: 'setWorkCarrier'; readonly form: WorkForm; readonly carrier: string }
  | { readonly kind: 'setDesignationSource'; readonly source: DesignationSource }
  | { readonly kind: 'addVariety' | 'editVariety'; readonly name: string; readonly consumableKind: string }
  | { readonly kind: 'deleteVariety'; readonly name: string }
  | { readonly kind: 'addId'; readonly variety: string; readonly id: string }
  | { readonly kind: 'removeId'; readonly id: string }
  | {
      readonly kind: 'addDevice' | 'editDevice';
      readonly device: { readonly id: string; readonly panel: string; readonly slots: readonly number[]; readonly slotRanks: readonly SlotRank[]; readonly platePlaces: number; readonly kind: string };
    }
  | { readonly kind: 'deleteDevice'; readonly id: string }
  | { readonly kind: 'addStation' | 'editStation'; readonly station: StationDraft }
  | { readonly kind: 'deleteStation'; readonly id: string }
  | { readonly kind: 'setStationSelection'; readonly rule: StationSelection }
  | { readonly kind: 'addWorkSize' | 'deleteWorkSize' | 'addFrameType' | 'deleteFrameType'; readonly name: string }
  | { readonly kind: 'addDeviceWork' | 'editDeviceWork'; readonly setting: DeviceWorkSetting }
  | { readonly kind: 'deleteDeviceWork'; readonly device: string }
  | { readonly kind: 'addLoader' | 'editLoader'; readonly loader: LoaderToSave }
  | { readonly kind: 'deleteLoader'; readonly id: string }
  | { readonly kind: 'addRecipe' | 'editRecipe'; readonly recipe: RecipeConfig }
  | { readonly kind: 'deleteRecipe'; readonly id: string };

/**
 * 操作の結果（サーバーの ConfigurationEndpoints と同じ言葉）。
 * - saved：受け付けた。alreadyRegistered・notFound・inUse・panelUnavailable・slotsOccupied・exceedsStockerSetting・usedByWorks・hostRole・noHostLink：断った（何も変えていない）。
 * - stale：読んだあとに、ほかの人が同じタブを保存していた（何も変えていない）。
 * - failed：応答がない、または思わない応答（やり直さない）。
 */
export type ConfigurationResult =
  | 'saved'
  | 'alreadyRegistered'
  | 'notFound'
  | 'inUse'
  | 'panelUnavailable'
  | 'slotsOccupied'
  | 'placesOccupied'
  | 'exceedsStockerSetting'
  | 'kindRequired'
  | 'kindConflict'
  | 'transferInProgress'
  | 'recipeInvalid'
  | 'usedByWorks'
  | 'hostRole'
  | 'noHostLink'
  | 'stale'
  | Rejection
  | 'failed';

const SERVER_RESULTS = [
  'saved',
  'alreadyRegistered',
  'notFound',
  'inUse',
  'panelUnavailable',
  'slotsOccupied',
  'placesOccupied',
  'exceedsStockerSetting',
  'kindRequired',
  'kindConflict',
  'transferInProgress',
  'recipeInvalid',
  'usedByWorks',
  'hostRole',
  'noHostLink',
  'stale',
] as const;

const segment = encodeURIComponent;

export function configurationRequest(command: ConfigurationCommand): { readonly path: string; readonly body: Record<string, unknown> } {
  switch (command.kind) {
    case 'addProcessKind':
      return { path: '/configuration/process-types', body: { id: command.name } };
    case 'deleteProcessKind':
      return { path: `/configuration/process-types/${segment(command.name)}/delete`, body: {} };
    case 'editKind':
      return {
        path: `/configuration/kinds/${segment(command.consumableKind)}/edit`,
        body:
          command.setup.carriage === 'plate'
            ? { processType: command.setup.processKind, plate: command.setup.plate }
            : { processType: command.setup.processKind, carrier: command.setup.carrier, capacity: command.setup.capacity },
      };
    case 'addPlateType':
      return { path: '/configuration/plate-types', body: { id: command.id, capacity: command.capacity } };
    case 'editPlateType':
      return { path: `/configuration/plate-types/${segment(command.id)}/edit`, body: { capacity: command.capacity } };
    case 'deletePlateType':
      return { path: `/configuration/plate-types/${segment(command.id)}/delete`, body: {} };
    case 'setPlateCarrier':
      return { path: '/configuration/plate-carrier', body: { carrier: command.carrier } };
    case 'setWorkCarrier':
      return { path: `/configuration/work-carriers/${command.form}`, body: { carrier: command.carrier } };
    case 'setDesignationSource':
      return { path: '/configuration/work-designation-source', body: { source: command.source } };
    case 'addVariety':
      return { path: '/configuration/varieties', body: { id: command.name, kind: command.consumableKind } };
    case 'editVariety':
      return { path: `/configuration/varieties/${segment(command.name)}/edit`, body: { kind: command.consumableKind } };
    case 'deleteVariety':
      return { path: `/configuration/varieties/${segment(command.name)}/delete`, body: {} };
    case 'addId':
      return { path: `/configuration/varieties/${segment(command.variety)}/expected-arrivals`, body: { consumable: command.id } };
    case 'removeId':
      return { path: `/configuration/expected-arrivals/${segment(command.id)}/delete`, body: {} };
    case 'addDevice':
      return {
        path: '/configuration/devices',
        body: { serialNumber: command.device.id, panel: command.device.panel, slots: command.device.slots, slotRanks: command.device.slotRanks, platePlaces: command.device.platePlaces, kind: command.device.kind },
      };
    case 'editDevice':
      return {
        path: `/configuration/devices/${segment(command.device.id)}/edit`,
        body: { panel: command.device.panel, slots: command.device.slots, slotRanks: command.device.slotRanks, platePlaces: command.device.platePlaces, kind: command.device.kind },
      };
    case 'deleteDevice':
      return { path: `/configuration/devices/${segment(command.id)}/delete`, body: {} };
    case 'addStation':
      return { path: '/configuration/stations', body: { serialNumber: command.station.id, panel: command.station.panel, kinds: command.station.kinds } };
    case 'editStation':
      return { path: `/configuration/stations/${segment(command.station.id)}/edit`, body: { panel: command.station.panel, kinds: command.station.kinds } };
    case 'deleteStation':
      return { path: `/configuration/stations/${segment(command.id)}/delete`, body: {} };
    case 'setStationSelection':
      return { path: '/configuration/station-selection', body: { rule: command.rule } };
    case 'addWorkSize':
      return { path: '/configuration/work-sizes', body: { id: command.name } };
    case 'deleteWorkSize':
      return { path: `/configuration/work-sizes/${segment(command.name)}/delete`, body: {} };
    case 'addFrameType':
      return { path: '/configuration/frame-types', body: { id: command.name } };
    case 'deleteFrameType':
      return { path: `/configuration/frame-types/${segment(command.name)}/delete`, body: {} };
    case 'addDeviceWork':
      return {
        path: '/configuration/device-work-settings',
        body: { serialNumber: command.setting.device, input: command.setting.input, output: command.setting.output, capacity: command.setting.capacity },
      };
    case 'editDeviceWork':
      return {
        path: `/configuration/device-work-settings/${segment(command.setting.device)}/edit`,
        body: { input: command.setting.input, output: command.setting.output, capacity: command.setting.capacity },
      };
    case 'deleteDeviceWork':
      return { path: `/configuration/device-work-settings/${segment(command.device)}/delete`, body: {} };
    case 'addLoader':
      return {
        path: '/configuration/loaders',
        body: { serialNumber: command.loader.id, panel: command.loader.panel, kind: command.loader.kind, input: command.loader.input, output: command.loader.output, capacity: command.loader.capacity },
      };
    case 'editLoader':
      return {
        path: `/configuration/loaders/${segment(command.loader.id)}/edit`,
        body: { panel: command.loader.panel, kind: command.loader.kind, input: command.loader.input, output: command.loader.output, capacity: command.loader.capacity },
      };
    case 'deleteLoader':
      return { path: `/configuration/loaders/${segment(command.id)}/delete`, body: {} };
    case 'addRecipe':
      return { path: '/configuration/recipes', body: { id: command.recipe.id, steps: stepsBody(command.recipe) } };
    case 'editRecipe':
      return { path: `/configuration/recipes/${segment(command.recipe.id)}/edit`, body: { steps: stepsBody(command.recipe) } };
    case 'deleteRecipe':
      return { path: `/configuration/recipes/${segment(command.id)}/delete`, body: {} };
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

function stepsBody(recipe: RecipeConfig) {
  return recipe.steps.map((step) => step.map((d) => ({ serialNumber: d.device, deviceData: d.data })));
}

/**
 * 操作を送る。revision は、そのタブの読んだときの版（ダイアログは開いたとき、その場で決める操作は押したときに出ている版）。
 * timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。
 */
export async function sendConfigurationCommand(baseUrl: ServerTarget, command: ConfigurationCommand, revision: string, timeoutMs: number): Promise<ConfigurationResult> {
  const { path, body } = configurationRequest(command);
  return postSessionOperation(baseUrl, path, timeoutMs, body, SERVER_RESULTS, revisionHeader(revision));
}

/** 画面に出す、操作の結果の知らせ（受け付けたときは null）。 */
export function configurationNotice(command: ConfigurationCommand, result: ConfigurationResult): string | null {
  const what = subjectOf(command);
  switch (result) {
    case 'forbidden':
      return forbiddenText(say({ ja: '消耗品の構成を変更する', en: 'change the consumable configuration' }));
    case 'saved':
      return null;
    case 'hostRole':
      // ワークの搬送が上位と連携しているときに、上位の役割の設定（レシピ、入庫の指定をするもと）を頼んだ（古い画面や競合のとき）
      return say({ ja: 'この現場では、ワークのレシピと、入庫したワークへの指定は、上位システムが受け持ちます。画面からは変えられません（何も変えていません）。表示を確かめてください。', en: 'At this site, the host system manages workpiece recipes and designations for received workpieces. They cannot be changed from the screen (nothing was changed). Check the display.' });
    case 'noHostLink':
      // 上位システムとつながないインテグレーテッドで、入庫の指定をするもとを「上位」にしようとした（画面は選ばせないので、古い画面か競合のとき）
      return say({ ja: '上位システムとつないでいないので、入庫したワークに指定するのを「上位システム」にはできません（何も変えていません）。表示を確かめてください。', en: 'No host system is connected, so designations for received workpieces cannot be set to "Host system" (nothing was changed). Check the display.' });
    case 'alreadyRegistered':
      return command.kind === 'addId'
        ? refusalNotice(say({ ja: `${command.id} は、もうほかの品種に対応させてあるか、消耗品の記録にあります`, en: `${command.id} is already assigned to another variety or is in the consumable records` }), say({ ja: 'ほかの ID を入れてください。', en: 'Enter another ID.' }))
        : refusalNotice(say({ ja: `その名前の${what}は、もう登録してあります`, en: `That name is already registered (${what})` }), say({ ja: 'ほかの名前を入れてください。', en: 'Enter another name.' }));
    case 'notFound':
      return command.kind === 'addVariety' || command.kind === 'editVariety'
        ? refusalNotice(say({ ja: 'その品種か消耗品の種類が見つからないか、消耗品の種類の設定がまだです', en: 'That variety or consumable type was not found, or the consumable type has not been set up yet' }))
        : notFoundText(what);
    case 'inUse':
      return refusalNotice(inUseReason(command, what));
    case 'panelUnavailable':
      return refusalNotice(say({ ja: 'その受け渡しパネルは、公開中のマップにないか、ほかの装置かステーションかローダーが使っています', en: 'That transfer panel is not in the published map, or another device, station or loader uses it' }));
    case 'slotsOccupied':
      return refusalNotice(say({ ja: '減らすストッカーかスロットに、消耗品があるか、届ける予定があるので、減らせませんでした', en: 'A stocker or slot to be removed holds a consumable or has a delivery planned, so it could not be reduced' }));
    case 'placesOccupied':
      return refusalNotice(say({ ja: '減らすプレートの置き場所に、プレートがあるか、頼んでいるプレートがあるので、減らせませんでした', en: 'A plate place to be removed holds a plate or has one requested, so it could not be reduced' }));
    case 'exceedsStockerSetting':
      return command.kind === 'editKind' || command.kind === 'editPlateType'
        ? say({ ja: 'プレートの置き場所の設定の個数の合計が、1枚に載る個数を超えるので、変えられませんでした（何も変えていません）。先に置き場所の設定を減らしてください。', en: 'The total count in a plate place setting would exceed what one plate holds, so it could not be changed (nothing was changed). Reduce the place settings first.' })
        : say({ ja: 'ストッカーの設定の個数の合計より、スロットが少なくなるので、減らせませんでした（何も変えていません）。先にストッカーの設定を減らしてください。', en: 'There would be fewer slots than the total count in the stocker settings, so they could not be reduced (nothing was changed). Reduce the stocker settings first.' });
    case 'usedByWorks':
      return refusalNotice(usedByWorksReason(command, what));
    case 'recipeInvalid':
      return say({ ja: 'レシピに合わないところ（ワークを扱わない装置、種類のずれ、形のつながらない工程）があるので、保存できませんでした（何も変えていません）。表示を確かめてください。', en: 'Something does not fit the recipe (a device that does not handle workpieces, mismatched types, or steps whose shapes do not connect), so it could not be saved (nothing was changed). Check the display.' });
    case 'kindRequired': {
      const kindOf = command.kind === 'addLoader' ? say({ ja: 'ローダーの種類', en: 'the loader type' }) : say({ ja: '装置の種類', en: 'the device type' });
      return say({ ja: `シリアルナンバーが、大文字のアルファベット2文字と数字4桁の形でないので、先頭の2文字を${kindOf}に使えませんでした（何も変えていません）。${kindOf}を入れてください。`, en: `The serial number is not two uppercase letters and four digits, so its first two letters could not be used as ${kindOf} (nothing was changed). Enter ${kindOf}.` });
    }
    case 'kindConflict':
      return say({ ja: 'この装置は、レシピでほかの装置と同じ工程に並んでいて、装置の種類を変えると種類がずれるので、変えられませんでした（何も変えていません）。レシピのタブで確かめてください。', en: 'A recipe lists this device in the same step as others, so changing its device type would cause a mismatch and it could not be changed (nothing was changed). Check the recipe tab.' });
    case 'transferInProgress':
      return refusalNotice(say({ ja: 'その相手との搬送がまだ終わっていないので、受け渡しパネルを変えられませんでした', en: 'A transport with that partner has not finished, so the transfer panel could not be changed' }), say({ ja: '搬送が終わってから変えてください。', en: 'Change it after the transport finishes.' }));
    case 'stale':
      return staleText(say({ ja: 'このタブの設定', en: 'the settings on this tab' }));
    case 'invalid':
      return invalidText();
    case 'failed':
      return say({ ja: 'サーバーから応答がなく、保存できたかわかりません。表示を確かめてください。', en: 'The server did not respond, so it is unknown whether it was saved. Check the display.' });
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}

/** 使っているものがあるので断ったわけ（句点なし。断りの文の形にするのは、呼ぶ側）。 */
function inUseReason(command: ConfigurationCommand, what: string): string {
  switch (command.kind) {
    case 'deleteProcessKind':
      return say({ ja: 'その加工の種類に入れた消耗品の種類があるので、消せませんでした', en: 'Some consumable types belong to that processing type, so it could not be deleted' });
    case 'editKind':
      return say({ ja: 'その消耗品の種類の品種があるので、加工の種類を変えられませんでした', en: 'There are varieties of that consumable type, so its processing type could not be changed' });
    case 'deletePlateType':
      return say({ ja: 'そのプレートの種類を使っている消耗品の種類があるので、消せませんでした', en: 'Some consumable types use that plate type, so it could not be deleted' });
    case 'deleteDevice':
      return say({ ja: 'その装置は、中に消耗品があるか、かかわる搬送があるか、ワークの設定があるので、消せませんでした', en: 'That device holds consumables, has related transports, or has workpiece settings, so it could not be deleted' });
    case 'deleteWorkSize':
      return say({ ja: 'そのサイズは、ワークが使っているので、消せませんでした', en: 'Workpieces use that size, so it could not be deleted' });
    case 'editDeviceWork':
    case 'deleteDeviceWork':
      return say({ ja: 'その装置はレシピで使っているので、ワークの設定を外せないか、レシピの形がつながらなくなる形には変えられませんでした', en: 'A recipe uses that device, so its workpiece settings could not be removed or changed to shapes that would no longer connect' });
    case 'editStation':
      return say({ ja: 'そのステーションは、中に消耗品があるか、かかわる搬送があるので、受け渡しパネルか扱える消耗品の種類を変えられませんでした', en: 'That station holds consumables or has related transports, so its transfer panel or consumable types could not be changed' });
    case 'editDevice':
    case 'deleteStation':
      return say({ ja: `その${what}は、中に消耗品があるか、かかわる搬送があるので、${command.kind === 'deleteStation' ? '消せません' : '受け渡しパネルを変えられません'}でした`, en: `It holds consumables or has related transports, so ${command.kind === 'deleteStation' ? 'it could not be deleted' : 'its transfer panel could not be changed'} (${what})` });
    default:
      return say({ ja: 'その品種は、消耗品の記録かストッカーの設定で使っているので、消耗品の種類を変えられませんでした', en: 'That variety is used in the consumable records or stocker settings, so its consumable type could not be changed' });
  }
}

/**
 * ワークが使っているので断ったわけ（ワークを使っているローダーと装置：いる、戻る予定、行く予定。句点なし）。
 * 言い回しは、サイズの「ワークが使っているので、消せませんでした」に合わせる。
 */
function usedByWorksReason(command: ConfigurationCommand, what: string): string {
  switch (command.kind) {
    case 'deleteLoader':
      return say({ ja: 'そのローダーは、ワークがいるか、ワークが戻る予定があるので、消せませんでした', en: 'Workpieces are on that loader or due to return to it, so it could not be deleted' });
    case 'editLoader':
      return say({ ja: 'そのローダーは、ワークがいるか、ワークが戻る予定があるので、入庫する形か出庫する形を変えられませんでした', en: 'Workpieces are on that loader or due to return to it, so its receiving or shipping shape could not be changed' });
    case 'deleteDeviceWork':
      return say({ ja: 'その装置は、ワークがいるか、ワークが行く予定があるので、ワークの設定を外せませんでした', en: 'Workpieces are on that device or on their way to it, so its workpiece settings could not be removed' });
    case 'editDeviceWork':
      return say({ ja: 'その装置は、ワークがいるか、ワークが行く予定があるので、受け取る形か出す形を変えられませんでした', en: 'Workpieces are on that device or on their way to it, so its input or output shape could not be changed' });
    default:
      return say({ ja: `その${what}は、ワークが使っているので、変えられませんでした`, en: `Workpieces use it, so it could not be changed (${what})` });
  }
}

function subjectOf(command: ConfigurationCommand): string {
  switch (command.kind) {
    case 'addProcessKind':
    case 'deleteProcessKind':
      return say({ ja: '加工の種類', en: 'processing type' });
    case 'editKind':
      return say({ ja: '消耗品の種類', en: 'consumable type' });
    case 'addPlateType':
    case 'editPlateType':
    case 'deletePlateType':
      return say({ ja: 'プレートの種類', en: 'plate type' });
    case 'setPlateCarrier':
      return say({ ja: 'プレートを運ぶキャリアの種類', en: 'carrier type for plates' });
    case 'setWorkCarrier':
      return say({ ja: 'ワークを運ぶキャリアの種類', en: 'carrier type for workpieces' });
    case 'setDesignationSource':
      return say({ ja: '入庫の指定をするもと', en: 'source of receiving designations' });
    case 'addVariety':
    case 'editVariety':
    case 'deleteVariety':
      return say({ ja: '品種', en: 'variety' });
    case 'addId':
    case 'removeId':
      return say({ ja: '入庫の予定', en: 'receiving plan' });
    case 'addDevice':
    case 'editDevice':
    case 'deleteDevice':
      return say({ ja: '装置', en: 'device' });
    case 'addStation':
    case 'editStation':
    case 'deleteStation':
      return say({ ja: 'ステーション', en: 'station' });
    case 'setStationSelection':
      return say({ ja: 'ステーションの選び方', en: 'how stations are chosen' });
    case 'addWorkSize':
    case 'deleteWorkSize':
      return say({ ja: 'ワークのサイズ', en: 'workpiece size' });
    case 'addFrameType':
    case 'deleteFrameType':
      return say({ ja: 'フレームの種類', en: 'frame type' });
    case 'addDeviceWork':
    case 'editDeviceWork':
    case 'deleteDeviceWork':
      return say({ ja: '装置のワークの設定', en: 'device workpiece settings' });
    case 'addLoader':
    case 'editLoader':
    case 'deleteLoader':
      return say({ ja: 'ローダー', en: 'loader' });
    case 'addRecipe':
    case 'editRecipe':
    case 'deleteRecipe':
      return say({ ja: 'レシピ', en: 'recipe' });
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

