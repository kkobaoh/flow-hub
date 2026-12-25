import { say } from '../../shared/i18n/language';
import { useId } from 'react';
import { conditionLabel, type Condition } from './station';

const CONDITIONS = ['new', 'used'] as const satisfies readonly Condition[];

/** 新品か中古品かを選ぶ欄（在庫の手入力と、要確認の消耗品を直す画面）。はじめは未選択にできる。 */
export function ConditionChoice({ value, onChange }: { readonly value: Condition | null; readonly onChange: (condition: Condition) => void }) {
  const name = useId();
  return (
    <fieldset className="m-0 flex flex-col gap-1.5 border-0 p-0">
      <legend className="p-0 text-sm font-bold">{say({ ja: '新品・中古品', en: 'New or used' })}</legend>
      <div className="flex gap-4">
        {CONDITIONS.map((c) => (
          <label key={c} className="flex min-h-11 items-center gap-1.5 text-[15px]">
            <input type="radio" name={name} value={c} checked={value === c} onChange={() => onChange(c)} className="size-5 accent-graphite" />
            {conditionLabel[c]}
          </label>
        ))}
      </div>
    </fieldset>
  );
}
