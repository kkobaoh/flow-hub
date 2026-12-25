import { say } from '../../../shared/i18n/language';
import type { ReactNode } from 'react';
import { ConfirmDialog } from '../../../shared/components/ConfirmDialog';
import { widePlainButton as plainButton, wideSection as section } from '../../../shared/components/forms';
import { Notice } from '../../../shared/components/Notice';
import { sendBlockedReason } from '../../../shared/utils/sendBlocked';
import { useCommand } from '../../../shared/utils/useCommand';
import { useOpenTarget } from '../../../shared/utils/useOpenTarget';
import type { Permissions } from '../../auth/permissions';
import { placeCheckBlockedReason, type DeviceInside, type HeldConsumable, type PlatePlaceBox, type SlotContent } from '../devices';
import { placeTone } from './placeTone';

/** 装置の中（加工部、ストッカー、受け渡し部）。確かめてくださいの置き場所は、確かめたことにできる。 */
export function DeviceInsideSection({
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
  // もう確かめてくださいでなければ、閉じるだけにする（確かめたことが済んだだけなので、知らせない）
  const [confirming, setConfirming] = useOpenTarget(
    (place: number) => device.places.find((p) => p.number === place && p.needsCheck),
    () => {},
  );
  const { sending, notice, send } = useCommand();
  const blocked = placeCheckBlockedReason(permissions, offline);
  const anyCheck = device.stockers.some((s) => s.layout === 'plate' && s.places.some((p) => p.needsCheck));
  const check = {
    disabled: blocked !== null || sending,
    onCheck: (place: number) => setConfirming(place),
  };

  return (
    <section aria-labelledby="inside-title" className={section}>
      <h2 id="inside-title" className="m-0 text-lg font-bold">
        {say({ ja: '装置の中', en: 'Inside the device' })}
      </h2>
      <Notice text={notice} />
      {anyCheck && blocked !== null && <p className="m-0 text-[13px] text-ink-muted">{blocked}</p>}
      <div className="flex flex-wrap items-stretch gap-4">
        <Part title={say({ ja: '加工部', en: 'Processing section' })} grow="flex-[1_1_180px]">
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
        <Part title={say({ ja: '受け渡し部', en: 'Transfer section' })} grow="flex-[1_1_160px]">
          <Items items={device.handover} />
        </Part>
      </div>
      {confirming !== null && (
        <ConfirmDialog
          title={say({ ja: `置き場所${confirming.key} を確かめましたか？`, en: `Have you checked place ${confirming.key}?` })}
          body={say({ ja: `置き場所${confirming.key} に届けるプレートが所在不明になったので、プレートを頼まずに待っています。現物を確かめて、置き場所が設定どおりのプレートを置ける様子なら、確かめたことにしてください。確かめたことにすると、次の判断で、プレートが要ればまた頼みます。`, en: `The location of the plate to be delivered to place ${confirming.key} is unknown, so no plate is being requested. Check the actual place, and if it can take the plate in its settings, mark it as checked. A plate will then be requested again at the next check if needed.` })}
          confirmLabel={say({ ja: '確かめたことにする', en: 'Mark as checked' })}
          tone="neutral"
          blocked={sendBlockedReason(null, blocked, sending)}
          onConfirm={() => {
            setConfirming(null);
            void send(() => onResolveCheck(confirming.key));
          }}
          onCancel={() => setConfirming(null)}
        />
      )}
    </section>
  );
}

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
    <div role="group" aria-label={say({ ja: `置き場所${place.number}`, en: `Place ${place.number}` })} className={`flex min-h-40 flex-col gap-1.5 rounded-lg p-2.5 ${frame}`}>
      <div className="flex items-baseline justify-between gap-1.5">
        <span className="text-[13px] font-bold">{say({ ja: `置き場所${place.number}`, en: `Place ${place.number}` })}</span>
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
        <button type="button" aria-label={say({ ja: `置き場所${place.number} を確かめた`, en: `Mark place ${place.number} as checked` })} disabled={check.disabled} onClick={() => check.onCheck(place.number)} className={plainButton}>
          {say({ ja: '確かめた', en: 'Checked' })}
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
    return <div className="flex min-h-[120px] flex-1 items-center justify-center rounded-lg border border-line bg-ground text-sm text-ink-muted">{say({ ja: '空き', en: 'Free' })}</div>;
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
      <div className="text-xs text-ink-muted">{say({ ja: `スロット${number}`, en: `Slot ${number}` })}</div>
      {content.kind === 'empty' ? <div className="mt-auto text-xs text-ink-muted">{say({ ja: '空き', en: 'Free' })}</div> : <Consumable item={content.consumable} />}
    </div>
  );
}
