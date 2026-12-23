import { expect, it } from 'vitest';
import serverNames from '../../../../src/FlowHub.Identity/FlowHub.Identity.Contracts/PermissionName.cs?raw';
import { initialRoles, isPermission, permissionLabels } from './permissions';

it('パーミッションの名前と順番が、サーバーの一覧（PermissionName.cs）とそろっている', () => {
  const names = [...serverNames.matchAll(/public const string \w+ = "(\w+)";/g)].map(([, name]) => name);
  expect(names.length).toBeGreaterThan(0);
  expect(permissionLabels.map(([name]) => name)).toEqual(names);
});

it('知っているパーミッションの名前だけを見分ける', () => {
  expect(isPermission('viewMap')).toBe(true);
  expect(isPermission('viewmap')).toBe(false);
  expect(isPermission('')).toBe(false);
});

it('管理者は、すべてのパーミッションを持つ', () => {
  expect([...initialRoles.管理者].sort()).toEqual(permissionLabels.map(([name]) => name).sort());
});
