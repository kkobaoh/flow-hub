import { say } from '../shared/i18n/language';
import type { Permissions } from '../features/auth/permissions';
import type { EquipmentId } from '../features/tool/equipment';
import { EquipmentSelect } from '../features/tool/EquipmentSelect';
import { ItemsSection, type ItemsSectionProps } from '../features/tool/inventory/ItemsSection';
import { PlateSections } from '../features/tool/inventory/PlateSections';
import { SummarySection, type SummarySectionProps } from '../features/tool/inventory/SummarySection';
import type { StationInventory } from '../features/tool/station';
import { emptyBox } from '../shared/components/forms';
import { chooseById } from '../shared/utils/listing';
import { useAreaCommands } from '../shared/utils/useCommand';

export interface StationPageProps extends Pick<ItemsSectionProps, 'onShip' | 'onCancelShipment' | 'onFix'>, Pick<SummarySectionProps, 'onResetReplenishment'> {
  readonly stations: readonly StationInventory[];
  /** URL で指定したステーション（マップから来たときなど）。ないときは null。 */
  readonly selected: string | null;
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作を送れない）。 */
  readonly offline: boolean;
  readonly onSelect: (id: EquipmentId) => void;
}

/** ステーションの在庫（docs/screens.md の「4 ステーションの在庫」）。品種ごとの数、補充の待ちを 0 に戻す、出庫とその取り消し、要確認の消耗品を直す。 */
export function StationPage({ stations, selected, varieties, permissions, offline, onSelect, onShip, onCancelShipment, onFix, onResetReplenishment }: StationPageProps) {
  const commands = useAreaCommands<'summary' | 'items'>();
  const station = chooseById(stations, selected);
  if (station === null) {
    return <p className={emptyBox}>{say({ ja: '登録してあるステーションはありません。ステーションは、消耗品の構成の画面で加えます。', en: 'No stations are registered. Add them on the consumable configuration screen.' })}</p>;
  }
  return (
    <>
      {stations.length > 1 ? (
        <EquipmentSelect label={say({ ja: 'ステーション', en: 'Stations' })} value={station.id} items={stations} onSelect={onSelect} />
      ) : (
        <p className="m-0 text-[15px] text-ink-muted">
          {say({ ja: `${station.id}（受け渡しパネル ${station.panel}）`, en: `${station.id} (transfer panel ${station.panel})` })}
        </p>
      )}

      <SummarySection station={station} permissions={permissions} offline={offline} command={commands('summary')} onResetReplenishment={onResetReplenishment} />
      {(station.emptyPlates.length > 0 || station.plateRequests.length > 0) && <PlateSections station={station} />}
      <ItemsSection
        station={station}
        varieties={varieties}
        permissions={permissions}
        offline={offline}
        command={commands('items')}
        onShip={onShip}
        onCancelShipment={onCancelShipment}
        onFix={onFix}
      />
    </>
  );
}
