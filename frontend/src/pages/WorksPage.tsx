import { useState } from 'react';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { Choice, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField, th } from '../shared/components/forms';
import { dateTimeOf } from '../shared/utils/dateTime';
import type { Permissions } from '../features/auth/permissions';
import { EMPTY_WORK_WATCH, watchedLocation, type WorkWatch } from '../features/work/api/workWatch';
import { DeviceWatchSection } from '../features/work/DeviceWatch';
import { entrySourceText, isAbnormal, locationText, progressText, type CorrectedPlace, type CorrectedPlaceOnly, type ScreenDesignation, type WorkCommand, type WorkView } from '../features/work/api/worksSnapshot';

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
   * 画面からの入庫の指定の扱い（サーバーが決めて送る）。onScreen と standingIn（上位の代わり）なら「指定する」を出し、leftToHost なら出さない。
   * standingIn のときは、わけを1行添える。
   */
  readonly screenDesignation: ScreenDesignation;
  /** ワークのインテグレーテッドで、上位とつないでいるか（standingIn のわけの文を選ぶ：通信が切れているのか、つないでいない設定なのか）。 */
  readonly workHostLinked: boolean;
  /**
   * ワークの搬送が上位と連携していて（スタンダード・コネクテッド）、上位の役割を上位に任せているか（docs/domain/host-link.md「上位と連携するときの画面」）。
   * 任せていれば、上位の役割の項目と操作（レシピ・進み具合・サイズ・優先度、指定、優先度の変更、加工のリクエストの出し直し）を出さず、
   * 所在の手直しは所在だけを選ぶ。現場の操作（ID を直す、所在を直す、取り除いた）は残す。
   */
  readonly leftToHost: boolean;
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

/** ワークがなくなって送らなかったときに、知らせの最後に添える文。 */
const NOT_SENT: Readonly<Record<Dialog['kind'], string>> = {
  designate: '指定しませんでした。',
  priority: '優先度を変えませんでした。',
  rename: 'ID を直しませんでした。',
  remove: '取り除いたにしませんでした。',
  location: '所在を直しませんでした。',
};

const FORM_NAMES = { framed: 'フレームに載っている', bare: 'そのまま' } as const;

/** 入庫の指定で決まる項目の列（上位に任せていれば、出さない）。 */
const DESIGNATION_COLUMNS = ['進み具合', 'レシピ', 'サイズ', '優先度'] as const;

/** 上位に任せているときに、一覧の上に出す説明。 */
const LEFT_TO_HOST_NOTE =
  'この現場では、ワークを運ぶ先は上位システムが決めます。レシピの指定、優先度の変更、加工のリクエストの出し直しは、この画面ではできません。現物と記録が合わないときの手直し（ID を直す、所在を直す、取り除いた）は、ここで行います。';

/** 上位システムが指定する現場で、上位の代わりに画面で指定できるときに添える、わけ（上位とつないでいて通信が切れている／上位とつないでいない設定）。 */
const STANDING_IN_NOTES = {
  disconnected: '上位システムとの通信が切れているので、画面で指定できます。指定したことは、つながったときに上位システムへ報告します。',
  noHost: '入庫の指定をするもとが「上位システム」ですが、上位システムとつないでいないので、画面で指定できます。',
} as const;

/** 優先度の欄を読む。空なら順位なし（null）、1 以上の整数でなければ undefined（保存できない）。 */
function priorityOf(text: string): number | null | undefined {
  const t = text.trim();
  if (t === '') {
    return null;
  }
  return /^\d+$/.test(t) && Number(t) >= 1 ? Number(t) : undefined;
}

const PRIORITY_PROBLEM = '優先度は、1 以上の整数で入れてください（空なら順位なし）。';

