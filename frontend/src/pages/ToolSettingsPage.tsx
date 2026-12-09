import { useState, type ReactNode } from 'react';
import {
  deviceDeleteBlockedReason,
  deviceDraftOf,
  deviceProblem,
  draftSlotRanks,
  slotRankKey,
  withoutStocker,
  idProblem,
  kindName,
  panelChoices,
  processKindDeleteBlockedReason,
  processKindProblem,
  removeIdBlockedReason,
  stationDeleteBlockedReason,
  stationProblem,
  varietyDeleteBlockedReason,
  varietyKindChoices,
  varietyProblem,
  type ConsumableKindConfig,
  type DeviceConfig,
  type KindDraft,
  type KindSetup,
  type PlateTypeConfig,
  kindDraftOf,
  kindProblem,
  kindSetupOf,
  nameOnlyProblem,
  deviceWorkProblem,
  loaderProblem,
  recipeProblems,
  workFormName,
  type RecipeConfig,
  type RecipeStepDevice,
  type LoaderConfig,
  type LoaderDraft,
  type LoaderToSave,
  WORK_FORMS,
  type DeviceWorkDraft,
  type DeviceWorkSetting,
  type WorkForm,
  plateTypeDeleteBlockedReason,
  plateTypeProblem,
  type DeviceDraft,
  type SlotRank,
  type ProcessKind,
  type StationConfig,
  type StationDraft,
  type StationSelection,
  STATION_SELECTIONS,
  type Variety,
} from '../features/tool/config';
import type { DesignationSource, WorkCarriers } from '../features/tool/api/configurationSnapshot';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { Choice, darkButton, field, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField, th } from '../shared/components/forms';
import { byIdNumber } from '../shared/utils/listing';
import type { Permission, Permissions } from '../features/auth/permissions';

