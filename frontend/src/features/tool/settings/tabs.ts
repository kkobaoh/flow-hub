import { sayEach } from '../../../shared/i18n/language';
import type { Permission, Permissions } from '../../auth/permissions';
import type { ConfigurationTab } from '../api/configurationSnapshot';

/** 消耗品の構成のタブ（版を持つ単位でもある。サーバーと同じ名前）。 */
export type Tab = ConfigurationTab;

/** タブと、画面に出す名前（並べる順）。 */
export const TABS: readonly (readonly [Tab, string])[] = sayEach([
  ['process', { ja: '加工の種類', en: 'Processing types' }],
  ['kind', { ja: '消耗品の種類', en: 'Consumable types' }],
  ['plate', { ja: 'プレートの種類', en: 'Plate types' }],
  ['variety', { ja: '品種', en: 'Varieties' }],
  ['device', { ja: '装置', en: 'Devices' }],
  ['station', { ja: 'ステーション', en: 'Stations' }],
  ['deviceWork', { ja: '装置のワーク', en: 'Device workpieces' }],
  ['loader', { ja: 'ローダー', en: 'Loaders' }],
  ['recipe', { ja: 'レシピ', en: 'Recipes' }],
  ['workSize', { ja: 'ワークのサイズ', en: 'Workpiece sizes' }],
  ['frameType', { ja: 'フレームの種類', en: 'Frame types' }],
]);

/** ワークの上位の役割の設定のタブ（ワークの搬送が上位と連携しているときは、出さない。レシピのタブは、レシピと、入庫の指定をするもとの設定）。 */
const WORK_HOST_ROLE_TABS: ReadonlySet<Tab> = new Set(['recipe']);

/** 消耗品の上位の役割の設定のタブ（消耗品のスタンダードのときは、出さない。品種のタブは、品種と入庫の予定）。 */
const CONSUMABLE_HOST_ROLE_TABS: ReadonlySet<Tab> = new Set(['variety']);

/**
 * 画面に出すタブ。ワークか消耗品の上位の役割を上位に任せていれば、その上位の役割の設定のタブを外す
 * （docs/domain/host-link.md「上位と連携するときの画面」「消耗品のスタンダード」）。
 */
export function shownTabs(workHostRole: boolean, consumableHostRole = false): readonly (readonly [Tab, string])[] {
  return TABS.filter(([key]) => !(workHostRole && WORK_HOST_ROLE_TABS.has(key)) && !(consumableHostRole && CONSUMABLE_HOST_ROLE_TABS.has(key)));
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
