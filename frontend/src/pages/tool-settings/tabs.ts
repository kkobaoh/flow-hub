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

/** ワークの上位の役割の設定のタブ（ワークの搬送が上位と連携しているときは、出さない。レシピのタブは、レシピと、入庫の指定をするもとの設定）。 */
const WORK_HOST_ROLE_TABS: ReadonlySet<Tab> = new Set(['recipe']);

/** 消耗品の上位の役割の設定のタブ（消耗品のスタンダードのときは、出さない。品種のタブは、品種と入庫の予定）。 */
const CONSUMABLE_HOST_ROLE_TABS: ReadonlySet<Tab> = new Set(['variety']);

/**
 * 画面に出すタブ。ワークか消耗品の上位の役割を上位に任せていれば、その上位の役割の設定のタブを外す
 * （docs/domain/host-link.md「上位と連携するときの画面」「消耗品のスタンダード」）。
 */
export function shownTabs(workLeftToHost: boolean, consumableLeftToHost = false): readonly (readonly [Tab, string])[] {
  return TABS.filter(([key]) => !(workLeftToHost && WORK_HOST_ROLE_TABS.has(key)) && !(consumableLeftToHost && CONSUMABLE_HOST_ROLE_TABS.has(key)));
}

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
