import { useState } from 'react';
import { ConfirmDialog } from '../../shared/components/ConfirmDialog';
import { DataTable } from '../../shared/components/DataTable';
import { darkButton, field, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField } from '../../shared/components/forms';
import { dateTimeOf } from '../../shared/utils/dateTime';
import { sortById } from '../../shared/utils/listing';
import { useOpenTarget } from '../../shared/utils/useOpenTarget';
import { NO_ADMIN, roleChangeBlockedReason, stateLabel, userProblem, type Role, type UserAccount } from './users';

/** 渡されていない操作は、押せなくする（管理者のロールだけに渡す）。 */
export interface UserSectionProps {
  readonly users: readonly UserAccount[];
  readonly roles: readonly Role[];
  /** 今ログインしている人（自分のパスワードは、仮のパスワードにできない）。 */
  readonly currentUserId?: string;
  readonly onChangeRole?: ((user: string, role: string) => void) | undefined;
  readonly onUnlock?: ((user: string) => void) | undefined;
  /** 仮のパスワードにする。システムが作ったパスワードを返す（画面で一度だけ見せる）。 */
  readonly onResetPassword?: ((user: string) => Promise<string>) | undefined;
  /** ユーザーを加える（デフォルトのロールを付ける）。システムが作った仮のパスワードを返す。 */
  readonly onAddUser?: ((user: string) => Promise<string>) | undefined;
  /** 今はサーバーへ送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
  /** 作っている仮のパスワードを、できたら見せる。 */
  readonly showPassword: (user: string, made: Promise<string>) => void;
  /** 送らずにやめたわけを、画面の上に出す。 */
  readonly inform: (text: string) => void;
}

/** ユーザーの一覧と、加える・ロールを変える・仮のパスワードにする・ロックを外す。 */
export function UserSection({ users, roles, currentUserId, onChangeRole, onUnlock, onResetPassword, onAddUser, blocked, showPassword, inform }: UserSectionProps) {
  const [adding, setAdding] = useState(false);
  const [resetting, setResetting] = useOpenTarget(
    (id: string) => users.find((u) => u.id === id),
    (id) => inform(`${id} は、もう一覧にありません。仮のパスワードにしませんでした。`),
  );
  const locked = blocked !== null;
  const defaultRole = roles.find((r) => r.isDefault);
  return (
    <>
      <section aria-label="ユーザー" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <p className="m-0 max-w-[70ch] text-sm text-ink-muted">
            新しいユーザーには、デフォルトのロール（{defaultRole?.name ?? '－'}）を付けます。パスワードを忘れた人には、仮のパスワードを設定します（次のログインで変更を求めます）。
          </p>
          <button type="button" disabled={!onAddUser || locked} onClick={() => setAdding(true)} className={plainButton}>
            ユーザーを加える
          </button>
        </div>
        <DataTable columns={['ユーザー ID', 'ロール', '最後のログイン', '状態']} buttons="操作" minWidth="min-w-[860px]">
          {sortById(users).map((u) => {
              const reason = onChangeRole ? roleChangeBlockedReason(u, users, roles) : NO_ADMIN;
              return (
                <tr key={u.id} className="border-b border-disabled-border">
                  <td className={`${td} font-number text-[17px] font-bold`}>{u.id}</td>
                  <td className={td}>
                    <select
                      aria-label={`${u.id} のロール`}
                      value={u.role}
                      disabled={reason !== null || locked}
                      onChange={(e) => onChangeRole?.(u.id, e.target.value)}
                      className={`${field} disabled:bg-ground`}
                    >
                      {roles.map((r) => (
                        <option key={r.id} value={r.id}>
                          {r.name}
                        </option>
                      ))}
                    </select>
                    {reason !== null && onChangeRole && <p className={`${note} mt-1`}>{reason}</p>}
                  </td>
                  <td className={`${td} font-number text-base font-medium`}>{u.lastLogin === null ? '－' : dateTimeOf(u.lastLogin)}</td>
                  <td className={`${td} font-bold ${u.state.kind === 'active' ? 'text-running' : 'text-attention'}`}>{stateLabel(u.state)}</td>
                  <td className="px-3 py-1.5">
                    <RowActions reason={null}>
                      {u.state.kind === 'locked' && (
                        <button type="button" disabled={!onUnlock || locked} onClick={() => onUnlock?.(u.id)} className={darkButton}>
                          ロックを外す
                        </button>
                      )}
                      <button type="button" disabled={!onResetPassword || locked || currentUserId === u.id} onClick={() => setResetting(u.id)} className={plainButton}>
                        仮のパスワードにする
                      </button>
                    </RowActions>
                  </td>
                </tr>
              );
            })}
        </DataTable>
      </section>

      {onAddUser && adding && (
        <AddUserDialog
          existing={users.map((u) => u.id)}
          defaultRole={defaultRole?.name ?? '－'}
          onSave={(id) => {
            setAdding(false);
            showPassword(id, onAddUser(id));
          }}
          onCancel={() => setAdding(false)}
          blocked={blocked}
        />
      )}
      {resetting !== null && (
        <ConfirmDialog
          title={`${resetting.key} を仮のパスワードにしますか？`}
          body="現在のパスワードは使えなくなり、すべての端末で再ログインが必要になります。新しい仮パスワードは一度だけ表示します。ログインの失敗回数とロックは引き継ぎます。"
          confirmLabel="仮のパスワードにする"
          tone="danger"
          blocked={onResetPassword ? blocked : NO_ADMIN}
          onConfirm={() => {
            setResetting(null);
            if (onResetPassword) showPassword(resetting.key, onResetPassword(resetting.key));
          }}
          onCancel={() => setResetting(null)}
        />
      )}
    </>
  );
}

function AddUserDialog({
  existing,
  defaultRole,
  onSave,
  onCancel,
  blocked,
}: {
  readonly existing: readonly string[];
  readonly defaultRole: string;
  readonly onSave: (id: string) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [id, setId] = useState('');
  return (
    <FormDialog title="ユーザーを加える" onCancel={onCancel}>
      <p className={note}>デフォルトのロール（{defaultRole}）を付けます。仮のパスワードはシステムが作り、加えたあとに一度だけ見せます。</p>
      <TextField label="ユーザー ID" value={id} onChange={setId} />
      <FormFooter blocked={blocked} problem={userProblem(id, existing)} saveLabel="ユーザーを加える" onCancel={onCancel} onSave={() => onSave(id.trim())} />
    </FormDialog>
  );
}
