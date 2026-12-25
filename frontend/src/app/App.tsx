import { say, setLanguage, useLanguage, type Language, type LocalizedText } from '../shared/i18n/language';
import { Suspense, useEffect, useLayoutEffect, useMemo, useState } from 'react';
import { useCurrentAccount, type Account } from '../features/auth/useCurrentAccount';
import type { Permissions } from '../features/auth/permissions';
import { toManualOutcome } from '../features/fleet/api/agvCommands';
import { panelOptions } from '../features/fleet/panelOptions';
import type { MapSnapshot } from '../features/routing/api/mapSnapshot';
import { runIndicator } from '../features/system/systemStatus';
import { MapPage } from '../pages/MapPage';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { emptyBox } from '../shared/components/forms';
import { snapshotOf } from '../shared/realtime/versioned';
import { EditingContext, useEditingRegistry } from '../shared/utils/editing';
import { matchesQuery } from '../shared/utils/listing';
import { useAgvCommands } from './hooks/useAgvCommands';
import { useChooseLanguage } from './hooks/useChooseLanguage';
import { useLogout } from './hooks/useLogout';
import { useMessages } from './hooks/useMessages';
import { useRunSwitch } from './hooks/useRunSwitch';
import { useScreenData } from './hooks/useScreenData';
import { ConnectionBanner } from './layouts/ConnectionBanner';
import { MainLayout } from './layouts/MainLayout';
import { Loading } from './Loading';
import type { ConnectionState, ServerLink } from './realtime/link';
import { useServer } from './realtime/useServer';
import { useRoute, type Route } from './router';
import { ScreenContent } from './ScreenContent';
import { pagePermission, screens, type ScreenKey } from './screens';

const noPermissions: Permissions = new Set();

/** まだ言語を選んでいない人に出す言語。 */
const DEFAULT_LANGUAGE: Language = 'ja';

const PERMISSIONS_HELD: LocalizedText = {
  ja: 'あなたの権限が変わりました。編集中のものがあるので、画面をまだ切り替えていません。編集を終えるか、やめると、切り替わります。',
  en: 'Your permissions changed. You are editing something, so the screen has not been updated yet. It will update when you finish or cancel editing.',
};

const LANGUAGE_HELD: LocalizedText = {
  ja: '画面の言語を変えました。編集中のものがあるので、画面をまだ切り替えていません。編集を終えるか、やめると、切り替わります。',
  en: 'The language was changed. You are editing something, so the screen has not been updated yet. It will update when you finish or cancel editing.',
};

/** メニューに出す、公開中のマップの版。 */
function mapVersionLabel(map: MapSnapshot | null): string {
  if (map === null) {
    return say({ ja: 'マップ（読み込んでいます）', en: 'Map (loading)' });
  }
  return map.mapVersion > 0 ? say({ ja: `マップ 版${map.mapVersion}（公開済み）`, en: `Map version ${map.mapVersion} (published)` }) : say({ ja: 'マップ（まだ公開していません）', en: 'Map (not published yet)' });
}

export interface AppProps {
  /** サーバーとのつながり（本物は main.tsx で作る。テストと Storybook は偽物）。 */
  readonly link: ServerLink;
  /** Storybook とテストで表示する本人情報。通常はサーバーから取得する。 */
  readonly fixtureAccount?: Account;
}

/**
 * 画面の入り口。本人情報を読み、パーミッションが変わったら画面を作り直す。
 */