export interface ToolSettingsPageProps {
  readonly processKinds: readonly ProcessKind[];
  /** 消耗品の種類（品種を加えるときに選ぶ。設定を決めたものだけ選べる）。 */
  readonly kinds: readonly ConsumableKindConfig[];
  /** プレートの種類。 */
  readonly plateTypes: readonly PlateTypeConfig[];
  /** プレートを運ぶキャリアの種類（まだ決めていなければ null）。 */
  readonly plateCarrier: string | null;
  readonly varieties: readonly Variety[];
  readonly devices: readonly DeviceConfig[];
  readonly stations: readonly StationConfig[];
  /** 届ける元のステーションの選び方。 */
  readonly stationSelection: StationSelection;
  /** ワークのサイズの名前（名前の順）。 */
  readonly workSizes: readonly string[];
  /** フレームの種類の名前（名前の順）。 */
  readonly frameTypes: readonly string[];
  /** 装置のワークの設定（これがある装置が、ワークを扱う装置）。 */
  readonly deviceWorkSettings: readonly DeviceWorkSetting[];
  /** ローダー（シリアルナンバーの順）。 */
  readonly loaders: readonly LoaderConfig[];
  /** レシピ（名前の順）。 */
  readonly recipes: readonly RecipeConfig[];
  /** ワークの形ごとの、運ぶキャリアの種類。 */
  readonly workCarriers: WorkCarriers;
  /** 入庫したワークに指定するのはだれか。 */
  readonly workDesignationSource: DesignationSource;
  /** 公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）。 */
  readonly transferPanels: readonly string[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（変えられない）。 */
  readonly offline: boolean;
  /**
   * 加工の種類、品種、ID の対応、装置、ステーションをサーバーへ送る。断られたら、その理由の文を返す（受け付けたら null）。
   * original は直す前の名前（加えるときは null）。
   */
  readonly onAddProcessKind: (name: string) => Promise<string | null>;
  readonly onDeleteProcessKind: (name: string) => Promise<string | null>;
  readonly onSaveKind: (kind: string, setup: KindSetup) => Promise<string | null>;
  readonly onSavePlateType: (original: string | null, plate: { readonly id: string; readonly capacity: number }) => Promise<string | null>;
  readonly onDeletePlateType: (id: string) => Promise<string | null>;
  readonly onSetPlateCarrier: (carrier: string) => Promise<string | null>;
  readonly onSetWorkCarrier: (form: 'framed' | 'bare', carrier: string) => Promise<string | null>;
  readonly onSetDesignationSource: (source: DesignationSource) => Promise<string | null>;
  readonly onSaveVariety: (original: string | null, variety: { readonly name: string; readonly kind: string }) => Promise<string | null>;
  readonly onDeleteVariety: (name: string) => Promise<string | null>;
  readonly onAddId: (variety: string, id: string) => Promise<string | null>;
  readonly onRemoveId: (variety: string, id: string) => Promise<string | null>;
  readonly onSaveDevice: (original: string | null, device: DeviceToSave) => Promise<string | null>;
  readonly onDeleteDevice: (id: string) => Promise<string | null>;
  readonly onSaveStation: (original: string | null, station: StationDraft) => Promise<string | null>;
  readonly onDeleteStation: (id: string) => Promise<string | null>;
  readonly onSetStationSelection: (rule: StationSelection) => Promise<string | null>;
  readonly onAddWorkSize: (name: string) => Promise<string | null>;
  readonly onDeleteWorkSize: (name: string) => Promise<string | null>;
  readonly onAddFrameType: (name: string) => Promise<string | null>;
  readonly onDeleteFrameType: (name: string) => Promise<string | null>;
  /** 装置のワークの設定を決める（existing が false）か、変える（true）。 */
  readonly onSaveDeviceWork: (existing: boolean, setting: DeviceWorkSetting) => Promise<string | null>;
  readonly onDeleteDeviceWork: (device: string) => Promise<string | null>;
  /** ローダーを加える（existing が false）か、変える（true）。 */
  readonly onSaveLoader: (existing: boolean, loader: LoaderToSave) => Promise<string | null>;
  readonly onDeleteLoader: (id: string) => Promise<string | null>;
  /** レシピを加える（existing が false）か、直す（true）。 */
  readonly onSaveRecipe: (existing: boolean, recipe: RecipeConfig) => Promise<string | null>;
  readonly onDeleteRecipe: (id: string) => Promise<string | null>;
}

type Tab = 'process' | 'kind' | 'plate' | 'variety' | 'device' | 'station' | 'deviceWork' | 'loader' | 'recipe' | 'workSize' | 'frameType';

const TABS: readonly (readonly [Tab, string])[] = [
  ['process', '加工の種類'],
  ['kind', '消耗品の種類'],
  ['plate', 'プレートの種類'],
  ['variety', '品種'],
  ['device', '装置'],
  ['station', 'ステーション'],
  ['deviceWork', '装置のワーク'],
  ['loader', 'ローダー'],
  ['recipe', 'レシピ'],
  ['workSize', 'ワークのサイズ'],
  ['frameType', 'フレームの種類'],
];

type Dialog =
  | { readonly kind: 'process' }
  | { readonly kind: 'name'; readonly what: string; readonly existing: readonly string[]; readonly save: (name: string) => Promise<string | null> }
  | { readonly kind: 'deviceWork'; readonly device: string; readonly target: DeviceWorkSetting | null }
  | { readonly kind: 'removeDeviceWork'; readonly device: string }
  | { readonly kind: 'loader'; readonly target: LoaderConfig | null }
  | { readonly kind: 'recipe'; readonly target: RecipeConfig | null }
  | { readonly kind: 'consumableKind'; readonly target: ConsumableKindConfig }
  | { readonly kind: 'plate'; readonly target: PlateTypeConfig | null }
  | { readonly kind: 'variety'; readonly target: Variety | null }
  | { readonly kind: 'ids'; readonly target: string }
  | { readonly kind: 'device'; readonly target: DeviceConfig | null }
  | { readonly kind: 'station'; readonly target: StationConfig | null }
  | { readonly kind: 'delete'; readonly what: string; readonly name: string; readonly run: () => void };

/** タブごとの、加える・変える・消すの権限（ない操作は null）。 */
const TAB_PERMISSIONS: Readonly<Record<Tab, { readonly add: Permission | null; readonly edit: Permission | null; readonly delete: Permission | null }>> = {
  process: { add: 'processTypeAdd', edit: null, delete: 'processTypeDelete' },
  kind: { add: null, edit: 'kindEdit', delete: null },
  plate: { add: 'plateTypeAdd', edit: 'plateTypeEdit', delete: 'plateTypeDelete' },
  variety: { add: 'varietyAdd', edit: 'varietyEdit', delete: 'varietyDelete' },
  device: { add: 'equipmentAdd', edit: 'equipmentEdit', delete: 'equipmentDelete' },
  station: { add: 'stationAdd', edit: 'stationEdit', delete: 'stationDelete' },
  deviceWork: { add: 'deviceWorkSettingAdd', edit: 'deviceWorkSettingEdit', delete: 'deviceWorkSettingDelete' },
  loader: { add: 'loaderAdd', edit: 'loaderEdit', delete: 'loaderDelete' },
  recipe: { add: 'recipeAdd', edit: 'recipeEdit', delete: 'recipeDelete' },
  workSize: { add: 'workSizeAdd', edit: null, delete: 'workSizeDelete' },
  frameType: { add: 'frameTypeAdd', edit: null, delete: 'frameTypeDelete' },
};

const NO_PERMISSION = 'このタブで許可されている構成操作はありません。';
const OFFLINE = 'サーバーとつながっていないので、消耗品の構成を加えたり変えたりできません。';
const num = 'font-number text-[17px] font-semibold';

/** 消耗品の構成（docs/screens.md の「8 消耗品の構成」）。加工の種類、品種、装置、ステーションを登録する。 */
export function ToolSettingsPage(props: ToolSettingsPageProps) {
  const [tab, setTab] = useState<Tab>('process');
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const actions = TAB_PERMISSIONS[tab];
  const canAdd = actions.add !== null && props.permissions.has(actions.add);
  const canEdit = actions.edit !== null && props.permissions.has(actions.edit);
  const canDelete = actions.delete !== null && props.permissions.has(actions.delete);
  const canAddId = props.permissions.has('arrivalAdd');
  const canRemoveId = props.permissions.has('arrivalRemove');
  const canSetSelection = props.permissions.has('stationSelection');
  const allowed = canAdd || canEdit || canDelete || (tab === 'variety' && (canAddId || canRemoveId)) || (tab === 'station' && canSetSelection);
  const blocked = allowed ? null : NO_PERMISSION;
  const close = () => setDialog(null);
  const usedPanels = [...props.devices.map((d) => d.panel), ...props.stations.map((s) => s.panel), ...props.loaders.map((l) => l.panel)];
  const askDelete = (what: string, name: string, run: () => void) => setDialog({ kind: 'delete', what, name, run });
  // サーバーへ送る。送って結果を待つあいだは押せなくし、断られたら理由を出す（次に送ったら消す）
  const [sending, setSending] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const send = async (operation: () => Promise<string | null>) => {
    setSending(true);
    setNotice(null);
    try {
      setNotice(await operation());
    } finally {
      setSending(false);
    }
  };
  const noticeLine = notice !== null && (
    <p role="alert" className="m-0 text-sm font-bold text-attention">
      {notice}
    </p>
  );

  const serverEnabled = !props.offline && !sending;

  // 変えられないもの（加工の種類）は、onChange を null にして「変える」を出さない
  const rowActions = (reason: string | null, onChange: (() => void) | null, onDelete: (() => void) | null, extra?: ReactNode, changeLabel = '変える') => (
    <RowActions reason={serverEnabled && canDelete ? reason : null}>
      {extra}
      {onChange !== null && (
        <button type="button" disabled={!serverEnabled || !canEdit} onClick={onChange} className={plainButton}>
          {changeLabel}
        </button>
      )}
      {onDelete !== null && (
        <button type="button" disabled={!serverEnabled || !canDelete || reason !== null} onClick={onDelete} className={plainButton}>
          消す
        </button>
      )}
    </RowActions>
  );

  return (
    <>
      {blocked !== null && <p className="m-0 text-sm font-bold">{blocked}</p>}
      {blocked === null && props.offline && <p className="m-0 text-sm font-bold">{OFFLINE}</p>}
      <div role="tablist" aria-label="登録するもの" className="flex flex-wrap gap-1 border-b-2 border-line">
        {TABS.map(([key, label]) => (
          <button
            key={key}
            type="button"
            role="tab"
            aria-selected={tab === key}
            onClick={() => setTab(key)}
            className={`-mb-0.5 min-h-12 border-b-3 px-4.5 text-[15px] font-bold focus-visible:outline-3 focus-visible:outline-focus ${tab === key ? 'border-graphite text-graphite' : 'border-transparent text-ink-muted'}`}
          >
            {label}
          </button>
        ))}
      </div>

      {tab === 'process' && (
        <Table
          note="加工の種類は、名前だけを登録します。どの消耗品の種類（カッター、砥石、ピーラー）をどの加工の種類に入れるかは、消耗品の種類の設定で決めます。"
          addLabel="加工の種類を加える"
          allowed={canAdd && serverEnabled}
          onAdd={() => setDialog({ kind: 'process' })}
          columns={['加工の種類', '入れている消耗品の種類']}
          notice={noticeLine}
        >
          {props.processKinds.map((k) => (
            <tr key={k.name} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{k.name}</td>
              <td className={td}>{props.kinds.filter((c) => c.setup?.processKind === k.name).map((c) => c.name).join('、') || 'なし'}</td>
              <td className="px-3 py-1.5">
                {rowActions(
                  processKindDeleteBlockedReason(k.name, props.kinds),
                  null,
                  () => askDelete('加工の種類', k.name, () => void send(() => props.onDeleteProcessKind(k.name))),
                )}
              </td>
            </tr>
          ))}
        </Table>
      )}

      {tab === 'deviceWork' && (
        <div className="flex flex-col gap-2">
          <CarrierField
            label="フレームに載っているワークを運ぶキャリアの種類"
            missing="まだ決めていないので、フレームに載っているワークを運べません。"
            current={props.workCarriers.framed}
            disabled={!serverEnabled || !canEdit}
            onSave={(carrier) => void send(() => props.onSetWorkCarrier('framed', carrier))}
          />
          <CarrierField
            label="そのまま搬送するワークを運ぶキャリアの種類"
            missing="まだ決めていないので、そのまま搬送するワークを運べません。"
            current={props.workCarriers.bare}
            disabled={!serverEnabled || !canEdit}
            onSave={(carrier) => void send(() => props.onSetWorkCarrier('bare', carrier))}
          />
        </div>
      )}
      {tab === 'deviceWork' && (
        <Table
          note="ワークを扱う装置だけが、ワークの設定を持ちます。形は、フレームに載っているか、そのままかです。持てる数は、装置にあるワークすべてと、届ける途中のワークを数えます。装置そのものは、装置のタブで加えて消します。"
          addLabel={null}
          allowed={false}
          onAdd={() => undefined}
          columns={['装置', '受け取る形', '出す形', '持てる数']}
          notice={noticeLine}
        >
          {props.devices.map((d) => {
            const setting = props.deviceWorkSettings.find((w) => w.device === d.id) ?? null;
            return (
              <tr key={d.id} className="border-b border-disabled-border">
                <td className={`${td} font-bold`}>{d.id}</td>
                <td className={td}>{setting === null ? '扱わない' : workFormName(setting.input)}</td>
                <td className={td}>{setting === null ? '－' : workFormName(setting.output)}</td>
                <td className={`${td} ${num}`}>{setting === null ? '－' : setting.capacity}</td>
                <td className="px-3 py-1.5">
                  {setting === null ? (
                    <RowActions reason={null}>
                      <button
                        type="button"
                        disabled={!serverEnabled || !canAdd}
                        onClick={() => setDialog({ kind: 'deviceWork', device: d.id, target: null })}
                        className={plainButton}
                      >
                        決める
                      </button>
                    </RowActions>
                  ) : (
                    rowActions(
                      null,
                      () => setDialog({ kind: 'deviceWork', device: d.id, target: setting }),
                      null,
                      <button
                        type="button"
                        disabled={!serverEnabled || !canDelete}
                        onClick={() => setDialog({ kind: 'removeDeviceWork', device: d.id })}
                        className={plainButton}
                      >
                        外す
                      </button>,
                    )
                  )}
                </td>
              </tr>
            );
          })}
        </Table>
      )}

      {tab === 'loader' && (
        <Table
          note="ローダーは、ワークを入出庫する口です。入庫する形・出庫する形は、フレームに載っているか、そのままかです。出庫は、入庫したローダーへ戻します。"
          addLabel="ローダーを加える"
          allowed={canAdd && serverEnabled}
          onAdd={() => setDialog({ kind: 'loader', target: null })}
          columns={['ローダー', '受け渡しパネル', '入庫する形', '出庫する形', '置ける数']}
          notice={noticeLine}
        >
          {props.loaders.map((l) => (
            <tr key={l.id} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{l.id}</td>
              <td className={td}>{l.panel}</td>
              <td className={td}>{l.setting === null ? '設定がない' : workFormName(l.setting.input)}</td>
              <td className={td}>{l.setting === null ? '－' : workFormName(l.setting.output)}</td>
              <td className={`${td} ${num}`}>{l.setting === null ? '－' : l.setting.capacity}</td>
              <td className="px-3 py-1.5">
                {rowActions(
                  null,
                  () => setDialog({ kind: 'loader', target: l }),
                  () => askDelete('ローダー', l.id, () => void send(() => props.onDeleteLoader(l.id))),
                )}
              </td>
            </tr>
          ))}
        </Table>
      )}

      {tab === 'recipe' && (
        <div className="flex flex-col gap-1.5">
          <Choice
            label="入庫したワークに指定するのは"
            value={props.workDesignationSource === 'upstream' ? '上位システム' : '画面'}
            options={['画面', '上位システム']}
            unselected={false}
            disabled={!serverEnabled || !canEdit}
            onChange={(source) => void send(() => props.onSetDesignationSource(source === '上位システム' ? 'upstream' : 'screen'))}
          />
          <p className="m-0 text-[13px] text-ink-muted">入庫したワークにレシピ・サイズ・優先度を指定するのは、現場ごとに画面か上位システムのどちらか1つです。上位システムにすると、「ワーク」の画面では指定できません。</p>
        </div>
      )}
      {tab === 'recipe' && (
        <Table
          note="レシピは、ワークを運ぶ装置の順と、装置ごとのデバイスデータの名前です。工程には、ワークを扱う装置で、装置の種類が同じものだけを並べられます。前の工程の装置が出す形と、次の工程の装置が受け取る形が合わないレシピは保存できません。直しても、加工の途中のワークは入庫したときのレシピのままです。"
          addLabel="レシピを加える"
          allowed={canAdd && serverEnabled}
          onAdd={() => setDialog({ kind: 'recipe', target: null })}
          columns={['レシピ', '工程']}
          notice={noticeLine}
        >
          {props.recipes.map((r) => (
            <tr key={r.id} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{r.id}</td>
              <td className={td}>{r.steps.map((step, i) => `${i + 1}. ${step.map((d) => d.device).join('・')}`).join(' → ')}</td>
              <td className="px-3 py-1.5">
                {rowActions(
                  null,
                  () => setDialog({ kind: 'recipe', target: r }),
                  () => askDelete('レシピ', r.id, () => void send(() => props.onDeleteRecipe(r.id))),
                )}
              </td>
            </tr>
          ))}
        </Table>
      )}

      {(tab === 'workSize' || tab === 'frameType') &&
        (() => {
          const what = tab === 'workSize' ? 'ワークのサイズ' : 'フレームの種類';
          const names = tab === 'workSize' ? props.workSizes : props.frameTypes;
          const add = tab === 'workSize' ? props.onAddWorkSize : props.onAddFrameType;
          const remove = tab === 'workSize' ? props.onDeleteWorkSize : props.onDeleteFrameType;
          return (
            <Table
              note={
                tab === 'workSize'
                  ? 'ワークのサイズは、名前だけを登録します。入庫のときに選びます。サイズで、使える装置やローダーは変わりません。'
                  : 'フレームの種類は、名前だけを登録します。'
              }
              addLabel={`${what}を加える`}
              allowed={canAdd && serverEnabled}
              onAdd={() => setDialog({ kind: 'name', what, existing: names, save: add })}
              columns={[what]}
              notice={noticeLine}
            >
              {names.map((name) => (
                <tr key={name} className="border-b border-disabled-border">
                  <td className={`${td} font-bold`}>{name}</td>
                  <td className="px-3 py-1.5">{rowActions(null, null, () => askDelete(what, name, () => void send(() => remove(name))))}</td>
                </tr>
              ))}
            </Table>
          );
        })()}

      {tab === 'kind' && (
        <Table
          note="運び方は、消耗品の種類で決まります（設定では変えません）。プレート搬送はプレートの種類を、専用 AGV 搬送はキャリアの種類とキャリアに入る個数を決めます。決めていない消耗品の種類は使いません（品種を加えられません）。"
          addLabel={null}
          allowed={false}
          onAdd={() => undefined}
          columns={['消耗品の種類', '加工の種類', '運び方', 'プレートの種類', 'キャリアの種類', 'キャリアに入る個数']}
          notice={noticeLine}
        >
          {props.kinds.map((k) => (
            <tr key={k.id} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{k.name}</td>
              <td className={td}>{k.setup?.processKind ?? 'まだ決めていない'}</td>
              <td className={td}>{k.carriage === 'plate' ? 'プレート搬送' : '専用 AGV 搬送'}</td>
              <td className={td}>{k.setup?.carriage === 'plate' ? k.setup.plate : '－'}</td>
              <td className={td}>{k.setup?.carriage === 'carrier' ? k.setup.carrier : '－'}</td>
              <td className={`${td} ${num}`}>{k.setup?.carriage === 'carrier' ? k.setup.capacity : '－'}</td>
              <td className="px-3 py-1.5">
                {rowActions(null, () => setDialog({ kind: 'consumableKind', target: k }), null, undefined, k.setup === null ? '決める' : '変える')}
              </td>
            </tr>
          ))}
        </Table>
      )}

      {tab === 'plate' && (
        <CarrierField
          label="プレートを運ぶキャリアの種類"
          missing="まだ決めていないので、プレートの搬送を頼めません。"
          current={props.plateCarrier}
          disabled={!serverEnabled || !canEdit}
          onSave={(carrier) => void send(() => props.onSetPlateCarrier(carrier))}
        />
      )}
      {tab === 'plate' && (
        <Table
          note="1枚のプレートに載る個数は、プレートの種類で決まります（どの品種でも同じ）。兼用 AGV のキャリアには、プレートが1枚入ります。"
          addLabel="プレートの種類を加える"
          allowed={canAdd && serverEnabled}
          onAdd={() => setDialog({ kind: 'plate', target: null })}
          columns={['プレートの種類', '使う消耗品の種類', '1枚に載る個数', 'ステーションの空のプレート']}
          notice={noticeLine}
        >
          {props.plateTypes.map((p) => (
            <tr key={p.id} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{p.id}</td>
              <td className={td}>{p.usedBy.map((k) => kindName(k, props.kinds)).join('、') || 'なし'}</td>
              <td className={`${td} ${num}`}>{p.capacity}</td>
              <td className={td}>{p.emptyPlates.map((e) => `${e.station}：${e.count}枚`).join('、') || '－'}</td>
              <td className="px-3 py-1.5">
                {rowActions(
                  plateTypeDeleteBlockedReason(p, props.kinds),
                  () => setDialog({ kind: 'plate', target: p }),
                  () => askDelete('プレートの種類', p.id, () => void send(() => props.onDeletePlateType(p.id))),
                )}
              </td>
            </tr>
          ))}
        </Table>
      )}

      {tab === 'variety' && (
        <Table
          note="品種の間に互換性はありません。ステーションで読んだ ID をどの品種にするか（ID と品種の対応）を、前もって登録しておきます。"
          addLabel="品種を加える"
          allowed={canAdd && serverEnabled}
          onAdd={() => setDialog({ kind: 'variety', target: null })}
          columns={['品種', '消耗品の種類', '対応させた ID']}
          notice={noticeLine}
        >
          {[...props.varieties]
            .sort((a, b) => byIdNumber(a.name, b.name))
            .map((v) => (
              <tr key={v.name} className="border-b border-disabled-border">
                <td className={`${td} font-bold`}>{v.name}</td>
                <td className={td}>{kindName(v.kind, props.kinds)}</td>
                <td className={`${td} ${num}`}>{v.ids.length}</td>
                <td className="px-3 py-1.5">
                  {rowActions(
                    varietyDeleteBlockedReason(v),
                    () => setDialog({ kind: 'variety', target: v }),
                    () => askDelete('品種', v.name, () => void send(() => props.onDeleteVariety(v.name))),
                    <button type="button" disabled={!serverEnabled || !(canAddId || canRemoveId)} onClick={() => setDialog({ kind: 'ids', target: v.name })} className={plainButton}>
                      ID の対応
                    </button>,
                  )}
                </td>
              </tr>
            ))}
        </Table>
      )}

      {tab === 'device' && (
        <Table
          note="装置ごとに、受け渡しパネルと、スロットのストッカー（ピーラー）か、プレートの置き場所の枚数（カッター・砥石）を決めます。ワークだけを扱う装置は、どちらもなくてかまいません。1台に両方あってもかまいません。"
          addLabel="装置を加える"
          allowed={canAdd && serverEnabled}
          onAdd={() => setDialog({ kind: 'device', target: null })}
          columns={['装置', '装置の種類', '受け渡しパネル', 'スロットのストッカー', 'プレートの置き場所', '入れるスロットの優先順位']}
          notice={noticeLine}
        >
          {[...props.devices]
            .sort((a, b) => byIdNumber(a.id, b.id))
            .map((d) => (
              <tr key={d.id} className="border-b border-disabled-border">
                <td className={`${td} font-number text-[17px] font-bold`}>{d.id}</td>
                <td className={td}>{d.kind === '' ? '－' : d.kind}</td>
                <td className={td}>{d.panel}</td>
                <td className={td}>{d.slots.map((n, i) => `ストッカー${i + 1}：スロット ${n}`).join('、') || '－'}</td>
                <td className={td}>{d.platePlaces === 0 ? '－' : `${d.platePlaces}枚`}</td>
                <td className={td}>{ranksText(d)}</td>
                <td className="px-3 py-1.5">
                  {rowActions(
                    deviceDeleteBlockedReason(d, props.deviceWorkSettings.some((w) => w.device === d.id)),
                    () => setDialog({ kind: 'device', target: d }),
                    () => askDelete('装置', d.id, () => void send(() => props.onDeleteDevice(d.id))),
                  )}
                </td>
              </tr>
            ))}
        </Table>
      )}

      {tab === 'station' && (
        <div className="flex flex-col gap-1.5">
          <Choice
            label="届ける元のステーションの選び方"
            value={props.stationSelection}
            options={STATION_SELECTIONS}
            unselected={false}
            disabled={!serverEnabled || !canSetSelection}
            onChange={(rule) => void send(() => props.onSetStationSelection(rule as StationSelection))}
          />
          <p className="m-0 text-[13px] text-ink-muted">同じ品種が複数のステーションにあるとき、どのステーションから届けるかを決めます。そのステーションが扱える消耗品の種類だけを候補にします。</p>
        </div>
      )}
      {tab === 'station' && (
        <Table
          note="ステーションの仕様が決まるまでは、スペースの数は扱いません。"
          addLabel="ステーションを加える"
          allowed={canAdd && serverEnabled}
          onAdd={() => setDialog({ kind: 'station', target: null })}
          columns={['ステーション', '受け渡しパネル', '扱える消耗品の種類']}
          notice={noticeLine}
        >
          {[...props.stations]
            .sort((a, b) => byIdNumber(a.id, b.id))
            .map((s) => (
              <tr key={s.id} className="border-b border-disabled-border">
                <td className={`${td} font-number text-[17px] font-bold`}>{s.id}</td>
                <td className={td}>{s.panel}</td>
                <td className={td}>{s.kinds.map((k) => kindName(k, props.kinds)).join('、')}</td>
                <td className="px-3 py-1.5">
                  {rowActions(
                    stationDeleteBlockedReason(s),
                    () => setDialog({ kind: 'station', target: s }),
                    () => askDelete('ステーション', s.id, () => void send(() => props.onDeleteStation(s.id))),
                  )}
                </td>
              </tr>
            ))}
        </Table>
      )}

      {dialog?.kind === 'delete' && canDelete && serverEnabled && (
        <ConfirmDialog
          title={`${dialog.name} を消しますか？`}
          body={`この${dialog.what}の登録を消します。消した登録は、元に戻せません。`}
          confirmLabel={`${dialog.what}を消す`}
          tone="danger"
          onConfirm={() => {
            dialog.run();
            close();
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'process' && serverEnabled && canAdd && (
        <ProcessKindDialog
          existing={props.processKinds.map((k) => k.name)}
          onSave={(name) => {
            close();
            void send(() => props.onAddProcessKind(name));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'deviceWork' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <DeviceWorkDialog
          device={dialog.device}
          target={dialog.target}
          onSave={(setting) => {
            const existing = dialog.target !== null;
            close();
            void send(() => props.onSaveDeviceWork(existing, setting));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'loader' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <LoaderDialog
          target={dialog.target}
          existing={props.loaders.map((l) => l.id)}
          panels={panelChoices(props.transferPanels, usedPanels, dialog.target?.panel ?? null)}
          onSave={(loader) => {
            const existing = dialog.target !== null;
            close();
            void send(() => props.onSaveLoader(existing, loader));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'recipe' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <RecipeDialog
          target={dialog.target}
          existing={props.recipes.map((r) => r.id)}
          devices={props.devices}
          settings={props.deviceWorkSettings}
          onSave={(recipe) => {
            const existing = dialog.target !== null;
            close();
            void send(() => props.onSaveRecipe(existing, recipe));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'removeDeviceWork' && serverEnabled && canDelete && (
        <ConfirmDialog
          title={`${dialog.device} のワークの設定を外しますか？`}
          body="外すと、この装置はワークを扱わなくなります（レシピに使えなくなります）。"
          confirmLabel="ワークの設定を外す"
          tone="danger"
          onConfirm={() => {
            const device = dialog.device;
            close();
            void send(() => props.onDeleteDeviceWork(device));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'name' && serverEnabled && canAdd && (
        <NameDialog
          what={dialog.what}
          existing={dialog.existing}
          onSave={(name) => {
            const save = dialog.save;
            close();
            void send(() => save(name));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'consumableKind' && serverEnabled && canEdit && (
        <KindDialog
          kind={dialog.target}
          processKinds={props.processKinds.map((p) => p.name)}
          plateTypes={props.plateTypes.map((p) => p.id)}
          onSave={(setup) => {
            const id = dialog.target.id;
            close();
            void send(() => props.onSaveKind(id, setup));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'plate' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <PlateTypeDialog
          target={dialog.target}
          existing={props.plateTypes.map((p) => p.id)}
          onSave={(plate) => {
            const original = dialog.target?.id ?? null;
            close();
            void send(() => props.onSavePlateType(original, plate));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'variety' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <VarietyDialog
          target={dialog.target}
          existing={props.varieties.map((v) => v.name)}
          kinds={varietyKindChoices(props.kinds)}
          onSave={(v) => {
            const original = dialog.target?.name ?? null;
            close();
            void send(() => props.onSaveVariety(original, v));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'ids' && (
        <IdsDialog
          variety={dialog.target}
          varieties={props.varieties}
          canAdd={serverEnabled && canAddId}
          canRemove={serverEnabled && canRemoveId}
          notice={noticeLine}
          onAdd={(variety, id) => void send(() => props.onAddId(variety, id))}
          onRemove={(variety, id) => void send(() => props.onRemoveId(variety, id))}
          onClose={close}
        />
      )}
      {dialog?.kind === 'device' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <DeviceDialog
          target={dialog.target}
          existing={props.devices.map((d) => d.id)}
          panels={panelChoices(props.transferPanels, usedPanels, dialog.target?.panel ?? null)}
          onSave={(d) => {
            const original = dialog.target?.id ?? null;
            close();
            void send(() => props.onSaveDevice(original, d));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'station' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <StationDialog
          target={dialog.target}
          existing={props.stations.map((s) => s.id)}
          panels={panelChoices(props.transferPanels, usedPanels, dialog.target?.panel ?? null)}
          kinds={props.kinds}
          onSave={(s) => {
            const original = dialog.target?.id ?? null;
            close();
            void send(() => props.onSaveStation(original, s));
          }}
          onCancel={close}
        />
      )}
    </>
  );
}

function Table({
  note: text,
  addLabel,
  allowed,
  onAdd,
  columns,
  notice,
  children,
}: {
  readonly note: string;
  /** 加えるボタンの文字（加えられないタブは null）。 */
  readonly addLabel: string | null;
  readonly allowed: boolean;
  readonly onAdd: () => void;
  readonly columns: readonly string[];
  /** 断られた理由など、表の上に出す知らせ。 */
  readonly notice?: ReactNode;
  readonly children: ReactNode;
}) {
  return (
    <section className={section}>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="m-0 max-w-[70ch] text-sm text-ink-muted">{text}</p>
        {addLabel !== null && (
          <button type="button" disabled={!allowed} onClick={onAdd} className={plainButton}>
            {addLabel}
          </button>
        )}
      </div>
      {notice}
      <div className="relative overflow-x-auto">
        <table className="w-full min-w-[720px] border-collapse text-sm">
          <thead>
            <tr>
              {columns.map((c) => (
                <th key={c} scope="col" className={th}>
                  {c}
                </th>
              ))}
              <th scope="col" className={th}>
                <span className="sr-only">操作</span>
              </th>
            </tr>
          </thead>
          <tbody>{children}</tbody>
        </table>
      </div>
    </section>
  );
}

/** 運ぶキャリアの種類（1つだけ。プレート、ワークの形ごと）。入れて「決める」で保存する。missing は、まだ決めていないときの知らせ。 */
function CarrierField({
  label,
  missing,
  current,
  disabled,
  onSave,
}: {
  readonly label: string;
  readonly missing: string;
  readonly current: string | null;
  readonly disabled: boolean;
  readonly onSave: (carrier: string) => void;
}) {
  const [draft, setDraft] = useState(current ?? '');
  const trimmed = draft.trim();
  return (
    <div className="flex flex-wrap items-end gap-2">
      <div className="min-w-0 flex-1">
        <TextField label={label} value={draft} onChange={setDraft} />
      </div>
      <button type="button" disabled={disabled || trimmed === '' || trimmed === current} onClick={() => onSave(trimmed)} className={plainButton}>
        決める
      </button>
      {current === null && <p className="m-0 w-full text-[13px] font-bold text-attention">{missing}</p>}
    </div>
  );
}

function KindDialog({
  kind,
  processKinds,
  plateTypes,
  onSave,
  onCancel,
}: {
  readonly kind: ConsumableKindConfig;
  readonly processKinds: readonly string[];
  readonly plateTypes: readonly string[];
  readonly onSave: (setup: KindSetup) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState<KindDraft>(() => kindDraftOf(kind));
  const problem = kindProblem(draft, kind);
  return (
    <FormDialog title={`${kind.name} の設定`} onCancel={onCancel}>
      <Choice label="加工の種類" value={draft.processKind} options={processKinds} onChange={(processKind) => setDraft((d) => ({ ...d, processKind }))} />
      {kind.hasVarieties && kind.setup !== null && <p className="m-0 text-[13px] text-ink-muted">品種があるあいだは、加工の種類を変えられません。</p>}
      {kind.carriage === 'plate' ? (
        <Choice label="プレートの種類" value={draft.plate} options={plateTypes} onChange={(plate) => setDraft((d) => ({ ...d, plate }))} />
      ) : (
        <>
          <TextField label="キャリアの種類" value={draft.carrier} onChange={(carrier) => setDraft((d) => ({ ...d, carrier }))} />
          <TextField label="キャリアに入る個数" numeric value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
        </>
      )}
      <FormFooter problem={problem} saveLabel="消耗品の種類の設定を保存する" onCancel={onCancel} onSave={() => onSave(kindSetupOf(draft, kind))} />
    </FormDialog>
  );
}

function PlateTypeDialog({
  target,
  existing,
  onSave,
  onCancel,
}: {
  readonly target: PlateTypeConfig | null;
  readonly existing: readonly string[];
  readonly onSave: (plate: { readonly id: string; readonly capacity: number }) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState({ id: target?.id ?? '', capacity: target === null ? '' : String(target.capacity) });
  const problem = plateTypeProblem(draft, existing, target);
  return (
    <FormDialog title={target === null ? 'プレートの種類を加える' : `${target.id} を変える`} onCancel={onCancel}>
      {target === null && <TextField label="プレートの種類の名前" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <TextField label="1枚に載る個数" numeric value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter problem={problem} saveLabel="プレートの種類を保存する" onCancel={onCancel} onSave={() => onSave({ id: draft.id.trim(), capacity: Number(draft.capacity) })} />
    </FormDialog>
  );
}

function ProcessKindDialog({
  existing,
  onSave,
  onCancel,
}: {
  readonly existing: readonly string[];
  readonly onSave: (name: string) => void;
  readonly onCancel: () => void;
}) {
  const [name, setName] = useState('');
  const problem = processKindProblem(name, existing);
  return (
    <FormDialog title="加工の種類を加える" onCancel={onCancel}>
      <TextField label="加工の種類の名前" value={name} onChange={setName} />
      <FormFooter problem={problem} saveLabel="加工の種類を保存する" onCancel={onCancel} onSave={() => onSave(name.trim())} />
    </FormDialog>
  );
}

/** レシピを作る・直す。工程を足して、工程ごとに装置とデバイスデータの名前を並べる。合わないところは、工程ごとに出す。 */
function RecipeDialog({
  target,
  existing,
  devices,
  settings,
  onSave,
  onCancel,
}: {
  readonly target: RecipeConfig | null;
  readonly existing: readonly string[];
  readonly devices: readonly DeviceConfig[];
  readonly settings: readonly DeviceWorkSetting[];
  readonly onSave: (recipe: RecipeConfig) => void;
  readonly onCancel: () => void;
}) {
  const blank: RecipeStepDevice = { device: '', data: '' };
  const [id, setId] = useState(target?.id ?? '');
  const [steps, setSteps] = useState<readonly (readonly RecipeStepDevice[])[]>(target?.steps ?? [[blank]]);
  const draft = { id: id.trim(), steps: steps.map((step) => step.map((d) => ({ device: d.device, data: d.data.trim() }))) };
  const problems = recipeProblems(draft, existing, target === null, settings, devices);
  // 選べるのは、ワークを扱う装置（シリアルナンバーの順）
  const choices = settings.map((s) => s.device).sort((a, b) => a.localeCompare(b));
  const setStep = (i: number, next: readonly RecipeStepDevice[]) => setSteps((all) => all.map((s, k) => (k === i ? next : s)));
  return (
    <FormDialog title={target === null ? 'レシピを加える' : `${target.id} を直す`} onCancel={onCancel}>
      {target === null && <TextField label="レシピの名前" value={id} onChange={setId} />}
      {steps.map((step, i) => (
        <fieldset key={i} className="flex flex-col gap-2 rounded-md border border-line p-3">
          <legend className="px-1 text-sm font-bold">工程{i + 1}</legend>
          {step.map((d, j) => (
            <div key={j} className="flex flex-wrap items-end gap-2">
              <Choice
                label={`工程${i + 1} の装置${j + 1}`}
                value={d.device}
                options={choices}
                onChange={(device) => setStep(i, step.map((x, k) => (k === j ? { ...x, device } : x)))}
              />
              <TextField
                label={`工程${i + 1} の装置${j + 1} のデバイスデータの名前`}
                value={d.data}
                onChange={(data) => setStep(i, step.map((x, k) => (k === j ? { ...x, data } : x)))}
              />
              <button type="button" className={plainButton} disabled={step.length === 1} onClick={() => setStep(i, step.filter((_, k) => k !== j))}>
                この装置を外す
              </button>
            </div>
          ))}
          <div className="flex gap-2">
            <button type="button" className={plainButton} onClick={() => setStep(i, [...step, blank])}>
              装置を足す
            </button>
            <button type="button" className={plainButton} disabled={steps.length === 1} onClick={() => setSteps((all) => all.filter((_, k) => k !== i))}>
              この工程を外す
            </button>
          </div>
        </fieldset>
      ))}
      <button type="button" className={plainButton} onClick={() => setSteps((all) => [...all, [blank]])}>
        工程を足す
      </button>
      {problems.length > 1 && (
        <ul className="m-0 flex list-disc flex-col gap-1 pl-5 text-sm font-bold text-attention">
          {problems.map((p) => (
            <li key={p}>{p}</li>
          ))}
        </ul>
      )}
      <FormFooter problem={problems[0] ?? null} saveLabel="レシピを保存する" onCancel={onCancel} onSave={() => onSave(draft)} />
    </FormDialog>
  );
}

/** ローダーを加える・変える。形は既定の値を置かず、必ず選ぶ。置ける数は 1 から始める。シリアルナンバーは変えられない。 */
function LoaderDialog({
  target,
  existing,
  panels,
  onSave,
  onCancel,
}: {
  readonly target: LoaderConfig | null;
  readonly existing: readonly string[];
  readonly panels: readonly string[];
  readonly onSave: (loader: LoaderToSave) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState<LoaderDraft>(() =>
    target === null
      ? { id: '', panel: '', input: '', output: '', capacity: '1' }
      : {
          id: target.id,
          panel: target.panel,
          input: target.setting?.input ?? '',
          output: target.setting?.output ?? '',
          capacity: String(target.setting?.capacity ?? 1),
        },
  );
  const problem = loaderProblem(draft, existing, target === null);
  return (
    <FormDialog title={target === null ? 'ローダーを加える' : `${target.id} を変える`} onCancel={onCancel}>
      {target === null && <TextField label="ローダーのシリアルナンバー" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <Choice label="受け渡しパネル" value={draft.panel} options={panels} onChange={(panel) => setDraft((d) => ({ ...d, panel }))} />
      <Choice label="入庫する形" value={draft.input} options={WORK_FORMS} onChange={(input) => setDraft((d) => ({ ...d, input: input as WorkForm | '' }))} />
      <Choice label="出庫する形" value={draft.output} options={WORK_FORMS} onChange={(output) => setDraft((d) => ({ ...d, output: output as WorkForm | '' }))} />
      <TextField label="置ける数" value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter
        problem={problem}
        saveLabel="ローダーを保存する"
        onCancel={onCancel}
        onSave={() => {
          if (draft.input !== '' && draft.output !== '') {
            onSave({ id: draft.id.trim(), panel: draft.panel, input: draft.input, output: draft.output, capacity: Number(draft.capacity.trim()) });
          }
        }}
      />
    </FormDialog>
  );
}

/** 装置のワークの設定を決める・変える。形は既定の値を置かず、必ず選ぶ。持てる数は 1 から始める。 */
function DeviceWorkDialog({
  device,
  target,
  onSave,
  onCancel,
}: {
  readonly device: string;
  readonly target: DeviceWorkSetting | null;
  readonly onSave: (setting: DeviceWorkSetting) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState<DeviceWorkDraft>(
    target === null ? { input: '', output: '', capacity: '1' } : { input: target.input, output: target.output, capacity: String(target.capacity) },
  );
  const problem = deviceWorkProblem(draft);
  return (
    <FormDialog title={`${device} のワークの設定を${target === null ? '決める' : '変える'}`} onCancel={onCancel}>
      <Choice label="受け取る形" value={draft.input} options={WORK_FORMS} onChange={(input) => setDraft((d) => ({ ...d, input: input as WorkForm | '' }))} />
      <Choice label="出す形" value={draft.output} options={WORK_FORMS} onChange={(output) => setDraft((d) => ({ ...d, output: output as WorkForm | '' }))} />
      <TextField label="持てる数" value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter
        problem={problem}
        saveLabel="ワークの設定を保存する"
        onCancel={onCancel}
        onSave={() => {
          if (draft.input !== '' && draft.output !== '') {
            onSave({ device, input: draft.input, output: draft.output, capacity: Number(draft.capacity.trim()) });
          }
        }}
      />
    </FormDialog>
  );
}

/** 名前だけを登録するものを加える（ワークのサイズ、フレームの種類）。 */
function NameDialog({
  what,
  existing,
  onSave,
  onCancel,
}: {
  readonly what: string;
  readonly existing: readonly string[];
  readonly onSave: (name: string) => void;
  readonly onCancel: () => void;
}) {
  const [name, setName] = useState('');
  const problem = nameOnlyProblem(name, `${what}の名前`, existing);
  return (
    <FormDialog title={`${what}を加える`} onCancel={onCancel}>
      <TextField label={`${what}の名前`} value={name} onChange={setName} />
      <FormFooter problem={problem} saveLabel={`${what}を保存する`} onCancel={onCancel} onSave={() => onSave(name.trim())} />
    </FormDialog>
  );
}

function VarietyDialog({
  target,
  existing,
  kinds,
  onSave,
  onCancel,
}: {
  readonly target: Variety | null;
  readonly existing: readonly string[];
  /** 選べる消耗品の種類（ID と名前）。 */
  readonly kinds: readonly (readonly [string, string])[];
  readonly onSave: (variety: { readonly name: string; readonly kind: string }) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState({ name: target?.name ?? '', kind: target?.kind ?? '' });
  const problem = varietyProblem(draft, existing, target);
  return (
    <FormDialog title={target === null ? '品種を加える' : `${target.name} を変える`} onCancel={onCancel}>
      {target === null && <TextField label="品種の名前" value={draft.name} onChange={(name) => setDraft((d) => ({ ...d, name }))} />}
      <Choice label="消耗品の種類" value={draft.kind} options={kinds} onChange={(kind) => setDraft((d) => ({ ...d, kind }))} />
      <FormFooter
        problem={problem}
        saveLabel="品種を保存する"
        onCancel={onCancel}
        onSave={() => onSave({ name: draft.name.trim(), kind: draft.kind })}
      />
    </FormDialog>
  );
}

function IdsDialog({
  variety: name,
  varieties,
  canAdd,
  canRemove,
  notice,
  onAdd,
  onRemove,
  onClose,
}: {
  readonly variety: string;
  readonly varieties: readonly Variety[];
  readonly canAdd: boolean;
  readonly canRemove: boolean;
  /** 断られた理由。 */
  readonly notice: ReactNode;
  readonly onAdd: (variety: string, id: string) => void;
  readonly onRemove: (variety: string, id: string) => void;
  readonly onClose: () => void;
}) {
  const [id, setId] = useState('');
  const variety = varieties.find((v) => v.name === name);
  if (variety === undefined) {
    return null;
  }
  const problem = id.trim() === '' ? null : idProblem(id, varieties);
  return (
    <FormDialog title={`${name} の ID の対応`} onCancel={onClose}>
      <p className={note}>ステーションで読んだ ID が、ここにあれば、{name} の新品として入庫します。在庫にある ID は外せません。</p>
      <div className="flex items-end gap-2">
        <div className="flex-1">
          <TextField label="加える ID" value={id} onChange={setId} />
        </div>
        <button
          type="button"
          disabled={!canAdd || id.trim() === '' || problem !== null}
          onClick={() => {
            onAdd(name, id.trim());
            setId('');
          }}
          className={darkButton}
        >
          加える
        </button>
      </div>
      {problem !== null && <p className="m-0 text-sm text-ink-muted">{problem}</p>}
      {notice}
      {variety.ids.length === 0 ? (
        <p className="m-0 text-[15px] text-ink-muted">まだ ID を対応させていません。</p>
      ) : (
        <ul className="m-0 flex max-h-72 list-none flex-col overflow-y-auto p-0">
          {[...variety.ids].sort(byIdNumber).map((i) => {
            const reason = removeIdBlockedReason(variety, i);
            return (
              <li key={i} className="flex flex-wrap items-center justify-between gap-2 border-b border-disabled-border py-1.5">
                <span className="font-number text-[17px] font-semibold">{i}</span>
                <span className="flex items-center gap-2">
                  {reason !== null && <span className={note}>在庫にある</span>}
                  <button type="button" disabled={!canRemove || reason !== null} title={reason ?? undefined} onClick={() => onRemove(name, i)} className={plainButton}>
                    外す
                  </button>
                </span>
              </li>
            );
          })}
        </ul>
      )}
      <div className="flex justify-end">
        <button type="button" onClick={onClose} className={plainButton}>
          閉じる
        </button>
      </div>
    </FormDialog>
  );
}

/** 保存する装置の構成。 */
/** 送る装置の構成。 */
type DeviceToSave = { readonly id: string; readonly panel: string; readonly slots: readonly number[]; readonly slotRanks: readonly SlotRank[]; readonly platePlaces: number; readonly kind: string };

/** 入れるスロットの優先順位を、順位の順に文にする。 */
function ranksText(device: DeviceConfig): string {
  if (device.ranks.length === 0) {
    return '－';
  }
  return [...device.ranks]
    .sort((a, b) => a.rank - b.rank || a.stocker - b.stocker || a.slot - b.slot)
    .map((r) => `${r.rank}：ストッカー${r.stocker} のスロット${r.slot}`)
    .join('、');
}

function DeviceDialog({
  target,
  existing,
  panels,
  onSave,
  onCancel,
}: {
  readonly target: DeviceConfig | null;
  readonly existing: readonly string[];
  readonly panels: readonly string[];
  readonly onSave: (device: DeviceToSave) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState<DeviceDraft>(() => (target === null ? { id: '', panel: '', kind: '', slots: [''], places: '0', ranks: {} } : deviceDraftOf(target)));
  const problem = deviceProblem(draft, existing, target);
  const setSlot = (i: number, v: string) => setDraft((d) => ({ ...d, slots: d.slots.map((s, j) => (j === i ? v : s)) }));

  return (
    <FormDialog title={target === null ? '装置を加える' : `${target.id} を変える`} onCancel={onCancel}>
      {target === null && <TextField label="装置のシリアルナンバー" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <Choice label="受け渡しパネル" value={draft.panel} options={panels} onChange={(panel) => setDraft((d) => ({ ...d, panel }))} />
      <TextField label="装置の種類（空なら、シリアルナンバーの先頭の2文字）" value={draft.kind} onChange={(kind) => setDraft((d) => ({ ...d, kind }))} />
      <div className="flex flex-col gap-2">
        {draft.slots.map((s, i) => (
          <div key={i} className="flex items-end gap-2">
            <div className="flex-1">
              <TextField label={`ストッカー${i + 1} のスロットの数`} numeric value={s} onChange={(v) => setSlot(i, v)} />
            </div>
            <button
              type="button"
              aria-label={`ストッカー${i + 1} を外す`}
              disabled={false}
              onClick={() => setDraft((d) => withoutStocker(d, i))}
              className={plainButton}
            >
              外す
            </button>
          </div>
        ))}
      </div>
      <TextField label="プレートの置き場所の枚数" numeric value={draft.places} onChange={(places) => setDraft((d) => ({ ...d, places }))} />
      <SlotRankFields draft={draft} onChange={(key, rank) => setDraft((d) => ({ ...d, ranks: { ...d.ranks, [key]: rank } }))} />
      <div className="flex flex-col gap-2">
        <div>
          <button type="button" onClick={() => setDraft((d) => ({ ...d, slots: [...d.slots, ''] }))} className={plainButton}>
            ストッカーを加える
          </button>
        </div>
      </div>
      <FormFooter problem={problem} saveLabel="装置を保存する" onCancel={onCancel} onSave={() => onSave({ id: draft.id.trim(), panel: draft.panel, slots: draft.slots.map(Number), slotRanks: draftSlotRanks(draft), platePlaces: Number(draft.places), kind: draft.kind.trim() })} />
    </FormDialog>
  );
}

function StationDialog({
  target,
  existing,
  panels,
  kinds,
  onSave,
  onCancel,
}: {
  readonly target: StationConfig | null;
  readonly existing: readonly string[];
  readonly panels: readonly string[];
  /** 消耗品の種類（扱える種類の選択肢）。 */
  readonly kinds: readonly ConsumableKindConfig[];
  readonly onSave: (station: StationDraft) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState<StationDraft>({ id: target?.id ?? '', panel: target?.panel ?? '', kinds: target?.kinds ?? [] });
  const problem = stationProblem(draft, existing, target, kinds);
  const toggle = (id: string, on: boolean) =>
    setDraft((d) => ({ ...d, kinds: kinds.map((k) => k.id).filter((k) => (k === id ? on : d.kinds.includes(k))) }));
  return (
    <FormDialog title={target === null ? 'ステーションを加える' : `${target.id} を変える`} onCancel={onCancel}>
      {target === null && <TextField label="ステーションのシリアルナンバー" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <Choice label="受け渡しパネル" value={draft.panel} options={panels} onChange={(panel) => setDraft((d) => ({ ...d, panel }))} />
      <fieldset className="m-0 flex flex-col gap-1.5 border-0 p-0">
        <legend className="mb-1.5 text-sm font-bold">扱える消耗品の種類</legend>
        {kinds.map((k) => (
          <label key={k.id} className="flex min-h-11 items-center gap-2 text-[15px]">
            <input type="checkbox" className="size-5" checked={draft.kinds.includes(k.id)} onChange={(e) => toggle(k.id, e.target.checked)} />
            {k.name}
          </label>
        ))}
      </fieldset>
      <FormFooter problem={problem} saveLabel="ステーションを保存する" onCancel={onCancel} onSave={() => onSave({ id: draft.id.trim(), panel: draft.panel, kinds: draft.kinds })} />
    </FormDialog>
  );
}

/** スロットごとの、入れる優先順位の入力欄（空なら設定しない）。スロットの数が決まったストッカーだけ出す。 */
function SlotRankFields({ draft, onChange }: { readonly draft: DeviceDraft; readonly onChange: (key: string, rank: string) => void }) {
  const stockers = draft.slots.map((s, i) => ({ stocker: i + 1, count: /^\d+$/.test(s.trim()) ? Number(s) : 0 })).filter((s) => s.count > 0);
  if (stockers.length === 0) {
    return null;
  }
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="text-sm font-bold">入れるスロットの優先順位</legend>
      <p className={note}>届けた消耗品は、順位の小さいスロットから入れます。空のスロットは、順位を入れたスロットのあとに、番号の順で使います。</p>
      {stockers.map(({ stocker, count }) => (
        <div key={stocker} className="flex flex-wrap items-center gap-2">
          <span className="w-24 text-sm">ストッカー{stocker}</span>
          {Array.from({ length: count }, (_, j) => {
            const key = slotRankKey(stocker, j + 1);
            return (
              <label key={key} className="flex items-center gap-1 text-sm">
                {j + 1}
                <input
                  aria-label={`ストッカー${stocker} のスロット${j + 1} の順位`}
                  type="number"
                  inputMode="numeric"
                  step={1}
                  min={1}
                  value={draft.ranks[key] ?? ''}
                  onChange={(e) => onChange(key, e.target.value)}
                  className={`${field} w-16 font-number text-[17px] font-semibold`}
                />
              </label>
            );
          })}
        </div>
      ))}
    </fieldset>
  );
}
