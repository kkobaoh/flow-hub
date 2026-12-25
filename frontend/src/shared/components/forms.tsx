import { say, noted } from '../i18n/language';
import { useEffect, useId, useRef, type ReactNode } from 'react';
import { useEditing } from '../utils/editing';
import { DialogBlocked, DialogFrame } from './DialogFrame';

/** 入力の画面（設定の画面で使う、ボタンと入力欄の見た目と、入力用のダイアログ）。 */

const buttonBase =
  'min-h-11 rounded-lg px-3.5 text-sm font-bold whitespace-nowrap focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed';
export const plainButton = `${buttonBase} border border-control-border bg-white text-graphite disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text`;
export const darkButton = `${buttonBase} bg-graphite text-white disabled:bg-disabled-border disabled:text-disabled-text`;
export const field =
  'min-h-11 rounded-lg border border-control-border bg-white px-2.5 text-[15px] font-normal text-graphite focus-visible:outline-3 focus-visible:outline-focus';
export const note = 'm-0 text-[13px] text-ink-muted';
export const th = 'border-b border-line px-3 py-2 text-left font-bold whitespace-nowrap text-ink-muted';
/** 出すものがないときの囲み。 */
export const emptyBox = 'm-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted';
/** くっつけて並べる切り替え（どちらか1つを選ぶボタン）。 */
export const segment = 'min-h-11 px-3 text-[13px] font-bold focus-visible:outline-3 focus-visible:outline-focus';
export const td = 'px-3 py-2.5 align-top';
export const section = 'flex flex-col gap-3 rounded-[10px] border border-line bg-paper p-5';

/** 横に広いボタンと、間の広い囲み（消耗品と装置の画面）。 */
const wideButtonBase =
  'min-h-11 rounded-lg px-4 text-sm font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed';
export const widePlainButton = `${wideButtonBase} border border-control-border bg-white text-graphite disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text`;
export const wideDarkButton = `${wideButtonBase} bg-graphite text-white disabled:bg-disabled-border disabled:text-disabled-text`;
export const wideSection = 'flex flex-col gap-4 rounded-[10px] border border-line bg-paper p-5';

/** 入力用のダイアログ。開いたら最初の入力欄に焦点を置き、Esc で閉じる。 */
export function FormDialog({ title, onCancel, children }: { readonly title: string; readonly onCancel: () => void; readonly children: ReactNode }) {
  const titleId = useId();
  const ref = useRef<HTMLDivElement>(null);
  useEditing();
  useEffect(() => {
    ref.current?.querySelector<HTMLElement>('input, select')?.focus();
  }, []);
  return (
    <DialogFrame role="dialog" titleId={titleId} title={title} width="wide" onCancel={onCancel} frameRef={ref}>
      {children}
    </DialogFrame>
  );
}

/**
 * 入力の画面の下（保存できない理由、やめる、保存する）。
 * 開いたあとにつながりが切れた・権限がなくなった・送っている途中になったら（blocked）、保存を押せなくして、そのわけを出す
 * （入れた値は残す。docs/screens.md「どの画面にも共通の決まり」）。
 */
export function FormFooter({
  problem,
  blocked,
  saveLabel,
  onCancel,
  onSave,
}: {
  /** 入力の誤り（なければ null）。 */
  readonly problem: string | null;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
  readonly saveLabel: string;
  readonly onCancel: () => void;
  readonly onSave: () => void;
}) {
  return (
    <>
      <DialogBlocked reason={blocked} />
      {problem !== null && <p className="m-0 text-sm text-ink-muted">{problem}</p>}
      <div className="flex flex-wrap justify-end gap-2">
        <button type="button" onClick={onCancel} className={plainButton}>
          {say({ ja: 'やめる', en: 'Cancel' })}
        </button>
        <button type="button" disabled={problem !== null || blocked !== null} onClick={onSave} className={darkButton}>
          {saveLabel}
        </button>
      </div>
    </>
  );
}

/** 見出しつきの選ぶ欄。最初は「選ぶ」（未選択）。 */
export function Choice({
  label,
  value,
  options,
  onChange,
  unselected = true,
  disabled = false,
  disabledOptions = [],
}: {
  readonly label: string;
  readonly value: string;
  readonly options: readonly (string | readonly [string, string])[];
  readonly onChange: (v: string) => void;
  /** 「選ぶ」（未選択）を置くか。 */
  readonly unselected?: boolean;
  /** 選べなくするか。 */
  readonly disabled?: boolean;
  /** 出すが、選べなくする選択肢（値）。今の値がこれでも、そのまま見せる。 */
  readonly disabledOptions?: readonly string[];
}) {
  return (
    <label className="flex flex-col gap-1.5 text-sm font-bold">
      {label}
      <select aria-label={label} value={value} disabled={disabled} onChange={(e) => onChange(e.target.value)} className={field}>
        {unselected && <option value="">{say({ ja: '選ぶ', en: 'Choose' })}</option>}
        {options.map((o) => {
          const [v, text] = typeof o === 'string' ? [o, o] : o;
          return (
            <option key={v} value={v} disabled={disabledOptions.includes(v)}>
              {text}
            </option>
          );
        })}
      </select>
    </label>
  );
}

/** 見出しつきの入力欄。 */
export function TextField({
  label,
  value,
  onChange,
  numeric = false,
  unit,
  placeholder,
  suggestions,
}: {
  readonly label: string;
  readonly value: string;
  readonly onChange: (v: string) => void;
  readonly numeric?: boolean;
  /** 見出しに添える単位（mm/s など）。 */
  readonly unit?: string | undefined;
  readonly placeholder?: string | undefined;
  /** 入れる候補（選んでも、ほかの文字を入れてもよい）。 */
  readonly suggestions?: readonly string[] | undefined;
}) {
  const listId = useId();
  return (
    <label className="flex flex-col gap-1.5 text-sm font-bold">
      {unit === undefined ? label : noted(label, unit)}
      <input
        aria-label={label}
        type={numeric ? 'number' : 'text'}
        inputMode={numeric ? 'numeric' : undefined}
        step={numeric ? 1 : undefined}
        placeholder={placeholder}
        list={suggestions === undefined ? undefined : listId}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        className={`${field} ${numeric ? 'font-number text-[17px] font-semibold' : ''}`}
      />
      {suggestions !== undefined && (
        <datalist id={listId}>
          {suggestions.map((s) => (
            <option key={s} value={s} />
          ))}
        </datalist>
      )}
    </label>
  );
}

/** 表の行の操作ボタンと、押せない理由。 */
export function RowActions({ reason, children }: { readonly reason: string | null; readonly children: ReactNode }) {
  return (
    <>
      <div className="flex justify-end gap-2">{children}</div>
      {reason !== null && <p className={`${note} mt-1 ml-auto max-w-64 text-right`}>{reason}</p>}
    </>
  );
}
