import { say } from '../../shared/i18n/language';
import { sortById } from '../../shared/utils/listing';
import type { EquipmentId } from './equipment';

/** 画面の上で、出す装置（ステーション）を選ぶ欄。番号の順に並べ、受け渡しパネルを添える。 */
export function EquipmentSelect({
  label,
  value,
  items,
  onSelect,
}: {
  /** 「装置」「ステーション」。 */
  readonly label: string;
  readonly value: EquipmentId;
  readonly items: readonly { readonly id: EquipmentId; readonly panel: string }[];
  readonly onSelect: (id: EquipmentId) => void;
}) {
  return (
    <label className="flex items-center gap-2 self-start text-sm font-bold">
      {label}
      <select
        aria-label={label}
        value={value}
        onChange={(e) => onSelect(e.target.value as EquipmentId)}
        className="min-h-11 min-w-[220px] rounded-lg border border-control-border bg-white px-2.5 text-[15px] font-normal text-graphite focus-visible:outline-3 focus-visible:outline-focus"
      >
        {sortById(items).map((i) => (
          <option key={i.id} value={i.id}>
            {say({ ja: `${i.id}（受け渡しパネル ${i.panel}）`, en: `${i.id} (transfer panel ${i.panel})` })}
          </option>
        ))}
      </select>
    </label>
  );
}
