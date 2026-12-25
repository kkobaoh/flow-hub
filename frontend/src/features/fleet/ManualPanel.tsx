import { say, noted } from '../../shared/i18n/language';
import { field, segment } from '../../shared/components/forms';
import { isWholeNumber } from '../../shared/utils/numberInput';
import { needsPermission } from '../../shared/utils/sendBlocked';
import { useId, useRef, useState } from 'react';
import type { Permissions } from '../auth/permissions';
import { heading as toHeading, type Heading, type PanelId } from '../routing/model';
import { manualAvailability, outcomeMessage, type ManualInput, type ManualOutcome } from './manual';
import { CARDINALS } from './agv';

export type ManualStepCommand =
  | { readonly kind: 'forward' }
  | { readonly kind: 'backward' }
  /** ラインを読み取る回転（0・90・180・270度）。 */
  | { readonly kind: 'rotate'; readonly heading: Heading }
  /** 角度を指定した回転（0〜359度）。 */
  | { readonly kind: 'freeRotate'; readonly heading: Heading };

export interface DestinationOption {
  readonly id: PanelId;
  readonly label: string;
  /** 着いたときの向きが決まっているパネル（特殊消耗品受け渡しパネル。キャリアを下ろす角度）なら、その向き。 */
  readonly fixedArrival?: Heading;
  /**
   * 行き止まりのパネル（受け渡しパネル、待機パネル）なら、前進で入ってくる向き。後退でだけ出て回転できないので、
   * そこにいる AGV はいつもこの向き（位置リセットでは、この向きだけを選べる）。
   */
  readonly deadEndHeading?: Heading;
}

export interface ManualPanelProps {
  readonly permissions: Permissions;
  readonly input: ManualInput;
  readonly destinations: readonly DestinationOption[];
  /** 行き先へ動かす。arrival は着いたときの向き（指定しなければ null）。 */
  readonly onMove: (destination: PanelId, arrival: Heading | null) => Promise<ManualOutcome>;
  readonly onStep: (step: ManualStepCommand) => Promise<ManualOutcome>;
  readonly onCarrier: (action: 'raise' | 'lower') => Promise<ManualOutcome>;
  /** サーバーとつながっていないか（どれも送れなくする）。 */
  readonly offline: boolean;
}

const button =
  'min-h-11 rounded-lg border border-control-border bg-white px-3 text-sm font-bold text-graphite focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text';

function parseFreeHeading(text: string): Heading | null {
  return isWholeNumber(text) && Number(text) < 360 ? toHeading(Number(text)) : null;
}

