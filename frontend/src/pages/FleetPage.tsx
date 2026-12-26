import type { Permissions } from '../features/auth/permissions';
import type { FleetTab } from '../features/fleet/api/fleetSnapshot';
import { AgvSection, type AgvSectionProps } from '../features/fleet/registration/AgvSection';
import { AgvTypeSection, type AgvTypeSectionProps } from '../features/fleet/registration/AgvTypeSection';
import type { AgvEntry, AgvType, ChargeDefaults } from '../features/fleet/agvRegistration';
import type { Revisions } from '../shared/realtime/revisions';
import { useAreaCommands } from '../shared/utils/useCommand';

/** AGV の操作と、種類の操作（どれも、受け付けたら null、断られたら理由の文を返す）。 */
type FleetOperations = Pick<AgvSectionProps, 'onAddAgv' | 'onChangeAgv' | 'onAlignAgv' | 'onDeleteAgv'> & Pick<AgvTypeSectionProps, 'onSaveType' | 'onDeleteType'>;

export interface FleetPageProps extends FleetOperations {
  readonly entries: readonly AgvEntry[];
  readonly types: readonly AgvType[];
  /** 登録してあるキャリアの種類。 */
  readonly carriers: readonly string[];
  /** 充電の値の、いまの既定値（種類を加えるときに、空の値を埋める）。 */
  readonly defaults: ChargeDefaults;
  readonly permissions: Permissions;
  /** サーバーとつながっていない（種類の操作を送れない）。 */
  readonly offline: boolean;
  /** 今の版（agv：AGV の登録、agvType：AGV の種類。docs/domain/system.md「設定を2人が同時に保存したとき」）。 */
  readonly revisions: Revisions<FleetTab>;
}

/** AGV と AGV の種類の登録（docs/screens.md の「7 AGV と AGV の種類の登録」）。 */
export function FleetPage({ entries, types, carriers, defaults, permissions, offline, revisions, ...operations }: FleetPageProps) {
  const commands = useAreaCommands<'agv' | 'type'>();
  const shared = { entries, types, permissions, offline, ...operations };
  return (
    <>
      <AgvSection {...shared} carriers={carriers} revision={revisions.agv} command={commands('agv')} />
      <AgvTypeSection {...shared} defaults={defaults} revision={revisions.agvType} command={commands('type')} />
    </>
  );
}
