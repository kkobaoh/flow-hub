import { say } from '../i18n/language';
import { Choice } from './forms';

/** 所在を直すときに選ぶ欄：所在の種類と、その場所のシリアルナンバー（ローダー、装置、ステーション）。種類を選び直したら、場所も選び直す。 */
export function PlaceFields({
  kinds,
  kind,
  target,
  targetName,
  targets,
  onChange,
}: {
  /** 選べる所在の種類。 */
  readonly kinds: readonly string[];
  /** 選んでいる種類（まだなら空）。 */
  readonly kind: string;
  /** 選んでいる場所（まだなら空）。 */
  readonly target: string;
  /** 選んでいる種類の、場所の名前（「ローダー」「装置」など）。 */
  readonly targetName: string;
  /** 選んでいる種類で選べる場所。 */
  readonly targets: readonly string[];
  readonly onChange: (kind: string, target: string) => void;
}) {
  return (
    <>
      <Choice label={say({ ja: '所在の種類', en: 'Location type' })} value={kind} options={kinds} onChange={(k) => onChange(k, '')} />
      {kind !== '' && <Choice label={targetName} value={target} options={targets} onChange={(t) => onChange(kind, t)} />}
    </>
  );
}
