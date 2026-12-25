import { Suspense, useEffect, useMemo, useState } from 'react';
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

/** メニューに出す、公開中のマップの版。 */
function mapVersionLabel(map: MapSnapshot | null): string {
  if (map === null) {
    return 'マップ（読み込んでいます）';
  }
  return map.mapVersion > 0 ? `マップ 版${map.mapVersion}（公開済み）` : 'マップ（まだ公開していません）';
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
  if (!latest && !access.failed) return <Loading what="本人情報" />;
  return (
    <EditingContext.Provider value={editingRegistry}>
      {holding && (
        <div role="alert" className="fixed inset-x-0 top-0 z-60 flex flex-wrap items-center justify-center gap-3 bg-attention px-4 py-3 text-sm font-bold text-white">
          <span>あなたの権限が変わりました。編集中のものがあるので、画面をまだ切り替えていません。編集を終えるか、やめると、切り替わります。</span>
          <button type="button" onClick={() => setUsed(latest)} className="min-h-11 rounded-lg bg-white px-4 font-bold text-graphite focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus">
            編集を捨てて切り替える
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

/** 本人情報が変わったかを比べる文字（変わったら、前の人・前の権限で受け取ったものを残さないように、画面を作り直す）。 */
function accessKeyOf(account: Account | null): string {
  return JSON.stringify([account?.userId, ...[...(account?.permissions ?? [])].sort()]);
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
    unreadable: server.unreadable,
    hostLink: data.hostLink,
  };

  return (
    <>
      <ConnectionBanner connection={server.connection} />
      {logout.error && <p role="alert">{logout.error}</p>}
      {failed && <div role="alert">操作権限を取得できませんでした。 <button type="button" className="underline" onClick={refresh}>再取得</button></div>}
      {!canRead ? (
        <MainLayout {...frame} current={route.screen} title={!lastAccount ? '本人情報の確認' : window.location.hash ? 'この画面を閲覧する権限がありません' : '画面を選択'}>
          {screens.filter(s => visible.has(pagePermission[s.key])).map(s =>
            <button key={s.key} type="button" className="rounded border p-3 text-left" onClick={() => navigate(s.key)}>{s.title}</button>)}
        </MainLayout>
      ) : route.screen === 'map' && data.layout.panels.length === 0 ? (
        <MainLayout {...frame} current="map" title="全体の様子（マップ）">
          <p className={emptyBox}>
            {data.map === null ? 'マップを読み込んでいます。' : 'マップがまだ公開されていません。マップの編集の画面で公開してください。'}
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
        <MainLayout {...frame} current={route.screen} title={screens.find((s) => s.key === route.screen)?.title ?? ''}>
          <Suspense fallback={<Loading what="画面" />}>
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
          title="保存していない変更を捨てて移りますか？"
          body="マップの編集で、下書きに保存していない変更があります。移ると、その変更は消えます。"
          confirmLabel="変更を捨てて移る"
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