export function App({ link, fixtureAccount }: AppProps) {
  const [route, navigate] = useRoute();
  const [connection, setConnection] = useState<ConnectionState>('connecting');
  const access = useCurrentAccount(route.screen, route.target, connection, fixtureAccount);
  const [editingRegistry, editing] = useEditingRegistry();
  // 画面に使っている本人情報。パーミッションが変わると画面を作り直すので、編集中のものがあれば、確かめるまで前のまま使う（docs/screens.md「権限」）
  const latest = access.lastAccount;
  const [used, setUsed] = useState(latest);
  const holding = editing && used !== null && latest !== null && used.userId === latest.userId && accessKeyOf(used) !== accessKeyOf(latest);
  if (!holding && used !== latest) {
    setUsed(latest);
  }
  const wanted = (holding ? used : latest)?.language ?? DEFAULT_LANGUAGE;
  const language = useLanguage();
  useLayoutEffect(() => setLanguage(wanted), [wanted]);
  // 言語を切り替える間は、何も描かない（描く前に切り替わる）。画面をはじめから作り直すので、届いた様子から作った文も、新しい言語になる
  if (language !== wanted) return null;
  if (!latest && !access.failed) return <Loading what={say({ ja: '本人情報', en: 'your account' })} />;
  return (
    <EditingContext.Provider value={editingRegistry}>
      {holding && (
        <div role="alert" className="fixed inset-x-0 top-0 z-60 flex flex-wrap items-center justify-center gap-3 bg-attention px-4 py-3 text-sm font-bold text-white">
          <span>{say(used.language !== latest.language ? LANGUAGE_HELD : PERMISSIONS_HELD)}</span>
          <button type="button" onClick={() => setUsed(latest)} className="min-h-11 rounded-lg bg-white px-4 font-bold text-graphite focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus">
            {say({ ja: '編集を捨てて切り替える', en: 'Discard edits and update' })}
          </button>
        </div>
      )}
      <BusinessScreen
        key={accessKeyOf(holding ? used : latest)}
        link={link}
        route={route}
        navigate={navigate}
        access={holding ? { ...access, lastAccount: used, account: used } : access}
        onConnection={setConnection}
      />
    </EditingContext.Provider>
  );
}

/** 本人情報が変わったかを比べる文字（変わったら、前の人・前の権限・前の言語で受け取ったものを残さないように、画面を作り直す）。 */
function accessKeyOf(account: Account | null): string {
  return JSON.stringify([account?.userId, account?.language, ...[...(account?.permissions ?? [])].sort()]);
}

