import { say, sayEach } from '../../../shared/i18n/language';
import { useState } from 'react';
import { ConfirmDialog } from '../../../shared/components/ConfirmDialog';
import { DataTable } from '../../../shared/components/DataTable';
import { Choice, darkButton, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField } from '../../../shared/components/forms';
import { BlockedNote, Notice } from '../../../shared/components/Notice';
import { needsPermission, offlineText, sendBlockedReason } from '../../../shared/utils/sendBlocked';
import type { AreaCommand } from '../../../shared/utils/useCommand';
import { useOpenTarget } from '../../../shared/utils/useOpenTarget';
import { MissingPermissions } from '../../auth/MissingPermissions';
import type { Permissions } from '../../auth/permissions';
import { agvChangeBlockedReason, agvProblem, registrationLabel, sortAgvEntries, typeNameOf, type AgvDraft, type AgvEntry, type AgvType } from '../agvRegistration';
import { controlStatusLabel } from '../controlStatus';

export interface AgvSectionProps {
  readonly entries: readonly AgvEntry[];
  readonly types: readonly AgvType[];
  /** 登録してあるキャリアの種類。 */
  readonly carriers: readonly string[];
  readonly permissions: Permissions;
  readonly offline: boolean;
  /** AGV の登録の今の版。 */
  readonly revision: string;
  readonly command: AreaCommand;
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
}

/** この一覧の操作（パーミッションと名前）。 */
const OPERATIONS = sayEach([['agvAdd', { ja: '追加', en: 'add' }], ['agvEdit', { ja: '変更', en: 'change' }], ['agvDelete', { ja: '削除', en: 'delete' }], ['agvAlign', { ja: '登録をそろえる', en: 'fix registration' }]]);

/** 登録がなくなって送らなかったときに、知らせの最後に添える文。 */
const NOT_SENT = sayEach({ changeAgv: { ja: '変えませんでした。', en: 'It was not changed.' }, alignAgv: { ja: '登録をそろえませんでした。', en: 'The registration was not fixed.' }, deleteAgv: { ja: '消しませんでした。', en: 'It was not deleted.' } });

/** 開いている画面。revision は、開いたときの版（送るときに添える）。 */
type Dialog = { readonly kind: keyof typeof NOT_SENT; readonly id: string; readonly revision: string };

/** 走行と配車の両方に登録してある。 */
const registeredBoth = (e: AgvEntry) => e.registration !== 'trafficOnly' && e.registration !== 'dispatchOnly';

