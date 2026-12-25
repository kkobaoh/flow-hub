import { say } from '../i18n/language';
import { CardHeader } from './CardHeader';

export interface GoneCardProps {
  /** カードを開いていたもの（AG0001、AA0001 など）。 */
  readonly id: string;
  readonly onClose: () => void;
  readonly onBack?: (() => void) | undefined;
}

/** カードを開いているあいだに、様子から消えたもの（登録を消した AGV、装置など）。空の枠を残さず、そう出す。 */
export function GoneCard({ id, onClose, onBack }: GoneCardProps) {
  return (
    <section aria-labelledby={`gone-${id}`} className="flex flex-col bg-paper text-graphite">
      <CardHeader titleId={`gone-${id}`} title={id} onClose={onClose} onBack={onBack} />
      <p role="status" className="m-0 px-5 py-4 text-[15px]">
        {say({ ja: `${id} は、もう登録されていません。`, en: `${id} is no longer registered.` })}
      </p>
    </section>
  );
}
