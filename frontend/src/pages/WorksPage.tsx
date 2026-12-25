import { say, sayEach } from '../shared/i18n/language';
import { BlockedNote, Notice } from '../shared/components/Notice';
import { DataTable } from '../shared/components/DataTable';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { note, plainButton, RowActions, section, td } from '../shared/components/forms';
import { dateTimeOf } from '../shared/utils/dateTime';
import type { Permissions } from '../features/auth/permissions';
import { MissingPermissions } from '../features/auth/MissingPermissions';
import { EMPTY_WORK_WATCH, watchedLocation, type WorkWatch } from '../features/work/api/workWatch';
import { DesignateDialog, LocationDialog, PlaceDialog, PriorityDialog, RenameDialog } from '../features/work/WorkDialogs';
import { workFormName } from '../features/work/workConfig';
import { DeviceWatchSection } from '../features/work/DeviceWatch';
import { entrySourceText, isAbnormal, locationText, progressText, type PendingDesignation, type ScreenDesignation, type WorkCommand, type WorkView } from '../features/work/api/worksSnapshot';
import { needsPermission, offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';
import { useOpenTarget } from '../shared/utils/useOpenTarget';

export interface WorksPageProps {
  /** ワーク（ID の順）。 */
  readonly works: readonly WorkView[];
  /** 指定に使えるレシピの名前。 */
  readonly recipes: readonly string[];
  /** 指定に使えるサイズ。 */
  readonly sizes: readonly string[];
  /** 所在を直すときに選べるローダー。 */
  readonly loaders: readonly string[];
  /** 所在を直すときに選べる装置（ワークを扱うもの）。 */
  readonly devices: readonly string[];
  /**
   * 画面からの入庫の指定の扱い（サーバーが決めて送る）。onScreen と standingIn（上位の代わり）なら「指定する」を出し、byHost なら出さない。
   * standingIn のときは、わけを1行添える。
   */
  readonly screenDesignation: ScreenDesignation;
  /** ワークのインテグレーテッドで、上位とつないでいるか（standingIn のわけの文を選ぶ：通信が切れているのか、つないでいない設定なのか）。 */
  readonly workHostLinked: boolean;
  /** 上位が入庫の前に指定して、覚えている指定（受けた順）。なければ、何も出さない。 */
  readonly pendingDesignations?: readonly PendingDesignation[];
  /**
   * ワークの搬送が上位と連携していて（スタンダード・コネクテッド）、上位の役割を上位に任せているか（docs/domain/host-link.md「上位と連携するときの画面」）。
   * 任せていれば、上位の役割の項目と操作（レシピ・進み具合・サイズ・優先度、指定、優先度の変更、加工のリクエストの出し直し）を出さず、
   * 所在の手直しは所在だけを選ぶ。現場の操作（ID を直す、所在を直す、取り除いた）は残す。
   */
  readonly hostRole: boolean;
  /**
   * ワークのコネクテッドの見える化（装置の様子、加工が終わる見込み、先回りの AGV、待ち時間の実績）。
   * コネクテッドでなければ（まだ届いていない、権限がないときも）、装置がないので、何も足さない。
   */
  readonly watch?: WorkWatch;
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作できない）。 */
  readonly offline: boolean;
  /** 操作をサーバーへ送る。断られたら、その理由の文を返す（受け付けたら null）。 */
  readonly onOperate: (command: WorkCommand) => Promise<string | null>;
}

/** 開いている画面。ワークは ID だけ持ち、描くたびと送るときに今の様子から引き直す（開いた時点の写しで送らない）。 */
type Dialog = { readonly kind: 'designate' | 'priority' | 'rename' | 'remove' | 'location'; readonly work: string };

/** この画面の操作のパーミッション。 */
type WorkPermission = 'workDesignate' | 'workPriority' | 'workCorrect' | 'workProcessingRetry';

/** ワークがなくなって送らなかったときに、知らせの最後に添える文。 */
const NOT_SENT: Readonly<Record<Dialog['kind'], string>> = sayEach({
  designate: { ja: '指定しませんでした。', en: 'No designation was made.' },
  priority: { ja: '優先度を変えませんでした。', en: 'The priority was not changed.' },
  rename: { ja: 'ID を直しませんでした。', en: 'The ID was not corrected.' },
  remove: { ja: '取り除いたにしませんでした。', en: 'It was not marked as removed.' },
  location: { ja: '所在を直しませんでした。', en: 'The location was not corrected.' },
});

/** この画面の操作（パーミッションと名前）。上位に任せている操作は、この画面に出さないので、手直しだけになる。 */
const FLOOR_OPERATIONS = sayEach([['workCorrect', { ja: '手直し', en: 'corrections' }]]);
const WORK_OPERATIONS = sayEach([['workDesignate', { ja: '指定', en: 'designation' }], ['workPriority', { ja: '優先度の変更', en: 'changing priority' }], ...FLOOR_OPERATIONS, ['workProcessingRetry', { ja: '加工のリクエストの出し直し', en: 'resending processing requests' }]]);

/** 入庫の指定で決まる項目の列（上位に任せていれば、出さない）。 */
const DESIGNATION_COLUMNS = sayEach([{ ja: '進み具合', en: 'Progress' }, { ja: 'レシピ', en: 'Recipe' }, { ja: 'サイズ', en: 'Size' }, { ja: '優先度', en: 'Priority' }]);

/** 上位に任せているときに、一覧の上に出す説明。 */
const HOST_ROLE_NOTE =
  { ja: 'この現場では、ワークを運ぶ先は上位システムが決めます。レシピの指定、優先度の変更、加工のリクエストの出し直しは、この画面ではできません。現物と記録が合わないときの手直し（ID を直す、所在を直す、取り除いた）は、ここで行います。', en: 'At this site, the host system decides where workpieces go. Recipes, priorities and resending processing requests are not available on this screen. Use it to correct records that do not match the actual workpieces (correct the ID or location, or mark as removed).' };

/** 上位システムが指定する現場で、上位の代わりに画面で指定できるときに添える、わけ（上位とつないでいて通信が切れている／上位とつないでいない設定）。 */
const STANDING_IN_NOTES = sayEach({
  disconnected: { ja: '上位システムとの通信が切れているので、画面で指定できます。指定したことは、つながったときに上位システムへ報告します。', en: 'The host system is disconnected, so designations can be made on the screen. They are reported to the host system when it is connected again.' },
  noHost: { ja: '入庫の指定をするもとが「上位システム」ですが、上位システムとつないでいないので、画面で指定できます。', en: 'The source of receiving designations is the host system, but no host system is connected, so designations can be made on the screen.' },
});

/** ワーク（docs/screens.md の「10 ワーク」）。入庫したワークに指定し、所在と進み具合を見て、手直しする。 */
export function WorksPage(props: WorksPageProps) {
  const { sending, notice, setNotice, send: sendCommand } = useCommand();
  const [opened, setDialog] = useOpenTarget(
    (d: Dialog) => props.works.find((w) => w.id === d.work),
    (d) => setNotice(say({ ja: `${d.work} は、もう一覧にありません（ほかの画面で変えられたかもしれません）。${NOT_SENT[d.kind]}`, en: `${d.work} is no longer in the list (it may have been changed on another screen). ${NOT_SENT[d.kind]}` })),
  );
  const close = () => setDialog(null);
  // 入庫の指定を、この画面でするか（画面で指定する現場か、上位の代わり）。上位の役割を上位に任せていれば（スタンダード・コネクテッド）、しない
  const designatesOnScreen = !props.hostRole && props.screenDesignation !== 'byHost';
  const standingIn = !props.hostRole && props.screenDesignation === 'standingIn';
  const enabled = !props.offline && !sending;
  const can = (permission: WorkPermission) => enabled && props.permissions.has(permission);
  const send = (command: WorkCommand) => sendCommand(() => props.onOperate(command));
  const run = (command: WorkCommand) => {
    close();
    void send(command);
  };
  const offlineNote = props.offline ? offlineText(say({ ja: 'ワークを操作できません', en: 'workpieces cannot be changed' })) : null;
  // 確かめる画面と入力の画面を開いたあとに送れなくなったら、実行を押せなくして、わけを出す（入れた値は残す）
  const blockedOf = (permission: WorkPermission, what: string) => sendBlockedReason(props.permissions.has(permission) ? null : needsPermission(what), offlineNote, sending);
  const correctBlocked = blockedOf('workCorrect', say({ ja: 'ワークの手直し', en: 'Correcting workpieces' }));

  return (
    <>
      <BlockedNote text={offlineNote} />
      <MissingPermissions what={say({ ja: 'ワークの操作', en: 'Using workpieces' })} operations={props.hostRole ? FLOOR_OPERATIONS : WORK_OPERATIONS} permissions={props.permissions} />
      <DeviceWatchSection devices={props.watch?.devices ?? []} loaders={props.watch?.loaders ?? []} prepositions={props.watch?.prepositions ?? []} />
      <section className={section}>
        {props.hostRole ? (
          <p className={note}>{say(HOST_ROLE_NOTE)}</p>
        ) : (
          <p className={note}>
            {say({ ja: `ローダーに入庫したワークは「指定を待っている」として出ます。レシピ・サイズ・優先度を指定すると、運び始めます。優先度を変えると、これから頼む搬送から効きます。${props.screenDesignation === 'byHost' && say({ ja: ' この現場では、入庫したワークへの指定は上位システムが行います。', en: ' At this site, the host system makes designations for received workpieces.' })}`, en: `Workpieces received at a loader appear as "Waiting for designation". They start moving once you designate a recipe, size and priority. A priority change applies to transports requested from then on.${props.screenDesignation === 'byHost' && say({ ja: ' この現場では、入庫したワークへの指定は上位システムが行います。', en: ' At this site, the host system makes designations for received workpieces.' })}` })}
          </p>
        )}
        {standingIn && (
          <p data-standing-in="" className={note}>
            {STANDING_IN_NOTES[props.workHostLinked ? 'disconnected' : 'noHost']}
          </p>
        )}
        <Notice text={notice} />
        {props.works.length === 0 ? (
          <p className={note}>{props.hostRole ? say({ ja: 'ワークはありません。上位システムから搬送の頼みが届くと、ここに出ます。', en: 'There are no workpieces. They appear here when the host system requests a transport.' }) : say({ ja: 'ワークはありません。ローダーに入庫すると、ここに出ます。', en: 'There are no workpieces. They appear here when received at a loader.' })}</p>
        ) : (
          <DataTable columns={['ID', say({ ja: '所在', en: 'Location' }), say({ ja: '形', en: 'Shape' }), say({ ja: '入庫のもと', en: 'Received at' }), ...(props.hostRole ? [] : DESIGNATION_COLUMNS), say({ ja: '入庫した時刻', en: 'Received time' }), say({ ja: '待ち始めた時刻', en: 'Waiting since' })]} buttons={say({ ja: '操作', en: 'Actions' })} minWidth="min-w-[820px]" large>
            {props.works.map((w) => (
              <tr key={w.id} className="border-b border-disabled-border">
                <td className={`${td} font-bold`}>
                  {w.id}
                  {w.temporary && <span className="ml-2 rounded bg-attention px-1.5 py-0.5 text-xs text-white">{say({ ja: '仮の ID', en: 'Temporary ID' })}</span>}
                </td>
                <td className={td}>{locationText(watchedLocation(w.location, w.id, props.watch ?? EMPTY_WORK_WATCH))}</td>
                <td className={td}>{workFormName(w.form)}</td>
                <td className={td}>{entrySourceText(w.entrySource)}</td>
                {!props.hostRole && (
                  <>
                    <td className={td}>{progressText(w.designation)}</td>
                    <td className={td}>{w.designation?.recipe ?? '－'}</td>
                    <td className={td}>{w.designation?.size ?? '－'}</td>
                    <td className={td}>{w.designation === null ? '－' : (w.designation.priority ?? say({ ja: '順位なし', en: 'No rank' }))}</td>
                  </>
                )}
                <td className={td}>{dateTimeOf(w.enteredAt)}</td>
                <td className={td}>{dateTimeOf(w.waitingSince)}</td>
                <td className="px-3 py-1.5">
                  <RowActions reason={null}>
                    {/* 指定と優先度の変更は、上位の役割（上位に任せていれば出さない） */}
                    {props.hostRole ? null : w.designation === null ? (
                      designatesOnScreen && (
                        <button type="button" disabled={!can('workDesignate')} onClick={() => setDialog({ kind: 'designate', work: w.id })} className={plainButton}>
                          {say({ ja: '指定する', en: 'Designate' })}
                        </button>
                      )
                    ) : (
                      <button type="button" disabled={!can('workPriority')} onClick={() => setDialog({ kind: 'priority', work: w.id })} className={plainButton}>
                        {say({ ja: '優先度を変える', en: 'Change priority' })}
                      </button>
                    )}
                    {w.temporary && (
                      <button type="button" disabled={!can('workCorrect')} onClick={() => setDialog({ kind: 'rename', work: w.id })} className={plainButton}>
                        {say({ ja: 'ID を直す', en: 'Correct ID' })}
                      </button>
                    )}
                    {isAbnormal(w) && (
                      <button type="button" disabled={!can('workCorrect')} onClick={() => setDialog({ kind: 'location', work: w.id })} className={plainButton}>
                        {say({ ja: '所在を直す', en: 'Correct location' })}
                      </button>
                    )}
                    {!props.hostRole && w.location.kind === 'device' && w.location.phase === 'needsCheck' && (
                      <button type="button" disabled={!can('workProcessingRetry')} onClick={() => void send({ kind: 'retryProcessing', work: w.id })} className={plainButton}>
                        {say({ ja: '加工のリクエストを出し直す', en: 'Resend processing request' })}
                      </button>
                    )}
                    <button type="button" disabled={!can('workCorrect')} onClick={() => setDialog({ kind: 'remove', work: w.id })} className={plainButton}>
                      {say({ ja: '取り除いた', en: 'Removed' })}
                    </button>
                  </RowActions>
                </td>
              </tr>
            ))}
          </DataTable>
        )}
      </section>

      <PendingDesignations items={props.pendingDesignations ?? []} />

      {opened?.key.kind === 'designate' && designatesOnScreen && (
        <DesignateDialog
          work={opened.target}
          recipes={props.recipes}
          sizes={props.sizes}
          onSave={(designation) => run({ kind: 'designate', work: opened.target.id, ...designation })}
          onCancel={close}
          blocked={blockedOf('workDesignate', say({ ja: 'ワークの指定', en: 'Workpiece designation' }))}
        />
      )}
      {opened?.key.kind === 'priority' && !props.hostRole && (
        <PriorityDialog work={opened.target} onSave={(priority) => run({ kind: 'priority', work: opened.target.id, priority })} onCancel={close} blocked={blockedOf('workPriority', say({ ja: '優先度の変更', en: 'Priority change' }))} />
      )}
      {opened?.key.kind === 'rename' && (
        <RenameDialog
          work={opened.target}
          existing={props.works.map((w) => w.id)}
          onSave={(id) => run({ kind: 'rename', work: opened.target.id, id })}
          onCancel={close}
          blocked={correctBlocked}
        />
      )}
      {opened?.key.kind === 'location' && props.hostRole && (
        <PlaceDialog work={opened.target} loaders={props.loaders} devices={props.devices} onSave={(place) => run({ kind: 'place', work: opened.target.id, place })} onCancel={close} blocked={correctBlocked} />
      )}
      {opened?.key.kind === 'location' && !props.hostRole && (
        <LocationDialog
          work={opened.target}
          loaders={props.loaders}
          devices={props.devices}
          onSave={(location) => run({ kind: 'location', work: opened.target.id, ...location })}
          onCancel={close}
          blocked={correctBlocked}
        />
      )}
      {opened?.key.kind === 'remove' && (
        <ConfirmDialog
          title={say({ ja: `${opened.target.id} を取り除いたにしますか？`, en: `Mark ${opened.target.id} as removed?` })}
          body={say({ ja: '人が取り除いたワークを、このシステムの記録から外します。外した記録は、元に戻せません。', en: 'A workpiece that someone removed is taken out of this system\'s records. This cannot be undone.' })}
          confirmLabel={say({ ja: '取り除いたにする', en: 'Mark as removed' })}
          tone="danger"
          blocked={correctBlocked}
          onConfirm={() => run({ kind: 'remove', work: opened.target.id })}
          onCancel={close}
        />
      )}
    </>
  );
}

/** 上位が入庫の前に指定して、覚えている指定の一覧（見るだけ。取り消しは上位が行う）。なければ、何も出さない。 */
function PendingDesignations({ items }: { readonly items: readonly PendingDesignation[] }) {
  if (items.length === 0) {
    return null;
  }
  return (
    <section aria-labelledby="pending-designations-title" className={section}>
      <h2 id="pending-designations-title" className="m-0 text-lg font-bold">
        {say({ ja: '入庫を待っている指定', en: 'Designations waiting for receiving' })}
      </h2>
      <p className={note}>{say({ ja: '上位システムが、入庫の前に指定したワークです。同じ ID のワークが入庫したら、この指定を当てます。取り消すときは、上位システムから取り消してください。', en: 'Workpieces the host system designated before they are received. The designation is applied when a workpiece with the same ID is received. To cancel one, do so from the host system.' })}</p>
      <DataTable columns={['ID', say({ ja: 'レシピ', en: 'Recipe' }), say({ ja: 'サイズ', en: 'Size' }), say({ ja: '優先度', en: 'Priority' }), say({ ja: '受けた時刻', en: 'Received time' })]} minWidth="min-w-[560px]" large>
        {items.map((d) => (
          <tr key={d.work} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{d.work}</td>
            <td className={td}>{d.recipe}</td>
            <td className={td}>{d.size}</td>
            <td className={td}>{d.priority ?? say({ ja: '順位なし', en: 'No rank' })}</td>
            <td className={td}>{dateTimeOf(d.receivedAt)}</td>
          </tr>
        ))}
      </DataTable>
    </section>
  );
}
