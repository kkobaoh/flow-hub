import { say } from '../shared/i18n/language';
import { Notice } from '../shared/components/Notice';
import { offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useEffect, useState } from 'react';
import type { Connection, PanelId } from '../features/routing/model';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { darkButton, note, plainButton, section } from '../shared/components/forms';
import { isDraftChanged, publishBlockedReason, removeConnection, type MapDraft } from '../features/routing/mapEdit';
import { MapGrid } from '../features/routing/edit/MapGrid';
import { pressCell, pressPanel, TOOL_HINT, TOOLS, type EditState, type Tool } from '../features/routing/edit/mapTool';
import { MapSettings, PanelEditor } from '../features/routing/edit/PanelEditor';
import type { Permissions } from '../features/auth/permissions';
import { dateTimeOf } from '../shared/utils/dateTime';
import type { CarrierHeight } from '../features/routing/api/mapDraft';
import { useCommand } from '../shared/utils/useCommand';
import { useEditing } from '../shared/utils/editing';

export interface MapEditPageProps {
  /** 保存してある下書き（なければ、公開中の版の写し）。 */
  readonly saved: MapDraft;
  readonly draftVersion: number;
  /** 下書きを保存した日時（まだ保存していなければ null）。 */
  readonly savedAt: Date | null;
  readonly publishedVersion: number;
  /** 装置とステーションと、その受け渡しパネル。 */
  readonly equipment: readonly { readonly id: string; readonly panel: string }[];
  /** 公開中の版にある受け渡しパネルの、キャリアの高さ。 */
  readonly heights: Readonly<Record<string, CarrierHeight | null>>;
  readonly running: boolean;
  /** 走っている AGV。AGV の様子が届いていなければ null（マップの閲覧がないときなど。確かめられないので公開できない）。 */
  readonly travelingAgvs: readonly string[] | null;
  readonly permissions: Permissions;
  /** サーバーとつながっていない（保存も公開もできない）。 */
  readonly offline: boolean;
  /** 下書きを保存する。断られたら、その理由の文を返す（保存できたら null）。 */
  readonly onSaveDraft: (draft: MapDraft) => Promise<string | null>;
  /** サーバーから下書きを読み直す（今の変更は捨てる）。 */
  readonly onReload: () => void;
  /** 検証する（サーバーが確かめる）。見つかった問題を返す。 */
  readonly onValidate: (draft: MapDraft) => Promise<readonly string[]>;
  /** 公開する（確かめる画面で選んだあと）。断られたら、その理由の文を返す（公開できたら null）。 */
  readonly onPublish: (draft: MapDraft | null) => Promise<string | null>;
  /** キャリアの高さを保存する（null で設定なしにする）。すぐ使われる。 */
  readonly onSaveHeight: (panel: string, heightMm: number | null) => Promise<string | null>;
  /** 保存していない変更があるかを知らせる（ほかの画面へ移るときに確かめるため）。 */
  readonly onDirtyChange: (dirty: boolean) => void;
}

