import { useEffect, useState, type ReactNode } from 'react';
import type { Permissions } from '../../features/auth/permissions';
import type { ConfigurationCommand, DesignationSource, UpstreamDesignation, WorkCarriers } from '../../features/tool/api/configurationSnapshot';
import type {
  ConsumableKindConfig,
  DeviceConfig,
  DeviceWorkSetting,
  LoaderConfig,
  PlateTypeConfig,
  ProcessKind,
  RecipeConfig,
  StationConfig,
  StationSelection,
  Variety,
} from '../../features/tool/config';
import { ConfirmDialog } from '../../shared/components/ConfirmDialog';
import { plainButton, RowActions, section, TextField, th } from '../../shared/components/forms';
import type { TabActions } from './tabs';

/** サーバーから届いた、消耗品の構成とワークの設定（画面に出すもの）。 */
export interface ToolSettingsData {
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
  /** 入庫したワークに指定するのはだれか（heldByHost は、上位に任せていて、サーバーが送らない。そのときは、レシピのタブを出さない）。 */
  readonly workDesignationSource: DesignationSource | 'heldByHost';
  /** 入庫したワークに指定するのを「上位システム」にできるか（noHostLink：上位システムとつないでいないので、選ばせない）。 */
  readonly upstreamDesignation: UpstreamDesignation;
  /** 公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）。 */
  readonly transferPanels: readonly string[];
}

/** タブの部品の引数（届いたものと、画面から渡すもの）。 */
export interface TabProps {
  readonly data: ToolSettingsData;
  readonly context: TabContext;
}

/** 受け渡しパネルを使っているもの（装置、ステーション、ローダー）のパネル。 */
export function usedPanels(data: ToolSettingsData): readonly string[] {
  return [...data.devices.map((d) => d.panel), ...data.stations.map((s) => s.panel), ...data.loaders.map((l) => l.panel)];
}

/** タブの部品に、画面（ToolSettingsPage）から渡すもの。 */
export interface TabContext {
  /** 今のタブで、加える・変える・消すができるか。 */
  readonly actions: TabActions;
  readonly permissions: Permissions;
  /** サーバーへ送れる（つながっていて、送っている途中でない）。 */
  readonly serverEnabled: boolean;
  /** 断られた理由など、表の上に出す知らせ。 */
  readonly notice: ReactNode;
  /**
   * 今のタブの、今出ている版（docs/domain/system.md「設定を2人が同時に保存したとき」）。
   * その場で決める操作（選び方、キャリアの種類など）は、押したときのこの版を添える。ダイアログは、開いたときの版を覚えて添える。
   */
  readonly revision: string;
  /** 操作を、読んだときの版（revision）を添えてサーバーへ送る（送っているあいだは押せなくし、断られたら理由を知らせに出す）。 */
  readonly operate: (command: ConfigurationCommand, revision: string) => void;
  /** 送らずにやめたわけなど、表の上に出す知らせを出す。 */
  readonly inform?: (text: string) => void;
}

/** 数を出す欄の字。 */
export const num = 'font-number text-[17px] font-semibold';

