import { say } from '../shared/i18n/language';
import type { Permissions } from '../features/auth/permissions';
import type { SavedPlace } from '../features/tool/api/consumableCommands';
import { draftOf, slotCapacity, toSaved, type DeviceInside, type SavedRow } from '../features/tool/devices';
import { DeviceInsideSection } from '../features/tool/stocker/DeviceInsideSection';
import { PlaceSettingSection } from '../features/tool/stocker/PlaceSettingSection';
import { VarietySettingSection } from '../features/tool/stocker/VarietySettingSection';
import type { EquipmentId } from '../features/tool/equipment';
import { EquipmentSelect } from '../features/tool/EquipmentSelect';
import { emptyBox } from '../shared/components/forms';
import { chooseById } from '../shared/utils/listing';

export interface DevicesPageProps {
  readonly devices: readonly DeviceInside[];
  /** URL で指定した装置（マップから来たときなど）。ないときは null。 */
  readonly selected: string | null;
  /** 登録してある品種（設定に加えられるもの）。 */
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作を送れない）。 */
  readonly offline: boolean;
  readonly onSelect: (id: EquipmentId) => void;
  /** ストッカーの設定の今の版（すべての装置で1つ。docs/domain/system.md「設定を2人が同時に保存したとき」）。 */
  readonly stockerRevision: string;
  /** 設定を保存する。revision は、設定を変え始めたときの版。受け付けたら null、断られたら理由の文を返す。 */
  readonly onSaveSetting: (id: EquipmentId, setting: readonly SavedRow[], revision: string) => Promise<string | null>;
  /** 置き場所ごとの設定を保存する（品種ごとの設定は、いまのまま送る。revision は、変え始めたときの版）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onSavePlaces: (id: EquipmentId, setting: readonly SavedRow[], places: readonly SavedPlace[], revision: string) => Promise<string | null>;
  /** 置き場所の「確かめてください」を、確かめたことにする（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onResolvePlaceCheck: (id: EquipmentId, place: number) => Promise<string | null>;
}


/** 装置とストッカー（docs/screens.md の「3 装置とストッカー」）。装置の中の様子と、ストッカーの設定（段取り替え）。 */
export function DevicesPage({ devices, selected, varieties, permissions, offline, stockerRevision, onSelect, onSaveSetting, onSavePlaces, onResolvePlaceCheck }: DevicesPageProps) {
  const device = chooseById(devices, selected);
  if (device === null) {
    return <p className={emptyBox}>{say({ ja: '登録してある装置はありません。装置は、消耗品の構成の画面で加えます。', en: 'No devices are registered. Add them on the consumable configuration screen.' })}</p>;
  }

  return (
    <>
      <EquipmentSelect label={say({ ja: '装置', en: 'Devices' })} value={device.id} items={devices} onSelect={onSelect} />
      <DeviceInsideSection key={`${device.id}-inside`} device={device} permissions={permissions} offline={offline} onResolveCheck={(place) => onResolvePlaceCheck(device.id, place)} />
      {(slotCapacity(device) > 0 || device.setting.length > 0) && (
        <VarietySettingSection
          key={device.id}
          device={device}
          varieties={varieties}
          permissions={permissions}
          offline={offline}
          revision={stockerRevision}
          onSave={(rows, revision) => onSaveSetting(device.id, rows, revision)}
        />
      )}
      {device.places.length > 0 && (
        <PlaceSettingSection
          key={`${device.id}-places`}
          device={device}
          varieties={varieties}
          permissions={permissions}
          offline={offline}
          revision={stockerRevision}
          onSave={(places, revision) => onSavePlaces(device.id, toSaved(draftOf(device.setting)), places, revision)}
        />
      )}
    </>
  );
}
