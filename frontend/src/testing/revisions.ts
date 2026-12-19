import type { ConfigurationSnapshot } from '../features/tool/api/configurationSnapshot';
import type { FleetSnapshot } from '../features/fleet/api/fleetSnapshot';
import type { EquipmentStatusSnapshot } from '../features/tool/api/equipmentStatus';

/** テストで使う、消耗品の構成のタブごとの版。 */
export const configurationRevisions: ConfigurationSnapshot['revisions'] = {
  process: 'r-process',
  kind: 'r-kind',
  plate: 'r-plate',
  variety: 'r-variety',
  device: 'r-device',
  station: 'r-station',
  deviceWork: 'r-deviceWork',
  loader: 'r-loader',
  recipe: 'r-recipe',
  workSize: 'r-workSize',
  frameType: 'r-frameType',
};

/** テストで使う、AGV の登録と AGV の種類の版。 */
export const fleetRevisions: FleetSnapshot['revisions'] = { agv: 'r-agv', agvType: 'r-agvType' };

/** テストで使う、ストッカーの設定の版。 */
export const equipmentRevisions: EquipmentStatusSnapshot['revisions'] = { stocker: 'r-stocker' };