/** ワーク（docs/screens.md の「10 ワーク」）。入庫したワークに指定し、所在と進み具合を見て、手直しする。 */
export function WorksPage(props: WorksPageProps) {
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [sending, setSending] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const close = () => setDialog(null);
  // 入庫の指定を、この画面でするか（画面で指定する現場か、上位の代わり）。上位の役割を上位に任せていれば（スタンダード・コネクテッド）、しない
  const designatesOnScreen = !props.leftToHost && props.screenDesignation !== 'leftToHost';
  const standingIn = !props.leftToHost && props.screenDesignation === 'standingIn';
  const enabled = !props.offline && !sending;
  const can = (permission: 'workDesignate' | 'workPriority' | 'workCorrect' | 'workProcessingRetry') => enabled && props.permissions.has(permission);
  const send = async (command: WorkCommand) => {
    setSending(true);
    setNotice(null);
    try {
      setNotice(await props.onOperate(command));
    } finally {
      setSending(false);
    }
  };
  // パーミッションがなくて押せない操作（押せない理由として、まとめて出す）
  // 上位に任せている操作は、この画面に出さないので、理由にも並べない
  const missing = (
    [
      ['workDesignate', '指定', 'host'],
      ['workPriority', '優先度の変更', 'host'],
      ['workCorrect', '手直し', 'floor'],
      ['workProcessingRetry', '加工のリクエストの出し直し', 'host'],
    ] as const
  )
    .filter(([, , role]) => !props.leftToHost || role === 'floor')
    .filter(([permission]) => !props.permissions.has(permission))
    .map(([, label]) => label);
  const run = (command: WorkCommand) => {
    close();
    void send(command);
  };
  // 確かめる画面と入力の画面を開いているあいだも、ワークは今の様子から引き直す。なくなっていたら、送らずに閉じて知らせる
  const target = dialog === null ? null : (props.works.find((w) => w.id === dialog.work) ?? null);
  if (dialog !== null && target === null) {
    setDialog(null);
    setNotice(`${dialog.work} は、もう一覧にありません（ほかの画面で変えられたかもしれません）。${NOT_SENT[dialog.kind]}`);
  }
  const removing = dialog?.kind === 'remove' ? target : null;
  const removeBlocked = !props.permissions.has('workCorrect')
    ? 'ワークの手直しには操作権限が必要です。'
    : props.offline
      ? 'サーバーとつながっていないので、ワークを操作できません。'
      : sending
        ? '送って、結果を待っています。'
        : null;

  return (
    <>
      {props.offline && <p className="m-0 text-sm font-bold">サーバーとつながっていないので、ワークを操作できません。</p>}
      {missing.length > 0 && <p className="m-0 text-sm text-ink-muted">ワークの操作には、操作権限が必要です（{missing.join('、')}）。</p>}
      <DeviceWatchSection devices={props.watch?.devices ?? []} loaders={props.watch?.loaders ?? []} prepositions={props.watch?.prepositions ?? []} />
      <section className={section}>
        {props.leftToHost ? (
          <p className={note}>{LEFT_TO_HOST_NOTE}</p>
        ) : (
          <p className={note}>
            ローダーに入庫したワークは「指定を待っている」として出ます。レシピ・サイズ・優先度を指定すると、運び始めます。優先度を変えると、これから頼む搬送から効きます。
            {props.screenDesignation === 'leftToHost' && ' この現場では、入庫したワークへの指定は上位システムが行います。'}
          </p>
        )}
        {standingIn && (
          <p data-standing-in="" className={note}>
            {STANDING_IN_NOTES[props.workHostLinked ? 'disconnected' : 'noHost']}
          </p>
        )}
        {notice !== null && (
          <p role="alert" className="m-0 text-sm font-bold text-attention">
            {notice}
          </p>
        )}
        {props.works.length === 0 ? (
          <p className={note}>{props.leftToHost ? 'ワークはありません。上位システムから搬送の頼みが届くと、ここに出ます。' : 'ワークはありません。ローダーに入庫すると、ここに出ます。'}</p>
        ) : (
          <div className="overflow-x-auto">
            {/* 狭い幅では、列をつぶさずに横へ送る（搬送の一覧と同じ） */}
            <table className="w-full min-w-[820px] border-collapse text-[15px]">
              <thead>
                <tr>
                  {['ID', '所在', '形', '入庫のもと', ...(props.leftToHost ? [] : DESIGNATION_COLUMNS), '入庫した時刻', '待ち始めた時刻', ''].map((c) => (
                    <th key={c} className={th}>
                      {c}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {props.works.map((w) => (
                  <tr key={w.id} className="border-b border-disabled-border">
                    <td className={`${td} font-bold`}>
                      {w.id}
                      {w.temporary && <span className="ml-2 rounded bg-attention px-1.5 py-0.5 text-xs text-white">仮の ID</span>}
                    </td>
                    <td className={td}>{locationText(watchedLocation(w.location, w.id, props.watch ?? EMPTY_WORK_WATCH))}</td>
                    <td className={td}>{FORM_NAMES[w.form]}</td>
                    <td className={td}>{entrySourceText(w.entrySource)}</td>
                    {!props.leftToHost && (
                      <>
                        <td className={td}>{progressText(w.designation)}</td>
                        <td className={td}>{w.designation?.recipe ?? '－'}</td>
                        <td className={td}>{w.designation?.size ?? '－'}</td>
                        <td className={td}>{w.designation === null ? '－' : (w.designation.priority ?? '順位なし')}</td>
                      </>
                    )}
                    <td className={td}>{dateTimeOf(w.enteredAt)}</td>
                    <td className={td}>{dateTimeOf(w.waitingSince)}</td>
                    <td className="px-3 py-1.5">
                      <RowActions reason={null}>
                        {/* 指定と優先度の変更は、上位の役割（上位に任せていれば出さない） */}
                        {props.leftToHost ? null : w.designation === null ? (
                          designatesOnScreen && (
                            <button type="button" disabled={!can('workDesignate')} onClick={() => setDialog({ kind: 'designate', work: w.id })} className={plainButton}>
                              指定する
                            </button>
                          )
                        ) : (
                          <button type="button" disabled={!can('workPriority')} onClick={() => setDialog({ kind: 'priority', work: w.id })} className={plainButton}>
                            優先度を変える
                          </button>
                        )}
                        {w.temporary && (
                          <button type="button" disabled={!can('workCorrect')} onClick={() => setDialog({ kind: 'rename', work: w.id })} className={plainButton}>
                            ID を直す
                          </button>
                        )}
                        {isAbnormal(w) && (
                          <button type="button" disabled={!can('workCorrect')} onClick={() => setDialog({ kind: 'location', work: w.id })} className={plainButton}>
                            所在を直す
                          </button>
                        )}
                        {!props.leftToHost && w.location.kind === 'device' && w.location.phase === 'needsCheck' && (
                          <button type="button" disabled={!can('workProcessingRetry')} onClick={() => void send({ kind: 'retryProcessing', work: w.id })} className={plainButton}>
                            加工のリクエストを出し直す
                          </button>
                        )}
                        <button type="button" disabled={!can('workCorrect')} onClick={() => setDialog({ kind: 'remove', work: w.id })} className={plainButton}>
                          取り除いた
                        </button>
                      </RowActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {dialog?.kind === 'designate' && target !== null && designatesOnScreen && can('workDesignate') && (
        <DesignateDialog
          work={target}
          recipes={props.recipes}
          sizes={props.sizes}
          onSave={(recipe, size, priority) => run({ kind: 'designate', work: target.id, recipe, size, priority })}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'priority' && target !== null && !props.leftToHost && can('workPriority') && (
        <PriorityDialog work={target} onSave={(priority) => run({ kind: 'priority', work: target.id, priority })} onCancel={close} />
      )}
      {dialog?.kind === 'rename' && target !== null && can('workCorrect') && (
        <RenameDialog
          work={target}
          existing={props.works.map((w) => w.id)}
          onSave={(id) => run({ kind: 'rename', work: target.id, id })}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'location' && target !== null && props.leftToHost && can('workCorrect') && (
        <PlaceDialog work={target} loaders={props.loaders} devices={props.devices} onSave={(place) => run({ kind: 'place', work: target.id, place })} onCancel={close} />
      )}
      {dialog?.kind === 'location' && target !== null && !props.leftToHost && can('workCorrect') && (
        <LocationDialog
          work={target}
          loaders={props.loaders}
          devices={props.devices}
          onSave={(place, completedSteps) => run({ kind: 'location', work: target.id, place, completedSteps })}
          onCancel={close}
        />
      )}
      {removing !== null && (
        <ConfirmDialog
          title={`${removing.id} を取り除いたにしますか？`}
          body="人が取り除いたワークを、このシステムの記録から外します。外した記録は、元に戻せません。"
          confirmLabel="取り除いたにする"
          tone="danger"
          blocked={removeBlocked}
          onConfirm={() => removeBlocked === null && run({ kind: 'remove', work: removing.id })}
          onCancel={close}
        />
      )}
    </>
  );
}

function DesignateDialog({
  work,
  recipes,
  sizes,
  onSave,
  onCancel,
}: {
  readonly work: WorkView;
  readonly recipes: readonly string[];
  readonly sizes: readonly string[];
  readonly onSave: (recipe: string, size: string, priority: number | null) => void;
  readonly onCancel: () => void;
}) {
  const [recipe, setRecipe] = useState('');
  const [size, setSize] = useState('');
  const [priority, setPriority] = useState('');
  const parsed = priorityOf(priority);
  const problem = recipe === '' ? 'レシピを選んでください。' : size === '' ? 'サイズを選んでください。' : parsed === undefined ? PRIORITY_PROBLEM : null;
  return (
    <FormDialog title={`${work.id} に指定する`} onCancel={onCancel}>
      <Choice label="レシピ" value={recipe} options={recipes} onChange={setRecipe} />
      <Choice label="サイズ" value={size} options={sizes} onChange={setSize} />
      <TextField label="優先度（空なら順位なし）" value={priority} onChange={setPriority} />
      <FormFooter problem={problem} saveLabel="指定する" onCancel={onCancel} onSave={() => parsed !== undefined && onSave(recipe, size, parsed)} />
    </FormDialog>
  );
}

function PriorityDialog({ work, onSave, onCancel }: { readonly work: WorkView; readonly onSave: (priority: number | null) => void; readonly onCancel: () => void }) {
  const [priority, setPriority] = useState(work.designation?.priority === null || work.designation === null ? '' : String(work.designation.priority));
  const parsed = priorityOf(priority);
  return (
    <FormDialog title={`${work.id} の優先度を変える`} onCancel={onCancel}>
      <TextField label="優先度（空なら順位なし）" value={priority} onChange={setPriority} />
      <FormFooter problem={parsed === undefined ? PRIORITY_PROBLEM : null} saveLabel="優先度を保存する" onCancel={onCancel} onSave={() => parsed !== undefined && onSave(parsed)} />
    </FormDialog>
  );
}

const PLACE_KINDS = ['ローダーの上', '装置の上で加工中', '装置の上で加工が終わった'] as const;

/**
 * 異常のワークの所在と、終わった工程の数を直す。レシピと合うかは、サーバーが確かめる
 * （加工中なら次の工程の装置、加工が終わったなら最後に終えた工程の装置、ローダーなら工程がないか、すべて終わったとき）。
 */
function LocationDialog({
  work,
  loaders,
  devices,
  onSave,
  onCancel,
}: {
  readonly work: WorkView;
  readonly loaders: readonly string[];
  readonly devices: readonly string[];
  readonly onSave: (place: CorrectedPlace, completedSteps: number) => void;
  readonly onCancel: () => void;
}) {
  const total = work.designation?.totalSteps ?? 0;
  const [kind, setKind] = useState('');
  const [target, setTarget] = useState('');
  const [steps, setSteps] = useState(String(work.designation?.completedSteps ?? 0));
  const onLoader = kind === PLACE_KINDS[0];
  const completed = /^\d+$/.test(steps.trim()) ? Number(steps.trim()) : undefined;
  const place: CorrectedPlace | null =
    kind === '' || target === ''
      ? null
      : onLoader
        ? { kind: 'loader', loader: target }
        : { kind: 'device', device: target, phase: kind === PLACE_KINDS[1] ? 'processing' : 'finished' };
  const problem =
    kind === ''
      ? '所在の種類を選んでください。'
      : target === ''
        ? `${onLoader ? 'ローダー' : '装置'}を選んでください。`
        : completed === undefined || completed > total
          ? `終わった工程の数は、0 から ${total} までの整数で入れてください。`
          : null;
  return (
    <FormDialog title={`${work.id} の所在を直す`} onCancel={onCancel}>
      <p className={note}>
        現物を確かめて、今ある場所と、終わった工程の数を入れてください。直したら、レシピの続きから運びます。加工が始まっていた要確認のワークは「装置の上で加工中」に直します（加工のリクエストは出しません）。
      </p>
      <Choice
        label="所在の種類"
        value={kind}
        options={PLACE_KINDS}
        onChange={(k) => {
          setKind(k);
          setTarget('');
        }}
      />
      {kind !== '' && <Choice label={onLoader ? 'ローダー' : '装置'} value={target} options={onLoader ? loaders : devices} onChange={setTarget} />}
      <TextField label={`終わった工程の数（全 ${total}）`} value={steps} onChange={setSteps} />
      <FormFooter problem={problem} saveLabel="所在を保存する" onCancel={onCancel} onSave={() => place !== null && completed !== undefined && onSave(place, completed)} />
    </FormDialog>
  );
}

const PLACE_ONLY_KINDS = ['ローダーの上', '装置の上'] as const;

/**
 * ワークの搬送が上位と連携しているときの、異常のワークの所在の手直し。所在（ローダーか装置と、シリアルナンバー）だけを選ぶ
 * （レシピを持たないので、加工の段階と終わった工程の数は出さない。直した所在は、サーバーが上位へ報告する）。
 */
function PlaceDialog({
  work,
  loaders,
  devices,
  onSave,
  onCancel,
}: {
  readonly work: WorkView;
  readonly loaders: readonly string[];
  readonly devices: readonly string[];
  readonly onSave: (place: CorrectedPlaceOnly) => void;
  readonly onCancel: () => void;
}) {
  const [kind, setKind] = useState('');
  const [target, setTarget] = useState('');
  const onLoader = kind === PLACE_ONLY_KINDS[0];
  const place: CorrectedPlaceOnly | null = kind === '' || target === '' ? null : { kind: onLoader ? 'loader' : 'device', serialNumber: target };
  const problem = kind === '' ? '所在の種類を選んでください。' : target === '' ? `${onLoader ? 'ローダー' : '装置'}を選んでください。` : null;
  return (
    <FormDialog title={`${work.id} の所在を直す`} onCancel={onCancel}>
      <p className={note}>現物を確かめて、今ある場所を選んでください。直した所在は、上位システムへ報告します。</p>
      <Choice
        label="所在の種類"
        value={kind}
        options={PLACE_ONLY_KINDS}
        onChange={(k) => {
          setKind(k);
          setTarget('');
        }}
      />
      {kind !== '' && <Choice label={onLoader ? 'ローダー' : '装置'} value={target} options={onLoader ? loaders : devices} onChange={setTarget} />}
      <FormFooter problem={problem} saveLabel="所在を保存する" onCancel={onCancel} onSave={() => place !== null && onSave(place)} />
    </FormDialog>
  );
}

function RenameDialog({
  work,
  existing,
  onSave,
  onCancel,
}: {
  readonly work: WorkView;
  readonly existing: readonly string[];
  readonly onSave: (id: string) => void;
  readonly onCancel: () => void;
}) {
  const [id, setId] = useState('');
  const t = id.trim();
  const problem = t === '' ? '本当の ID を入れてください。' : existing.includes(t) ? `${t} のワークが、もうあります。` : null;
  return (
    <FormDialog title={`${work.id} の ID を直す`} onCancel={onCancel}>
      <TextField label="本当の ID" value={id} onChange={setId} />
      <FormFooter problem={problem} saveLabel="ID を保存する" onCancel={onCancel} onSave={() => onSave(t)} />
    </FormDialog>
  );
}
