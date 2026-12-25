import { listSeparator, say } from '../../shared/i18n/language';
import { useState } from 'react';
import { noReplyText } from '../../shared/api/postCommand';
import { ConfirmDialog } from '../../shared/components/ConfirmDialog';
import { DataTable } from '../../shared/components/DataTable';
import { Choice, FormDialog, FormFooter, plainButton, RowActions, section, td, TextField } from '../../shared/components/forms';
import { Notice } from '../../shared/components/Notice';
import { errorText } from '../../shared/utils/errorText';
import { waitingText } from '../../shared/utils/sendBlocked';
import { useOpenTarget } from '../../shared/utils/useOpenTarget';
import { permissionLabels, type Permission } from '../auth/permissions';
import { durationLabel, durationUnitLabel, noAdmin, roleDeleteBlockedReason, roleProblem, type Duration, type DurationUnit, type Role, type RoleDraft, type UserAccount } from './users';

/** 渡されていない操作は、押せなくする（管理者のロールだけに渡す）。 */
export interface RoleSectionProps {
  readonly roles: readonly Role[];
  /** ユーザー（付けている数を出し、付けてあるロールは消せない）。 */
  readonly users: readonly UserAccount[];
  /** ロールを保存する。original は直すロールの id（加えるときは null）。 */
  readonly onSaveRole?:
    | ((original: string | null, role: { readonly name: string; readonly timeout: Duration; readonly permissions?: readonly Permission[] }) => void | Promise<void>)
    | undefined;
  readonly onDeleteRole?: ((id: string) => void) | undefined;
  readonly onMakeDefault?: ((id: string) => void) | undefined;
  /** 今はサーバーへ送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
  /** 送らずにやめたわけを、画面の上に出す。 */
  readonly inform: (text: string) => void;
}

/** 変える・消すロール。名前は、なくなったときの知らせに使う（開いたときの名前）。 */
type RoleRef = { readonly id: string; readonly name: string };

/** ロールの一覧と、加える・変える・消す・デフォルトにする。 */
export function RoleSection({ roles, users, onSaveRole, onDeleteRole, onMakeDefault, blocked, inform }: RoleSectionProps) {
  const [adding, setAdding] = useState(false);
  const roleOf = (role: RoleRef) => roles.find((r) => r.id === role.id);
  const [editing, setEditing] = useOpenTarget(roleOf, ({ name }) => inform(say({ ja: `${name} は、もうありません（ほかの画面で消されたかもしれません）。変えませんでした。`, en: `${name} no longer exists (it may have been deleted on another screen). It was not changed.` })));
  const [deleting, setDeleting] = useOpenTarget(roleOf, ({ name }) => inform(say({ ja: `${name} は、もうありません（ほかの画面で消されたかもしれません）。消しませんでした。`, en: `${name} no longer exists (it may have been deleted on another screen). It was not deleted.` })));
  const locked = blocked !== null;
  const deleteBlocked = deleting === null ? null : !onDeleteRole ? noAdmin() : (roleDeleteBlockedReason(deleting.target, users) ?? blocked);
  return (
    <>
      <section aria-label={say({ ja: 'ロール', en: 'Roles' })} className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <p className="m-0 max-w-[70ch] text-sm text-ink-muted">
            {say({ ja: '管理者のロールは、名前とパーミッションが固定で、消せません。デフォルトのロールは消せません（中身は変えられます）。', en: 'The administrator role has a fixed name and permissions and cannot be deleted. The default role cannot be deleted (its contents can be changed).' })}
          </p>
          <button type="button" disabled={!onSaveRole || locked} onClick={() => setAdding(true)} className={plainButton}>
            {say({ ja: 'ロールを加える', en: 'Add role' })}
          </button>
        </div>
        <DataTable columns={[say({ ja: 'ロール', en: 'Role' }), say({ ja: 'ユーザーの数', en: 'Users' }), say({ ja: '操作がないままログインしておける時間', en: 'Log out after no activity for' }), say({ ja: '印', en: 'Mark' })]} buttons={say({ ja: '操作', en: 'Actions' })} minWidth="min-w-[860px]">
          {roles.map((r) => {
            const reason = roleDeleteBlockedReason(r, users);
            return (
              <tr key={r.id} className="border-b border-disabled-border">
                <td className={`${td} font-bold`}>{r.name}</td>
                <td className={`${td} font-number text-[17px] font-semibold`}>{users.filter((u) => u.role === r.id).length}</td>
                <td className={td}>{durationLabel(r.timeout)}</td>
                <td className={td}>{[r.isDefault ? say({ ja: 'デフォルト', en: 'Default' }) : '', r.fixed ? say({ ja: '固定', en: 'Fixed' }) : ''].filter((m) => m !== '').join(listSeparator())}</td>
                <td className="px-3 py-1.5">
                  <RowActions reason={onDeleteRole && !r.fixed && !r.isDefault ? reason : null}>
                    {!r.isDefault && !r.fixed && (
                      <button type="button" disabled={!onMakeDefault || locked} onClick={() => onMakeDefault?.(r.id)} className={plainButton}>
                        {say({ ja: 'デフォルトにする', en: 'Make default' })}
                      </button>
                    )}
                    <button type="button" disabled={!onSaveRole || locked} onClick={() => setEditing(r)} className={plainButton}>
                      {say({ ja: '変える', en: 'Change' })}
                    </button>
                    <button type="button" disabled={!onDeleteRole || reason !== null || locked} onClick={() => setDeleting(r)} className={plainButton}>
                      {say({ ja: '消す', en: 'Delete' })}
                    </button>
                  </RowActions>
                </td>
              </tr>
            );
          })}
        </DataTable>
      </section>

      {(adding || editing !== null) && (
        <RoleDialog
          target={editing?.target ?? null}
          roles={roles}
          onSave={(role) => onSaveRole?.(editing?.key.id ?? null, role)}
          onCancel={() => {
            setAdding(false);
            setEditing(null);
          }}
          blocked={onSaveRole ? blocked : noAdmin()}
        />
      )}
      {deleting !== null && (
        <ConfirmDialog
          title={say({ ja: `${deleting.target.name} を消しますか？`, en: `Delete ${deleting.target.name}?` })}
          body={say({ ja: 'このロールを消します。消したロールは、元に戻せません。', en: 'This role is deleted. This cannot be undone.' })}
          confirmLabel={say({ ja: 'ロールを消す', en: 'Delete role' })}
          tone="danger"
          blocked={deleteBlocked}
          onConfirm={() => {
            onDeleteRole?.(deleting.key.id);
            setDeleting(null);
          }}
          onCancel={() => setDeleting(null)}
        />
      )}
    </>
  );
}

