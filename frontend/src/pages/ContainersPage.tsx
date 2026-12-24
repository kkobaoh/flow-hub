import { useState } from 'react';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { Choice, FormDialog, FormFooter, note, plainButton, RowActions, section, td, th } from '../shared/components/forms';
import type { Permissions } from '../features/auth/permissions';
import { containerPlaceText, correctable, type ContainerCommand, type ContainerData } from '../features/tool/api/containers';
import { needsPermission, offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';

export interface ContainersPageProps {
  /** 入れ物の一覧（サーバーから届いた順）。 */
  readonly containers: readonly ContainerData[];
  /** 所在を直すときに選べる、ステーションと装置のシリアルナンバー。 */
  readonly stations: readonly string[];
  readonly devices: readonly string[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作できない）。 */
  readonly offline: boolean;
  /** 入れ物の現場の操作（所在を直す、取り除いた）を送る。断られたら、その理由の文を返す（受け付けたら null）。 */
  readonly onOperate: (command: ContainerCommand) => Promise<string | null>;
}

type Dialog = { readonly kind: 'place' | 'remove'; readonly container: string };

const NOTE = 'この現場では、消耗品の搬送は上位システムが頼みます。このシステムは、入れ物（プレート）の ID と種類と所在だけを持ちます。';
const PLACE_KINDS = ['ステーション', '装置'] as const;

/**
 * 入れ物の一覧（消耗品のスタンダード。docs/screens.md「消耗品の検索」の、消耗品のスタンダードのとき）。
 * 入れ物の ID、種類、所在を並べ、現場の操作（所在不明か AGV の中の入れ物の所在を直す、取り除いた）だけを出す。
 */
export function ContainersPage(props: ContainersPageProps) {
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const { sending, notice, setNotice, send } = useCommand();
  const close = () => setDialog(null);
  const allowed = props.permissions.has('consumableCorrect');
  const enabled = allowed && !props.offline && !sending;
  const run = (command: ContainerCommand) => {
    close();
    void send(() => props.onOperate(command));
  };
  // 開いているあいだも、入れ物は今の様子から引き直す。なくなっていたら、送らずに閉じて知らせる
  const target = dialog === null ? null : (props.containers.find((c) => c.id === dialog.container) ?? null);
  if (dialog !== null && target === null) {
    setDialog(null);
    setNotice(`${dialog.container} は、もう一覧にありません（ほかの画面で変えられたかもしれません）。送っていません。`);
  }
  const deniedNote = allowed ? null : needsPermission('入れ物の手直し');
  const offlineNote = props.offline ? offlineText('入れ物を操作できません') : null;
  // 確かめる画面と入力の画面を開いたあとに送れなくなったら、実行を押せなくして、わけを出す（入れた値は残す）
  const blocked = sendBlockedReason(deniedNote, offlineNote, sending);

  return (
    <>
      {offlineNote !== null && <p className="m-0 text-sm font-bold">{offlineNote}</p>}
      {deniedNote !== null && <p className="m-0 text-sm text-ink-muted">{deniedNote}</p>}
      <section className={section}>
        <p className={note}>{NOTE}</p>
        {notice !== null && (
          <p role="alert" className="m-0 text-sm font-bold text-attention">
            {notice}
          </p>
        )}
        {props.containers.length === 0 ? (
          <p className={note}>入れ物はありません。上位システムから搬送の頼みが届くと、ここに出ます。</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[600px] border-collapse text-[15px]">
              <thead>
                <tr>
                  {['ID', '種類', '所在', ''].map((c) => (
                    <th key={c} className={th}>
                      {c}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {props.containers.map((c) => (
                  <tr key={c.id} className="border-b border-disabled-border">
                    <td className={`${td} font-bold`}>{c.id}</td>
                    <td className={td}>{c.kind}</td>
                    <td className={td}>{containerPlaceText(c.place)}</td>
                    <td className="px-3 py-1.5">
                      <RowActions reason={null}>
                        {correctable(c.place) && (
                          <button type="button" disabled={!enabled} onClick={() => setDialog({ kind: 'place', container: c.id })} className={plainButton}>
                            所在を直す
                          </button>
                        )}
                        <button type="button" disabled={!enabled} onClick={() => setDialog({ kind: 'remove', container: c.id })} className={plainButton}>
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

      {dialog?.kind === 'place' && target !== null && (
        <PlaceDialog
          container={target}
          stations={props.stations}
          devices={props.devices}
          onSave={(place) => run({ kind: 'place', container: target.id, place })}
          onCancel={close}
          blocked={blocked}
        />
      )}
      {dialog?.kind === 'remove' && target !== null && (
        <ConfirmDialog
          title={`${target.id} を取り除いたにしますか？`}
          body="人が取り除いた入れ物を、このシステムの記録から外します。外した記録は、元に戻せません。"
          confirmLabel="取り除いたにする"
          tone="danger"
          blocked={blocked}
          onConfirm={() => blocked === null && run({ kind: 'remove', container: target.id })}
          onCancel={close}
        />
      )}
    </>
  );
}

/** 所在不明か AGV の中の入れ物の所在を、ステーションか装置と、そのシリアルナンバーで直す（直した所在は、サーバーが上位へ報告する）。 */
function PlaceDialog({
  container,
  stations,
  devices,
  onSave,
  onCancel,
  blocked,
}: {
  readonly container: ContainerData;
  readonly stations: readonly string[];
  readonly devices: readonly string[];
  readonly onSave: (place: { readonly kind: 'station' | 'device'; readonly serialNumber: string }) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [kind, setKind] = useState('');
  const [target, setTarget] = useState('');
  const atStation = kind === PLACE_KINDS[0];
  const label = atStation ? 'ステーション' : '装置';
  const problem = kind === '' ? '所在の種類を選んでください。' : target === '' ? `${label}を選んでください。` : null;
  return (
    <FormDialog title={`${container.id} の所在を直す`} onCancel={onCancel}>
      <p className={note}>現物を確かめて、今ある場所を選んでください。直した所在は、上位システムへ報告します。</p>
      <Choice
        label="所在の種類"
        value={kind}
        options={PLACE_KINDS}
        onChange={(k) => {
          setKind(k);
          setTarget('');
        }}
      />
      {kind !== '' && <Choice label={label} value={target} options={atStation ? stations : devices} onChange={setTarget} />}
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel="所在を保存する"
        onCancel={onCancel}
        onSave={() => kind !== '' && target !== '' && onSave({ kind: atStation ? 'station' : 'device', serialNumber: target })}
      />
    </FormDialog>
  );
}
