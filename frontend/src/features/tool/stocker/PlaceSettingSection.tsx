import { say } from '../../../shared/i18n/language';
import { listSeparator } from '../../../shared/i18n/language';
import { DataTable } from '../../../shared/components/DataTable';
import { widePlainButton as plainButton } from '../../../shared/components/forms';
import type { Permissions } from '../../auth/permissions';
import type { SavedPlace } from '../api/consumableCommands';
import { placeDraftOf, placeProblem, toSavedPlaces, type DeviceInside, type PlaceDraft } from '../devices';
import { placeTone } from './placeTone';
import { NumberInput, SettingFooter, SettingFrame, useSettingDraft, VarietyAdder } from './SettingEditor';

/** 置き場所ごとの設定（docs/screens.md の「3 装置とストッカー」）。置き場所ごとに、プレートに載せる品種と個数と、装置ごとの優先度を決める。 */
export function PlaceSettingSection({
  device,
  varieties,
  permissions,
  offline,
  revision,
  onSave,
}: {
  readonly device: DeviceInside;
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  readonly offline: boolean;
  /** ストッカーの設定の今の版。 */
  readonly revision: string;
  /** 保存する（revision は、変え始めたときの版）。 */
  readonly onSave: (places: readonly SavedPlace[], revision: string) => Promise<string | null>;
}) {
  const { draft, change, begin, cancel, save, saving, notice, blocked } = useSettingDraft<readonly PlaceDraft[]>(revision, permissions, offline);
  const problem = draft === null ? null : placeProblem(draft);

  const editPlace = (number: number, next: (p: PlaceDraft) => PlaceDraft) => change((d) => d.map((p) => (p.number === number ? next(p) : p)));

  return (
    <SettingFrame
      id="place-setting-title"
      title={say({ ja: 'ストッカーの設定（置き場所ごと）', en: 'Stocker settings (by place)' })}
      beginLabel={say({ ja: '置き場所の設定を変える（段取り替え）', en: 'Change place settings (setup change)' })}
      editing={draft !== null}
      blocked={blocked}
      explanation={say({ ja: '置き場所ごとに、そのプレートに載せる品種と個数を決めます。置き場所が空いたら、設定どおりのプレートをステーションに頼んで届けます。プレートは、載っているものがすべて廃棄になったときか、装置から回収の指示があったときに回収します。設定を変えても、置いてあるプレートは回収するまでそのままです。優先度は、生産を止めないための順位です（1 が一番先。空なら設定しない）。', en: 'For each place, set the varieties and counts to put on its plate. When a place becomes free, a plate with these settings is requested from a station and delivered. A plate is collected when everything on it is to be discarded or when the device asks for collection. Changing the settings does not affect a plate already there until it is collected. The priority is used to keep production running (1 comes first; leave empty for none).' })}
      onBegin={() => begin(placeDraftOf(device.places))}
    >
      <DataTable columns={[say({ ja: '置き場所', en: 'Place' }), say({ ja: '載せる品種と個数', en: 'Varieties and counts' }), say({ ja: '優先度', en: 'Priority' }), say({ ja: 'いまの様子', en: 'Now' })]} minWidth="min-w-[640px]">
        {device.places.map((place) => {
          const editing = draft?.find((p) => p.number === place.number) ?? null;
          return (
            <tr key={place.number} className="border-b border-disabled-border align-top">
              <td className="px-3 py-2.5 font-bold">{say({ ja: `置き場所${place.number}`, en: `Place ${place.number}` })}</td>
              <td className="px-3 py-2.5">
                {editing === null ? (
                  place.counts.length === 0 ? (
                    '－'
                  ) : (
                    place.counts.map((c) => say({ ja: `${c.variety} ${c.count}個`, en: `${c.variety} x${c.count}` })).join(listSeparator())
                  )
                ) : (
                  <PlaceLinesEditor
                    draft={editing}
                    varieties={varieties}
                    onChange={(next) => editPlace(place.number, next)}
                  />
                )}
              </td>
              <td className="px-3 py-2.5">
                {editing === null ? (
                  <span className="font-number text-[17px] font-semibold">{place.priority ?? '－'}</span>
                ) : (
                  <NumberInput label={say({ ja: `置き場所${place.number} の優先度`, en: `Priority of place ${place.number}` })} min={1} value={editing.priority} placeholder={say({ ja: 'なし', en: 'None' })} onChange={(v) => editPlace(place.number, (p) => ({ ...p, priority: v }))} />
                )}
              </td>
              <td className={`px-3 py-2.5 font-bold ${placeTone[place.tone]}`}>{place.state}</td>
            </tr>
          );
        })}
      </DataTable>

      {draft !== null && (
        <SettingFooter
          problem={problem}
          notice={notice}
          blocked={blocked}
          saving={saving}
          saveLabel={say({ ja: '置き場所の設定を保存する', en: 'Save place settings' })}
          onCancel={cancel}
          onSave={() => save((opened) => onSave(toSavedPlaces(draft), opened))}
        />
      )}
    </SettingFrame>
  );
}

/** 編集中の置き場所1つの品種と個数（個数を変える、外す、品種を加える）。 */
function PlaceLinesEditor({
  draft,
  varieties,
  onChange,
}: {
  readonly draft: PlaceDraft;
  readonly varieties: readonly string[];
  readonly onChange: (change: (p: PlaceDraft) => PlaceDraft) => void;
}) {
  const choices = varieties.filter((v) => !draft.lines.some((l) => l.variety === v));
  const where = say({ ja: `置き場所${draft.number}`, en: `Place ${draft.number}` });
  return (
    <div className="flex flex-col gap-1.5">
      {draft.lines.map((line) => (
        <div key={line.variety} className="flex items-center gap-2">
          <span className="min-w-[110px] font-bold">{line.variety}</span>
          <NumberInput label={say({ ja: `${where} の ${line.variety} の個数`, en: `${where}: count of ${line.variety}` })} min={1} value={line.count} onChange={(v) => onChange((p) => ({ ...p, lines: p.lines.map((l) => (l.variety === line.variety ? { ...l, count: v } : l)) }))} />
          <button
            type="button"
            aria-label={say({ ja: `${where} から ${line.variety} を外す`, en: `Remove ${line.variety} from ${where}` })}
            onClick={() => onChange((p) => ({ ...p, lines: p.lines.filter((l) => l.variety !== line.variety) }))}
            className={plainButton}
          >
            {say({ ja: '外す', en: 'Remove' })}
          </button>
        </div>
      ))}
      <VarietyAdder
        label={say({ ja: `${where} に加える品種`, en: `Variety to add to ${where}` })}
        buttonLabel={say({ ja: `${where} に品種を加える`, en: `Add variety to ${where}` })}
        choices={choices}
        compact
        onAdd={(variety) => onChange((p) => ({ ...p, lines: [...p.lines, { variety, count: '' }] }))}
      />
    </div>
  );
}