/** AGV の一覧と、加える・変える・そろえる・消す。 */
export function AgvSection({ entries, types, carriers, permissions, offline, revision, command, onAddAgv, onChangeAgv, onAlignAgv, onDeleteAgv }: AgvSectionProps) {
  const offlineNote = offline ? offlineText(say({ ja: 'AGV を加えたり変えたりできません', en: 'AGVs cannot be added or changed' })) : null;
  // 加える画面（開いたときの版。閉じていれば null）
  const [adding, setAdding] = useState<string | null>(null);
  const [opened, setOpened] = useOpenTarget(
    (d: Dialog) => entries.find((e) => e.id === d.id),
    (d) => command.setNotice(say({ ja: `${d.id} は、もう登録にありません（ほかの画面で消されたかもしれません）。${NOT_SENT[d.kind]}`, en: `${d.id} is no longer registered (it may have been deleted on another screen). ${NOT_SENT[d.kind]}` })),
  );
  const open = (kind: Dialog['kind'], id: string) => setOpened({ kind, id, revision });
  const close = () => {
    setAdding(null);
    setOpened(null);
  };
  const deleting = opened?.key.kind === 'deleteAgv' ? opened : null;
  // 加える・変える・そろえる画面
  const form: (AgvForm & { readonly revision: string }) | null =
    adding !== null
      ? { kind: 'addAgv', revision: adding }
      : opened !== null && opened.key.kind !== 'deleteAgv'
        ? { kind: opened.key.kind, entry: opened.target, revision: opened.key.revision }
        : null;
  const deleteBlocked =
    deleting === null
      ? null
      : sendBlockedReason(
          (permissions.has('agvDelete') ? null : needsPermission(say({ ja: 'AGV を消す', en: 'Deleting AGVs' }))) ?? offlineNote ?? (registeredBoth(deleting.target) ? agvChangeBlockedReason(deleting.target) : null),
          null,
          command.sending,
        );
  // 入力の画面を開いたあとに送れなくなったら、保存を押せなくして、わけを出す（入れた値は残す）
  const saving = form?.kind === 'addAgv' ? 'agvAdd' : form?.kind === 'alignAgv' ? 'agvAlign' : 'agvEdit';
  const saveBlocked = sendBlockedReason(permissions.has(saving) ? null : needsPermission(say({ ja: '保存', en: 'Saving' })), offlineNote, command.sending);

  return (
    <>
      <section aria-labelledby="agv-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="agv-title" className="m-0 text-lg font-bold">
            AGV
          </h2>
          <button type="button" disabled={!permissions.has('agvAdd') || offlineNote !== null || command.sending} onClick={() => setAdding(revision)} className={plainButton}>
            {say({ ja: 'AGV を加える', en: 'Add AGV' })}
          </button>
        </div>
        <BlockedNote text={offlineNote} />
        <MissingPermissions what={say({ ja: 'この一覧の操作', en: 'Using this list' })} operations={OPERATIONS} permissions={permissions} />
        <Notice text={command.notice} />
        <p className="m-0 text-sm text-ink-muted">{say({ ja: '新しく加えた AGV と、初めて通信してきて自動で登録した AGV は、切り離しから始めます（自動で登録した AGV は、種類とキャリアの種類を入れるまで動かしません）。マップの上に置いて位置リセットをしてから、コントロールステータスを切り替えてください。', en: 'AGVs you add, and AGVs registered automatically when they first connect, start as detached (automatically registered AGVs are not moved until you enter their type and carrier type). Place the AGV on the map, reset its position, then switch its control status.' })}</p>
        <DataTable columns={['AGV', say({ ja: 'AGV の種類', en: 'AGV type' }), say({ ja: 'キャリアの種類', en: 'Carrier type' }), say({ ja: 'コントロールステータス', en: 'Control status' }), say({ ja: '登録', en: 'Registration' })]} buttons={say({ ja: '操作', en: 'Actions' })} minWidth="min-w-[820px]">
          {sortAgvEntries(entries).map((e) => {
            const odd = !registeredBoth(e);
            const unconfigured = e.registration === 'unconfigured';
            const reason = offlineNote ?? (odd ? null : agvChangeBlockedReason(e));
            return (
              <tr key={e.id} className={`border-b border-disabled-border ${odd || unconfigured ? 'bg-white' : ''}`}>
                <td className={`${td} font-number text-[17px] font-bold`}>{e.id}</td>
                <td className={td}>{e.type === null ? '－' : typeNameOf(types, e.type)}</td>
                <td className={td}>{e.carrier ?? '－'}</td>
                <td className={td}>{e.control === null ? '－' : controlStatusLabel[e.control]}</td>
                <td className={`${td} font-bold ${odd || unconfigured ? 'text-attention' : 'text-running'}`}>{registrationLabel[e.registration]}</td>
                <td className="px-3 py-1.5">
                  <RowActions reason={offlineNote === null ? reason : null}>
                    {odd ? (
                      <button type="button" disabled={!permissions.has('agvAlign') || reason !== null || command.sending} onClick={() => open('alignAgv', e.id)} className={darkButton}>
                        {say({ ja: '登録をそろえる', en: 'Fix registration' })}
                      </button>
                    ) : unconfigured ? (
                      <button type="button" disabled={!permissions.has('agvEdit') || reason !== null || command.sending} onClick={() => open('changeAgv', e.id)} className={darkButton}>
                        {say({ ja: '種類を入れる', en: 'Set type' })}
                      </button>
                    ) : (
                      <button type="button" disabled={!permissions.has('agvEdit') || reason !== null || command.sending} onClick={() => open('changeAgv', e.id)} className={plainButton}>
                        {say({ ja: '変える', en: 'Change' })}
                      </button>
                    )}
                    <button type="button" disabled={!permissions.has('agvDelete') || reason !== null || command.sending} onClick={() => open('deleteAgv', e.id)} className={plainButton}>
                      {say({ ja: '消す', en: 'Delete' })}
                    </button>
                  </RowActions>
                </td>
              </tr>
            );
          })}
        </DataTable>
      </section>

      {form !== null && (
        <AgvDialog
          form={form}
          existingIds={entries.map((e) => e.id)}
          types={types.map((t) => [t.id, t.name] as const)}
          carriers={carriers}
          onSave={(draft) => {
            close();
            command.send(() =>
              form.kind === 'addAgv'
                ? onAddAgv(draft, form.revision)
                : (form.kind === 'alignAgv' ? onAlignAgv : onChangeAgv)(form.entry.id, { type: draft.type, carrier: draft.carrier }, form.revision),
            );
          }}
          onCancel={close}
          blocked={saveBlocked}
        />
      )}
      {deleting !== null && (
        <ConfirmDialog
          title={say({ ja: `${deleting.key.id} を消しますか？`, en: `Delete ${deleting.key.id}?` })}
          body={say({ ja: '交通整理と配車の両方から、この AGV の登録を消します。消した登録は、元に戻せません。', en: 'The registration of this AGV is deleted from both traffic control and dispatching. This cannot be undone.' })}
          confirmLabel={say({ ja: 'AGV を消す', en: 'Delete AGV' })}
          tone="danger"
          blocked={deleteBlocked}
          onConfirm={() => {
            close();
            command.send(() => onDeleteAgv(deleting.key.id, deleting.key.revision));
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
      ? say({ ja: 'AGV を加える', en: 'Add AGV' })
      : form.kind === 'alignAgv'
        ? say({ ja: `${entry.id} の登録をそろえる`, en: `Fix the registration of ${entry.id}` })
        : entry.registration === 'unconfigured'
          ? say({ ja: `${entry.id} の種類とキャリアの種類を入れる`, en: `Set the type and carrier type of ${entry.id}` })
          : say({ ja: `${entry.id} を変える`, en: `Change ${entry.id}` });

  return (
    <FormDialog title={title} onCancel={onCancel}>
      <p className={note}>
        {form.kind === 'alignAgv'
          ? say({ ja: `${entry?.registration === 'trafficOnly' ? say({ ja: '配車', en: 'dispatching' }) : say({ ja: '走行', en: 'traffic control' })}の側に足りない項目を入れて、両方に登録します。そろえた AGV は、切り離しから始めます。`, en: `Enter what is missing in ${entry?.registration === 'trafficOnly' ? say({ ja: '配車', en: 'dispatching' }) : say({ ja: '走行', en: 'traffic control' })} to register the AGV in both. It will start as detached.` })
          : say({ ja: '保存した AGV は、切り離しのまま、両方（走行と配車）に登録します。', en: 'The AGV is saved as detached and registered in both traffic control and dispatching.' })}
      </p>
      {entry === null && (
        <TextField label={say({ ja: 'AGV の番号', en: 'AGV number' })} value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />
      )}
      {showType && <Choice label={say({ ja: 'AGV の種類', en: 'AGV type' })} value={draft.type} options={types} onChange={(type) => setDraft((d) => ({ ...d, type }))} />}
      {showCarrier && <Choice label={say({ ja: 'キャリアの種類', en: 'Carrier type' })} value={draft.carrier} options={carriers} onChange={(carrier) => setDraft((d) => ({ ...d, carrier }))} />}
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: 'AGV を保存する', en: 'Save AGV' })} onCancel={onCancel} onSave={() => onSave({ ...draft, id: draft.id.trim() })} />
    </FormDialog>
  );
}
