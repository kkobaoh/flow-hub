import { say, sayEach } from '../shared/i18n/language';
import { BlockedNote, Notice } from '../shared/components/Notice';
import { DataTable } from '../shared/components/DataTable';
import { useState } from 'react';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { PlaceFields } from '../shared/components/PlaceFields';
import { FormDialog, FormFooter, note, plainButton, RowActions, section, td } from '../shared/components/forms';
import type { Permissions } from '../features/auth/permissions';
import { containerPlaceText, correctable, type ContainerCommand, type ContainerData } from '../features/tool/api/containers';
import { needsPermission, offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';
import { useOpenTarget } from '../shared/utils/useOpenTarget';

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

/** 開いている画面。入れ物は ID だけ持つ。 */
type Dialog = { readonly kind: 'place' | 'remove'; readonly container: string };

const NOTE = { ja: 'この現場では、消耗品の搬送は上位システムが頼みます。このシステムは、入れ物（プレート）の ID と種類と所在だけを持ちます。', en: 'At this site, the host system requests consumable transports. This system keeps only the ID, type and location of containers (plates).' };
const PLACE_KINDS = sayEach([{ ja: 'ステーション', en: 'Station' }, { ja: '装置', en: 'Device' }]);

/**
 * 入れ物の一覧（消耗品のスタンダード。docs/screens.md「消耗品の検索」の、消耗品のスタンダードのとき）。
 * 入れ物の ID、種類、所在を並べ、現場の操作（所在不明か AGV の中の入れ物の所在を直す、取り除いた）だけを出す。
 */
export function ContainersPage(props: ContainersPageProps) {
  const { sending, notice, setNotice, send } = useCommand();
  const [opened, setDialog] = useOpenTarget(
    (d: Dialog) => props.containers.find((c) => c.id === d.container),
    (d) => setNotice(say({ ja: `${d.container} は、もう一覧にありません（ほかの画面で変えられたかもしれません）。送っていません。`, en: `${d.container} is no longer in the list (it may have been changed on another screen). Nothing was sent.` })),
  );
  const close = () => setDialog(null);
  const allowed = props.permissions.has('consumableCorrect');
  const enabled = allowed && !props.offline && !sending;
  const run = (command: ContainerCommand) => {
    close();
    void send(() => props.onOperate(command));
  };
  const deniedNote = allowed ? null : needsPermission(say({ ja: '入れ物の手直し', en: 'Correcting containers' }));
  const offlineNote = props.offline ? offlineText(say({ ja: '入れ物を操作できません', en: 'containers cannot be changed' })) : null;
  // 確かめる画面と入力の画面を開いたあとに送れなくなったら、実行を押せなくして、わけを出す（入れた値は残す）
  const blocked = sendBlockedReason(deniedNote, offlineNote, sending);

  return (
    <>
      <BlockedNote text={offlineNote} />
      {deniedNote !== null && <p className="m-0 text-sm text-ink-muted">{deniedNote}</p>}
      <section className={section}>
        <p className={note}>{say(NOTE)}</p>
        <Notice text={notice} />
        {props.containers.length === 0 ? (
          <p className={note}>{say({ ja: '入れ物はありません。上位システムから搬送の頼みが届くと、ここに出ます。', en: 'There are no containers. They appear here when the host system requests a transport.' })}</p>
        ) : (
          <DataTable columns={['ID', say({ ja: '種類', en: 'Type' }), say({ ja: '所在', en: 'Location' })]} buttons={say({ ja: '操作', en: 'Actions' })} minWidth="min-w-[600px]" large>
            {props.containers.map((c) => (
              <tr key={c.id} className="border-b border-disabled-border">
                <td className={`${td} font-bold`}>{c.id}</td>
                <td className={td}>{c.kind}</td>
                <td className={td}>{containerPlaceText(c.place)}</td>
                <td className="px-3 py-1.5">
                  <RowActions reason={null}>
                    {correctable(c.place) && (
                      <button type="button" disabled={!enabled} onClick={() => setDialog({ kind: 'place', container: c.id })} className={plainButton}>
                        {say({ ja: '所在を直す', en: 'Correct location' })}
                      </button>
                    )}
                    <button type="button" disabled={!enabled} onClick={() => setDialog({ kind: 'remove', container: c.id })} className={plainButton}>
                      {say({ ja: '取り除いた', en: 'Removed' })}
                    </button>
                  </RowActions>
                </td>
              </tr>
            ))}
          </DataTable>
        )}
      </section>

      {opened?.key.kind === 'place' && (
        <PlaceDialog
          container={opened.target}
          stations={props.stations}
          devices={props.devices}
          onSave={(place) => run({ kind: 'place', container: opened.target.id, place })}
          onCancel={close}
          blocked={blocked}
        />
      )}
      {opened?.key.kind === 'remove' && (
        <ConfirmDialog
          title={say({ ja: `${opened.target.id} を取り除いたにしますか？`, en: `Mark ${opened.target.id} as removed?` })}
          body={say({ ja: '人が取り除いた入れ物を、このシステムの記録から外します。外した記録は、元に戻せません。', en: 'A container that someone removed is taken out of this system\'s records. This cannot be undone.' })}
          confirmLabel={say({ ja: '取り除いたにする', en: 'Mark as removed' })}
          tone="danger"
          blocked={blocked}
          onConfirm={() => run({ kind: 'remove', container: opened.target.id })}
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
  const label = atStation ? say({ ja: 'ステーション', en: 'Station' }) : say({ ja: '装置', en: 'Device' });
  const problem = kind === '' ? say({ ja: '所在の種類を選んでください。', en: 'Choose the location type.' }) : target === '' ? say({ ja: `${label}を選んでください。`, en: `Choose the ${label.toLowerCase()}.` }) : null;
  return (
    <FormDialog title={say({ ja: `${container.id} の所在を直す`, en: `Correct the location of ${container.id}` })} onCancel={onCancel}>
      <p className={note}>{say({ ja: '現物を確かめて、今ある場所を選んでください。直した所在は、上位システムへ報告します。', en: 'Check the actual container and choose where it is now. The corrected location is reported to the host system.' })}</p>
      <PlaceFields
        kinds={PLACE_KINDS}
        kind={kind}
        target={target}
        targetName={label}
        targets={atStation ? stations : devices}
        onChange={(k, t) => {
          setKind(k);
          setTarget(t);
        }}
      />
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel={say({ ja: '所在を保存する', en: 'Save location' })}
        onCancel={onCancel}
        onSave={() => kind !== '' && target !== '' && onSave({ kind: atStation ? 'station' : 'device', serialNumber: target })}
      />
    </FormDialog>
  );
}
