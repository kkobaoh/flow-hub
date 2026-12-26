import { say, labeled } from '../../shared/i18n/language';
import { useState } from 'react';
import { darkButton, section, th } from '../../shared/components/forms';
import { useEditing } from '../../shared/utils/editing';
import { permissionLabels, type Permission } from '../auth/permissions';
import type { PermissionChange, Role } from './users';

/** ロールごとのパーミッションの表。変えたものだけを、まとめて保存する。 */
export function PermissionMatrix({
  locked,
  roles,
  onSave,
}: {
  /** 今は送れない（保存を押せなくする。入れた変更は残す）。 */
  readonly locked: boolean;
  readonly roles: readonly Role[];
  /** 変えたパーミッションだけを保存する。返すのは、入れた変更を片付けてよいか（受け付けられたか、すべて取り消した。断られたわけは、渡す側が画面の上に出す）。 */
  readonly onSave: ((changes: readonly PermissionChange[]) => Promise<boolean>) | undefined;
}) {
  const allowed = onSave !== undefined;
  const [entered, setChanges] = useState<readonly PermissionChange[]>([]);
  // 入れた変更のうち、今の一覧と違うものだけ（読み直した一覧で、もう同じになったもの、ロールごとなくなったものは送らない）
  const changes = entered.filter((c) => roles.some((r) => r.id === c.roleId && r.permissions.has(c.permission) !== c.enabled));
  useEditing(changes.length > 0);
  const [saving, setSaving] = useState(false);
  const has = (role: Role, permission: Permission) =>
    changes.find(c => c.roleId === role.id && c.permission === permission)?.enabled ?? role.permissions.has(permission);
  function toggle(role: Role, permission: Permission, enabled: boolean) {
    setChanges(previous => {
      const other = previous.filter(c => c.roleId !== role.id || c.permission !== permission);
      return enabled === role.permissions.has(permission) ? other : [...other, { roleId: role.id, permission, enabled }];
    });
  }
  async function save() {
    setSaving(true);
    try {
      // 応答がない・権限がないなどで断られたら、入れた変更は残す（直すか、もう一度送れるように）
      if (await onSave?.(changes)) {
        setChanges([]);
      }
    } finally {
      setSaving(false);
    }
  }

  return (
    <section aria-labelledby="perm-title" className={section}>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id="perm-title" className="m-0 text-lg font-bold">
          {say({ ja: 'ロールごとのパーミッション', en: 'Permissions by role' })}
        </h2>
        <button type="button" disabled={!allowed || saving || locked || changes.length === 0} onClick={save} className={darkButton}>
          {say({ ja: 'パーミッションを保存する', en: 'Save permissions' })}
        </button>
      </div>
      <div className="relative overflow-x-auto">
        <table className="w-full min-w-[760px] border-collapse text-sm">
          <thead>
            <tr>
              <th scope="col" className={th}>
                {say({ ja: 'パーミッション', en: 'Permission' })}
              </th>
              {roles.map((r) => (
                <th key={r.id} scope="col" className={`${th} text-center`}>
                  {r.name}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {permissionLabels.map(([p, names]) => [p, say(names)] as const).map(([p, label]) => (
              <tr key={p} className="border-b border-disabled-border">
                <th scope="row" className="px-3 py-2 text-left font-normal">
                  {label}
                </th>
                {roles.map((r) => (
                  <td key={r.id} className="px-3 py-2 text-center">
                    <input
                      type="checkbox"
                      checked={has(r, p)}
                      disabled={!allowed || saving || r.fixed || p === 'userAdmin'}
                      onChange={event => toggle(r, p, event.target.checked)}
                      aria-label={labeled(r.name, label)}
                      className="size-5 accent-graphite"
                    />
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}
