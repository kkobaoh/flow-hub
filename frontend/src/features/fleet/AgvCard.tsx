import { say, sayEach, noted, labeled } from '../../shared/i18n/language';
import { needsPermission } from '../../shared/utils/sendBlocked';
import { useState, type ReactNode } from 'react';
import { LIGHT_BACKGROUND, CARDINALS, indicatorLight, lightLabel, type AgvId, type AgvPosition, type AgvStatus } from './agv';
import type { Heading } from '../routing/model';
import type { AgvPose } from './api/agvCommands';
import { ConfirmDialog } from '../../shared/components/ConfirmDialog';
import { controlOptions, controlStatusLabel, isMaintenanceChange, type AgvOperation, type ControlOption, type ControlStatus } from './controlStatus';
import type { DestinationOption } from './ManualPanel';
import { PositionDialog } from './PositionDialog';
import type { ManualActivity } from './manual';
import { CardHeader } from '../../shared/components/CardHeader';
import type { Permissions } from '../auth/permissions';
import { prepositionNote, type Preposition } from '../work/api/workWatch';
import { FinishForecast } from '../work/DeviceWatch';

/** AGV に割り当て済みの搬送（カードに出す形）。 */
export interface AgvTransport {
  /** 番号と搬送元から搬送先（「#12 ST0001 から AA0001 へ」）。 */
  readonly label: string;
  /** 今の段階（「搬送先へ移動」など。一時停止中なら、そう添える）。 */
  readonly step: string;
}

/** カードに出す AGV の詳細。 */
export interface AgvDetail {
  readonly id: AgvId;
  /** マップの印に書く短い名前。 */
  readonly label: string;
  readonly position: AgvPosition;
  readonly status: AgvStatus;
  readonly control: ControlStatus;
  readonly operation: AgvOperation;
  /** 割り当て済みの搬送（なければ null。隠したときも null で、transportHidden を付ける）。 */
  readonly transport: AgvTransport | null;
  /** 搬送の閲覧の権限がなくて、サーバーが搬送を隠したか（隠した印。搬送は「ない」のではなく「わからない」）。 */
  readonly transportHidden?: true;
  /** 充電残量（%）。まだ一度も届いていなければ null。 */
  readonly batteryPercent: number | null;
  /** マニュアルで、今走らせているもの（なければ 'none'）。 */
  readonly manualActivity?: ManualActivity;
  /** 走る途中で待っているわけ（待っていなければ null。画面の通知は出さず、カードにだけ出す）。 */
  readonly waiting?: string | null;
  /** 通信が切れているおそれがあるか（決めた時間、GET も通知も来ていない。新しい搬送を割り当てない。docs/screens.md「AGV の様子」）。 */
  readonly contactMaybeLost?: boolean;
  /** 先回りで寄せているなら、その中身（どの装置の、どのワークのためか。ワークのコネクテッド）。先回りでなければ、ない。 */
  readonly preposition?: Preposition;
}

export interface AgvCardProps {
  readonly agv: AgvDetail;
  /** いるパネルに充電ピンがあるか（標示灯の色を決めるため）。 */
  readonly onChargingPin: boolean;
  readonly permissions: Permissions;
  readonly onClose: () => void;
  /** 緊急停止を送る（確かめずに、すぐ送る）。 */
  readonly onEmergencyStop: (id: AgvId) => void;
  /** コントロールステータスを切り替える。position は、切り離しから戻すときに選んだ位置（ほかは null）。 */
  readonly onChangeControl: (id: AgvId, status: ControlStatus, position: AgvPose | null) => void;
  readonly onAlarmClear: (id: AgvId) => void;
  readonly onPositionReset: (id: AgvId, position: AgvPose) => void;
  /** 位置リセットと、切り離しから戻すときに選べるパネル。 */
  readonly panels: readonly DestinationOption[];
  /** サーバーとつながっていないか（緊急停止も含めて、操作を押せなくする）。 */
  readonly offline: boolean;
  /** この AGV への操作を送っていて、結果を待っているか（緊急停止のほかの操作を押せなくする）。 */
  readonly sending: boolean;
  /** 操作が受け付けられなかったときの知らせ（なければ null）。 */
  readonly notice: string | null;
  /** マニュアル操作の欄（ManualPanel）。保守のロールで、AGV がマニュアルのときだけ出す。 */
  readonly manual?: ReactNode;
  /** 一覧から開いたときだけ渡す（一覧に戻るボタンを出す）。 */
  readonly onBack?: (() => void) | undefined;
}

