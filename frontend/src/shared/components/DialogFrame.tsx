import type { ReactNode, Ref } from 'react';

/** ダイアログの枠（後ろを暗くする、見出し、Esc で閉じる）。確かめる画面と入力の画面が使う。 */
export function DialogFrame({
  role,
  titleId,
  title,
  describedBy,
  width,
  onCancel,
  frameRef,
  children,
}: {
  /** 入力の画面は dialog、確かめる画面は alertdialog。 */
  readonly role: 'dialog' | 'alertdialog';
  readonly titleId: string;
  readonly title: string;
  /** 説明の文の id。 */
  readonly describedBy?: string;
  /** narrow は確かめる画面、wide は入力の画面。 */
  readonly width: 'narrow' | 'wide';
  readonly onCancel: () => void;
  readonly frameRef?: Ref<HTMLDivElement>;
  readonly children: ReactNode;
}) {
  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-graphite/55 p-4">
      <div
        ref={frameRef}
        role={role}
        aria-modal="true"
        aria-labelledby={titleId}
        aria-describedby={describedBy}
        onKeyDown={(e) => {
          if (e.key === 'Escape') {
            onCancel();
          }
        }}
        className={`flex max-h-full w-full flex-col overflow-y-auto rounded-xl bg-paper p-6 text-graphite ${width === 'narrow' ? 'max-w-[440px] gap-3' : 'max-w-[520px] gap-4'}`}
      >
        <h2 id={titleId} className="m-0 text-xl font-bold">
          {title}
        </h2>
        {children}
      </div>
    </div>
  );
}

/** 今は送れないわけ（ダイアログのボタンの上に出す）。送れるなら何も出さない。 */
export function DialogBlocked({ reason }: { readonly reason: string | null }) {
  return reason === null ? null : (
    <p data-confirm-blocked="" className="m-0 text-sm font-bold text-attention">
      {reason}
    </p>
  );
}

const dialogButton =
  'min-h-11 rounded-lg px-4.5 text-[15px] font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed';
/** 確かめる画面の「やめる」。 */
export const dialogCancelButton = `${dialogButton} border border-control-border bg-white text-graphite`;
/** 確かめる画面の、実行するボタン（色は、呼ぶ側が足す）。 */
export const dialogConfirmButton = `${dialogButton} text-white disabled:bg-disabled-border disabled:text-disabled-text`;
