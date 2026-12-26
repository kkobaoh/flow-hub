import { say, sayEach } from '../../../shared/i18n/language';
import { useState } from 'react';
import { ConfirmDialog } from '../../../shared/components/ConfirmDialog';
import { DataTable } from '../../../shared/components/DataTable';
import { FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField } from '../../../shared/components/forms';
import { BlockedNote, Notice } from '../../../shared/components/Notice';
import { needsPermission, offlineText, sendBlockedReason } from '../../../shared/utils/sendBlocked';
import type { AreaCommand } from '../../../shared/utils/useCommand';
import { useOpenTarget } from '../../../shared/utils/useOpenTarget';
import { MissingPermissions } from '../../auth/MissingPermissions';
import type { Permissions } from '../../auth/permissions';
import { toAgvType, typeDeleteBlockedReason, typeDraftOf, typeProblem, type AgvEntry, type AgvType, type ChargeDefaults, type TypeDraft } from '../agvRegistration';

export interface AgvTypeSectionProps {
  readonly types: readonly AgvType[];
  /** AGV の登録（使っている種類は消せない）。 */
  readonly entries: readonly AgvEntry[];
  /** 充電の値の、いまの既定値（種類を加えるときに、空の値を埋める）。 */
  readonly defaults: ChargeDefaults;
  readonly permissions: Permissions;
  readonly offline: boolean;
  /** AGV の種類の今の版。 */
  readonly revision: string;
  readonly command: AreaCommand;
  /** 種類を保存する。original は変える種類の ID（加えるときは null）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onSaveType: (original: string | null, type: AgvType, revision: string) => Promise<string | null>;
  /** 種類を消す。受け付けたら null、断られたら理由の文を返す。 */
  readonly onDeleteType: (id: string, revision: string) => Promise<string | null>;
}

/** この一覧の操作（パーミッションと名前）。 */
const OPERATIONS = sayEach([['agvTypeAdd', { ja: '追加', en: 'add' }], ['agvTypeEdit', { ja: '変更', en: 'change' }], ['agvTypeDelete', { ja: '削除', en: 'delete' }]]);

/** 種類がなくなって送らなかったときに、知らせの最後に添える文。 */
const NOT_SENT = sayEach({ changeType: { ja: '変えませんでした。', en: 'It was not changed.' }, deleteType: { ja: '消しませんでした。', en: 'It was not deleted.' } });

/** 開いている画面。revision は、開いたときの版（送るときに添える）。name は、なくなったときの知らせに使う。 */
type Dialog = { readonly kind: keyof typeof NOT_SENT; readonly id: string; readonly name: string; readonly revision: string };

