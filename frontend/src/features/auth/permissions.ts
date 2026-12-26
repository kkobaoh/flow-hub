import type { LocalizedText } from '../../shared/i18n/language';
/**
 * パーミッションと、画面に出す名前（docs/screens.md の「パーミッションと最初のロール」の表の順）。
 * パーミッションの一覧のもとは、ここだけ（型もここから引く）。足すときは、サーバーの PermissionName.cs と両方に足す（そろっていることは、テストで確かめる）。
 */
export const permissionLabels = [
  ['viewMap', { ja: '全体の様子（マップ）の閲覧', en: 'View: Overview (map)' }],
  ['viewTransports', { ja: '搬送の一覧の閲覧', en: 'View: Transport list' }],
  ['viewDevices', { ja: '装置とストッカーの閲覧', en: 'View: Devices and stockers' }],
  ['viewStation', { ja: 'ステーションの在庫の閲覧', en: 'View: Station stock' }],
  ['viewConsumables', { ja: '消耗品の検索と手入力の閲覧', en: 'View: Consumable search and manual entry' }],
  ['viewMapEdit', { ja: 'マップの編集の閲覧', en: 'View: Map editing' }],
  ['viewAgvs', { ja: 'AGV と AGV の種類の登録の閲覧', en: 'View: AGV registration' }],
  ['viewConsumableConfig', { ja: '消耗品の構成の閲覧', en: 'View: Consumable configuration' }],
  ['viewUsers', { ja: 'ユーザーとロールの管理の閲覧', en: 'View: Users and roles' }],
  ['viewWorks', { ja: 'ワークの閲覧', en: 'View: Workpieces' }],
  ['systemStart', { ja: '運転状態のスタート', en: 'Start the system' }],
  ['systemStop', { ja: '運転状態の停止', en: 'Stop the system' }],
  ['emergencyStop', { ja: '緊急停止', en: 'Emergency stop' }],
  ['transportCancel', { ja: '搬送の取りやめ、中断した搬送のやり直し・取りやめ', en: 'Cancel transports; retry or cancel interrupted transports' }],
  ['controlBasic', { ja: 'コントロールステータス：オート ⇔ 割り当て停止', en: 'Control status: Automatic ⇔ Assignment stopped' }],
  ['stockerSetting', { ja: 'ストッカーの設定（段取り替え）', en: 'Stocker settings (setup change)' }],
  ['consumableShip', { ja: '消耗品の出庫', en: 'Ship consumables' }],
  ['consumableCorrect', { ja: '要確認の消耗品の修正', en: 'Correct consumables that need checking' }],
  ['designate', { ja: '消耗品の指名（AGV での交換を含む）', en: 'Designate consumables (including swaps on an AGV)' }],
  ['cancelDesignation', { ja: '消耗品の指名取消', en: 'Cancel consumable designations' }],
  ['workDesignate', { ja: 'ワークの入庫の指定（レシピ・サイズ・優先度）', en: 'Workpiece receiving designations (recipe, size, priority)' }],
  ['workPriority', { ja: 'ワークの優先度の変更', en: 'Change workpiece priority' }],
  ['workCorrect', { ja: 'ワークの手直し（仮の ID を直す、所在を直す、取り除いた）', en: 'Correct workpieces (temporary IDs, locations, removal)' }],
  ['workProcessingRetry', { ja: '加工のリクエストの出し直し', en: 'Resend processing requests' }],
  ['controlAdvanced', { ja: 'コントロールステータス：マニュアル・ロック・切り離し（と、切り離しから戻す）', en: 'Control status: Manual, Locked, Detached (and return from Detached)' }],
  ['alarmClear', { ja: 'アラームクリア', en: 'Clear alarms' }],
  ['positionReset', { ja: '位置リセット', en: 'Reset position' }],
  ['manualMove', { ja: 'マニュアル操作（移動）', en: 'Manual operation (move)' }],
  ['manualStep', { ja: 'マニュアル操作（単発動作）', en: 'Manual operation (single step)' }],
  ['manualCarrier', { ja: 'マニュアル操作（キャリア昇降）', en: 'Manual operation (raise and lower the carrier)' }],
  ['stockCreate', { ja: '在庫の手入力（登録）', en: 'Manual stock entry (register)' }],
  ['stockUpdate', { ja: '在庫の手入力（修正）', en: 'Manual stock entry (correct)' }],
  ['stockDelete', { ja: '在庫の手入力（削除）', en: 'Manual stock entry (delete)' }],
  ['agvAdd', { ja: 'AGV の追加', en: 'Add AGVs' }],
  ['agvEdit', { ja: 'AGV の登録内容の変更', en: 'Change AGV registrations' }],
  ['agvDelete', { ja: 'AGV の削除', en: 'Delete AGVs' }],
  ['agvAlign', { ja: 'AGV の登録の食い違いをそろえる', en: 'Fix inconsistent AGV registrations' }],
  ['agvTypeAdd', { ja: 'AGV の種類の追加', en: 'Add AGV types' }],
  ['agvTypeEdit', { ja: 'AGV の種類の変更', en: 'Change AGV types' }],
  ['agvTypeDelete', { ja: 'AGV の種類の削除', en: 'Delete AGV types' }],
  ['mapValidate', { ja: 'マップの下書きの検証', en: 'Validate the map draft' }],
  ['carrierHeight', { ja: 'キャリア高さの設定', en: 'Set carrier heights' }],
  ['mapEdit', { ja: 'マップの編集・下書きの保存', en: 'Edit the map and save the draft' }],
  ['mapPublish', { ja: 'マップの公開', en: 'Publish the map' }],
  ['processTypeAdd', { ja: '加工の種類の追加', en: 'Add processing types' }],
  ['processTypeDelete', { ja: '加工の種類の削除', en: 'Delete processing types' }],
  ['kindEdit', { ja: '消耗品の種類の設定', en: 'Set consumable types' }],
  ['plateTypeAdd', { ja: 'プレートの種類の追加', en: 'Add plate types' }],
  ['plateTypeEdit', { ja: 'プレートの種類の変更', en: 'Change plate types' }],
  ['plateTypeDelete', { ja: 'プレートの種類の削除', en: 'Delete plate types' }],
  ['varietyAdd', { ja: '品種の追加', en: 'Add varieties' }],
  ['varietyEdit', { ja: '品種の変更', en: 'Change varieties' }],
  ['varietyDelete', { ja: '品種の削除', en: 'Delete varieties' }],
  ['equipmentAdd', { ja: '装置の追加', en: 'Add devices' }],
  ['equipmentEdit', { ja: '装置の変更', en: 'Change devices' }],
  ['equipmentDelete', { ja: '装置の削除', en: 'Delete devices' }],
  ['stationAdd', { ja: 'ステーションの追加', en: 'Add stations' }],
  ['stationEdit', { ja: 'ステーションの変更', en: 'Change stations' }],
  ['stationDelete', { ja: 'ステーションの削除', en: 'Delete stations' }],
  ['stationSelection', { ja: 'ステーションの選び方の設定', en: 'Set how stations are chosen' }],
  ['arrivalAdd', { ja: '入庫予定の追加', en: 'Add receiving plans' }],
  ['arrivalRemove', { ja: '入庫予定の解除', en: 'Remove receiving plans' }],
  ['replenishmentWaitCancel', { ja: '補充の待ちを取り消す', en: 'Cancel waiting replenishment' }], // 品種ごとの、補充を頼んでまだ入っていない数を 0 に戻す
  ['workSizeAdd', { ja: 'ワークのサイズの追加', en: 'Add workpiece sizes' }],
  ['workSizeDelete', { ja: 'ワークのサイズの削除', en: 'Delete workpiece sizes' }],
  ['frameTypeAdd', { ja: 'フレームの種類の追加', en: 'Add frame types' }],
  ['frameTypeDelete', { ja: 'フレームの種類の削除', en: 'Delete frame types' }],
  ['deviceWorkSettingAdd', { ja: '装置のワークの設定の追加', en: 'Add device workpiece settings' }],
  ['deviceWorkSettingEdit', { ja: '装置のワークの設定の変更', en: 'Change device workpiece settings' }],
  ['deviceWorkSettingDelete', { ja: '装置のワークの設定の削除', en: 'Delete device workpiece settings' }],
  ['loaderAdd', { ja: 'ローダーの追加', en: 'Add loaders' }],
  ['loaderEdit', { ja: 'ローダーの変更', en: 'Change loaders' }],
  ['loaderDelete', { ja: 'ローダーの削除', en: 'Delete loaders' }],
  ['recipeAdd', { ja: 'レシピの追加', en: 'Add recipes' }],
  ['recipeEdit', { ja: 'レシピの変更', en: 'Change recipes' }],
  ['recipeDelete', { ja: 'レシピの削除', en: 'Delete recipes' }],
  ['userAdmin', { ja: 'ユーザーとロールの管理', en: 'Manage users and roles' }],
] as const satisfies readonly (readonly [string, LocalizedText])[];

