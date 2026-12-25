import { say, listSeparator } from '../../shared/i18n/language';
import type { Permission, Permissions } from './permissions';

/** 一覧の操作のうち、パーミッションがなくて押せないものを、まとめて1行で出す（すべてあれば、何も出さない）。 */
export function MissingPermissions({
  what,
  operations,
  permissions,
}: {
  /** 「この一覧の操作」「ワークの操作」など。 */
  readonly what: string;
  /** 操作のパーミッションと、操作の名前。 */
  readonly operations: readonly (readonly [Permission, string])[];
  readonly permissions: Permissions;
}) {
  const missing = operations.filter(([permission]) => !permissions.has(permission)).map(([, name]) => name);
  return missing.length === 0 ? null : (
    <p className="m-0 text-sm text-ink-muted">
      {say({ ja: `${what}には、操作権限が必要です（${missing.join(listSeparator())}）。`, en: `${what} requires permission (${missing.join(listSeparator())}).` })}
    </p>
  );
}