/** AGV の種類の一覧と、加える・変える・消す。 */
export function AgvTypeSection({ types, entries, defaults, permissions, offline, revision, command, onSaveType, onDeleteType }: AgvTypeSectionProps) {
  const offlineNote = offline ? offlineText(say({ ja: '種類を加えたり変えたりできません', en: 'types cannot be added or changed' })) : null;
  // 加える画面（開いたときの版。閉じていれば null）
  const [adding, setAdding] = useState<string | null>(null);
  const [opened, setOpened] = useOpenTarget(
    (d: Dialog) => types.find((t) => t.id === d.id),
    (d) => command.setNotice(say({ ja: `${d.name} は、もう種類にありません（ほかの画面で消されたかもしれません）。${NOT_SENT[d.kind]}`, en: `${d.name} is no longer a type (it may have been deleted on another screen). ${NOT_SENT[d.kind]}` })),
  );
  const open = (kind: Dialog['kind'], type: AgvType) => setOpened({ kind, id: type.id, name: type.name, revision });
  const close = () => {
    setAdding(null);
    setOpened(null);
  };
  const deleting = opened?.key.kind === 'deleteType' ? opened : null;
  const form: { readonly type: AgvType | null; readonly revision: string } | null =
    adding !== null ? { type: null, revision: adding } : opened?.key.kind === 'changeType' ? { type: opened.target, revision: opened.key.revision } : null;
  const deleteBlocked =
    deleting === null
      ? null
      : sendBlockedReason((permissions.has('agvTypeDelete') ? null : needsPermission(say({ ja: '種類を消す', en: 'Deleting types' }))) ?? typeDeleteBlockedReason(deleting.target, entries), offlineNote, command.sending);
  // 入力の画面を開いたあとに送れなくなったら、保存を押せなくして、わけを出す（入れた値は残す）
  const saveBlocked = sendBlockedReason(permissions.has(form?.type === null ? 'agvTypeAdd' : 'agvTypeEdit') ? null : needsPermission(say({ ja: '保存', en: 'Saving' })), offlineNote, command.sending);

  return (
    <>
      <section aria-labelledby="type-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="type-title" className="m-0 text-lg font-bold">
            {say({ ja: 'AGV の種類', en: 'AGV types' })}
          </h2>
          <button type="button" disabled={!permissions.has('agvTypeAdd') || offlineNote !== null || command.sending} onClick={() => setAdding(revision)} className={plainButton}>
            {say({ ja: '種類を加える', en: 'Add type' })}
          </button>
        </div>
        <p className="m-0 text-sm text-ink-muted">{say({ ja: '変えた値は、次の割り当てと充電の判断から効きます。', en: 'Changes take effect from the next assignment and charging decisions.' })}</p>
        <BlockedNote text={offlineNote} />
        <MissingPermissions what={say({ ja: 'この一覧の操作', en: 'Using this list' })} operations={OPERATIONS} permissions={permissions} />
        <Notice text={command.notice} />
        <DataTable columns={[say({ ja: '種類', en: 'Type' }), 'ID', say({ ja: '前進の速さ', en: 'Forward speed' }), say({ ja: '後退の速さ', en: 'Backward speed' }), say({ ja: '回転の速さ', en: 'Rotation speed' }), say({ ja: '充電に向かう残量', en: 'Start charging at' }), say({ ja: '割り当てに戻す残量', en: 'Resume assignment at' }), say({ ja: '特殊消耗品受け渡しパネル', en: 'Special consumable transfer panels' })]} buttons={say({ ja: '操作', en: 'Actions' })} minWidth="min-w-[960px]">
          {types.map((t) => {
            const reason = typeDeleteBlockedReason(t, entries) ?? offlineNote;
            return (
              <tr key={t.id} className="border-b border-disabled-border">
                <td className={`${td} font-bold`}>{t.name}</td>
                <td className={`${td} font-number`}>{t.id}</td>
                <td className={`${td} font-number text-base font-semibold`}>{t.forward} mm/s</td>
                <td className={`${td} font-number text-base font-semibold`}>{t.backward} mm/s</td>
                <td className={`${td} font-number text-base font-semibold`}>{t.rotation} °/s</td>
                <td className={`${td} font-number text-base font-semibold`}>{t.chargeAt}%</td>
                <td className={`${td} font-number text-base font-semibold`}>{t.resumeAt}%</td>
                <td className={td}>{t.special ? say({ ja: '走れる', en: 'Can run' }) : say({ ja: '走れない', en: 'Cannot run' })}</td>
                <td className="px-3 py-1.5">
                  <RowActions reason={offlineNote === null ? reason : null}>
                    <button type="button" disabled={!permissions.has('agvTypeEdit') || offlineNote !== null || command.sending} onClick={() => open('changeType', t)} className={plainButton}>
                      {say({ ja: '変える', en: 'Change' })}
                    </button>
                    <button type="button" disabled={!permissions.has('agvTypeDelete') || reason !== null || command.sending} onClick={() => open('deleteType', t)} className={plainButton}>
                      {say({ ja: '消す', en: 'Delete' })}
                    </button>
                  </RowActions>
                </td>
              </tr>
            );
          })}
        </DataTable>
      </section>

      {form !== null && (
        <TypeDialog
          type={form.type}
          existingIds={types.map((t) => t.id)}
          // 変えるときは、自分の名前は数えない
          existingNames={types.filter((t) => t.id !== form.type?.id).map((t) => t.name)}
          defaults={defaults}
          onSave={(type) => {
            close();
            command.send(() => onSaveType(form.type?.id ?? null, type, form.revision));
          }}
          onCancel={close}
          blocked={saveBlocked}
        />
      )}
      {deleting !== null && (
        <ConfirmDialog
          title={say({ ja: `${deleting.target.name} を消しますか？`, en: `Delete ${deleting.target.name}?` })}
          body={say({ ja: 'この AGV の種類を消します。消した種類は、元に戻せません。', en: 'This AGV type is deleted. This cannot be undone.' })}
          confirmLabel={say({ ja: '種類を消す', en: 'Delete type' })}
          tone="danger"
          blocked={deleteBlocked}
          onConfirm={() => {
            close();
            command.send(() => onDeleteType(deleting.key.id, deleting.key.revision));
          }}
          onCancel={close}
        />
      )}
    </>
  );
}