const OPERATION_LABEL: Record<Exclude<AgvOperation, 'idle'>, string> = sayEach({
  traveling: { ja: '走行動作中', en: 'Running' },
  emergencyStopped: { ja: '緊急停止中', en: 'Emergency stop' },
  fault: { ja: '異常', en: 'Fault' },
  awaitingPositionReset: { ja: '位置リセット待ち', en: 'Waiting for position reset' },
  positionUnknown: { ja: '位置がわからない', en: 'Position unknown' },
});

function headingText(h: Heading): string {
  const cardinal = CARDINALS.find(([degrees]) => degrees === h)?.[1];
  return cardinal ? noted(`${h}°`, cardinal) : `${h}°`;
}

function positionText(position: AgvPosition): string {
  switch (position.kind) {
    case 'onMap':
      return `${position.panel}　${headingText(position.heading)}`;
    case 'offMap':
      return say({ ja: `${position.panel}（マップにない）　${headingText(position.heading)}`, en: `${position.panel} (not on the map)  ${headingText(position.heading)}` });
    case 'unknown':
      return say({ ja: 'わからない', en: 'Unknown' });
    default:
      throw new Error(`知らない位置です: ${JSON.stringify(position satisfies never)}`);
  }
}

const NO_COMMAND = { ja: '切り離し中の AGV には、コマンドを送りません。', en: 'No commands are sent to a detached AGV.' };

/** 保守の操作になる切り替えで、確かめる画面に出す説明（切り替えた先ごと）。 */
const CONTROL_CONFIRM: Record<ControlStatus, string> = sayEach({
  auto: { ja: 'システムの判断で動かし、搬送を割り当てるようになります。', en: 'The system will move this AGV and assign transports to it.' },
  assignmentPaused: { ja: 'システムの判断で動かしますが、新しい搬送は割り当てません。', en: 'The system will move this AGV but will not assign new transports to it.' },
  manual: { ja: 'システムの判断では動かさなくなり、行き先と残りの経路を捨てます。このカードから、マニュアル操作を送れるようになります。', en: 'The system will stop moving this AGV and discard its destination and remaining route. You can then send manual operations from this card.' },
  locked: { ja: '緊急停止と位置リセットのほかは、コマンドを受け付けなくなります。行き先と残りの経路を捨てます。', en: 'The AGV will accept only emergency stop and position reset. Its destination and remaining route are discarded.' },
  detached: { ja: 'どのコマンドも送らず、全台の計画からも外して、予約を外します。戻すときは、位置を指定します。', en: 'No commands will be sent. The AGV is removed from the plan and its reservations are released. To return it, you will specify its position.' },
});

/** 確かめている操作。 */
type Asking =
  | { readonly kind: 'control'; readonly status: ControlStatus }
  | { readonly kind: 'leaveDetached'; readonly status: ControlStatus }
  | { readonly kind: 'alarmClear' }
  | { readonly kind: 'positionReset' }
  | null;

/** 今わかっている位置（位置を選ぶ画面で、最初から選んでおく）。 */
function knownPose(position: AgvPosition): AgvPose | null {
  return position.kind === 'unknown' ? null : { panel: position.panel, heading: position.heading };
}

