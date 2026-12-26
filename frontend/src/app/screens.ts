import type { LocalizedText } from '../shared/i18n/language';

/** 画面の一覧（docs/screens.md の「画面の一覧」と同じ）。 */
export type ScreenKey =
  | 'map'
  | 'transports'
  | 'devices'
  | 'station'
  | 'consumables'
  | 'works'
  | 'mapEdit'
  | 'agvs'
  | 'consumableConfig'
  | 'users';

export interface ScreenEntry {
  readonly key: ScreenKey;
  readonly title: LocalizedText;
  /** 「設定」の見出しの下に並べるか（構成を変える画面）。 */
  readonly setting: boolean;
}

export const screens: readonly ScreenEntry[] = [
  { key: 'map', title: { ja: '全体の様子（マップ）', en: 'Overview (map)' }, setting: false },
  { key: 'transports', title: { ja: '搬送の一覧', en: 'Transport list' }, setting: false },
  { key: 'devices', title: { ja: '装置とストッカー', en: 'Devices and stockers' }, setting: false },
  { key: 'station', title: { ja: 'ステーションの在庫', en: 'Station stock' }, setting: false },
  { key: 'consumables', title: { ja: '消耗品の検索と手入力', en: 'Consumable search and manual entry' }, setting: false },
  { key: 'works', title: { ja: 'ワーク', en: 'Workpieces' }, setting: false },
  { key: 'mapEdit', title: { ja: 'マップの編集', en: 'Map editing' }, setting: true },
  { key: 'agvs', title: { ja: 'AGV と AGV の種類の登録', en: 'AGV registration' }, setting: true },
  { key: 'consumableConfig', title: { ja: '消耗品の構成', en: 'Consumable configuration' }, setting: true },
  { key: 'users', title: { ja: 'ユーザーとロールの管理', en: 'Users and roles' }, setting: true },
];

export const pagePermission = {
  map: 'viewMap',
  transports: 'viewTransports',
  devices: 'viewDevices',
  station: 'viewStation',
  consumables: 'viewConsumables',
  works: 'viewWorks',
  mapEdit: 'viewMapEdit',
  agvs: 'viewAgvs',
  consumableConfig: 'viewConsumableConfig',
  users: 'viewUsers',
} as const satisfies Record<ScreenKey, import('../features/auth/permissions').Permission>;