const TYPE_FIELDS: readonly (readonly [keyof Omit<TypeDraft, 'id' | 'name' | 'special'>, string, string])[] = sayEach([
  ['forward', { ja: '前進の速さ', en: 'Forward speed' }, 'mm/s'],
  ['backward', { ja: '後退の速さ', en: 'Backward speed' }, 'mm/s'],
  ['rotation', { ja: '回転の速さ', en: 'Rotation speed' }, '°/s'],
  ['chargeAt', { ja: '充電に向かう残量', en: 'Start charging at' }, '%'],
  ['resumeAt', { ja: '割り当てに戻す残量', en: 'Resume assignment at' }, '%'],
]);

function TypeDialog({
  type,
  existingIds,
  existingNames,
  defaults,
  onSave,
  onCancel,
  blocked,
}: {
  readonly type: AgvType | null;
  readonly existingIds: readonly string[];
  /** ほかの種類の名前。 */
  readonly existingNames: readonly string[];
  readonly defaults: ChargeDefaults;
  readonly onSave: (type: AgvType) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState<TypeDraft>(() =>
    type === null ? { id: '', name: '', forward: '', backward: '', rotation: '', chargeAt: '', resumeAt: '', special: false } : typeDraftOf(type),
  );
  const problem = typeProblem(draft, type === null ? { mode: 'add', existingIds, existingNames, defaults } : { mode: 'edit', existingNames, defaults });
  const placeholder = (key: string) => (type === null && key === 'chargeAt' ? say({ ja: `既定値 ${defaults.chargeAt}`, en: `Default ${defaults.chargeAt}` }) : type === null && key === 'resumeAt' ? say({ ja: `既定値 ${defaults.resumeAt}`, en: `Default ${defaults.resumeAt}` }) : undefined);

  return (
    <FormDialog title={type === null ? say({ ja: 'AGV の種類を加える', en: 'Add AGV type' }) : say({ ja: `${type.name} を変える`, en: `Change ${type.name}` })} onCancel={onCancel}>
      {type === null && <p className={note}>{say({ ja: '充電の値を空にすると、いまの既定値で埋めて保存します。あとで既定値を変えても、この種類の値は変わりません。', en: 'If you leave a charging value empty, the current default is saved. Changing the default later does not change this type.' })}</p>}
      {type === null ? (
        <TextField label={say({ ja: '種類の ID', en: 'Type ID' })} value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />
      ) : (
        <p className={note}>
          {say({ ja: '種類の ID：', en: 'Type ID:' })}<span className="font-number font-bold">{type.id}</span>{say({ ja: '（ID は変えられません）', en: '(the ID cannot be changed)' })}
        </p>
      )}
      {type === null && <p className={note}>{say({ ja: 'ID は、AGV が使う種類を指すものです。英数字と「-」「_」で入れてください。あとから変えられません。', en: 'The ID identifies the type an AGV uses. Use only letters, digits, "-" and "_". It cannot be changed later.' })}</p>}
      <TextField label={say({ ja: '種類の名前', en: 'Type name' })} value={draft.name} onChange={(name) => setDraft((d) => ({ ...d, name }))} />
      <div className="grid grid-cols-2 gap-3 max-sm:grid-cols-1">
        {TYPE_FIELDS.map(([key, label, unit]) => (
          <TextField key={key} label={label} unit={unit} numeric placeholder={placeholder(key)} value={draft[key]} onChange={(v) => setDraft((d) => ({ ...d, [key]: v }))} />
        ))}
      </div>
      <label className="flex min-h-11 items-center gap-2 text-[15px]">
        <input type="checkbox" checked={draft.special} onChange={(e) => setDraft((d) => ({ ...d, special: e.target.checked }))} className="size-5 accent-graphite" />
        {say({ ja: '特殊消耗品受け渡しパネルを走れる', en: 'Can run on special consumable transfer panels' })}
      </label>
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: '種類を保存する', en: 'Save type' })} onCancel={onCancel} onSave={() => onSave(toAgvType(draft, defaults))} />
    </FormDialog>
  );
}
