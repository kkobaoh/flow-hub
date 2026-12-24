import { useState } from 'react';
import {
  agvChangeBlockedReason,
  agvProblem,
  registrationLabel,
  sortAgvEntries,
  toAgvType,
  typeDeleteBlockedReason,
  typeDraftOf,
  typeNameOf,
  typeProblem,
  type AgvDraft,
  type AgvEntry,
  type AgvType,
  type ChargeDefaults,
  type TypeDraft,
} from '../features/fleet/agvRegistration';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { controlStatusLabel } from '../features/fleet/controlStatus';
import { Choice, darkButton, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField, th } from '../shared/components/forms';
import type { Permission, Permissions } from '../features/auth/permissions';
import type { FleetTab } from '../features/fleet/api/fleetSnapshot';
import type { Revisions } from '../shared/realtime/revisions';
import { needsPermission, offlineText, sendBlockedReason, WAITING_TEXT } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';

export interface FleetPageProps {
  readonly entries: readonly AgvEntry[];
  readonly types: readonly AgvType[];
  /** 登録してあるキャリアの種類。 */
  readonly carriers: readonly string[];
  /** 充電の値の、いまの既定値（種類を加えるときに、空の値を埋める）。 */
  readonly defaults: ChargeDefaults;
  readonly permissions: Permissions;
  /** サーバーとつながっていない（種類の操作を送れない）。 */
  readonly offline: boolean;
  /** 今の版（agv：AGV の登録、agvType：AGV の種類。docs/domain/system.md「設定を2人が同時に保存したとき」）。 */
  readonly revisions: Revisions<FleetTab>;
  /**
   * AGV を加える。受け付けたら null、断られたら理由の文を返す（AGV の操作は、どれも同じ）。
   * revision は、画面を開いたときの AGV の登録の版（AGV と種類の操作は、どれも開いたときの版を渡す）。
   */
  readonly onAddAgv: (agv: AgvDraft, revision: string) => Promise<string | null>;
  /** 種類とキャリアの種類を変える（種類が未定の AGV に入れるときも）。 */
  readonly onChangeAgv: (id: string, change: { readonly type: string; readonly carrier: string }, revision: string) => Promise<string | null>;
  /** 登録の食い違いをそろえる（足りない側に登録する）。 */
  readonly onAlignAgv: (id: string, change: { readonly type: string; readonly carrier: string }, revision: string) => Promise<string | null>;
  readonly onDeleteAgv: (id: string, revision: string) => Promise<string | null>;
  /** 種類を保存する。original は変える種類の ID（加えるときは null）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onSaveType: (original: string | null, type: AgvType, revision: string) => Promise<string | null>;
  /** 種類を消す。受け付けたら null、断られたら理由の文を返す。 */
  readonly onDeleteType: (id: string, revision: string) => Promise<string | null>;
}

/**
 * 開く画面。AGV と種類は ID だけ持ち、描くたびと送るときに今の様子から引き直す（開いた時点の写しで送らない）。
 * 種類の名前は、なくなったときの知らせに使う（開いたときの名前）。
 */
type DialogTarget =
  | { readonly kind: 'addAgv' }
  | { readonly kind: 'changeAgv' | 'alignAgv' | 'deleteAgv'; readonly id: string }
  | { readonly kind: 'addType' }
  | { readonly kind: 'changeType' | 'deleteType'; readonly id: string; readonly name: string };

/** 開いている画面。revision は、開いたときの版（AGV の画面は AGV の登録の、種類の画面は AGV の種類の版。送るときに添える）。 */
type Dialog = DialogTarget & { readonly revision: string };

/** AGV か種類がなくなって送らなかったときに、知らせの最後に添える文。 */
const NOT_SENT = { changeAgv: '変えませんでした。', alignAgv: '登録をそろえませんでした。', deleteAgv: '消しませんでした。', changeType: '変えませんでした。', deleteType: '消しませんでした。' } as const;