const offlineNote = () => offlineText(say({ ja: '下書きを保存したり公開したりできません', en: 'the draft cannot be saved or published' }));
/** マップの編集（docs/screens.md の「6 マップの編集」）。パネルとつながりを置いて直し、下書きを保存し、検証してから公開する。 */
export function MapEditPage(props: MapEditPageProps) {
  const { saved, permissions } = props;
  const allowed = permissions.has('mapEdit');
  const canPublish = permissions.has('mapPublish');
  const [draft, setDraft] = useState<MapDraft>(saved);
  const [baseline, setBaseline] = useState<MapDraft>(saved);
  const [tool, setTool] = useState<Tool>('select');
  const [selected, setSelected] = useState<PanelId | null>(null);
  const [pending, setPending] = useState<PanelId | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [validation, setValidation] = useState<{ readonly draft: MapDraft; readonly problems: readonly string[] } | null>(null);
  const [confirming, setConfirming] = useState(false);
  const [confirmingReload, setConfirmingReload] = useState(false);
  // 保存と公開は、送って結果を待つあいだは押せなくし、断られたら理由を出す（次に送ったら消す）
  const { sending, notice, send: run } = useCommand();
  const canSend = allowed && !props.offline && !sending;
  const dirty = isDraftChanged(baseline, draft);
  useEditing(dirty);
  /** 送って、受け付けられたら、送った下書きを保存済みにする。 */
  const send = (sent: MapDraft, operation: () => Promise<string | null>) => run(operation, () => setBaseline(sent));
  const { onDirtyChange } = props;

  useEffect(() => {
    onDirtyChange(dirty);
  }, [dirty, onDirtyChange]);

  useEffect(() => {
    if (!dirty) {
      return undefined;
    }
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  const publishBlocked = publishBlockedReason({
    validated: validation?.draft ?? null,
    problems: validation?.problems ?? [],
    current: draft,
    running: props.running,
    travelingAgvs: props.travelingAgvs,
    allowed: canPublish,
    validateAtPublish: !allowed || !permissions.has('mapValidate'),
  });
  const publishReason = !allowed && canPublish && props.savedAt === null
    ? say({ ja: '保存済みの共有下書きがありません。編集担当者が保存すると公開できます。', en: 'There is no saved shared draft. The map can be published after someone with editing permission saves one.' })
    : props.offline && canPublish ? offlineNote() : publishBlocked;

  const pickTool = (t: Tool) => {
    setTool(t);
    setPending(null);
    setMessage(null);
  };
  const apply = (next: EditState) => {
    setDraft(next.draft);
    setSelected(next.selected);
    setPending(next.pending);
  };
  const pressCellAt = (column: number, row: number) => {
    if (allowed) {
      apply(pressCell({ draft, selected, pending }, tool, column, row));
    }
  };
  const pressPanelAt = (id: PanelId) => {
    // 編集のパーミッションがなければ、選んで見るだけ
    const { state, refused } = pressPanel({ draft, selected, pending }, allowed ? tool : 'select', id);
    apply(state);
    setMessage(refused);
  };
  const eraseConnection = (connection: Connection) => {
    if (allowed && tool === 'erase') {
      setDraft(removeConnection(draft, connection));
    }
  };

  const panel = draft.layout.panels.find((p) => p.id === selected) ?? null;

  return (
    <>
      <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
        <p className="m-0 text-sm text-ink-muted">
          {say({ ja: `下書き：版${props.draftVersion}（${props.savedAt === null ? say({ ja: 'まだ保存していません', en: 'not saved yet' }) : say({ ja: `${dateTimeOf(props.savedAt)} に保存`, en: `saved ${dateTimeOf(props.savedAt)}` })}${dirty ? say({ ja: '。保存していない変更があります', en: '; there are unsaved changes' }) : ''}）　公開中：版${props.publishedVersion}`, en: `Draft: version ${props.draftVersion} (${props.savedAt === null ? say({ ja: 'まだ保存していません', en: 'not saved yet' }) : say({ ja: `${dateTimeOf(props.savedAt)} に保存`, en: `saved ${dateTimeOf(props.savedAt)}` })}${dirty ? say({ ja: '。保存していない変更があります', en: '; there are unsaved changes' }) : ''})  Published: version ${props.publishedVersion}` })}
        </p>
        <div className="ml-auto flex flex-wrap gap-2">
          <button type="button" disabled={sending} onClick={() => (dirty ? setConfirmingReload(true) : props.onReload())} className={plainButton}>
            {say({ ja: 'サーバーから読み直す', en: 'Reload from server' })}
          </button>
          <button
            type="button"
            disabled={!canSend || !dirty}
            onClick={() => {
              const sent = draft;
              void send(sent, () => props.onSaveDraft(sent));
            }}
            className={plainButton}
          >
            {say({ ja: '下書きを保存する', en: 'Save draft' })}
          </button>
          <button
            type="button"
            disabled={!permissions.has('mapValidate')}
            onClick={() => {
              const checked = draft;
              void props.onValidate(checked).then((problems) => setValidation({ draft: checked, problems }));
            }}
            className={plainButton}
          >
            {say({ ja: '確かめる（検証）', en: 'Validate' })}
          </button>
          <button type="button" disabled={publishReason !== null || sending} onClick={() => setConfirming(true)} className={darkButton}>
            {say({ ja: `版${props.draftVersion}を公開する`, en: `Publish version ${props.draftVersion}` })}
          </button>
        </div>
      </div>
      <Notice text={notice} />
      {allowed && props.offline && publishReason !== offlineNote() && <p className="m-0 text-sm font-bold">{offlineNote()}</p>}
      {publishReason !== null && <p className={note}>{publishReason}</p>}

      <div className="grid grid-cols-1 items-start gap-4 lg:grid-cols-[180px_minmax(0,1fr)_320px]">
        <nav aria-label={say({ ja: '置くもの', en: 'Items to place' })} className={`${section} gap-2`}>
          <h2 className="m-0 text-sm font-bold text-ink-muted">{say({ ja: '置くもの', en: 'Items to place' })}</h2>
          {TOOLS.map(([key, label]) => (
            <button
              key={key}
              type="button"
              data-tool={key}
              aria-pressed={tool === key}
              disabled={!allowed && key !== 'select'}
              onClick={() => pickTool(key)}
              className={`min-h-11 rounded-lg px-3 text-left text-sm font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed disabled:text-disabled-text ${tool === key ? 'bg-graphite text-white' : 'border border-control-border bg-white text-graphite'}`}
            >
              {label}
            </button>
          ))}
        </nav>

        <section aria-label={say({ ja: 'マップ', en: 'Map' })} className={`${section} gap-2`}>
          <p className={note}>
            {pending !== null ? say({ ja: `${pending} とつなぐパネルを押してください。`, en: `Press the panel to connect with ${pending}.` }) : TOOL_HINT[tool]}
          </p>
          <Notice text={message} role="status" />
          <MapGrid draft={draft} equipment={props.equipment} marked={[selected, pending]} erasing={tool === 'erase'} onCell={pressCellAt} onPanel={pressPanelAt} onConnection={eraseConnection} />
        </section>

        <aside aria-labelledby="prop-title" className={`${section} gap-4`}>
          {panel === null ? (
            <MapSettings draft={draft} allowed={allowed} onChange={setDraft} />
          ) : (
            <PanelEditor
              key={panel.id}
              draft={draft}
              panel={panel}
              allowed={allowed}
              equipment={props.equipment}
              canSetHeight={permissions.has('carrierHeight')}
              height={props.heights[panel.id]}
              onChange={setDraft}
              onRenamed={setSelected}
              onSaveHeight={props.onSaveHeight}
            />
          )}
          {validation !== null && validation.draft === draft && (
            <div role={validation.problems.length > 0 ? 'alert' : 'status'} className={`rounded-lg border p-3 ${validation.problems.length > 0 ? 'border-attention bg-white' : 'border-running bg-white'}`}>
              {validation.problems.length === 0 ? (
                <p className="m-0 text-sm font-bold text-running">{say({ ja: '検証で見つかった問題はありません。', en: 'Validation found no problems.' })}</p>
              ) : (
                <>
                  <p className="m-0 text-sm font-bold text-attention">{say({ ja: `検証で見つかった問題 ${validation.problems.length}件`, en: `Validation found ${validation.problems.length} problems` })}</p>
                  <ul className="m-0 mt-1 flex flex-col gap-1 pl-5 text-[13px]">
                    {validation.problems.map((p) => (
                      <li key={p}>{p}</li>
                    ))}
                  </ul>
                </>
              )}
            </div>
          )}
        </aside>
      </div>

      {confirming && (
        <ConfirmDialog
          title={say({ ja: `版${props.draftVersion}を公開しますか？`, en: `Publish version ${props.draftVersion}?` })}
          body={say({ ja: '公開すると、すぐにこの版で AGV を動かします。公開した版は、元に戻せません（前の版に戻すときは、前の版を写して直し、もう一度公開します）。', en: 'The AGVs run on this version as soon as it is published. This cannot be undone (to go back, copy the earlier version, correct it and publish it again).' })}
          confirmLabel={say({ ja: `版${props.draftVersion}を公開する`, en: `Publish version ${props.draftVersion}` })}
          tone="primary"
          // 開いたあとに、つながりが切れた・運転を始めた・AGV が走り出したなどで公開できなくなったら、押せなくして理由を出す
          blocked={sendBlockedReason(publishReason, null, sending)}
          onConfirm={() => {
            const sent = draft;
            setConfirming(false);
            void send(sent, () => props.onPublish(allowed ? sent : null));
          }}
          onCancel={() => setConfirming(false)}
        />
      )}
      {confirmingReload && (
        <ConfirmDialog
          title={say({ ja: '保存していない変更を捨てて読み直しますか？', en: 'Discard unsaved changes and reload?' })}
          body={say({ ja: 'サーバーに保存してある下書き（なければ公開中の版）を読み直します。保存していない変更は、元に戻せません。', en: 'The draft saved on the server (or the published version if there is none) is loaded again. Unsaved changes cannot be recovered.' })}
          confirmLabel={say({ ja: '変更を捨てて読み直す', en: 'Discard and reload' })}
          tone="danger"
          onConfirm={() => {
            setConfirmingReload(false);
            props.onReload();
          }}
          onCancel={() => setConfirmingReload(false)}
        />
      )}
    </>
  );
}
