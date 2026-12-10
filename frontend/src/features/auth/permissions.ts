/** パーミッション（docs/screens.md の「パーミッションと最初のロール」の各行）。 */
export type Permission =
  | 'viewMap'
  | 'viewTransports'
  | 'viewDevices'
  | 'viewStation'
  | 'viewConsumables'
  | 'viewMapEdit'
  | 'viewAgvs'
  | 'viewConsumableConfig'
  | 'viewUsers'
  | 'viewWorks'
  | 'systemStart'
  | 'systemStop'
  | 'emergencyStop' // 緊急停止
  | 'transportCancel' // 搬送の取りやめ、中断した搬送のやり直し・取りやめ
  | 'controlBasic' // コントロールステータス：オート ⇔ 割り当て停止
  | 'stockerSetting' // ストッカーの設定（段取り替え）
  | 'consumableShip'
  | 'consumableCorrect'
  | 'designate'
  | 'cancelDesignation'
  | 'workDesignate'
  | 'workPriority'
  | 'workCorrect'
  | 'workProcessingRetry'
  | 'controlAdvanced' // コントロールステータス：マニュアル・ロック・切り離し（と、切り離しから戻す）
  | 'alarmClear'
  | 'positionReset'
  | 'manualMove'
  | 'manualStep'
  | 'manualCarrier'
  | 'stockCreate'
  | 'stockUpdate'
  | 'stockDelete'
  | 'agvAdd'
  | 'agvEdit'
  | 'agvDelete'
  | 'agvAlign'
  | 'agvTypeAdd'
  | 'agvTypeEdit'
  | 'agvTypeDelete'
  | 'mapValidate'
  | 'carrierHeight'
  | 'mapEdit'
  | 'mapPublish'
  | 'processTypeAdd'
  | 'processTypeDelete'
  | 'kindEdit'
  | 'plateTypeAdd'
  | 'plateTypeEdit'
  | 'plateTypeDelete'
  | 'varietyAdd'
  | 'varietyEdit'
  | 'varietyDelete'
  | 'equipmentAdd'
  | 'equipmentEdit'
  | 'equipmentDelete'
  | 'stationAdd'
  | 'stationEdit'
  | 'stationDelete'
  | 'stationSelection'
  | 'arrivalAdd'
  | 'arrivalRemove'
  | 'replenishmentWaitCancel' // 補充の待ちを取り消す（品種ごとの、補充を頼んでまだ入っていない数を 0 に戻す）
  | 'workSizeAdd'
  | 'workSizeDelete'
  | 'frameTypeAdd'
  | 'frameTypeDelete'
  | 'deviceWorkSettingAdd'
  | 'deviceWorkSettingEdit'
  | 'deviceWorkSettingDelete'
  | 'loaderAdd'
  | 'loaderEdit'
  | 'loaderDelete'
  | 'recipeAdd'
  | 'recipeEdit'
  | 'recipeDelete'
  | 'userAdmin'; // ユーザーとロールの管理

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