/** AGV と AGV の種類の登録（docs/screens.md の「7 AGV と AGV の種類の登録」）。 */
export function FleetPage(props: FleetPageProps) {
  const { entries, types, permissions } = props;
  const [dialog, setDialog] = useState<Dialog | null>(null);
  /** 画面を開き、開いたときの版を覚える。 */
  const open = (target: DialogTarget) =>
    setDialog({ ...target, revision: target.kind === 'addType' || target.kind === 'changeType' || target.kind === 'deleteType' ? props.revisions.agvType : props.revisions.agv });
  const missingTypeActions = ([
    ['agvTypeAdd', '追加'], ['agvTypeEdit', '変更'], ['agvTypeDelete', '削除'],
  ] as const).filter(([permission]) => !permissions.has(permission)).map(([, label]) => label);
  const missingVehicleActions = ([
    ['agvAdd', '追加'], ['agvEdit', '変更'], ['agvDelete', '削除'], ['agvAlign', '登録をそろえる'],
  ] as const).filter(([permission]) => !permissions.has(permission)).map(([, label]) => label);
  const agvBlocked = props.offline ? offlineText('AGV を加えたり変えたりできません') : null;
  const typeBlocked = props.offline ? offlineText('種類を加えたり変えたりできません') : null;
  // 種類の操作は、送って結果を待つあいだは押せなくする。断られたら、理由を出す（次に送ったら消す）
  const { sending, notice, setNotice, send: run } = useCommand<{ readonly about: 'agv' | 'type'; readonly text: string }>();
  const close = () => setDialog(null);
  /** 送って、断られたら、その欄（AGV か種類）に理由を出す。 */
  const send = (about: 'agv' | 'type', operation: () => Promise<string | null>) =>
    run(async () => {
      const text = await operation();
      return text === null ? null : { about, text };
    });
  // 確かめている・入れているあいだも、AGV と種類は今の様子から引き直す（開いた時点の写しで送らない）。消えていたら、送らずに閉じて知らせる
  const onAgv = dialog?.kind === 'changeAgv' || dialog?.kind === 'alignAgv' || dialog?.kind === 'deleteAgv' ? dialog : null;
  const onType = dialog?.kind === 'changeType' || dialog?.kind === 'deleteType' ? dialog : null;
  const agv = onAgv === null ? null : (entries.find((e) => e.id === onAgv.id) ?? null);
  const type = onType === null ? null : (types.find((t) => t.id === onType.id) ?? null);
  if (onAgv !== null && agv === null) {
    setDialog(null);
    setNotice({ about: 'agv', text: `${onAgv.id} は、もう登録にありません（ほかの画面で消されたかもしれません）。${NOT_SENT[onAgv.kind]}` });
  }
  if (onType !== null && type === null) {
    setDialog(null);
    setNotice({ about: 'type', text: `${onType.name} は、もう種類にありません（ほかの画面で消されたかもしれません）。${NOT_SENT[onType.kind]}` });
  }
  const deletingAgv = dialog?.kind === 'deleteAgv' ? agv : null;
  // 加える・変える・そろえる画面に渡す AGV は、今の様子
  const agvForm =
    dialog?.kind === 'addAgv' ? dialog : (dialog?.kind === 'changeAgv' || dialog?.kind === 'alignAgv') && agv !== null ? { kind: dialog.kind, entry: agv } : null;
  const deletingType = dialog?.kind === 'deleteType' ? type : null;
  const waiting = sending ? WAITING_TEXT : null;
  const agvDeleteBlocked =
    deletingAgv === null
      ? null
      : (permissions.has('agvDelete') ? null : needsPermission('AGV を消す')) ??
        agvBlocked ??
        (deletingAgv.registration === 'trafficOnly' || deletingAgv.registration === 'dispatchOnly' ? null : agvChangeBlockedReason(deletingAgv)) ??
        waiting;
  const typeDeleteBlocked =
    deletingType === null
      ? null
      : (permissions.has('agvTypeDelete') ? null : needsPermission('種類を消す')) ?? typeDeleteBlockedReason(deletingType, entries) ?? typeBlocked ?? waiting;
  // 入力の画面を開いたあとに送れなくなったら、保存を押せなくして、わけを出す（入れた値は残す）
  const saveDenied = (permission: Permission) => (permissions.has(permission) ? null : needsPermission('保存'));
  const agvSaveBlocked = sendBlockedReason(saveDenied(dialog?.kind === 'addAgv' ? 'agvAdd' : dialog?.kind === 'alignAgv' ? 'agvAlign' : 'agvEdit'), agvBlocked, sending);
  const typeSaveBlocked = sendBlockedReason(saveDenied(dialog?.kind === 'addType' ? 'agvTypeAdd' : 'agvTypeEdit'), typeBlocked, sending);
  const noticeOf = (about: 'agv' | 'type') =>
    notice?.about === about && (
      <p role="alert" className="m-0 text-sm font-bold text-attention">
        {notice.text}
      </p>
    );

  return (
    <>
      <section aria-labelledby="agv-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="agv-title" className="m-0 text-lg font-bold">
            AGV
          </h2>
          <button type="button" disabled={!permissions.has('agvAdd') || agvBlocked !== null || sending} onClick={() => open({ kind: 'addAgv' })} className={plainButton}>
            AGV を加える
          </button>
        </div>
        {agvBlocked !== null && <p className="m-0 text-sm font-bold">{agvBlocked}</p>}
        {missingVehicleActions.length > 0 && <p className="m-0 text-sm text-ink-muted">この一覧の操作には、操作権限が必要です（{missingVehicleActions.join('、')}）。</p>}
        {noticeOf('agv')}
        <p className="m-0 text-sm text-ink-muted">新しく加えた AGV と、初めて通信してきて自動で登録した AGV は、切り離しから始めます（自動で登録した AGV は、種類とキャリアの種類を入れるまで動かしません）。マップの上に置いて位置リセットをしてから、コントロールステータスを切り替えてください。</p>
        <div className="relative overflow-x-auto">
          <table className="w-full min-w-[820px] border-collapse text-sm">
            <thead>
              <tr>
                <th scope="col" className={th}>
                  AGV
                </th>
                <th scope="col" className={th}>
                  AGV の種類
                </th>
                <th scope="col" className={th}>
                  キャリアの種類
                </th>
                <th scope="col" className={th}>
                  コントロールステータス
                </th>
                <th scope="col" className={th}>
                  登録
                </th>
                <th scope="col" className={th}>
                  <span className="sr-only">操作</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {sortAgvEntries(entries).map((e) => {
                const odd = e.registration === 'trafficOnly' || e.registration === 'dispatchOnly';
                const unconfigured = e.registration === 'unconfigured';
                const reason = agvBlocked ?? (odd ? null : agvChangeBlockedReason(e));
                return (
                  <tr key={e.id} className={`border-b border-disabled-border ${odd || unconfigured ? 'bg-white' : ''}`}>
                    <td className={`${td} font-number text-[17px] font-bold`}>{e.id}</td>
                    <td className={td}>{e.type === null ? '－' : typeNameOf(types, e.type)}</td>
                    <td className={td}>{e.carrier ?? '－'}</td>
                    <td className={td}>{e.control === null ? '－' : controlStatusLabel[e.control]}</td>
                    <td className={`${td} font-bold ${odd || unconfigured ? 'text-attention' : 'text-running'}`}>{registrationLabel[e.registration]}</td>
                    <td className="px-3 py-1.5">
                      <RowActions reason={agvBlocked === null ? reason : null}>
                        {odd ? (
                          <button type="button" disabled={!permissions.has('agvAlign') || reason !== null || sending} onClick={() => open({ kind: 'alignAgv', id: e.id })} className={darkButton}>
                            登録をそろえる
                          </button>
                        ) : unconfigured ? (
                          <button type="button" disabled={!permissions.has('agvEdit') || reason !== null || sending} onClick={() => open({ kind: 'changeAgv', id: e.id })} className={darkButton}>
                            種類を入れる
                          </button>
                        ) : (
                          <button type="button" disabled={!permissions.has('agvEdit') || reason !== null || sending} onClick={() => open({ kind: 'changeAgv', id: e.id })} className={plainButton}>
                            変える
                          </button>
                        )}
                        <button type="button" disabled={!permissions.has('agvDelete') || reason !== null || sending} onClick={() => open({ kind: 'deleteAgv', id: e.id })} className={plainButton}>
                          消す
                        </button>
                      </RowActions>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </section>

      <section aria-labelledby="type-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="type-title" className="m-0 text-lg font-bold">
            AGV の種類
          </h2>
          <button type="button" disabled={!permissions.has('agvTypeAdd') || typeBlocked !== null || sending} onClick={() => open({ kind: 'addType' })} className={plainButton}>
            種類を加える
          </button>
        </div>
        <p className="m-0 text-sm text-ink-muted">変えた値は、次の割り当てと充電の判断から効きます。</p>
        {typeBlocked !== null && <p className="m-0 text-sm font-bold">{typeBlocked}</p>}
        {missingTypeActions.length > 0 && <p className="m-0 text-sm text-ink-muted">この一覧の操作には、操作権限が必要です（{missingTypeActions.join('、')}）。</p>}
        {noticeOf('type')}
        <div className="relative overflow-x-auto">
          <table className="w-full min-w-[960px] border-collapse text-sm">
            <thead>
              <tr>
                {['種類', 'ID', '前進の速さ', '後退の速さ', '回転の速さ', '充電に向かう残量', '割り当てに戻す残量', '特殊消耗品受け渡しパネル'].map((h) => (
                  <th key={h} scope="col" className={th}>
                    {h}
                  </th>
                ))}
                <th scope="col" className={th}>
                  <span className="sr-only">操作</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {types.map((t) => {
                const reason = typeDeleteBlockedReason(t, entries) ?? typeBlocked;
                return (
                  <tr key={t.id} className="border-b border-disabled-border">
                    <td className={`${td} font-bold`}>{t.name}</td>
                    <td className={`${td} font-number`}>{t.id}</td>
                    <td className={`${td} font-number text-base font-semibold`}>{t.forward} mm/s</td>
                    <td className={`${td} font-number text-base font-semibold`}>{t.backward} mm/s</td>
                    <td className={`${td} font-number text-base font-semibold`}>{t.rotation} °/s</td>
                    <td className={`${td} font-number text-base font-semibold`}>{t.chargeAt}%</td>
                    <td className={`${td} font-number text-base font-semibold`}>{t.resumeAt}%</td>
                    <td className={td}>{t.special ? '走れる' : '走れない'}</td>
                    <td className="px-3 py-1.5">
                      <RowActions reason={typeBlocked === null ? reason : null}>
                        <button type="button" disabled={!permissions.has('agvTypeEdit') || typeBlocked !== null || sending} onClick={() => open({ kind: 'changeType', id: t.id, name: t.name })} className={plainButton}>
                          変える
                        </button>
                        <button type="button" disabled={!permissions.has('agvTypeDelete') || reason !== null || sending} onClick={() => open({ kind: 'deleteType', id: t.id, name: t.name })} className={plainButton}>
                          消す
                        </button>
                      </RowActions>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </section>

      {agvForm !== null && (
        <AgvDialog
          dialog={agvForm}
          existingIds={entries.map((e) => e.id)}
          types={types.map((t) => [t.id, t.name] as const)}
          carriers={props.carriers}
          onSave={(draft) => {
            const current = agvForm;
            if (dialog === null) return;
            const { revision } = dialog;
            close();
            void send('agv', () =>
              current.kind === 'addAgv'
                ? props.onAddAgv(draft, revision)
                : (current.kind === 'alignAgv' ? props.onAlignAgv : props.onChangeAgv)(current.entry.id, { type: draft.type, carrier: draft.carrier }, revision),
            );
          }}
          onCancel={close}
          blocked={agvSaveBlocked}
        />
      )}
      {deletingAgv !== null && (
        <ConfirmDialog
          title={`${deletingAgv.id} を消しますか？`}
          body="交通整理と配車の両方から、この AGV の登録を消します。消した登録は、元に戻せません。"
          confirmLabel="AGV を消す"
          tone="danger"
          blocked={agvDeleteBlocked}
          onConfirm={() => {
            if (agvDeleteBlocked !== null || dialog === null) return;
            const id = deletingAgv.id;
            const { revision } = dialog;
            close();
            void send('agv', () => props.onDeleteAgv(id, revision));
          }}
          onCancel={close}
        />
      )}
      {(dialog?.kind === 'addType' || (dialog?.kind === 'changeType' && type !== null)) && (
        <TypeDialog
          type={dialog.kind === 'changeType' ? type : null}
          existingIds={types.map((t) => t.id)}
          // 変えるときは、自分の名前は数えない
          existingNames={types.filter((t) => dialog.kind !== 'changeType' || t.id !== dialog.id).map((t) => t.name)}
          defaults={props.defaults}
          onSave={(type) => {
            const original = dialog.kind === 'changeType' ? dialog.id : null;
            const { revision } = dialog;
            close();
            void send('type', () => props.onSaveType(original, type, revision));
          }}
          onCancel={close}
          blocked={typeSaveBlocked}
        />
      )}
      {deletingType !== null && (
        <ConfirmDialog
          title={`${deletingType.name} を消しますか？`}
          body="この AGV の種類を消します。消した種類は、元に戻せません。"
          confirmLabel="種類を消す"
          tone="danger"
          blocked={typeDeleteBlocked}
          onConfirm={() => {
            if (typeDeleteBlocked !== null || dialog === null) return;
            const id = deletingType.id;
            const { revision } = dialog;
            close();
            void send('type', () => props.onDeleteType(id, revision));
          }}
          onCancel={close}
        />
      )}
    </>
  );
}

function AgvDialog({
  dialog,
  existingIds,
  types,
  carriers,
  onSave,
  onCancel,
  blocked,
}: {
  readonly dialog: { readonly kind: 'addAgv' } | { readonly kind: 'changeAgv' | 'alignAgv'; readonly entry: AgvEntry };
  readonly existingIds: readonly string[];
  /** 種類（ID と名前）。 */
  readonly types: readonly (readonly [string, string])[];
  readonly carriers: readonly string[];
  readonly onSave: (draft: AgvDraft) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const entry = dialog.kind === 'addAgv' ? null : dialog.entry;
  const [draft, setDraft] = useState<AgvDraft>({ id: entry?.id ?? '', type: entry?.type ?? '', carrier: entry?.carrier ?? '' });
  const problem = agvProblem(draft, entry === null ? existingIds : null);
  const showType = dialog.kind !== 'alignAgv' || entry?.type === null;
  const showCarrier = dialog.kind !== 'alignAgv' || entry?.carrier === null;
  const title =
    entry === null
      ? 'AGV を加える'
      : dialog.kind === 'alignAgv'
        ? `${entry.id} の登録をそろえる`
        : entry.registration === 'unconfigured'
          ? `${entry.id} の種類とキャリアの種類を入れる`
          : `${entry.id} を変える`;

  return (
    <FormDialog title={title} onCancel={onCancel}>
      <p className={note}>
        {dialog.kind === 'alignAgv'
          ? `${entry?.registration === 'trafficOnly' ? '配車' : '走行'}の側に足りない項目を入れて、両方に登録します。そろえた AGV は、切り離しから始めます。`
          : '保存した AGV は、切り離しのまま、両方（走行と配車）に登録します。'}
      </p>
      {entry === null && (
        <TextField label="AGV の番号" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />
      )}
      {showType && <Choice label="AGV の種類" value={draft.type} options={types} onChange={(type) => setDraft((d) => ({ ...d, type }))} />}
      {showCarrier && <Choice label="キャリアの種類" value={draft.carrier} options={carriers} onChange={(carrier) => setDraft((d) => ({ ...d, carrier }))} />}
      <FormFooter blocked={blocked} problem={problem} saveLabel="AGV を保存する" onCancel={onCancel} onSave={() => onSave({ ...draft, id: draft.id.trim() })} />
    </FormDialog>
  );
}

const TYPE_FIELDS: readonly (readonly [keyof Omit<TypeDraft, 'id' | 'name' | 'special'>, string, string])[] = [
  ['forward', '前進の速さ', 'mm/s'],
  ['backward', '後退の速さ', 'mm/s'],
  ['rotation', '回転の速さ', '°/s'],
  ['chargeAt', '充電に向かう残量', '%'],
  ['resumeAt', '割り当てに戻す残量', '%'],
];

function TypeDialog({
  type,
  existingIds,
  existingNames,
  defaults,
  onSave,
  onCancel,
  blocked,
}: {
  readonly type: AgvType | null;
  readonly existingIds: readonly string[];
  /** ほかの種類の名前。 */
  readonly existingNames: readonly string[];
  readonly defaults: ChargeDefaults;
  readonly onSave: (type: AgvType) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState<TypeDraft>(() =>
    type === null ? { id: '', name: '', forward: '', backward: '', rotation: '', chargeAt: '', resumeAt: '', special: false } : typeDraftOf(type),
  );
  const problem = typeProblem(draft, type === null ? { mode: 'add', existingIds, existingNames, defaults } : { mode: 'edit', existingNames, defaults });
  const placeholder = (key: string) => (type === null && key === 'chargeAt' ? `既定値 ${defaults.chargeAt}` : type === null && key === 'resumeAt' ? `既定値 ${defaults.resumeAt}` : undefined);

  return (
    <FormDialog title={type === null ? 'AGV の種類を加える' : `${type.name} を変える`} onCancel={onCancel}>
      {type === null && <p className={note}>充電の値を空にすると、いまの既定値で埋めて保存します。あとで既定値を変えても、この種類の値は変わりません。</p>}
      {type === null ? (
        <TextField label="種類の ID" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />
      ) : (
        <p className={note}>
          種類の ID：<span className="font-number font-bold">{type.id}</span>（ID は変えられません）
        </p>
      )}
      {type === null && <p className={note}>ID は、AGV が使う種類を指すものです。英数字と「-」「_」で入れてください。あとから変えられません。</p>}
      <TextField label="種類の名前" value={draft.name} onChange={(name) => setDraft((d) => ({ ...d, name }))} />
      <div className="grid grid-cols-2 gap-3 max-sm:grid-cols-1">
        {TYPE_FIELDS.map(([key, label, unit]) => (
          <TextField key={key} label={label} unit={unit} numeric placeholder={placeholder(key)} value={draft[key]} onChange={(v) => setDraft((d) => ({ ...d, [key]: v }))} />
        ))}
      </div>
      <label className="flex min-h-11 items-center gap-2 text-[15px]">
        <input type="checkbox" checked={draft.special} onChange={(e) => setDraft((d) => ({ ...d, special: e.target.checked }))} className="size-5 accent-graphite" />
        特殊消耗品受け渡しパネルを走れる
      </label>
      <FormFooter blocked={blocked} problem={problem} saveLabel="種類を保存する" onCancel={onCancel} onSave={() => onSave(toAgvType(draft, defaults))} />
    </FormDialog>
  );
}