/** 確かめている操作を、今の AGV の様子とパーミッションでも選べるか（ボタンを押せる決まりと同じ）。 */
function stillAllowed(asking: NonNullable<Asking>, agv: AgvDetail, options: readonly ControlOption[], canClearAlarm: boolean, canResetPosition: boolean): boolean {
  const detached = agv.control === 'detached';
  switch (asking.kind) {
    case 'control':
      return !detached && (options.find((o) => o.status === asking.status)?.allowed ?? false);
    case 'leaveDetached':
      return detached && (options.find((o) => o.status === asking.status)?.allowed ?? false);
    case 'alarmClear':
      return canClearAlarm && !detached && agv.control !== 'locked';
    case 'positionReset':
      return canResetPosition && !detached;
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(asking satisfies never)}`);
  }
}

const optionButton =
  'min-h-11 rounded-lg text-sm font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed';
const plainButton = `${optionButton} border border-control-border bg-white text-graphite disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text`;

/** AGV のカード。詳細と、その AGV への操作（緊急停止、コントロールステータス、復旧）をまとめて出す。 */
export function AgvCard({
  agv,
  onChargingPin,
  permissions,
  onClose,
  onEmergencyStop,
  onChangeControl,
  onAlarmClear,
  onPositionReset,
  panels,
  offline,
  sending,
  notice,
  manual,
  onBack,
}: AgvCardProps) {
  const [asking, setAsking] = useState<Asking>(null);
  const light = indicatorLight(agv.status, onChargingPin);
  const stateText = agv.operation === 'idle' ? lightLabel(light.color) : OPERATION_LABEL[agv.operation];
  const options = controlOptions({
    current: agv.control,
    operation: agv.operation,
    hasAssignedTransport: agv.transportHidden ? 'unknown' : agv.transport !== null,
    manualActivity: agv.manualActivity ?? 'none',
    permissions,
  });
  const reasons = [...new Set(options.flatMap((o) => (o.reason ? [labeled(o.label, o.reason)] : [])))];
  const detached = agv.control === 'detached';
  const canStop = permissions.has('emergencyStop') && !detached && !offline;
  // 緊急停止のほかの操作は、つながっていないときと、送って結果を待っているあいだは押せない
  const locked = offline || sending;
  // 押せなくなったら（つながりが切れたなど）、確かめる画面も閉じる
  const canClearAlarm = permissions.has('alarmClear');
  const canResetPosition = permissions.has('positionReset');
  // 確かめているあいだに、今の様子とパーミッションで選べなくなっても閉じる（開いた時点の写しで送らない）
  if (asking !== null && (locked || !stillAllowed(asking, agv, options, canClearAlarm, canResetPosition))) {
    setAsking(null);
  }
  const chooseControl = (status: ControlStatus) => {
    if (agv.control === 'detached') {
      setAsking({ kind: 'leaveDetached', status });
    } else if (isMaintenanceChange(agv.control, status)) {
      setAsking({ kind: 'control', status });
    } else {
      onChangeControl(agv.id, status, null);
    }
  };
  const stopNote = detached ? say(NO_COMMAND) : permissions.has('emergencyStop') ? null : needsPermission(say({ ja: '緊急停止', en: 'Emergency stop' }));
  const canRecover = canClearAlarm || canResetPosition;

  return (
    <section aria-labelledby={`agv-${agv.id}`} className="flex flex-col bg-paper text-graphite">
      <div className="sticky top-0 z-1">
        <CardHeader titleId={`agv-${agv.id}`} title={agv.id} onClose={onClose} onBack={onBack} />
        <div className="border-b border-line bg-paper px-5 py-3">
          <button
            type="button"
            disabled={!canStop}
            onClick={() => onEmergencyStop(agv.id)}
            className="flex min-h-16 w-full items-center gap-3.5 rounded-[10px] border-2 border-graphite bg-estop-plate px-3.5 text-lg font-bold text-graphite focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed disabled:opacity-50"
          >
            <span aria-hidden="true" className="size-12 shrink-0 rounded-full bg-estop shadow-[inset_0_-4px_0_rgba(0,0,0,0.3),0_0_0_3px_var(--color-graphite)]" />
            {say({ ja: '緊急停止', en: 'Emergency stop' })}
          </button>
          {stopNote && <p className="m-0 mt-2 text-xs text-ink-muted">{stopNote}</p>}
          {notice && (
            <p role="status" data-agv-notice="" className="m-0 mt-2 rounded-lg border border-attention bg-white p-2.5 text-[13px] font-bold text-attention">
              {notice}
            </p>
          )}
        </div>
      </div>

      <div className="flex flex-col gap-3 px-5 py-4">
        <div className="flex items-center gap-2 text-base font-bold">
          <span aria-hidden="true" className={`size-3.5 rounded-full ring-1 ring-graphite ${LIGHT_BACKGROUND[light.color]}${light.blinking ? ' animate-agv-blink' : ''}`} />
          {stateText}
        </div>
        <dl className="m-0 grid grid-cols-[max-content_1fr] gap-x-4 gap-y-1.5 text-sm">
          <dt className="text-ink-muted">{say({ ja: 'コントロール', en: 'Control' })}</dt>
          <dd className="m-0 font-bold">{controlStatusLabel[agv.control]}</dd>
          <dt className="text-ink-muted">{say({ ja: '位置', en: 'Position' })}</dt>
          <dd className="m-0">
            {positionText(agv.position)}
          </dd>
          <dt className="text-ink-muted">{say({ ja: '搬送', en: 'Transport' })}</dt>
          <dd className="m-0">
            {agv.transportHidden ? (
              <span className="text-ink-muted">{say({ ja: '（閲覧の権限がありません）', en: '(no permission to view)' })}</span>
            ) : agv.transport === null ? (
              say({ ja: 'なし', en: 'None' })
            ) : (
              <>
                <span className="block">{agv.transport.label}</span>
                <span className="block text-xs text-ink-muted">{agv.transport.step}</span>
              </>
            )}
          </dd>
          {agv.preposition ? (
            <>
              <dt className="text-ink-muted">{say({ ja: '先回り', en: 'Pre-positioning' })}</dt>
              <dd data-agv-preposition="" className="m-0">
                <span className="block font-bold">{say({ ja: `装置 ${agv.preposition.deviceSerialNumber} の近くへ寄せています`, en: `Moving close to device ${agv.preposition.deviceSerialNumber}` })}</span>
                <span className="block text-xs text-ink-muted">{prepositionNote(agv.preposition)}</span>
                {agv.preposition.basis.kind === 'forecast' && (
                  <span className="block text-xs">
                    <FinishForecast at={agv.preposition.basis.expectedFinishAt} />
                  </span>
                )}
              </dd>
            </>
          ) : null}
          {agv.waiting ? (
            <>
              <dt className="text-ink-muted">{say({ ja: '待ち', en: 'Waiting' })}</dt>
              <dd className="m-0">{agv.waiting}</dd>
            </>
          ) : null}
          {agv.contactMaybeLost ? (
            <>
              <dt className="text-ink-muted">{say({ ja: '通信', en: 'Connection' })}</dt>
              <dd data-contact-lost="" className="m-0 font-bold text-attention">
                {say({ ja: '通信が切れているおそれ（新しい搬送を割り当てません）', en: 'May be offline (no new transports are assigned)' })}
              </dd>
            </>
          ) : null}
          <dt className="text-ink-muted">{say({ ja: '充電残量', en: 'Battery' })}</dt>
          <dd className="m-0 flex items-center gap-2">
            {agv.batteryPercent === null ? (
              // 充電残量が届くまで、配車は搬送を割り当てない（基本の原則2）。そのわけも出す
              <span>
                {say({ ja: '不明', en: 'Unknown' })}<span className="text-xs text-ink-muted">{say({ ja: '（届くまで搬送を割り当てません）', en: '(no transports are assigned until it is reported)' })}</span>
              </span>
            ) : (
              <>
                <span className="h-2 flex-1 overflow-hidden rounded bg-track">
                  <span className="block h-2 bg-running" style={{ width: `${agv.batteryPercent}%` }} />
                </span>
                <span className="font-number text-base font-semibold">{agv.batteryPercent}%</span>
              </>
            )}
          </dd>
        </dl>
      </div>

      <div className="flex flex-col gap-2 border-t border-line px-5 py-4">
        <h3 className="m-0 text-sm font-bold">{say({ ja: 'コントロールステータス', en: 'Control status' })}</h3>
        <div className="grid grid-cols-2 gap-2">
          {options.map((o) => (
            <button
              key={o.status}
              type="button"
              aria-pressed={o.current}
              disabled={!o.current && (!o.allowed || locked)}
              title={o.reason ?? undefined}
              onClick={() => o.allowed && !locked && chooseControl(o.status)}
              className={o.current ? `${optionButton} border-2 border-graphite bg-graphite text-white` : plainButton}
            >
              {o.label}
            </button>
          ))}
        </div>
        {reasons.length > 0 && (
          <ul className="m-0 flex list-none flex-col gap-1 p-0 text-xs text-ink-muted">
            {reasons.map((r) => (
              <li key={r}>{r}</li>
            ))}
          </ul>
        )}
      </div>

      {canRecover ? (
        <div className="flex flex-col gap-2 border-t border-line px-5 pt-4 pb-6">
          <h3 className="m-0 text-sm font-bold">{say({ ja: '復旧', en: 'Recovery' })}</h3>
          <div className="grid grid-cols-2 gap-2">
            <button
              type="button"
              disabled={!canClearAlarm || detached || agv.control === 'locked' || locked}
              title={agv.control === 'locked' ? say({ ja: 'ロック中は、アラームクリアを送れません（AGV が続きを走り出すため）。', en: 'The alarm cannot be cleared while the AGV is locked (it would resume moving).' }) : undefined}
              onClick={() => setAsking({ kind: 'alarmClear' })}
              className={plainButton}
            >
              {say({ ja: 'アラームクリア', en: 'Clear alarm' })}
            </button>
            <button type="button" disabled={!canResetPosition || detached || locked} onClick={() => setAsking({ kind: 'positionReset' })} className={plainButton}>
              {say({ ja: '位置リセット', en: 'Reset position' })}
            </button>
          </div>
          {!canClearAlarm && <p className="m-0 text-xs text-ink-muted">{needsPermission(say({ ja: 'アラームクリア', en: 'Clear alarm' }))}</p>}
          {!canResetPosition && <p className="m-0 text-xs text-ink-muted">{needsPermission(say({ ja: '位置リセット', en: 'Reset position' }))}</p>}
          {canClearAlarm && agv.control === 'locked' && <p className="m-0 text-xs text-ink-muted">{say({ ja: 'ロック中は、アラームクリアを送れません（AGV が続きを走り出すため）。', en: 'The alarm cannot be cleared while the AGV is locked (it would resume moving).' })}</p>}
          {detached && <p className="m-0 text-xs text-ink-muted">{say(NO_COMMAND)}</p>}
        </div>
      ) : null}
      {permissions.has('manualMove') || permissions.has('manualStep') || permissions.has('manualCarrier') ? (
        agv.control === 'manual' ? (
          manual
        ) : (
          <p className="m-0 border-t border-line px-5 pt-3.5 pb-6 text-[13px] text-ink-muted">{say({ ja: 'マニュアルに切り替えると、ここから行き先や1つずつの動作を送れます。', en: 'Switch to Manual to send destinations or single steps from here.' })}</p>
        )
      ) : null}
      {canRecover ? null : (
        <p className="m-0 border-t border-line px-5 pt-3.5 pb-6 text-[13px] text-ink-muted">{needsPermission(say({ ja: 'アラームクリアと位置リセット', en: 'Clearing alarms and resetting positions' }))}</p>
      )}
      {asking?.kind === 'control' && (
        <ConfirmDialog
          title={say({ ja: `${agv.id} を「${controlStatusLabel[asking.status]}」に切り替えますか`, en: `Switch ${agv.id} to "${controlStatusLabel[asking.status]}"?` })}
          body={CONTROL_CONFIRM[asking.status]}
          confirmLabel={say({ ja: `${controlStatusLabel[asking.status]}に切り替える`, en: `Switch to ${controlStatusLabel[asking.status]}` })}
          tone="neutral"
          onCancel={() => setAsking(null)}
          onConfirm={() => {
            setAsking(null);
            onChangeControl(agv.id, asking.status, null);
          }}
        />
      )}
      {asking?.kind === 'leaveDetached' && (
        <PositionDialog
          title={say({ ja: `${agv.id} を「${controlStatusLabel[asking.status]}」に戻しますか`, en: `Return ${agv.id} to "${controlStatusLabel[asking.status]}"?` })}
          confirmLabel={say({ ja: `${controlStatusLabel[asking.status]}に戻す`, en: `Return to ${controlStatusLabel[asking.status]}` })}
          panels={panels}
          initial={knownPose(agv.position)}
          onCancel={() => setAsking(null)}
          onConfirm={(position) => {
            setAsking(null);
            onChangeControl(agv.id, asking.status, position);
          }}
        />
      )}
      {asking?.kind === 'alarmClear' && (
        <ConfirmDialog
          title={say({ ja: `${agv.id} にアラームクリアを送りますか`, en: `Send an alarm clear to ${agv.id}?` })}
          body={say({ ja: 'AGV は、止まる前の続きを走り出します。周りに人や物がないことを確かめてから送ってください。', en: 'The AGV will resume what it was doing before it stopped. Make sure no people or objects are nearby before sending.' })}
          confirmLabel={say({ ja: 'アラームクリアする', en: 'Clear alarm' })}
          tone="neutral"
          onCancel={() => setAsking(null)}
          onConfirm={() => {
            setAsking(null);
            onAlarmClear(agv.id);
          }}
        />
      )}
      {asking?.kind === 'positionReset' && (
        <PositionDialog
          title={say({ ja: `${agv.id} を位置リセットしますか`, en: `Reset the position of ${agv.id}?` })}
          confirmLabel={say({ ja: '位置リセットする', en: 'Reset position' })}
          panels={panels}
          initial={knownPose(agv.position)}
          onCancel={() => setAsking(null)}
          onConfirm={(position) => {
            setAsking(null);
            onPositionReset(agv.id, position);
          }}
        />
      )}
    </section>
  );
}
