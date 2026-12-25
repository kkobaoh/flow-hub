import { say } from '../../../shared/i18n/language';
import { useState, type ReactNode } from 'react';
import { field, wideDarkButton as darkButton, widePlainButton as plainButton, wideSection as section } from '../../../shared/components/forms';
import { BlockedNote, Notice } from '../../../shared/components/Notice';
import { useEditing } from '../../../shared/utils/editing';
import { needsPermission, offlineText } from '../../../shared/utils/sendBlocked';
import { useCommand } from '../../../shared/utils/useCommand';
import type { Permissions } from '../../auth/permissions';

/** ストッカーの設定の、変えている途中の値と、送っている様子（品種ごとの設定と、置き場所ごとの設定で同じ）。 */
export function useSettingDraft<D>(revision: string, permissions: Permissions, offline: boolean) {
  const [draft, setDraft] = useState<D | null>(null);
  useEditing(draft !== null);
  // 変え始めたときの版（保存するときに添える。そのあいだにほかの人が変えていたら、サーバーが断る）
  const [opened, setOpened] = useState(revision);
  const { sending: saving, notice, setNotice, send } = useCommand();
  return {
    /** 変えている途中の値。変えていなければ null。 */
    draft,
    /** 途中の値を変える（変えていなければ、何もしない）。 */
    change: (next: (draft: D) => D) => setDraft((d) => (d === null ? null : next(d))),
    begin: (initial: D) => {
      setOpened(revision);
      setDraft(initial);
    },
    cancel: () => {
      setDraft(null);
      setNotice(null);
    },
    /** 送って、受け付けられたら終える。断られたら、わけを出して、入れた値は残す。 */
    save: (operation: (revision: string) => Promise<string | null>) => void send(() => operation(opened), () => setDraft(null)),
    saving,
    notice,
    /** 今は設定を変えられないわけ（変えられるなら null）。 */
    blocked: !permissions.has('stockerSetting') ? needsPermission(say({ ja: 'ストッカーの設定', en: 'Stocker settings' })) : offline ? offlineText(say({ ja: '設定を変えられません', en: 'settings cannot be changed' })) : null,
  };
}

/** 設定の囲み（見出し、変え始めるボタン、説明、変えられないわけ）。children は、設定の表。 */
export function SettingFrame({
  id,
  title,
  beginLabel,
  editing,
  blocked,
  explanation,
  onBegin,
  children,
}: {
  /** 見出しの id。 */
  readonly id: string;
  readonly title: string;
  readonly beginLabel: string;
  readonly editing: boolean;
  readonly blocked: string | null;
  readonly explanation: string;
  readonly onBegin: () => void;
  readonly children: ReactNode;
}) {
  return (
    <section aria-labelledby={id} className={section}>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id={id} className="m-0 text-lg font-bold">
          {title}
        </h2>
        {!editing && (
          <button type="button" disabled={blocked !== null} onClick={onBegin} className={plainButton}>
            {beginLabel}
          </button>
        )}
      </div>
      <p className="m-0 text-sm text-ink-muted">{explanation}</p>
      <BlockedNote text={blocked} />
      {children}
    </section>
  );
}

/** 表の中で、数（個数、優先度）を入れる欄。 */
export function NumberInput({ label, min, value, placeholder, onChange }: { readonly label: string; readonly min: number; readonly value: string; readonly placeholder?: string; readonly onChange: (value: string) => void }) {
  return (
    <input
      type="number"
      min={min}
      step={1}
      inputMode="numeric"
      value={value}
      placeholder={placeholder}
      aria-label={label}
      onChange={(e) => onChange(e.target.value)}
      className="min-h-10 w-22 rounded-md border border-control-border bg-white px-2 font-number text-[17px] font-semibold focus-visible:outline-3 focus-visible:outline-focus"
    />
  );
}


/** ストッカーの設定を変えているときの下の行（問題か断られたわけ、やめる、保存する）。children は、左に並べる欄（品種を加えるなど）。 */
export function SettingFooter({
  problem,
  notice,
  blocked,
  saving,
  saveLabel,
  onCancel,
  onSave,
  children,
}: {
  readonly problem: string | null;
  readonly notice: string | null;
  /** 今は送れないわけ（表の上に出しているので、ここでは押せなくするだけ）。 */
  readonly blocked: string | null;
  readonly saving: boolean;
  readonly saveLabel: string;
  readonly onCancel: () => void;
  readonly onSave: () => void;
  readonly children?: ReactNode;
}) {
  return (
    <div className="flex flex-col gap-3">
      <Notice text={problem ?? notice} />
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-2">{children}</div>
        <div className="flex gap-2">
          <button type="button" onClick={onCancel} className={plainButton}>
            {say({ ja: 'やめる', en: 'Cancel' })}
          </button>
          <button type="button" disabled={problem !== null || blocked !== null || saving} onClick={onSave} className={darkButton}>
            {saving ? say({ ja: '保存しています', en: 'Saving' }) : saveLabel}
          </button>
        </div>
      </div>
    </div>
  );
}

/** 設定に加える品種を選んで加える欄。choices は、まだ設定にない品種。 */
export function VarietyAdder({
  label,
  buttonLabel,
  choices,
  compact = false,
  onAdd,
}: {
  /** 選ぶ欄の読み上げの名前。 */
  readonly label: string;
  /** 「加える」の読み上げの名前（同じボタンが並ぶとき）。 */
  readonly buttonLabel?: string;
  readonly choices: readonly string[];
  /** 表の中に出す小さい形。 */
  readonly compact?: boolean;
  readonly onAdd: (variety: string) => void;
}) {
  const [adding, setAdding] = useState('');
  return (
    <div className="flex flex-wrap items-center gap-2">
      <select
        aria-label={label}
        value={adding}
        onChange={(e) => setAdding(e.target.value)}
        disabled={choices.length === 0}
        className={
          compact
            ? 'min-h-10 rounded-lg border border-control-border bg-white px-2 text-sm text-graphite focus-visible:outline-3 focus-visible:outline-focus disabled:bg-ground'
            : `${field} disabled:bg-ground`
        }
      >
        <option value="">{say({ ja: '品種を選ぶ', en: 'Choose a variety' })}</option>
        {choices.map((v) => (
          <option key={v} value={v}>
            {v}
          </option>
        ))}
      </select>
      <button
        type="button"
        aria-label={buttonLabel}
        disabled={adding === ''}
        onClick={() => {
          onAdd(adding);
          setAdding('');
        }}
        className={plainButton}
      >
        {say({ ja: '加える', en: 'Add' })}
      </button>
    </div>
  );
}