/** マニュアル操作の欄（AGV のカードの中に出す）。送れないものは押せなくし、理由を出す。 */
export function ManualPanel({ permissions, input, destinations, onMove, onStep, onCarrier, offline }: ManualPanelProps) {
  const ids = { destination: useId(), arrival: useId(), free: useId() };
  const [mode, setMode] = useState<'destination' | 'steps'>('destination');
  const [destination, setDestination] = useState<string>(destinations[0]?.id ?? '');
  const [arrival, setArrival] = useState('');
  const [freeText, setFreeText] = useState('0');
  const [pending, setPending] = useState(false);
  const sending = useRef(false);
  const [message, setMessage] = useState<string | null>(null);

  const available = manualAvailability(input);
  const stepDenied = { allowed: false, reason: needsPermission(say({ ja: '単発動作', en: 'Single steps' })) };
  const a = {
    destination: permissions.has('manualMove') ? available.destination : { allowed: false, reason: needsPermission(say({ ja: '移動', en: 'Moving' })) },
    step: permissions.has('manualStep') ? available.step : stepDenied,
    forwardBackward: permissions.has('manualStep') ? available.forwardBackward : stepDenied,
    carrier: permissions.has('manualCarrier') ? available.carrier : { allowed: false, reason: needsPermission(say({ ja: 'キャリア昇降', en: 'Raising and lowering the carrier' })) },
  };
  // 送ってから結果が返るまでと、つながっていないあいだは、どれも送れない
  const blocked = pending || offline;
  const fixedArrival = destinations.find((d) => d.id === destination)?.fixedArrival;
  const freeHeading = parseFreeHeading(freeText);

  // 送ってから結果が返るまでは、続けて送らない（ボタンの連打を防ぐ）
  const send = async (kind: 'move' | 'step' | 'carrier', run: () => Promise<ManualOutcome>) => {
    if (sending.current) {
      return;
    }
    sending.current = true;
    setPending(true);
    setMessage(null);
    try {
      setMessage(outcomeMessage(kind, await run()));
    } finally {
      sending.current = false;
      setPending(false);
    }
  };

  const reasons = [
    ...new Set(
      [mode === 'destination' ? a.destination.reason : a.step.reason, mode === 'steps' ? a.forwardBackward.reason : null, a.carrier.reason].filter(
        (r): r is string => r !== null,
      ),
    ),
  ];

  return (
    <div className="flex flex-col gap-3.5 border-t border-line px-5 pt-4 pb-6">
      <h3 className="m-0 text-sm font-bold">{say({ ja: 'マニュアル操作', en: 'Manual operation' })}</h3>
      <div role="group" aria-label={say({ ja: '動かし方', en: 'How to move' })} className="grid grid-cols-2 overflow-hidden rounded-lg border border-control-border bg-white">
        {(
          [
            ['destination', say({ ja: '行き先を指定する', en: 'Choose a destination' })],
            ['steps', say({ ja: '1つずつ動かす', en: 'Move step by step' })],
          ] as const
        ).map(([key, label]) => (
          <button
            key={key}
            type="button"
            aria-pressed={mode === key}
            onClick={() => setMode(key)}
            className={`${segment} ${mode === key ? 'bg-graphite text-white' : 'bg-white text-graphite'}`}
          >
            {label}
          </button>
        ))}
      </div>

      {mode === 'destination' ? (
        <div className="flex flex-col gap-2.5">
          <label htmlFor={ids.destination} className="text-[13px] font-bold">
            {say({ ja: '行き先のパネル', en: 'Destination panel' })}
          </label>
          <select id={ids.destination} value={destination} onChange={(e) => setDestination(e.target.value)} className={field}>
            {destinations.map((d) => (
              <option key={d.id} value={d.id}>
                {d.label}
              </option>
            ))}
          </select>
          <label htmlFor={ids.arrival} className="text-[13px] font-bold">
            {say({ ja: '着いたときの向き', en: 'Heading on arrival' })}
          </label>
          <select
            id={ids.arrival}
            value={fixedArrival === undefined ? arrival : ''}
            disabled={fixedArrival !== undefined}
            onChange={(e) => setArrival(e.target.value)}
            className={`${field} disabled:bg-ground disabled:text-disabled-text`}
          >
            <option value="">{say({ ja: '指定しない', en: 'Not specified' })}</option>
            {CARDINALS.map(([deg, dir]) => (
              <option key={deg} value={deg}>
                {noted(`${deg}°`, dir)}
              </option>
            ))}
          </select>
          {fixedArrival !== undefined && <p className="m-0 text-xs text-ink-muted">{say({ ja: `着いたら、キャリアを下ろす角度（${fixedArrival}°）を向きます。`, en: `On arrival, the AGV turns to the angle for lowering the carrier (${fixedArrival}°).` })}</p>}
          <button
            type="button"
            disabled={blocked || !a.destination.allowed || destination === ''}
            onClick={() => {
              const target = destinations.find((d) => d.id === destination);
              if (target) {
                // 向きが決まっているパネルでは、向きを送らない（サーバーが決まった向きにする）
                const chosen = target.fixedArrival === undefined && arrival !== '' ? toHeading(Number(arrival)) : null;
                void send('move', () => onMove(target.id, chosen));
              }
            }}
            className="min-h-11 rounded-lg bg-graphite px-4 text-sm font-bold text-white focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed disabled:bg-disabled-border disabled:text-disabled-text"
          >
            {say({ ja: 'この行き先へ動かす', en: 'Move to this destination' })}
          </button>
          <p className="m-0 text-xs text-ink-muted">{say({ ja: '経路はシステムが決め、ほかの AGV を避けて動かします。', en: 'The system chooses the route and avoids other AGVs.' })}</p>
        </div>
      ) : (
        <div className="flex flex-col gap-2.5">
          <div className="grid grid-cols-2 gap-2">
            <button type="button" disabled={blocked || !a.forwardBackward.allowed} onClick={() => void send('step', () => onStep({ kind: 'forward' }))} className={button}>
              {say({ ja: '前進', en: 'Forward' })}
            </button>
            <button type="button" disabled={blocked || !a.forwardBackward.allowed} onClick={() => void send('step', () => onStep({ kind: 'backward' }))} className={button}>
              {say({ ja: '後退', en: 'Backward' })}
            </button>
          </div>
          <div className="text-[13px] font-bold">{say({ ja: '回転（ラインに合わせる）', en: 'Rotate (align to line)' })}</div>
          <div className="grid grid-cols-2 gap-2">
            {CARDINALS.map(([deg, dir]) => (
              <button
                key={deg}
                type="button"
                disabled={blocked || !a.step.allowed}
                onClick={() => void send('step', () => onStep({ kind: 'rotate', heading: toHeading(deg) }))}
                className={button}
              >
                {noted(`${deg}°`, dir)}
              </button>
            ))}
          </div>
          <label htmlFor={ids.free} className="text-[13px] font-bold">
            {say({ ja: '角度を指定した回転（0〜359度。北が0度、時計回り）', en: 'Rotate to an angle (0 to 359 degrees; north is 0, clockwise)' })}
          </label>
          <div className="flex gap-2">
            <input
              id={ids.free}
              type="number"
              min={0}
              max={359}
              value={freeText}
              onChange={(e) => setFreeText(e.target.value)}
              className={`${field} w-28 font-number text-[17px] font-semibold`}
            />
            <button
              type="button"
              disabled={blocked || !a.step.allowed || freeHeading === null}
              onClick={() => {
                if (freeHeading !== null) {
                  void send('step', () => onStep({ kind: 'freeRotate', heading: freeHeading }));
                }
              }}
              className={button}
            >
              {say({ ja: 'この角度に回す', en: 'Rotate to this angle' })}
            </button>
          </div>
          {freeHeading === null && <p className="m-0 text-xs text-attention">{say({ ja: '0〜359 の整数を入れてください。', en: 'Enter a whole number from 0 to 359.' })}</p>}
          <p className="m-0 text-xs text-ink-muted">{say({ ja: '前の動作が終わる前に押すと、順に並べます。', en: 'Steps pressed before the previous one finishes are queued in order.' })}</p>
        </div>
      )}

      <div className="grid grid-cols-2 gap-2">
        <button type="button" disabled={blocked || !a.carrier.allowed} onClick={() => void send('carrier', () => onCarrier('raise'))} className={button}>
          {say({ ja: 'キャリアを上げる', en: 'Raise carrier' })}
        </button>
        <button type="button" disabled={blocked || !a.carrier.allowed} onClick={() => void send('carrier', () => onCarrier('lower'))} className={button}>
          {say({ ja: 'キャリアを下げる', en: 'Lower carrier' })}
        </button>
      </div>

      {reasons.length > 0 && (
        <ul className="m-0 flex list-none flex-col gap-1 p-0 text-xs text-ink-muted">
          {reasons.map((r) => (
            <li key={r}>{r}</li>
          ))}
        </ul>
      )}
      <p role="status" className="m-0 min-h-5 text-[13px] font-bold text-attention">
        {message}
      </p>
    </div>
  );
}