/** 画面に出すパーミッションの名前（docs/screens.md の表の順）。「すべての画面を見る」は、どのロールも持つので入れない。 */
export const permissionLabels: readonly (readonly [Permission, string])[] = [
  ['viewMap', '全体の様子（マップ）の閲覧'],
  ['viewTransports', '搬送の一覧の閲覧'],
  ['viewDevices', '装置とストッカーの閲覧'],
  ['viewStation', 'ステーションの在庫の閲覧'],
  ['viewConsumables', '消耗品の検索と手入力の閲覧'],
  ['viewMapEdit', 'マップの編集の閲覧'],
  ['viewAgvs', 'AGV と AGV の種類の登録の閲覧'],
  ['viewConsumableConfig', '消耗品の構成の閲覧'],
  ['viewUsers', 'ユーザーとロールの管理の閲覧'],
  ['viewWorks', 'ワークの閲覧'],
  ['systemStart', '運転状態のスタート'],
  ['systemStop', '運転状態の停止'],
  ['emergencyStop', '緊急停止'],
  ['transportCancel', '搬送の取りやめ、中断した搬送のやり直し・取りやめ'],
  ['controlBasic', 'コントロールステータス：オート ⇔ 割り当て停止'],
  ['stockerSetting', 'ストッカーの設定（段取り替え）'],
  ['consumableShip', '消耗品の出庫'],
  ['consumableCorrect', '要確認の消耗品の修正'],
  ['designate', '消耗品の指名（AGV での交換を含む）'],
  ['cancelDesignation', '消耗品の指名取消'],
  ['workDesignate', 'ワークの入庫の指定（レシピ・サイズ・優先度）'],
  ['workPriority', 'ワークの優先度の変更'],
  ['workCorrect', 'ワークの手直し（仮の ID を直す、所在を直す、取り除いた）'],
  ['workProcessingRetry', '加工のリクエストの出し直し'],
  ['controlAdvanced', 'コントロールステータス：マニュアル・ロック・切り離し（と、切り離しから戻す）'],
  ['alarmClear', 'アラームクリア'],
  ['positionReset', '位置リセット'],
  ['manualMove', 'マニュアル操作（移動）'],
  ['manualStep', 'マニュアル操作（単発動作）'],
  ['manualCarrier', 'マニュアル操作（キャリア昇降）'],
  ['stockCreate', '在庫の手入力（登録）'],
  ['stockUpdate', '在庫の手入力（修正）'],
  ['stockDelete', '在庫の手入力（削除）'],
  ['agvAdd', 'AGV の追加'],
  ['agvEdit', 'AGV の登録内容の変更'],
  ['agvDelete', 'AGV の削除'],
  ['agvAlign', 'AGV の登録の食い違いをそろえる'],
  ['agvTypeAdd', 'AGV の種類の追加'],
  ['agvTypeEdit', 'AGV の種類の変更'],
  ['agvTypeDelete', 'AGV の種類の削除'],
  ['mapValidate', 'マップの下書きの検証'],
  ['carrierHeight', 'キャリア高さの設定'],
  ['mapEdit', 'マップの編集・下書きの保存'],
  ['mapPublish', 'マップの公開'],
  ['processTypeAdd', '加工の種類の追加'],
  ['processTypeDelete', '加工の種類の削除'],
  ['kindEdit', '消耗品の種類の設定'],
  ['plateTypeAdd', 'プレートの種類の追加'],
  ['plateTypeEdit', 'プレートの種類の変更'],
  ['plateTypeDelete', 'プレートの種類の削除'],
  ['varietyAdd', '品種の追加'],
  ['varietyEdit', '品種の変更'],
  ['varietyDelete', '品種の削除'],
  ['equipmentAdd', '装置の追加'],
  ['equipmentEdit', '装置の変更'],
  ['equipmentDelete', '装置の削除'],
  ['stationAdd', 'ステーションの追加'],
  ['stationEdit', 'ステーションの変更'],
  ['stationDelete', 'ステーションの削除'],
  ['stationSelection', 'ステーションの選び方の設定'],
  ['arrivalAdd', '入庫予定の追加'],
  ['arrivalRemove', '入庫予定の解除'],
  ['replenishmentWaitCancel', '補充の待ちを取り消す'],
  ['workSizeAdd', 'ワークのサイズの追加'],
  ['workSizeDelete', 'ワークのサイズの削除'],
  ['frameTypeAdd', 'フレームの種類の追加'],
  ['frameTypeDelete', 'フレームの種類の削除'],
  ['deviceWorkSettingAdd', '装置のワークの設定の追加'],
  ['deviceWorkSettingEdit', '装置のワークの設定の変更'],
  ['deviceWorkSettingDelete', '装置のワークの設定の削除'],
  ['loaderAdd', 'ローダーの追加'],
  ['loaderEdit', 'ローダーの変更'],
  ['loaderDelete', 'ローダーの削除'],
  ['recipeAdd', 'レシピの追加'],
  ['recipeEdit', 'レシピの変更'],
  ['recipeDelete', 'レシピの削除'],
  ['userAdmin', 'ユーザーとロールの管理'],
];