/** 1人ぶんの画面。サーバーとつないで、届いた様子を開いている画面へ渡す（状態ごとの扱いは hooks/ に分けてある）。 */
function BusinessScreen({ link, route, navigate, access, onConnection }: {
  link: ServerLink; route: Route; navigate: ReturnType<typeof useRoute>[1]; access: ReturnType<typeof useCurrentAccount>;
  onConnection: (state: ConnectionState) => void;
}) {
  const server = useServer(access.lastAccount ? link : null);
  useEffect(() => onConnection(server.connection), [server.connection, onConnection]);
  const offline = server.connection !== 'connected';
  const { account, failed, refresh, lastAccount } = access;
  const visible = lastAccount?.permissions ?? noPermissions;
  const canRead = visible.has(pagePermission[route.screen]);
  const permissions = account?.permissions ?? noPermissions;
  const data = useScreenData(server);
  const destinations = useMemo(() => panelOptions(data.layout), [data.layout]);
  const { messages, markAllSeen, tell } = useMessages(link, !offline, snapshotOf(server.messages)?.messages ?? []);
  const runSwitch = useRunSwitch(link, tell);
  const agvCommands = useAgvCommands(link);
  const logout = useLogout();
  const languageChoice = useChooseLanguage(refresh);
  const [mapDirty, setMapDirty] = useState(false);
  const [leaving, setLeaving] = useState<{ readonly screen: ScreenKey; readonly target: string | undefined } | null>(null);
  const go = (screen: ScreenKey, target?: string) => {
    if (route.screen === 'mapEdit' && mapDirty && screen !== 'mapEdit') {
      setLeaving({ screen, target });
      return;
    }
    navigate(screen, target);
  };

  const run = runIndicator(server.status);
  const frame = {
    run,
    user: { name: lastAccount?.userId ?? '－', role: lastAccount?.roleName ?? '－', visible },
    permissions,
    mapVersion: mapVersionLabel(data.map),
    messages,
    onMarkAllSeen: markAllSeen,
    onNavigate: go,
    onChangePassword: () => window.location.assign('/login?change-password'),
    onLogout: logout.logout,
    onChooseLanguage: (language: Language) => void languageChoice.choose(language),
    unreadable: server.unreadable,
    hostLink: data.hostLink,
  };

  return (
    <>
      <ConnectionBanner connection={server.connection} />
      {languageChoice.error && <p role="alert">{languageChoice.error}</p>}
      {logout.error && <p role="alert">{logout.error}</p>}
      {failed && <div role="alert">{say({ ja: '操作権限を取得できませんでした。 ', en: 'Your permissions could not be read. ' })} <button type="button" className="underline" onClick={refresh}>{say({ ja: '再取得', en: 'Retry' })}</button></div>}
      {!canRead ? (
        <MainLayout {...frame} current={route.screen} title={!lastAccount ? say({ ja: '本人情報の確認', en: 'Checking your account' }) : window.location.hash ? say({ ja: 'この画面を閲覧する権限がありません', en: 'You do not have permission to view this screen' }) : say({ ja: '画面を選択', en: 'Choose a screen' })}>
          {screens.filter(s => visible.has(pagePermission[s.key])).map(s =>
            <button key={s.key} type="button" className="rounded border p-3 text-left" onClick={() => navigate(s.key)}>{say(s.title)}</button>)}
        </MainLayout>
      ) : route.screen === 'map' && data.layout.panels.length === 0 ? (
        <MainLayout {...frame} current="map" title={say({ ja: '全体の様子（マップ）', en: 'Overview (map)' })}>
          <p className={emptyBox}>
            {data.map === null ? say({ ja: 'マップを読み込んでいます。', en: 'Loading the map.' }) : say({ ja: 'マップがまだ公開されていません。マップの編集の画面で公開してください。', en: 'No map has been published yet. Publish one on the map editing screen.' })}
          </p>
        </MainLayout>
      ) : route.screen === 'map' ? (
        <MapPage
          {...frame}
          layout={data.layout}
          agvs={data.agvs}
          equipment={data.equipment}
          reservedPanels={data.overlays.reservedPanels}
          routes={data.overlays.routes}
          destinations={destinations}
          searchConsumables={(query) => data.hits.filter((c) => matchesQuery(c.id, query))}
          onOpenEquipment={(screen, id) => navigate(screen, id)}
          onOpenConsumable={(id) => navigate('consumables', id)}
          runSwitchBlocked={offline ? 'offline' : runSwitch.sending ? 'sending' : null}
          onStart={() => void runSwitch.send('start')}
          onStop={() => void runSwitch.send('stop')}
          offline={offline}
          agvSending={agvCommands.isSending}
          agvNotice={agvCommands.noticeOf}
          onEmergencyStop={(id) => agvCommands.operateWithNotice(id, { kind: 'emergencyStop' })}
          onChangeControl={(id, status, position) => agvCommands.operateWithNotice(id, { kind: 'control', status, position })}
          onAlarmClear={(id) => agvCommands.operateWithNotice(id, { kind: 'alarmClear' })}
          onPositionReset={(id, position) => agvCommands.operateWithNotice(id, { kind: 'positionReset', position })}
          onManualMove={(id, destination, arrival) => agvCommands.operate(id, { kind: 'manualMove', destination, arrival }).then(toManualOutcome)}
          onManualStep={(id, step) => agvCommands.operate(id, { kind: 'manualStep', step }).then(toManualOutcome)}
          onManualCarrier={(id, action) => agvCommands.operate(id, { kind: 'manualCarrier', action }).then(toManualOutcome)}
        />
      ) : (
        <MainLayout {...frame} current={route.screen} title={say(screens.find((s) => s.key === route.screen)!.title)}>
          <Suspense fallback={<Loading what={say({ ja: '画面', en: 'the screen' })} />}>
            <ScreenContent
              screen={route.screen}
              target={route.target}
              link={link}
              server={server}
              data={data}
              permissions={permissions}
              offline={offline}
              navigate={navigate}
              onMapDirtyChange={setMapDirty}
            />
          </Suspense>
        </MainLayout>
      )}
      {leaving !== null && (
        <ConfirmDialog
          title={say({ ja: '保存していない変更を捨てて移りますか？', en: 'Discard unsaved changes and leave?' })}
          body={say({ ja: 'マップの編集で、下書きに保存していない変更があります。移ると、その変更は消えます。', en: 'You have changes in map editing that are not saved to the draft. They will be lost if you leave.' })}
          confirmLabel={say({ ja: '変更を捨てて移る', en: 'Discard and leave' })}
          tone="danger"
          onConfirm={() => {
            setMapDirty(false);
            setLeaving(null);
            navigate(leaving.screen, leaving.target);
          }}
          onCancel={() => setLeaving(null)}
        />
      )}
    </>
  );
}
