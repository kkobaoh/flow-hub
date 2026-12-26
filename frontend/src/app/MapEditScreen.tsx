import { say } from '../shared/i18n/language';
import { useCallback, useContext, useEffect, useMemo, useState } from 'react';
import type { Permissions } from '../features/auth/permissions';
import { carrierHeightNotice, mapDraftNotice, mapPublishNotice, type MapDraftLoad } from '../features/routing/api/mapDraft';
import { holdsCarrierHeight } from '../features/routing/model';
import { runIndicator } from '../features/system/systemStatus';
import { FirstMapPage } from '../pages/FirstMapPage';
import { snapshotOf } from '../shared/realtime/versioned';
import { ClockContext } from '../shared/utils/clock';
import type { ScreenData } from './hooks/useScreenData';
import { MapEditPage } from './lazyPages';
import { Loading } from './Loading';
import type { ServerLink } from './realtime/link';
import type { ServerView } from './realtime/useServer';

/** 読んだ下書き。key は、読み直すたびに進める（編集の画面を、読んだものから始め直すため）。 */
type DraftView = { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'loaded'; readonly load: MapDraftLoad; readonly key: number };

/**
 * マップの編集の画面。開くたびにサーバーから下書きを読む。読めるまでは、つながっていれば読み直す。
 * 読んだあとは、「サーバーから読み直す」を押したときだけ読み直す（つながり直しても、画面の変更は捨てない）。
 */
export function MapEditScreen({
  link,
  server,
  data,
  permissions,
  offline,
  onDirtyChange,
}: {
  readonly link: ServerLink;
  readonly server: ServerView;
  readonly data: ScreenData;
  readonly permissions: Permissions;
  readonly offline: boolean;
  /** 保存していない変更があるかを知らせる。 */
  readonly onDirtyChange: (dirty: boolean) => void;
}) {
  const clock = useContext(ClockContext);
  const [draftView, setDraftView] = useState<DraftView>({ kind: 'loading' });
  const reload = useCallback(async () => {
    const result = await link.loadMapDraft();
    setDraftView((view) => (result === 'failed' ? { kind: 'failed' } : { kind: 'loaded', load: result, key: (view.kind === 'loaded' ? view.key : 0) + 1 }));
  }, [link]);
  useEffect(() => {
    if (!offline && draftView.kind === 'loading') {
      void reload();
    }
  }, [offline, draftView.kind, reload]);
  // 装置とステーション（消耗品の構成から。届くまでは、ないものとする）
  const configuration = snapshotOf(server.configuration);
  const equipment = useMemo(() => (configuration === null ? [] : [...configuration.devices, ...configuration.stations]), [configuration]);

  if (draftView.kind === 'failed') {
    return (
      <div className="flex flex-col items-start gap-3 rounded-[10px] border border-line bg-paper p-5 text-[15px]">
        <p className="m-0">{say({ ja: 'マップの下書きを読めませんでした。サーバーから応答がありません。', en: 'The map draft could not be read. The server did not respond.' })}</p>
        <button type="button" onClick={() => void reload()} className="min-h-11 rounded-md border-2 border-graphite px-4 font-bold">
          {say({ ja: '読み直す', en: 'Reload' })}
        </button>
      </div>
    );
  }
  if (draftView.kind === 'loading') {
    return <Loading what={say({ ja: 'マップの下書き', en: 'the map draft' })} />;
  }
  if (draftView.load.draft === null) {
    return (
      <FirstMapPage
        permissions={permissions}
        onStart={(draft) => setDraftView((view) => (view.kind === 'loaded' ? { ...view, load: { ...view.load, draft } } : view))}
      />
    );
  }
  return (
    <MapEditPage
      key={draftView.key}
      saved={draftView.load.draft}
      draftVersion={draftView.load.publishedVersion + 1}
      savedAt={draftView.load.savedAt}
      publishedVersion={draftView.load.publishedVersion}
      equipment={equipment}
      heights={Object.fromEntries(data.layout.panels.filter((p) => holdsCarrierHeight(p.type)).map((p) => [p.id, draftView.load.heights[p.id] ?? null]))}
      running={runIndicator(server.status) !== 'stopped'} // わからないときは、運転中として扱う（公開の決まりが厳しい側）
      // AGV の様子が届いていなければ（マップの閲覧がないなど）、走っている AGV がないとはみなさない
      travelingAgvs={server.agvs.kind === 'waiting' ? null : data.agvs.filter((a) => a.operation === 'traveling').map((a) => a.id)}
      permissions={permissions}
      offline={offline}
      onSaveDraft={async (d) => {
        const load = draftView.load;
        const outcome = await link.saveMapDraft(load.revision, d);
        if (outcome.result === 'saved') {
          // 画面はそのまま（選んでいるパネルなどを残す）。番号と保存した日時だけ進める
          setDraftView((view) => (view.kind === 'loaded' ? { ...view, load: { ...view.load, revision: outcome.revision, savedAt: clock(), draft: d } } : view));
        }
        return mapDraftNotice(outcome);
      }}
      onReload={() => void reload()}
      onValidate={(d) => link.validateMapDraft(d)}
      onPublish={async (d) => {
        const outcome = await link.publishMapDraft(draftView.load.revision, d);
        if (outcome.result === 'published') {
          // 下書きは消えたので、公開した版の写しから始め直す
          await reload();
        }
        return mapPublishNotice(outcome);
      }}
      onSaveHeight={async (panel, mm) => {
        const outcome = await link.saveCarrierHeight(panel, mm);
        if (outcome.result === 'saved') {
          setDraftView((view) => {
            if (view.kind !== 'loaded') {
              return view;
            }
            const { [panel]: _old, ...rest } = view.load.heights;
            return { ...view, load: { ...view.load, heights: outcome.height === null ? rest : { ...rest, [panel]: outcome.height } } };
          });
        }
        return carrierHeightNotice(panel, outcome);
      }}
      onDirtyChange={onDirtyChange}
    />
  );
}