/** パーミッション（サーバーの名前と同じ文字）。 */
export type Permission = (typeof permissionLabels)[number][0];

const names: ReadonlySet<string> = new Set(permissionLabels.map(([name]) => name));

/** この画面が知っているパーミッションの名前か。 */
export const isPermission = (name: string): name is Permission => names.has(name);

export type Permissions = ReadonlySet<Permission>;

const viewer: Permission[] = ['viewMap', 'viewTransports', 'viewDevices', 'viewStation', 'viewConsumables', 'viewMapEdit', 'viewAgvs', 'viewConsumableConfig', 'viewUsers', 'viewWorks'];
const operator: Permission[] = [...viewer, 'systemStart', 'systemStop', 'emergencyStop', 'transportCancel', 'controlBasic', 'stockerSetting', 'consumableShip', 'consumableCorrect', 'designate', 'cancelDesignation', 'workDesignate', 'workPriority', 'workCorrect', 'workProcessingRetry'];
const maintainer: Permission[] = [...operator, 'controlAdvanced', 'alarmClear', 'positionReset', 'manualMove', 'manualStep', 'manualCarrier', 'stockCreate', 'stockUpdate', 'stockDelete'];
const admin: Permission[] = [...maintainer, 'agvAdd', 'agvEdit', 'agvDelete', 'agvAlign', 'agvTypeAdd', 'agvTypeEdit', 'agvTypeDelete', 'mapValidate', 'carrierHeight', 'mapEdit', 'mapPublish', 'processTypeAdd', 'processTypeDelete', 'kindEdit', 'plateTypeAdd', 'plateTypeEdit', 'plateTypeDelete', 'varietyAdd', 'varietyEdit', 'varietyDelete', 'equipmentAdd', 'equipmentEdit', 'equipmentDelete', 'stationAdd', 'stationEdit', 'stationDelete', 'stationSelection', 'arrivalAdd', 'arrivalRemove', 'replenishmentWaitCancel', 'workSizeAdd', 'workSizeDelete', 'frameTypeAdd', 'frameTypeDelete', 'deviceWorkSettingAdd', 'deviceWorkSettingEdit', 'deviceWorkSettingDelete', 'loaderAdd', 'loaderEdit', 'loaderDelete', 'recipeAdd', 'recipeEdit', 'recipeDelete', 'userAdmin'];

/** 最初から用意する4つのロール（Storybook とテストの見本。本物は、サーバーから受け取る）。 */
export const initialRoles = {
  閲覧のみ: new Set(viewer) as Permissions,
  運用: new Set(operator) as Permissions,
  保守: new Set(maintainer) as Permissions,
  管理者: new Set(admin) as Permissions,
} as const;
