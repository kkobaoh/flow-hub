import { say } from '../shared/i18n/language';
import { useState } from 'react';
import type { MapDraft } from '../features/routing/mapEdit';
import type { Permissions } from '../features/auth/permissions';
import { darkButton, note, section, TextField } from '../shared/components/forms';
import { isPositiveWholeNumber } from '../shared/utils/numberInput';

export interface FirstMapPageProps {
  readonly permissions: Permissions;
  /** パネルのない下書きから、編集を始める（まだ保存はしない）。 */
  readonly onStart: (draft: MapDraft) => void;
}

/** 公開中のマップも下書きもないときの、マップの編集（docs/screens.md の「6 マップの編集」）。パネルの一辺を入れて、空のマップから始める。 */
export function FirstMapPage({ permissions, onStart }: FirstMapPageProps) {
  const [size, setSize] = useState('');
  if (!permissions.has('mapEdit')) {
    return <p className={`${section} m-0 text-[15px] text-ink-muted`}>{say({ ja: '公開中のマップも下書きもありません。編集担当者が最初のマップを作ると、ここに出ます。', en: 'There is no published map and no draft. The first map appears here once someone with editing permission creates it.' })}</p>;
  }
  const ok = isPositiveWholeNumber(size);
  return (
    <form
      aria-labelledby="first-map-title"
      className={`${section} max-w-xl`}
      onSubmit={(e) => {
        e.preventDefault();
        if (ok) {
          onStart({ layout: { panelSizeMm: Number(size), panels: [], connections: [] }, outlines: {} });
        }
      }}
    >
      <h2 id="first-map-title" className="m-0 text-lg font-bold">
        {say({ ja: '最初のマップを作る', en: 'Create the first map' })}
      </h2>
      <p className="m-0 text-[15px]">{say({ ja: '公開中のマップも下書きもありません。床のパネルの一辺の長さを入れて、空のマップから始めます。', en: 'There is no published map and no draft. Enter the side length of a floor panel to start from an empty map.' })}</p>
      <TextField label={say({ ja: 'パネルの一辺', en: 'Panel side' })} unit="mm" numeric value={size} onChange={setSize} />
      <p className={note}>{say({ ja: '現物のパネルを測って、1 以上の整数（mm）で入れてください。あとで「マップ全体」で直せます。', en: 'Measure an actual panel and enter a whole number of 1 or more (mm). You can change it later under "Whole map".' })}</p>
      <div>
        <button type="submit" disabled={!ok} className={darkButton}>
          {say({ ja: '空のマップから始める', en: 'Start with an empty map' })}
        </button>
      </div>
    </form>
  );
}
