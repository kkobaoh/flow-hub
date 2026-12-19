import { useState, type ReactNode } from 'react';
import type { EquipmentId } from '../features/tool/equipment';
import { byIdNumber } from '../shared/utils/listing';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import type { SavedPlace } from '../features/tool/api/consumableCommands';
import {
  chooseDevice,
  draftOf,
  placeCheckBlockedReason,
  placeDraftOf,
  placeProblem,
  toSavedPlaces,
  type PlaceDraft,
  settingProblem,
  slotCapacity,
  toSaved,
  type DeviceInside,
  type DraftRow,
  type HeldConsumable,
  type PlatePlaceBox,
  type SavedRow,
  type SettingRow,
  type SlotContent,
} from '../features/tool/devices';
import type { Permissions } from '../features/auth/permissions';

export interface DevicesPageProps {
  readonly devices: readonly DeviceInside[];
  /** URL で指定した装置（マップから来たときなど）。ないときは null。 */
  readonly selected: string | null;
  /** 登録してある品種（設定に加えられるもの）。 */
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作を送れない）。 */
  readonly offline: boolean;
  readonly onSelect: (id: EquipmentId) => void;
  /** ストッカーの設定の今の版（すべての装置で1つ。docs/domain/system.md「設定を2人が同時に保存したとき」）。 */
  readonly stockerRevision: string;
  /** 設定を保存する。revision は、設定を変え始めたときの版。受け付けたら null、断られたら理由の文を返す。 */
  readonly onSaveSetting: (id: EquipmentId, setting: readonly SavedRow[], revision: string) => Promise<string | null>;
  /** 置き場所ごとの設定を保存する（品種ごとの設定は、いまのまま送る。revision は、変え始めたときの版）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onSavePlaces: (id: EquipmentId, setting: readonly SavedRow[], places: readonly SavedPlace[], revision: string) => Promise<string | null>;
  /** 置き場所の「確かめてください」を、確かめたことにする（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onResolvePlaceCheck: (id: EquipmentId, place: number) => Promise<string | null>;
}

const section = 'flex flex-col gap-4 rounded-[10px] border border-line bg-paper p-5';
const button =
  'min-h-11 rounded-lg px-4 text-sm font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed';
const plainButton = `${button} border border-control-border bg-white text-graphite disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text`;
const darkButton = `${button} bg-graphite text-white disabled:bg-disabled-border disabled:text-disabled-text`;
const th = 'border-b border-line px-3 py-2 text-left font-bold text-ink-muted';

/** 装置とストッカー（docs/screens.md の「3 装置とストッカー」）。装置の中の様子と、ストッカーの設定（段取り替え）。 */
export function DevicesPage({ devices, selected, varieties, permissions, offline, stockerRevision, onSelect, onSaveSetting, onSavePlaces, onResolvePlaceCheck }: DevicesPageProps) {
  const device = chooseDevice(devices, selected);
  if (device === null) {
    return <p className="m-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted">登録してある装置はありません。装置は、消耗品の構成の画面で加えます。</p>;
  }
  const ordered = [...devices].sort((a, b) => byIdNumber(a.id, b.id));

  return (
    <>
      <label className="flex items-center gap-2 self-start text-sm font-bold">
        装置
        <select
          aria-label="装置"
          value={device.id}
          onChange={(e) => onSelect(e.target.value as EquipmentId)}
          className="min-h-11 min-w-[220px] rounded-lg border border-control-border bg-white px-2.5 text-[15px] font-normal text-graphite focus-visible:outline-3 focus-visible:outline-focus"
        >
          {ordered.map((d) => (
            <option key={d.id} value={d.id}>
              {d.id}（受け渡しパネル {d.panel}）
            </option>
          ))}
        </select>
      </label>
      <Inside key={`${device.id}-inside`} device={device} permissions={permissions} offline={offline} onResolveCheck={(place) => onResolvePlaceCheck(device.id, place)} />
      {(slotCapacity(device) > 0 || device.setting.length > 0) && (
        <SettingSection
          key={device.id}
          device={device}
          varieties={varieties}
          permissions={permissions}
          offline={offline}
          revision={stockerRevision}
          onSave={(rows, revision) => onSaveSetting(device.id, rows, revision)}
        />
      )}
      {device.places.length > 0 && (
        <PlaceSettingSection
          key={`${device.id}-places`}
          device={device}
          varieties={varieties}
          permissions={permissions}
          offline={offline}
          revision={stockerRevision}
          onSave={(places, revision) => onSavePlaces(device.id, toSaved(draftOf(device.setting)), places, revision)}
        />
      )}
    </>
  );
}

function Inside({
  device,
  permissions,
  offline,
  onResolveCheck,
}: {
  readonly device: DeviceInside;
  readonly permissions: Permissions;
  readonly offline: boolean;
  readonly onResolveCheck: (place: number) => Promise<string | null>;
}) {
  // 確かめる画面を出している置き場所。送って結果を待つあいだは、ほかも押せない。断られたら、理由を装置の中の上に出す（次に送ったら消す）
  const [confirming, setConfirming] = useState<number | null>(null);
  const [sending, setSending] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const blocked = placeCheckBlockedReason(permissions, offline);
  const anyCheck = device.stockers.some((s) => s.layout === 'plate' && s.places.some((p) => p.needsCheck));
  // 確かめる画面を出しているあいだも、置き場所は今の様子から引き直す。もう確かめてくださいでなければ閉じる
  if (confirming !== null && !device.places.some((p) => p.number === confirming && p.needsCheck)) {
    setConfirming(null);
  }
  const resolve = async (place: number) => {
    setSending(true);
    setNotice(null);
    try {
      setNotice(await onResolveCheck(place));
    } finally {
      setSending(false);
    }
  };
  const check = {
    disabled: blocked !== null || sending,
    onCheck: (place: number) => setConfirming(place),
  };

  return (
    <section aria-labelledby="inside-title" className={section}>
      <h2 id="inside-title" className="m-0 text-lg font-bold">
        装置の中
      </h2>
      {notice !== null && (
        <p role="alert" className="m-0 text-sm font-bold text-attention">
          {notice}
        </p>
      )}
      {anyCheck && blocked !== null && <p className="m-0 text-[13px] text-ink-muted">{blocked}</p>}
      <div className="flex flex-wrap items-stretch gap-4">
        <Part title="加工部" grow="flex-[1_1_180px]">
          <Items items={device.processing} dashed />
        </Part>
        {device.stockers.map((s) => (
          <Part key={s.name} title={s.name} grow="flex-[2_1_320px]">
            {s.layout === 'slots' ? (
              <div className="grid grid-cols-[repeat(auto-fill,minmax(104px,1fr))] gap-2">
                {s.slots.map((slot) => (
                  <SlotBox key={slot.number} number={slot.number} content={slot.content} />
                ))}
              </div>
            ) : (
              <div className="grid grid-cols-[repeat(auto-fill,minmax(180px,1fr))] gap-2">
                {s.places.map((place) => (
                  <PlaceBox key={place.number} place={place} check={check} />
                ))}
              </div>
            )}
          </Part>
        ))}
        <Part title="受け渡し部" grow="flex-[1_1_160px]">
          <Items items={device.handover} />
        </Part>
      </div>
      {confirming !== null && (
        <ConfirmDialog
          title={`置き場所${confirming} を確かめましたか？`}
          body={`置き場所${confirming} に届けるプレートが所在不明になったので、プレートを頼まずに待っています。現物を確かめて、置き場所が設定どおりのプレートを置ける様子なら、確かめたことにしてください。確かめたことにすると、次の判断で、プレートが要ればまた頼みます。`}
          confirmLabel="確かめたことにする"
          tone="neutral"
          blocked={blocked ?? (sending ? '送って、結果を待っています。' : null)}
          onConfirm={() => {
            if (blocked !== null || sending) return;
            const place = confirming;
            setConfirming(null);
            void resolve(place);
          }}
          onCancel={() => setConfirming(null)}
        />
      )}
    </section>
  );
}

const placeTone: Record<PlatePlaceBox['tone'], string> = {
  ok: 'text-running',
  quiet: 'text-ink-muted',
  attention: 'text-attention',
};

/**
 * プレートの置き場所1つ：プレートの種類、載っているもの、様子。プレートがなければ点線の枠。
 * 「確かめてください」なら太い枠で目立たせ、確かめたことにするボタンを出す。
 */
function PlaceBox({ place, check }: { readonly place: PlatePlaceBox; readonly check: { readonly disabled: boolean; readonly onCheck: (place: number) => void } }) {
  const frame = place.needsCheck
    ? 'border-2 border-attention bg-white'
    : place.plateType === null
      ? 'border border-dashed border-control-border bg-ground'
      : 'border border-control-border bg-white';
  return (
    <div role="group" aria-label={`置き場所${place.number}`} className={`flex min-h-40 flex-col gap-1.5 rounded-lg p-2.5 ${frame}`}>
      <div className="flex items-baseline justify-between gap-1.5">
        <span className="text-[13px] font-bold">置き場所{place.number}</span>
        {place.plateType !== null && <span className="text-xs text-ink-muted">{place.plateType}</span>}
      </div>
      {place.items.map((item, i) => (
        <div key={item.id ?? i} className="flex items-baseline justify-between gap-1.5 rounded-md border border-line bg-white px-1.5 py-1">
          <span className="text-[13px] font-bold">{item.variety}</span>
          {item.id !== null && <span className="font-number text-[15px] font-semibold">{item.id}</span>}
          <span className={`text-xs ${noteTone[item.tone]}`}>{item.note}</span>
        </div>
      ))}
      <div className={`mt-auto text-xs font-bold ${placeTone[place.tone]}`}>{place.state}</div>
      {place.needsCheck && (
        <button type="button" aria-label={`置き場所${place.number} を確かめた`} disabled={check.disabled} onClick={() => check.onCheck(place.number)} className={plainButton}>
          確かめた
        </button>
      )}
    </div>
  );
}

function Part({ title, grow, children }: { readonly title: string; readonly grow: string; readonly children: ReactNode }) {
  return (
    <div className={`flex flex-col gap-2 ${grow}`}>
      <h3 className="m-0 text-sm font-bold text-ink-muted">{title}</h3>
      {children}
    </div>
  );
}

const noteTone: Record<HeldConsumable['tone'], string> = {
  normal: 'text-ink-muted',
  collect: 'text-attention',
  blocked: 'text-attention',
};

function Consumable({ item }: { readonly item: HeldConsumable }) {
  return (
    <>
      <div className="font-bold">{item.variety}</div>
      {item.id !== null && <div className="font-number text-base font-semibold">{item.id}</div>}
      <div className={`mt-auto text-xs font-bold ${noteTone[item.tone]}`}>{item.note}</div>
    </>
  );
}

/** 加工部や受け渡し部にあるもの（なければ空き）。 */
function Items({ items, dashed = false }: { readonly items: readonly HeldConsumable[]; readonly dashed?: boolean }) {
  return items.length === 0 ? <Box item={null} /> : items.map((item, i) => <Box key={item.id ?? i} item={item} dashed={dashed} />);
}

function Box({ item, dashed = false }: { readonly item: HeldConsumable | null; readonly dashed?: boolean }) {
  if (item === null) {
    return <div className="flex min-h-[120px] flex-1 items-center justify-center rounded-lg border border-line bg-ground text-sm text-ink-muted">空き</div>;
  }
  const border = item.tone === 'blocked' ? 'border-2 border-attention' : dashed ? 'border-2 border-dashed border-control-border' : 'border border-control-border';
  return <div className={`flex min-h-[120px] flex-1 flex-col gap-0.5 rounded-lg bg-white p-3 ${border}`}><Consumable item={item} /></div>;
}

function SlotBox({ number, content }: { readonly number: number; readonly content: SlotContent }) {
  const look =
    content.kind === 'held'
      ? content.consumable.tone === 'blocked'
        ? 'border-2 border-attention bg-white'
        : 'border border-control-border bg-white'
      : 'border border-dashed border-control-border bg-ground';
  return (
    <div data-slot className={`flex min-h-[120px] flex-col gap-0.5 rounded-lg p-2.5 ${look}`}>
      <div className="text-xs text-ink-muted">スロット{number}</div>
      {content.kind === 'empty' ? <div className="mt-auto text-xs text-ink-muted">空き</div> : <Consumable item={content.consumable} />}
    </div>
  );
}

const statusLabel: Record<SettingRow['status'], string> = {
  enough: '足りている',
  short: '足りない（届ける）',
  excess: '設定より多い',
  notInSetting: '設定にない（回収する）',
};

const statusTone: Record<SettingRow['status'], string> = {
  enough: 'text-running',
  short: 'text-attention',
  excess: 'text-graphite',
  notInSetting: 'text-attention',
};

function SettingSection({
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
  readonly onSave: (rows: readonly SavedRow[], revision: string) => Promise<string | null>;
}) {
  const [draft, setDraft] = useState<DraftRow[] | null>(null);
  // 変え始めたときの版（保存するときに添える。そのあいだにほかの人が変えていたら、サーバーが断る）
  const [opened, setOpened] = useState(revision);
  const [adding, setAdding] = useState('');
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const allowed = permissions.has('stockerSetting');
  const blocked = !allowed ? 'ストッカーの設定は、操作権限が必要です。' : offline ? 'サーバーとつながっていないので、設定を変えられません。' : null;
  const save = async (rows: readonly SavedRow[]) => {
    setSaving(true);
    setNotice(null);
    try {
      const refused = await onSave(rows, opened);
      if (refused === null) {
        setDraft(null);
      } else {
        setNotice(refused);
      }
    } finally {
      setSaving(false);
    }
  };
  const capacity = slotCapacity(device);
  const problem = draft === null ? null : settingProblem(draft, capacity);
  const addable = draft === null ? [] : varieties.filter((v) => !draft.some((r) => r.variety === v));
  const current = (variety: string) => device.setting.find((r) => r.variety === variety);

  const edit = (variety: string, change: Partial<Pick<DraftRow, 'target' | 'priority'>>) =>
    setDraft((d) => d?.map((r) => (r.variety === variety ? { ...r, ...change } : r)) ?? null);

  return (
    <section aria-labelledby="setting-title" className={section}>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id="setting-title" className="m-0 text-lg font-bold">
          ストッカーの設定
        </h2>
        {draft === null && (
          <button type="button" disabled={blocked !== null} onClick={() => {
              setOpened(revision);
              setDraft(draftOf(device.setting));
            }} className={plainButton}>
            設定を変える（段取り替え）
          </button>
        )}
      </div>
      <p className="m-0 text-sm text-ink-muted">
        どの品種を何個置いておくかを決めます。設定を変えると、足りないものを届け、設定にないものを回収します。
        {capacity === null ? '' : `スロットは ${capacity} 個あります。`}
        優先度は、生産を止めないための順位です（1 が一番先。空なら設定しない）。搬送は、優先度の順、同じなら必要になった順に動きます。
      </p>
      {blocked !== null && <p className="m-0 text-sm font-bold">{blocked}</p>}

      <div className="relative overflow-x-auto">
        <table className="w-full min-w-[600px] border-collapse text-sm">
          <thead>
            <tr>
              <th scope="col" className={th}>
                品種
              </th>
              <th scope="col" className={th}>
                設定の個数
              </th>
              <th scope="col" className={th}>
                ある新品（届ける途中を含む）
              </th>
              <th scope="col" className={th}>
                状態
              </th>
              <th scope="col" className={th}>
                優先度
              </th>
              {draft !== null && (
                <th scope="col" className={th}>
                  <span className="sr-only">外す</span>
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {draft === null
              ? device.setting.map((r) => (
                  <tr key={r.variety} className="border-b border-disabled-border">
                    <td className="px-3 py-2.5 font-bold">{r.variety}</td>
                    <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{r.status === 'notInSetting' ? '－' : r.target}</td>
                    <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{r.have}</td>
                    <td className={`px-3 py-2.5 font-bold ${statusTone[r.status]}`}>{statusLabel[r.status]}</td>
                    <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{r.priority ?? '－'}</td>
                  </tr>
                ))
              : draft.map((r) => (
                  <tr key={r.variety} className="border-b border-disabled-border">
                    <td className="px-3 py-2 font-bold">{r.variety}</td>
                    <td className="px-3 py-2">
                      <input
                        type="number"
                        min={0}
                        step={1}
                        inputMode="numeric"
                        value={r.target}
                        aria-label={`${r.variety} の設定の個数`}
                        onChange={(e) => edit(r.variety, { target: e.target.value })}
                        className="min-h-10 w-22 rounded-md border border-control-border bg-white px-2 font-number text-[17px] font-semibold focus-visible:outline-3 focus-visible:outline-focus"
                      />
                    </td>
                    <td className="px-3 py-2 font-number text-[17px] font-semibold">{current(r.variety)?.have ?? 0}</td>
                    <td className="px-3 py-2 text-ink-muted">{current(r.variety) ? statusLabel[current(r.variety)!.status] : '加える品種'}</td>
                    <td className="px-3 py-2">
                      <input
                        type="number"
                        min={1}
                        step={1}
                        inputMode="numeric"
                        value={r.priority}
                        placeholder="なし"
                        aria-label={`${r.variety} の優先度`}
                        onChange={(e) => edit(r.variety, { priority: e.target.value })}
                        className="min-h-10 w-22 rounded-md border border-control-border bg-white px-2 font-number text-[17px] font-semibold focus-visible:outline-3 focus-visible:outline-focus"
                      />
                    </td>
                    <td className="px-3 py-2 text-right">
                      <button
                        type="button"
                        aria-label={`${r.variety} を設定から外す`}
                        onClick={() => setDraft((d) => d?.filter((x) => x.variety !== r.variety) ?? null)}
                        className={plainButton}
                      >
                        外す
                      </button>
                    </td>
                  </tr>
                ))}
          </tbody>
        </table>
        {draft === null && device.setting.length === 0 && <p className="m-0 py-3 text-sm text-ink-muted">まだ設定していません。設定するまでは、届けることも回収することもしません。</p>}
      </div>

      {draft !== null && (
        <div className="flex flex-col gap-3">
          {(problem ?? notice) !== null && (
            <p role="alert" className="m-0 text-sm font-bold text-attention">
              {problem ?? notice}
            </p>
          )}
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex flex-wrap items-center gap-2">
              <select
                aria-label="加える品種"
                value={adding}
                onChange={(e) => setAdding(e.target.value)}
                disabled={addable.length === 0}
                className="min-h-11 rounded-lg border border-control-border bg-white px-2.5 text-[15px] text-graphite focus-visible:outline-3 focus-visible:outline-focus disabled:bg-ground"
              >
                <option value="">品種を選ぶ</option>
                {addable.map((v) => (
                  <option key={v} value={v}>
                    {v}
                  </option>
                ))}
              </select>
              <button
                type="button"
                disabled={adding === ''}
                onClick={() => {
                  setDraft((d) => (d === null ? d : [...d, { variety: adding, target: '', priority: '' }]));
                  setAdding('');
                }}
                className={plainButton}
              >
                加える
              </button>
            </div>
            <div className="flex gap-2">
              <button
                type="button"
                onClick={() => {
                  setDraft(null);
                  setNotice(null);
                }}
                className={plainButton}
              >
                やめる
              </button>
              <button type="button" disabled={problem !== null || saving || offline} onClick={() => void save(toSaved(draft))} className={darkButton}>
                {saving ? '保存しています' : '設定を保存する'}
              </button>
            </div>
          </div>
        </div>
      )}
    </section>
  );
}

const numberInput =
  'min-h-10 w-22 rounded-md border border-control-border bg-white px-2 font-number text-[17px] font-semibold focus-visible:outline-3 focus-visible:outline-focus';

/** 置き場所ごとの設定（docs/screens.md の「3 装置とストッカー」）。置き場所ごとに、プレートに載せる品種と個数と、装置ごとの優先度を決める。 */
function PlaceSettingSection({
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
  const [draft, setDraft] = useState<PlaceDraft[] | null>(null);
  // 変え始めたときの版（保存するときに添える。そのあいだにほかの人が変えていたら、サーバーが断る）
  const [opened, setOpened] = useState(revision);
  const [adding, setAdding] = useState<Readonly<Record<number, string>>>({});
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const blocked = !permissions.has('stockerSetting')
    ? 'ストッカーの設定は、操作権限が必要です。'
    : offline
      ? 'サーバーとつながっていないので、設定を変えられません。'
      : null;
  const problem = draft === null ? null : placeProblem(draft);

  const editPlace = (number: number, change: (p: PlaceDraft) => PlaceDraft) => setDraft((d) => d?.map((p) => (p.number === number ? change(p) : p)) ?? null);
  const save = async (places: readonly SavedPlace[]) => {
    setSaving(true);
    setNotice(null);
    try {
      const refused = await onSave(places, opened);
      if (refused === null) {
        setDraft(null);
      } else {
        setNotice(refused);
      }
    } finally {
      setSaving(false);
    }
  };

  return (
    <section aria-labelledby="place-setting-title" className={section}>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id="place-setting-title" className="m-0 text-lg font-bold">
          ストッカーの設定（置き場所ごと）
        </h2>
        {draft === null && (
          <button type="button" disabled={blocked !== null} onClick={() => {
              setOpened(revision);
              setDraft(placeDraftOf(device.places));
            }} className={plainButton}>
            置き場所の設定を変える（段取り替え）
          </button>
        )}
      </div>
      <p className="m-0 text-sm text-ink-muted">
        置き場所ごとに、そのプレートに載せる品種と個数を決めます。置き場所が空いたら、設定どおりのプレートをステーションに頼んで届けます。プレートは、載っているものがすべて廃棄になったときか、装置から回収の指示があったときに回収します。設定を変えても、置いてあるプレートは回収するまでそのままです。優先度は、生産を止めないための順位です（1 が一番先。空なら設定しない）。
      </p>
      {blocked !== null && <p className="m-0 text-sm font-bold">{blocked}</p>}

      <div className="overflow-x-auto">
        <table className="w-full min-w-[640px] border-collapse text-sm">
          <thead>
            <tr>
              <th scope="col" className={th}>
                置き場所
              </th>
              <th scope="col" className={th}>
                載せる品種と個数
              </th>
              <th scope="col" className={th}>
                優先度
              </th>
              <th scope="col" className={th}>
                いまの様子
              </th>
            </tr>
          </thead>
          <tbody>
            {device.places.map((place) => {
              const editing = draft?.find((p) => p.number === place.number) ?? null;
              return (
                <tr key={place.number} className="border-b border-disabled-border align-top">
                  <td className="px-3 py-2.5 font-bold">置き場所{place.number}</td>
                  <td className="px-3 py-2.5">
                    {editing === null ? (
                      place.counts.length === 0 ? (
                        '－'
                      ) : (
                        place.counts.map((c) => `${c.variety} ${c.count}個`).join('、')
                      )
                    ) : (
                      <PlaceLinesEditor
                        draft={editing}
                        varieties={varieties}
                        adding={adding[place.number] ?? ''}
                        onAdding={(variety) => setAdding((a) => ({ ...a, [place.number]: variety }))}
                        onChange={(change) => editPlace(place.number, change)}
                      />
                    )}
                  </td>
                  <td className="px-3 py-2.5">
                    {editing === null ? (
                      <span className="font-number text-[17px] font-semibold">{place.priority ?? '－'}</span>
                    ) : (
                      <input
                        type="number"
                        min={1}
                        step={1}
                        inputMode="numeric"
                        value={editing.priority}
                        placeholder="なし"
                        aria-label={`置き場所${place.number} の優先度`}
                        onChange={(e) => editPlace(place.number, (p) => ({ ...p, priority: e.target.value }))}
                        className={numberInput}
                      />
                    )}
                  </td>
                  <td className={`px-3 py-2.5 font-bold ${placeTone[place.tone]}`}>{place.state}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      {draft !== null && (
        <div className="flex flex-col gap-3">
          {(problem ?? notice) !== null && (
            <p role="alert" className="m-0 text-sm font-bold text-attention">
              {problem ?? notice}
            </p>
          )}
          <div className="flex justify-end gap-2">
            <button
              type="button"
              onClick={() => {
                setDraft(null);
                setNotice(null);
              }}
              className={plainButton}
            >
              やめる
            </button>
            <button type="button" disabled={problem !== null || saving || offline} onClick={() => void save(toSavedPlaces(draft))} className={darkButton}>
              {saving ? '保存しています' : '置き場所の設定を保存する'}
            </button>
          </div>
        </div>
      )}
    </section>
  );
}

/** 編集中の置き場所1つの品種と個数（個数を変える、外す、品種を加える）。 */
function PlaceLinesEditor({
  draft,
  varieties,
  adding,
  onAdding,
  onChange,
}: {
  readonly draft: PlaceDraft;
  readonly varieties: readonly string[];
  readonly adding: string;
  readonly onAdding: (variety: string) => void;
  readonly onChange: (change: (p: PlaceDraft) => PlaceDraft) => void;
}) {
  const choices = varieties.filter((v) => !draft.lines.some((l) => l.variety === v));
  const where = `置き場所${draft.number}`;
  return (
    <div className="flex flex-col gap-1.5">
      {draft.lines.map((line) => (
        <div key={line.variety} className="flex items-center gap-2">
          <span className="min-w-[110px] font-bold">{line.variety}</span>
          <input
            type="number"
            min={1}
            step={1}
            inputMode="numeric"
            value={line.count}
            aria-label={`${where} の ${line.variety} の個数`}
            onChange={(e) => onChange((p) => ({ ...p, lines: p.lines.map((l) => (l.variety === line.variety ? { ...l, count: e.target.value } : l)) }))}
            className={numberInput}
          />
          <button
            type="button"
            aria-label={`${where} から ${line.variety} を外す`}
            onClick={() => onChange((p) => ({ ...p, lines: p.lines.filter((l) => l.variety !== line.variety) }))}
            className={plainButton}
          >
            外す
          </button>
        </div>
      ))}
      <div className="flex flex-wrap items-center gap-2">
        <select
          aria-label={`${where} に加える品種`}
          value={adding}
          onChange={(e) => onAdding(e.target.value)}
          disabled={choices.length === 0}
          className="min-h-10 rounded-lg border border-control-border bg-white px-2 text-sm text-graphite focus-visible:outline-3 focus-visible:outline-focus disabled:bg-ground"
        >
          <option value="">品種を選ぶ</option>
          {choices.map((v) => (
            <option key={v} value={v}>
              {v}
            </option>
          ))}
        </select>
        <button
          type="button"
          aria-label={`${where} に品種を加える`}
          disabled={adding === ''}
          onClick={() => {
            onChange((p) => ({ ...p, lines: [...p.lines, { variety: adding, count: '' }] }));
            onAdding('');
          }}
          className={plainButton}
        >
          加える
        </button>
      </div>
    </div>
  );
}
