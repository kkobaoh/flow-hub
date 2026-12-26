import { say } from '../i18n/language';
import { useEffect, useId, useRef } from 'react';
import { DialogBlocked, dialogCancelButton, dialogConfirmButton, DialogFrame } from './DialogFrame';

export interface ConfirmDialogProps {
  readonly title: string;
  readonly body: string;
  /** 実行するボタンの文言（「停止する」など。何が起きるかを書く）。 */
  readonly confirmLabel: string;
  /** 実行するボタンの色。danger は止める・消すなど、影響の大きい操作。 */
  readonly tone: 'primary' | 'danger' | 'neutral';
  /**
   * 今の様子では実行できない理由（開いたあとに、つながりが切れた、パーミッションを失った、相手の様子が変わった など）。
   * あるあいだは実行するボタンを押せなくし、理由を出す（docs/screens.md「画面とサーバーの通信」）。「やめる」はいつでも押せる。
   */
  readonly blocked?: string | null;
  readonly onConfirm: () => void;
  readonly onCancel: () => void;
}

const toneClass: Record<ConfirmDialogProps['tone'], string> = {
  primary: 'bg-running',
  danger: 'bg-estop',
  neutral: 'bg-graphite',
};

/** 影響の大きい操作の前に出す、確かめる画面。開いたら「やめる」に焦点を置き、Esc でも閉じる。 */
export function ConfirmDialog({ title, body, confirmLabel, tone, blocked = null, onConfirm, onCancel }: ConfirmDialogProps) {
  const titleId = useId();
  const bodyId = useId();
  const cancelRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    cancelRef.current?.focus();
  }, []);

  return (
    <DialogFrame role="alertdialog" titleId={titleId} title={title} describedBy={bodyId} width="narrow" onCancel={onCancel}>
      <p id={bodyId} className="m-0 text-[15px] leading-relaxed">
        {body}
      </p>
      <DialogBlocked reason={blocked} />
      <div className="mt-2 flex flex-wrap justify-end gap-2">
        <button ref={cancelRef} type="button" onClick={onCancel} className={dialogCancelButton}>
          {say({ ja: 'やめる', en: 'Cancel' })}
        </button>
        <button type="button" disabled={blocked !== null} onClick={() => blocked === null && onConfirm()} className={`${dialogConfirmButton} ${toneClass[tone]}`}>
          {confirmLabel}
        </button>
      </div>
    </DialogFrame>
  );
}