function RoleDialog({
  target,
  roles,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: Role | null;
  readonly roles: readonly Role[];
  readonly onSave: (role: { readonly name: string; readonly timeout: Duration; readonly permissions?: readonly Permission[] }) => void | Promise<void>;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [selected, setSelected] = useState<readonly Permission[]>([]);
  const [draft, setDraft] = useState<RoleDraft>(
    target === null ? { name: '', amount: '8', unit: 'hours' } : { name: target.name, amount: String(target.timeout.amount), unit: target.timeout.unit },
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  async function submit() {
    setBusy(true);
    setError('');
    try {
      await onSave({ name: draft.name.trim(), timeout: { amount: Number(draft.amount), unit: draft.unit }, ...(target === null && { permissions: selected }) });
      onCancel();
    } catch (reason) {
      setError(errorText(reason, noReplyText()));
    } finally {
      setBusy(false);
    }
  }
  const cancel = () => { if (!busy) onCancel(); };
  const problem = roleProblem(draft, roles, target?.id ?? null);
  return (
    <FormDialog title={target === null ? say({ ja: 'ロールを加える', en: 'Add role' }) : say({ ja: `${target.name} を変える`, en: `Change ${target.name}` })} onCancel={cancel}>
      {target?.fixed !== true && <TextField label={say({ ja: 'ロールの名前', en: 'Role name' })} value={draft.name} onChange={(name) => setDraft((d) => ({ ...d, name }))} />}
      <div className="flex items-end gap-2">
        <div className="flex-1">
          <TextField label={say({ ja: 'ログインしておける時間', en: 'Time until logout' })} numeric value={draft.amount} onChange={(amount) => setDraft((d) => ({ ...d, amount }))} />
        </div>
        <Choice
          label={say({ ja: '単位', en: 'Unit' })}
          unselected={false}
          value={draft.unit}
          options={(Object.keys(durationUnitLabel) as DurationUnit[]).map((u) => [u, durationUnitLabel[u]] as const)}
          onChange={(unit) => setDraft((d) => ({ ...d, unit: unit as DurationUnit }))}
        />
      </div>
      {target === null && <fieldset disabled={busy} className="grid gap-2">
        <legend>{say({ ja: '付与するパーミッション', en: 'Permissions to grant' })}</legend>
        {permissionLabels.filter(([key]) => key !== 'userAdmin').map(([key, names]) => [key, say(names)] as const).map(([key, label]) => (
          <label key={key} className="flex gap-2">
            <input type="checkbox" aria-label={label} checked={selected.includes(key)} onChange={event => {
              const checked = event.currentTarget.checked;
              setSelected(previous => checked ? [...previous, key] : previous.filter(value => value !== key));
            }} />{label}
          </label>
        ))}
      </fieldset>}
      <Notice text={error} />
      <FormFooter blocked={blocked ?? (busy ? waitingText() : null)} problem={problem} saveLabel={say({ ja: 'ロールを保存する', en: 'Save role' })} onCancel={cancel} onSave={submit} />
    </FormDialog>
  );
}