/** タブの表（説明、加えるボタン、知らせ、行）。 */
export function Table({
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

/**
 * 表の行の「変える」「消す」。変えられないもの（加工の種類）は、onChange を null にして「変える」を出さない。
 * reason は消せないわけ（消すパーミッションがあって、送れるときだけ出す）。extra は、前に並べるボタン。
 */
export function RowButtons({
  context,
  reason,
  onChange,
  onDelete,
  extra,
  changeLabel = '変える',
}: {
  readonly context: TabContext;
  readonly reason: string | null;
  readonly onChange: (() => void) | null;
  readonly onDelete: (() => void) | null;
  readonly extra?: ReactNode;
  readonly changeLabel?: string;
}) {
  const { serverEnabled } = context;
  const { canEdit, canDelete } = context.actions;
  return (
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
}

/**
 * 消すものを、今届いている様子から引き直した結果。gone はもうない。文字列は今は消せないわけ。null は消せる。
 * 確かめる画面を開いたあとに様子が変わっても、開いた時点の写しで送らないために使う。
 */
export type DeleteCheck = 'gone' | string | null;

/**
 * 消す前に確かめる。ask で確かめる画面を開き（what は消すものの種類、name は名前）、確かめたら command を送る。
 * 消すパーミッションがあって、送れるときだけ開く。開いたあとに送れなくなったら、実行を押せなくして理由を出す。
 * check は、描くたびに今の様子から引き直す（なくなっていたら閉じて知らせる）。
 * 送るときは、開いたときのタブの版を添える（開いているあいだにほかの人がタブを変えていたら、サーバーが断る）。
 */
export function useDeleteConfirm(
  context: TabContext,
  check: (name: string) => DeleteCheck = () => null,
): { readonly ask: (what: string, name: string, command: ConfigurationCommand) => void; readonly dialog: ReactNode } {
  const [pending, setPending] = useState<{ readonly what: string; readonly name: string; readonly command: ConfigurationCommand; readonly revision: string } | null>(null);
  const close = () => setPending(null);
  const now = pending === null ? null : check(pending.name);
  const gone = pending !== null && now === 'gone' ? pending.name : null;
  const { inform } = context;
  // 知らせは画面（ToolSettingsPage）が持つので、描いたあとに出す（ほかの部品を描いている途中で変えない）
  useEffect(() => {
    if (gone !== null) {
      setPending(null);
      inform?.(`${gone} は、もうありません（ほかの画面で変えられたかもしれません）。消しませんでした。`);
    }
  }, [gone, inform]);
  const blocked = !context.actions.canDelete
    ? `${pending?.what ?? ''}を消すには操作権限が必要です。`
    : !context.serverEnabled
      ? 'サーバーとつながっていないか、送って結果を待っているので、今は消せません。'
      : now === 'gone' ? null : now;
  const dialog = pending !== null && now !== 'gone' && (
    <ConfirmDialog
      title={`${pending.name} を消しますか？`}
      body={`この${pending.what}の登録を消します。消した登録は、元に戻せません。`}
      confirmLabel={`${pending.what}を消す`}
      tone="danger"
      blocked={blocked}
      onConfirm={() => {
        if (blocked !== null) return;
        context.operate(pending.command, pending.revision);
        close();
      }}
      onCancel={close}
    />
  );
  return {
    ask: (what, name, command) => {
      if (context.actions.canDelete && context.serverEnabled) setPending({ what, name, command, revision: context.revision });
    },
    dialog,
  };
}

/** 加える・変える入力の画面の、開いている様子（null なら閉じている。target が null なら加える）。 */
export type Editing<T> = { readonly target: T | null } | null;

/**
 * 加える・変える入力の画面を開く。変える相手は key（と、なくなったときの知らせに使う開いたときの名前）だけ持ち、
 * 描くたびと送るときに、今届いている様子から引き直す（開いた時点の写しで送らない。確かめる画面と同じ決まり）。
 * 変える相手がなくなっていたら、送らずに閉じて知らせる。入れた値は、入力の画面が持っているので、引き直しても残る。
 * 開いたときのタブの版を覚え、返す operate で、その版を添えて送る（開いているあいだにほかの人がタブを変えていたら、サーバーが断る）。
 */
export function useEditDialog<T>(
  context: TabContext,
  find: (key: string) => T | undefined,
  keyOf: (target: T) => string,
  labelOf: (target: T) => string = keyOf,
): readonly [Editing<T>, (next: Editing<T>) => void, (command: ConfigurationCommand) => void] {
  const [open, setOpen] = useState<{ readonly target: { readonly key: string; readonly label: string } | null; readonly revision: string } | null>(null);
  const current = open?.target == null ? undefined : find(open.target.key);
  const gone = open?.target != null && current === undefined ? open.target.label : null;
  const { inform } = context;
  // 知らせは画面（ToolSettingsPage）が持つので、描いたあとに出す（ほかの部品を描いている途中で変えない）
  useEffect(() => {
    if (gone !== null) {
      setOpen(null);
      inform?.(`${gone} は、もうありません（ほかの画面で変えられたかもしれません）。変えませんでした。`);
    }
  }, [gone, inform]);
  const editing: Editing<T> = open === null ? null : open.target === null ? { target: null } : current === undefined ? null : { target: current };
  const set = (next: Editing<T>) =>
    setOpen(next === null ? null : { target: next.target === null ? null : { key: keyOf(next.target), label: labelOf(next.target) }, revision: context.revision });
  // 開いていないときに送ることはない（呼ぶ側の誤り）
  const operate = (command: ConfigurationCommand) => {
    if (open === null) throw new Error('入力の画面を開いていないのに、送ろうとしました。');
    context.operate(command, open.revision);
  };
  return [editing, set, operate];
}

/** 運ぶキャリアの種類（1つだけ。プレート、ワークの形ごと）。入れて「決める」で保存する。missing は、まだ決めていないときの知らせ。 */
export function CarrierField({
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
