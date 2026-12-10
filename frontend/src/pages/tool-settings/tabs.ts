import type { Permission, Permissions } from '../../features/auth/permissions';

/** 消耗品の構成のタブ。 */
export type Tab = 'process' | 'kind' | 'plate' | 'variety' | 'device' | 'station' | 'deviceWork' | 'loader' | 'recipe' | 'workSize' | 'frameType';

/** タブと、画面に出す名前（並べる順）。 */
export const TABS: readonly (readonly [Tab, string])[] = [
  ['process', '加工の種類'],
  ['kind', '消耗品の種類'],
  ['plate', 'プレートの種類'],
  ['variety', '品種'],
  ['device', '装置'],
  ['station', 'ステーション'],
  ['deviceWork', '装置のワーク'],
  ['loader', 'ローダー'],
  ['recipe', 'レシピ'],
  ['workSize', 'ワークのサイズ'],
  ['frameType', 'フレームの種類'],
];

/** タブごとの、加える・変える・消すの権限（ない操作は null）。 */
const TAB_PERMISSIONS: Readonly<Record<Tab, { readonly add: Permission | null; readonly edit: Permission | null; readonly delete: Permission | null }>> = {
  process: { add: 'processTypeAdd', edit: null, delete: 'processTypeDelete' },
  kind: { add: null, edit: 'kindEdit', delete: null },
  plate: { add: 'plateTypeAdd', edit: 'plateTypeEdit', delete: 'plateTypeDelete' },
  variety: { add: 'varietyAdd', edit: 'varietyEdit', delete: 'varietyDelete' },
  device: { add: 'equipmentAdd', edit: 'equipmentEdit', delete: 'equipmentDelete' },
  station: { add: 'stationAdd', edit: 'stationEdit', delete: 'stationDelete' },
  deviceWork: { add: 'deviceWorkSettingAdd', edit: 'deviceWorkSettingEdit', delete: 'deviceWorkSettingDelete' },
  loader: { add: 'loaderAdd', edit: 'loaderEdit', delete: 'loaderDelete' },
  recipe: { add: 'recipeAdd', edit: 'recipeEdit', delete: 'recipeDelete' },
  workSize: { add: 'workSizeAdd', edit: null, delete: 'workSizeDelete' },
  frameType: { add: 'frameTypeAdd', edit: null, delete: 'frameTypeDelete' },
};

/** タブで、加える・変える・消すができるか。allowed は、そのタブで何か1つでもできるか。 */
export interface TabActions {
  readonly canAdd: boolean;
  readonly canEdit: boolean;
  readonly canDelete: boolean;
  readonly allowed: boolean;
}

/**
 * タブで、加える・変える・消すができるかを、パーミッションから決める。
 * 品種のタブは ID の対応（arrivalAdd・arrivalRemove）、ステーションのタブは選び方（stationSelection）ができても、許されている。
 */
export function tabActions(tab: Tab, permissions: Permissions): TabActions {
  const actions = TAB_PERMISSIONS[tab];
  const canAdd = actions.add !== null && permissions.has(actions.add);
  const canEdit = actions.edit !== null && permissions.has(actions.edit);
  const canDelete = actions.delete !== null && permissions.has(actions.delete);
  const extra =
    (tab === 'variety' && (permissions.has('arrivalAdd') || permissions.has('arrivalRemove'))) || (tab === 'station' && permissions.has('stationSelection'));
  return { canAdd, canEdit, canDelete, allowed: canAdd || canEdit || canDelete || extra };
}
