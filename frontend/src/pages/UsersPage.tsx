import { useState, type ReactNode } from 'react';
import { useIssuedPassword } from '../features/user-management/IssuedPassword';
import { PermissionMatrix } from '../features/user-management/PermissionMatrix';
import { RoleSection, type RoleSectionProps } from '../features/user-management/RoleSection';
import { NO_ADMIN, type PermissionChange } from '../features/user-management/users';
import { UserSection, type UserSectionProps } from '../features/user-management/UserSection';
import { BlockedNote, Notice } from '../shared/components/Notice';
import { Tabs } from '../shared/components/Tabs';

/** 渡されていない操作は、押せなくする（管理者のロールだけに渡す）。 */
export interface UsersPageProps extends Omit<UserSectionProps, 'showPassword' | 'inform'>, Omit<RoleSectionProps, 'inform'> {
  /** 仮のパスワードを見せる画面を閉じた。 */
  readonly onIssuedClosed?: () => void;
  /** 変えたパーミッションだけを保存する。返すのは、入れた変更を片付けてよいか（受け付けられたか、すべて取り消した。断られたわけは、渡す側が画面の上に出す）。 */
  readonly onSavePermissionChanges?: ((changes: readonly PermissionChange[]) => Promise<boolean>) | undefined;
  /** 今はサーバーへ送れないわけ（つながっていない、送っている途中）。送れるなら null。 */
  readonly blocked: string | null;
  /** 操作の記録（管理者だけ）。渡さなければ、タブを出さない。 */
  readonly operationLog?: ReactNode;
}

/** ユーザーとロールの管理（docs/screens.md の「9 ユーザーとロールの管理」）。 */
export function UsersPage({ operationLog, blocked, onIssuedClosed, onSavePermissionChanges, ...props }: UsersPageProps) {
  const [tab, setTab] = useState<'users' | 'roles' | 'operations'>('users');
  const [notice, setNotice] = useState<string | null>(null);
  const issued = useIssuedPassword(onIssuedClosed);
  // つながっていない・送っている途中・仮のパスワードを作っている途中は、どの操作も押せない
  const sendBlocked = blocked ?? (issued.issuing ? '仮のパスワードを作っています。' : null);

  return (
    <>
      <p className="m-0 text-sm font-bold">{props.onAddUser ? 'ユーザーの追加、ロールの付け替え、ロックの解除ができます。' : NO_ADMIN}</p>
      <BlockedNote text={blocked} />
      <Notice text={notice} role="status" />
      <Tabs
        label="管理するもの"
        tabs={[['users', 'ユーザー'], ['roles', 'ロール'], ...(operationLog ? [['operations', '操作の記録'] as const] : [])] as const}
        current={tab}
        onSelect={setTab}
      />

      {tab === 'operations' && operationLog ? (
        operationLog
      ) : tab === 'roles' ? (
        <>
          <RoleSection {...props} blocked={sendBlocked} inform={setNotice} />
          <PermissionMatrix locked={sendBlocked !== null} roles={props.roles} onSave={onSavePermissionChanges} />
        </>
      ) : (
        <UserSection {...props} blocked={sendBlocked} showPassword={issued.show} inform={setNotice} />
      )}
      {issued.dialog}
    </>
  );
}
