import { BlockedNote, Notice } from '../shared/components/Notice';
import { DataTable } from '../shared/components/DataTable';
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
import { Choice, darkButton, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField } from '../shared/components/forms';
import type { Permission, Permissions } from '../features/auth/permissions';
import { MissingPermissions } from '../features/auth/MissingPermissions';
import type { FleetTab } from '../features/fleet/api/fleetSnapshot';
import type { Revisions } from '../shared/realtime/revisions';
import { needsPermission, offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';
import { useOpenTarget } from '../shared/utils/useOpenTarget';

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

/** 加える画面。revision は、開いたときの版（変える・そろえる・消す画面も同じ。送るときに添える）。 */
type Adding = { readonly kind: 'addAgv' | 'addType'; readonly revision: string };
/** AGV か種類がなくなって送らなかったときに、知らせの最後に添える文。 */
const NOT_SENT = { changeAgv: '変えませんでした。', alignAgv: '登録をそろえませんでした。', deleteAgv: '消しませんでした。', changeType: '変えませんでした。', deleteType: '消しませんでした。' } as const;

/** それぞれの一覧の操作（パーミッションと名前）。 */
const AGV_OPERATIONS = [['agvAdd', '追加'], ['agvEdit', '変更'], ['agvDelete', '削除'], ['agvAlign', '登録をそろえる']] as const;
const TYPE_OPERATIONS = [['agvTypeAdd', '追加'], ['agvTypeEdit', '変更'], ['agvTypeDelete', '削除']] as const;

/** AGV と AGV の種類の登録（docs/screens.md の「7 AGV と AGV の種類の登録」）。 */
export function FleetPage(props: FleetPageProps) {
  const { entries, types, permissions } = props;
  const agvBlocked = props.offline ? offlineText('AGV を加えたり変えたりできません') : null;
  const typeBlocked = props.offline ? offlineText('種類を加えたり変えたりできません') : null;
  // 種類の操作は、送って結果を待つあいだは押せなくする。断られたら、理由を出す（次に送ったら消す）
  const { sending, notice, setNotice, send: run } = useCommand<{ readonly about: 'agv' | 'type'; readonly text: string }>();
  const [adding, setAdding] = useState<Adding | null>(null);
  const [onAgv, setOnAgv] = useOpenTarget(
    (d: { readonly kind: 'changeAgv' | 'alignAgv' | 'deleteAgv'; readonly id: string; readonly revision: string }) => entries.find((e) => e.id === d.id),
    (d) => setNotice({ about: 'agv', text: `${d.id} は、もう登録にありません（ほかの画面で消されたかもしれません）。${NOT_SENT[d.kind]}` }),
  );
  const [onType, setOnType] = useOpenTarget(
    (d: { readonly kind: 'changeType' | 'deleteType'; readonly id: string; readonly name: string; readonly revision: string }) => types.find((t) => t.id === d.id),
    (d) => setNotice({ about: 'type', text: `${d.name} は、もう種類にありません（ほかの画面で消されたかもしれません）。${NOT_SENT[d.kind]}` }),
  );
  const openAgv = (kind: 'changeAgv' | 'alignAgv' | 'deleteAgv', id: string) => setOnAgv({ kind, id, revision: props.revisions.agv });
  const openType = (kind: 'changeType' | 'deleteType', type: AgvType) => setOnType({ kind, id: type.id, name: type.name, revision: props.revisions.agvType });
  const close = () => {
    setAdding(null);
    setOnAgv(null);
    setOnType(null);
  };
  /** 送って、断られたら、その欄（AGV か種類）に理由を出す。 */
  const send = (about: 'agv' | 'type', operation: () => Promise<string | null>) =>
    run(async () => {
      const text = await operation();
      return text === null ? null : { about, text };
    });
  const deletingAgv = onAgv?.key.kind === 'deleteAgv' ? onAgv : null;
  const deletingType = onType?.key.kind === 'deleteType' ? onType : null;
  // 加える・変える・そろえる画面
  const agvForm: (AgvForm & { readonly revision: string }) | null =
    adding?.kind === 'addAgv'
      ? { kind: 'addAgv', revision: adding.revision }
      : onAgv !== null && onAgv.key.kind !== 'deleteAgv'
        ? { kind: onAgv.key.kind, entry: onAgv.target, revision: onAgv.key.revision }
        : null;
  const typeForm: { readonly type: AgvType | null; readonly revision: string } | null =
    adding?.kind === 'addType' ? { type: null, revision: adding.revision } : onType?.key.kind === 'changeType' ? { type: onType.target, revision: onType.key.revision } : null;
  const registeredBoth = (e: AgvEntry) => e.registration !== 'trafficOnly' && e.registration !== 'dispatchOnly';
  const agvDeleteBlocked =
    deletingAgv === null
      ? null
      : sendBlockedReason(
          (permissions.has('agvDelete') ? null : needsPermission('AGV を消す')) ?? agvBlocked ?? (registeredBoth(deletingAgv.target) ? agvChangeBlockedReason(deletingAgv.target) : null),
          null,
          sending,
        );
  const typeDeleteBlocked =
    deletingType === null
      ? null
      : sendBlockedReason((permissions.has('agvTypeDelete') ? null : needsPermission('種類を消す')) ?? typeDeleteBlockedReason(deletingType.target, entries), typeBlocked, sending);
  // 入力の画面を開いたあとに送れなくなったら、保存を押せなくして、わけを出す（入れた値は残す）
  const saveDenied = (permission: Permission) => (permissions.has(permission) ? null : needsPermission('保存'));
  const agvSaveBlocked = sendBlockedReason(saveDenied(agvForm?.kind === 'addAgv' ? 'agvAdd' : agvForm?.kind === 'alignAgv' ? 'agvAlign' : 'agvEdit'), agvBlocked, sending);
  const typeSaveBlocked = sendBlockedReason(saveDenied(typeForm?.type === null ? 'agvTypeAdd' : 'agvTypeEdit'), typeBlocked, sending);
  const noticeOf = (about: 'agv' | 'type') =>
    notice?.about === about && (
      <Notice text={notice.text} />
    );

  return (
    <>
      <section aria-labelledby="agv-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="agv-title" className="m-0 text-lg font-bold">
            AGV
          </h2>
          <button type="button" disabled={!permissions.has('agvAdd') || agvBlocked !== null || sending} onClick={() => setAdding({ kind: 'addAgv', revision: props.revisions.agv })} className={plainButton}>
            AGV を加える
          </button>
        </div>
        <BlockedNote text={agvBlocked} />
        <MissingPermissions what="この一覧の操作" operations={AGV_OPERATIONS} permissions={permissions} />
        {noticeOf('agv')}
        <p className="m-0 text-sm text-ink-muted">新しく加えた AGV と、初めて通信してきて自動で登録した AGV は、切り離しから始めます（自動で登録した AGV は、種類とキャリアの種類を入れるまで動かしません）。マップの上に置いて位置リセットをしてから、コントロールステータスを切り替えてください。</p>
        <DataTable columns={['AGV', 'AGV の種類', 'キャリアの種類', 'コントロールステータス', '登録']} buttons="操作" minWidth="min-w-[820px]">
          {sortAgvEntries(entries).map((e) => {
            const odd = !registeredBoth(e);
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
                      <button type="button" disabled={!permissions.has('agvAlign') || reason !== null || sending} onClick={() => openAgv('alignAgv', e.id)} className={darkButton}>
                        登録をそろえる
                      </button>
                    ) : unconfigured ? (
                      <button type="button" disabled={!permissions.has('agvEdit') || reason !== null || sending} onClick={() => openAgv('changeAgv', e.id)} className={darkButton}>
                        種類を入れる
                      </button>
                    ) : (
                      <button type="button" disabled={!permissions.has('agvEdit') || reason !== null || sending} onClick={() => openAgv('changeAgv', e.id)} className={plainButton}>
                        変える
                      </button>
                    )}
                    <button type="button" disabled={!permissions.has('agvDelete') || reason !== null || sending} onClick={() => openAgv('deleteAgv', e.id)} className={plainButton}>
                      消す
                    </button>
                  </RowActions>
                </td>
              </tr>
            );
          })}
        </DataTable>
      </section>

      <section aria-labelledby="type-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="type-title" className="m-0 text-lg font-bold">
            AGV の種類
          </h2>
          <button type="button" disabled={!permissions.has('agvTypeAdd') || typeBlocked !== null || sending} onClick={() => setAdding({ kind: 'addType', revision: props.revisions.agvType })} className={plainButton}>
            種類を加える
          </button>
        </div>
        <p className="m-0 text-sm text-ink-muted">変えた値は、次の割り当てと充電の判断から効きます。</p>
        <BlockedNote text={typeBlocked} />
        <MissingPermissions what="この一覧の操作" operations={TYPE_OPERATIONS} permissions={permissions} />
        {noticeOf('type')}
        <DataTable columns={['種類', 'ID', '前進の速さ', '後退の速さ', '回転の速さ', '充電に向かう残量', '割り当てに戻す残量', '特殊消耗品受け渡しパネル']} buttons="操作" minWidth="min-w-[960px]">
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
                    <button type="button" disabled={!permissions.has('agvTypeEdit') || typeBlocked !== null || sending} onClick={() => openType('changeType', t)} className={plainButton}>
                      変える
                    </button>
                    <button type="button" disabled={!permissions.has('agvTypeDelete') || reason !== null || sending} onClick={() => openType('deleteType', t)} className={plainButton}>
                      消す
                    </button>
                  </RowActions>
                </td>
              </tr>
            );
          })}
        </DataTable>
      </section>

      {agvForm !== null && (
        <AgvDialog
          form={agvForm}
          existingIds={entries.map((e) => e.id)}
          types={types.map((t) => [t.id, t.name] as const)}
          carriers={props.carriers}
          onSave={(draft) => {
            close();
            void send('agv', () =>
              agvForm.kind === 'addAgv'
                ? props.onAddAgv(draft, agvForm.revision)
                : (agvForm.kind === 'alignAgv' ? props.onAlignAgv : props.onChangeAgv)(agvForm.entry.id, { type: draft.type, carrier: draft.carrier }, agvForm.revision),
            );
          }}
          onCancel={close}
          blocked={agvSaveBlocked}
        />
      )}
      {deletingAgv !== null && (
        <ConfirmDialog
          title={`${deletingAgv.key.id} を消しますか？`}
          body="交通整理と配車の両方から、この AGV の登録を消します。消した登録は、元に戻せません。"
          confirmLabel="AGV を消す"
          tone="danger"
          blocked={agvDeleteBlocked}
          onConfirm={() => {
            close();
            void send('agv', () => props.onDeleteAgv(deletingAgv.key.id, deletingAgv.key.revision));
          }}
          onCancel={close}
        />
      )}
      {typeForm !== null && (
        <TypeDialog
          type={typeForm.type}
          existingIds={types.map((t) => t.id)}
          // 変えるときは、自分の名前は数えない
          existingNames={types.filter((t) => t.id !== typeForm.type?.id).map((t) => t.name)}
          defaults={props.defaults}
          onSave={(type) => {
            close();
            void send('type', () => props.onSaveType(typeForm.type?.id ?? null, type, typeForm.revision));
          }}
          onCancel={close}
          blocked={typeSaveBlocked}
        />
      )}
      {deletingType !== null && (
        <ConfirmDialog
          title={`${deletingType.target.name} を消しますか？`}
          body="この AGV の種類を消します。消した種類は、元に戻せません。"
          confirmLabel="種類を消す"
          tone="danger"
          blocked={typeDeleteBlocked}
          onConfirm={() => {
            close();
            void send('type', () => props.onDeleteType(deletingType.key.id, deletingType.key.revision));
          }}
          onCancel={close}
        />
      )}
    </>
  );
}

/** 加える・変える・そろえる画面と、その相手。 */
type AgvForm = { readonly kind: 'addAgv' } | { readonly kind: 'changeAgv' | 'alignAgv'; readonly entry: AgvEntry };

function AgvDialog({
  form,
  existingIds,
  types,
  carriers,
  onSave,
  onCancel,
  blocked,
}: {
  readonly form: AgvForm;
  readonly existingIds: readonly string[];
  /** 種類（ID と名前）。 */
  readonly types: readonly (readonly [string, string])[];
  readonly carriers: readonly string[];
  readonly onSave: (draft: AgvDraft) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const entry = form.kind === 'addAgv' ? null : form.entry;
  const [draft, setDraft] = useState<AgvDraft>({ id: entry?.id ?? '', type: entry?.type ?? '', carrier: entry?.carrier ?? '' });
  const problem = agvProblem(draft, entry === null ? existingIds : null);
  const showType = form.kind !== 'alignAgv' || entry?.type === null;
  const showCarrier = form.kind !== 'alignAgv' || entry?.carrier === null;
  const title =
    entry === null
      ? 'AGV を加える'
      : form.kind === 'alignAgv'
        ? `${entry.id} の登録をそろえる`
        : entry.registration === 'unconfigured'
          ? `${entry.id} の種類とキャリアの種類を入れる`
          : `${entry.id} を変える`;

  return (
    <FormDialog title={title} onCancel={onCancel}>
      <p className={note}>
        {form.kind === 'alignAgv'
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
