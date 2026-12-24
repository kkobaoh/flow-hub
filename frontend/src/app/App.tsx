import { errorText } from '../shared/utils/errorText';
import { workNotice } from '../features/work/api/worksSnapshot';
import { Suspense, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ConnectionBanner } from './layouts/ConnectionBanner';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { ClockContext } from '../shared/utils/clock';
import { EditingContext, useEditingRegistry } from '../shared/utils/editing';
import { matchesQuery } from '../shared/utils/listing';
import { MapPage } from '../pages/MapPage';
import { useRoute, type Route } from './router';
import type { Permissions } from '../features/auth/permissions';
import { useCurrentAccount, type Account } from '../features/auth/useCurrentAccount';
import { useIdentity } from '../features/auth/identity';
import { MainLayout } from './layouts/MainLayout';
import { screens, pagePermission, type ScreenKey } from './screens';
import { fixProblem } from '../features/tool/station';
import type { AgvId } from '../features/fleet/agv';
import { panelOptions } from '../features/fleet/panelOptions';
import { latestSequence, railMessages, type LocalMessage } from '../features/alarm/messageList';
import type { RunCommandResult, StartRefusal } from '../features/system/api/runCommands';
import type { ConnectionState, ServerLink } from './realtime/link';
import { commandNotice, toManualOutcome, type AgvCommand, type AgvCommandResult } from '../features/fleet/api/agvCommands';
import { mapOverlays, toAgvDetails } from '../features/fleet/api/agvSnapshots';
import { runIndicator } from '../features/system/systemStatus';
import { consumableHostRole, hostLinkIndicator, workHostLinked, workHostRole } from '../features/system/hostLink';
import { workWatchOf } from '../features/work/api/workWatch';
import { withPrepositions } from '../features/fleet/agvPlacement';
import { useServer } from './realtime/useServer';
import { holdsCarrierHeight, type MapLayout } from '../features/routing/model';
import type { MapSnapshot } from '../features/routing/api/mapSnapshot';
import { equipmentDetails } from '../features/tool/equipmentDetails';
import { deviceInsideOf, stationInventoryOf } from '../features/tool/inside';
import { toTransports } from '../features/dispatch/api/transportsSnapshot';
import { toHit, toRecord } from '../features/tool/api/consumablesSnapshot';
import { agvRegistrationNotice, agvTypeNotice, type AgvRegistrationCommand } from '../features/fleet/api/fleetSnapshot';
import { configurationNotice, type ConfigurationCommand } from '../features/tool/api/configurationSnapshot';
import { carrierHeightNotice, mapDraftNotice, mapPublishNotice, type MapDraftLoad } from '../features/routing/api/mapDraft';
import { cancelNotice, heldCancelNotice, interruptedNotice, permissionRetryNotice } from '../features/dispatch/api/transportCommands';
import { consumableNotice, type ConsumableCommand } from '../features/tool/api/consumableCommands';
import { FirstMapPage } from '../pages/FirstMapPage';
import { ConsumablesPage, ContainersPage, DevicesPage, DispatchPage, FleetPage, MapEditPage, StationPage, ToolSettingsPage, UserDirectoryPage, WorksPage } from './lazyPages';
import { containerNotice } from '../features/tool/api/containers';

const noPermissions: Permissions = new Set();

/** マップが届くまで、またはまだ公開されていないときのマップ（パネルがない）。 */
const EMPTY_LAYOUT: MapLayout = { panelSizeMm: 1000, panels: [], connections: [] };

/** 消耗品のスタンダードのときに、装置とストッカー、ステーションの在庫の画面に出す文（上位の役割の画面なので、中身は出さない）。 */
const CONSUMABLE_STANDARD_NOTE =
  'この現場では、装置のストッカーの設定とステーションの在庫は、上位システムが受け持ちます（消耗品のスタンダード）。入れ物の所在は「消耗品の検索と手入力」の画面で見られます。';

/** メニューに出す、公開中のマップの版。 */
function mapVersionLabel(map: MapSnapshot | null): string {
  if (map === null) {
    return 'マップ（読み込んでいます）';
  }
  return map.mapVersion > 0 ? `マップ 版${map.mapVersion}（公開済み）` : 'マップ（まだ公開していません）';
}

/** ブラウザーの置き場（使えないときは null）。 */
function browserStorage(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}


/** 運転の切り替えを送れなかったときに出すメッセージ。 */
const commandFailed = {
  start: { title: 'スタートできたかわかりません', detail: 'サーバーから応答がなかったか、受け付けられませんでした。表示の運転状態を確かめてください。' },
  stop: { title: '停止できたかわかりません', detail: 'サーバーから応答がなかったか、受け付けられませんでした。表示の運転状態を確かめてください。' },
} as const;

/** 運転の切り替えを、権限がなくて断られたときの知らせ（届いたかわからないとはしない）。 */
const commandForbidden = {
  start: { title: '運転をスタートする権限がありません', detail: 'スタートしていません。権限は、管理者に確かめてください。' },
  stop: { title: '運転を停止する権限がありません', detail: '停止していません。権限は、管理者に確かめてください。' },
} as const;

/** スタートを、わけを付けて断られたときの知らせ（docs/screens.md「画面とサーバーの通信」）。 */
const START_REFUSED: Readonly<Record<StartRefusal, { readonly title: string; readonly detail: string }>> = {
  mapPublishing: { title: 'マップを公開中です。', detail: '公開後にもう一度スタートしてください。' },
  mapNeedsRepublish: { title: '公開中のマップが、今の決まりに合いません。', detail: 'マップの編集で直して、公開し直してからスタートしてください。' },
  mapNotPublished: { title: 'マップを公開してください。', detail: 'マップがまだ公開されていないので、スタートしていません。マップの編集で公開してからスタートしてください。' },
};


/** キャリアの種類の候補（いまある加工の種類のもの。重ねず、名前の順）。 */

/** サーバーから様子が届くまで出す。 */
function Loading({ what }: { readonly what: string }) {
  return <p className="m-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted">{what}を読み込んでいます。</p>;
}

export interface AppProps {
  /** サーバーとのつながり（本物は main.tsx で作る。テストと Storybook は偽物）。 */
  readonly link: ServerLink;
  /** Storybook とテストで表示する本人情報。通常はサーバーから取得する。 */
  readonly fixtureAccount?: Account;
}

/**
 * 画面の入り口。マップ、運転状態、AGV、メッセージ、搬送の一覧、装置とストッカー、ステーションの在庫、消耗品の検索はサーバーとつないで、届いた様子を出す。ほかは、まだ見本のデータで画面を動かす。
 * 見本のデータを操作した結果は、この中で覚えて、画面が切り替わるようにしている。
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

function BusinessScreen({ link, route, navigate, access, onConnection }: {
  link: ServerLink; route: Route; navigate: ReturnType<typeof useRoute>[1]; access: ReturnType<typeof useCurrentAccount>;
  onConnection: (state: ConnectionState) => void;
}) {
  const clock = useContext(ClockContext);
  const server = useServer(access.lastAccount ? link : null);
  useEffect(() => onConnection(server.connection), [server.connection, onConnection]);
  const { account, failed, refresh, lastAccount } = access;
  const visible = lastAccount?.permissions ?? noPermissions;
  const canRead = visible.has(pagePermission[route.screen]);
  const user = { name: lastAccount?.userId ?? '－', role: lastAccount?.roleName ?? '－', visible };
  const permissions = account?.permissions ?? noPermissions;
  const run = runIndicator(server.status);
  // 上位システムとの連携（今のモードと、上位との通信の様子）。画面の頭に出す
  const hostLink = useMemo(() => hostLinkIndicator(server.hostLink), [server.hostLink]);
  // ワークの、上位の役割の画面と操作を、上位に任せて出さないか（届くまでは null：わからない）
  const hostRole = workHostRole(hostLink);
  // 消耗品のスタンダード（消耗品の上位の役割を上位に任せ、入れ物の ID と種類と所在だけを持つ）か。届くまでは null：わからない
  const consumableStandard = consumableHostRole(hostLink);
  // ワークのコネクテッドの見える化（装置の様子、待たせている上位の頼み、先回りの AGV）。コネクテッドでなければ（届くまでも）、何もない
  const workWatch = useMemo(() => workWatchOf(server.workWatch), [server.workWatch]);
  const [sending, setSending] = useState(false);
  // メッセージは、サーバーに残しているものと、その画面だけの知らせ（操作が届かなかった、など）を混ぜて出す
  const [localMessages, setLocalMessages] = useState<readonly LocalMessage[]>([]);
  const messageCount = useRef(0);
  // どこまで見たか（メッセージの番号）は、ログインした人ごとにサーバーに残す（どの端末でも同じ）。
  // 読めるまでは 0（すべて「まだ見ていない」）。サーバーは戻さないので、画面でも大きいほうを使う
  const [seenUpTo, setSeenUpTo] = useState(0);
  const advanceSeen = useCallback((upTo: number | 'failed') => {
    if (upTo !== 'failed') {
      setSeenUpTo((seen) => Math.max(seen, upTo));
    }
  }, []);
  // つながったとき（つなぎ直したときも）に読む。ほかの端末で見たところも、ここで取り込む
  useEffect(() => {
    if (server.connection !== 'connected') {
      return;
    }
    let live = true;
    void link.loadSeenMessages().then((upTo) => live && advanceSeen(upTo));
    return () => {
      live = false;
    };
  }, [link, server.connection, advanceSeen]);
  const serverMessages = server.messages.kind === 'waiting' ? [] : server.messages.snapshot.messages;
  const messages = railMessages(serverMessages, seenUpTo, localMessages, clock());
  const markAllSeen = () => {
    const latest = Math.max(seenUpTo, latestSequence(serverMessages));
    advanceSeen(latest); // 残せなくても、その画面の中では見たことにしておく（やり直さない）
    void link.markMessagesSeen(latest).then(advanceSeen);
    setLocalMessages((ms) => ms.map((m) => ({ ...m, unread: false })));
  };
  // AGV ごとの、送って結果を待っている操作の数と、受け付けられなかったときの知らせ
  const [sendingAgvs, setSendingAgvs] = useState<ReadonlyMap<AgvId, number>>(new Map());
  const [agvNotices, setAgvNotices] = useState<ReadonlyMap<AgvId, string>>(new Map());
  const offline = server.connection !== 'connected';
  // マップの編集の画面は、開くたびにサーバーから下書きを読む。読めるまでは、つながっていれば読み直す。
  // 読んだあとは、「サーバーから読み直す」を押したときだけ読み直す（つながり直しても、画面の変更は捨てない）
  const [draftView, setDraftView] = useState<{ readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'loaded'; readonly load: MapDraftLoad; readonly key: number }>({
    kind: 'loading',
  });
  const reloadDraft = useCallback(async () => {
    const result = await link.loadMapDraft();
    setDraftView((view) => (result === 'failed' ? { kind: 'failed' } : { kind: 'loaded', load: result, key: (view.kind === 'loaded' ? view.key : 0) + 1 }));
  }, [link]);
  const onMapEdit = route.screen === 'mapEdit' && canRead;
  useEffect(() => {
    if (!onMapEdit) {
      setDraftView({ kind: 'loading' }); // 次に開いたときに読み直す
    } else if (!offline && draftView.kind === 'loading') {
      void reloadDraft();
    }
  }, [onMapEdit, offline, draftView.kind, reloadDraft]);
  // マップの画面は、サーバーから届いた公開中のマップを描く（届くまでは、まだない）
  const serverMap = server.map.kind === 'waiting' ? null : server.map.snapshot;
  const layout = serverMap?.layout ?? EMPTY_LAYOUT;
  // 消耗品の構成で選べる受け渡しパネル（公開中のマップの受け渡しパネルと特殊消耗品受け渡しパネル）
  const transferPanels = useMemo(() => layout.panels.filter((p) => p.type === 'Transfer' || p.type === 'SpecialTransfer').map((p): string => p.id), [layout]);
  // マップの編集の画面の装置とステーション（消耗品の構成から。届くまでは、ないものとする）
  const editEquipment = useMemo(
    () => (server.configuration.kind === 'waiting' ? [] : [...server.configuration.snapshot.devices, ...server.configuration.snapshot.stations]),
    [server.configuration],
  );
  const destinations = useMemo(() => panelOptions(layout), [layout]);
  const equipmentStatus = server.equipment.kind === 'waiting' ? null : server.equipment.snapshot;
  const equipment = useMemo(() => equipmentDetails(serverMap?.equipment ?? [], equipmentStatus, workWatch), [serverMap, equipmentStatus, workWatch]);
  // 装置とストッカー、ステーションの在庫の画面も、届いた装置とステーションの様子から出す
  const deviceInsides = useMemo(() => equipmentStatus?.devices.map(deviceInsideOf) ?? [], [equipmentStatus]);
  const stationInventories = useMemo(() => equipmentStatus?.stations.map(stationInventoryOf) ?? [], [equipmentStatus]);
  /** 消耗品の操作を送り、断られたら理由の文を返す（やり直さない。表示は、届いた様子で変える）。 */
  // 消耗品の検索と、マップの「消耗品を探す」も、届いた消耗品の記録から出す
  const consumableData = useMemo(() => (server.consumables.kind === 'waiting' ? [] : server.consumables.snapshot.consumables), [server.consumables]);
  const records = useMemo(() => consumableData.map(toRecord), [consumableData]);
  const hits = useMemo(() => consumableData.map(toHit), [consumableData]);
  // 搬送の一覧も、届いた様子から出す
  const transportList = useMemo(() => (server.transports.kind === 'waiting' ? [] : toTransports(server.transports.snapshot.transports)), [server.transports]);
  /** AGV の登録の操作を送り、断られたら理由の文を返す（やり直さない。表示は、届いた様子で変える）。 */
  const operateAgvRegistrations = async (command: AgvRegistrationCommand, revision: string) => agvRegistrationNotice(await link.operateAgvRegistrations(command, revision));
  const operateConsumables = async (command: ConsumableCommand) => consumableNotice(command.kind, await link.operateConsumables(command));
  // これまでの動きは、開いている消耗品が変わったときに読み直すので、同じ関数を渡し続ける
  const loadHistory = useCallback((id: string, skip: number) => link.loadConsumableHistory(id, skip), [link]);
  const loadDiscarded = useCallback((id: string) => link.loadDiscardedConsumable(id), [link]);
  /** 消耗品の構成の操作を送り、断られたら理由の文を返す（やり直さない。表示は、届いた様子で変える）。 */
  const operateConfiguration = async (command: ConfigurationCommand, revision: string) => configurationNotice(command, await link.operateConfiguration(command, revision));
  // AGV は、サーバーから届いた様子を、描いているマップに合わせて使う（まだ届いていなければ、いない）
  // 先回りで寄せている AGV（ワークのコネクテッド）には、どの装置のためかを付ける（AGV の様子には入っていないので、ID で突き合わせる）
  const agvs = useMemo(
    () => (server.agvs.kind === 'waiting' ? [] : withPrepositions(toAgvDetails(server.agvs.snapshot.agvs, layout), workWatch.prepositions)),
    [server.agvs, layout, workWatch.prepositions],
  );
  // 予約しているパネルと走る予定の経路も、サーバーから届いた AGV の様子から描く
  const overlays = useMemo(
    () => (server.agvs.kind === 'waiting' ? { reservedPanels: [], routes: [] } : mapOverlays(server.agvs.snapshot.agvs, layout)),
    [server.agvs, layout],
  );
  const [mapDirty, setMapDirty] = useState(false);
  const [leaving, setLeaving] = useState<{ readonly screen: ScreenKey; readonly target: string | undefined } | null>(null);
  const go = (screen: ScreenKey, target?: string) => {
    if (route.screen === 'mapEdit' && mapDirty && screen !== 'mapEdit') {
      setLeaving({ screen, target });
      return;
    }
    navigate(screen, target);
  };
  /** AGV へ操作を送る。結果が返るまでは、その AGV の操作を押せなくする（緊急停止のほかは）。 */
  const operate = async (id: AgvId, command: AgvCommand): Promise<AgvCommandResult> => {
    const count = (delta: number) =>
      setSendingAgvs((m) => {
        const next = new Map(m);
        const n = (next.get(id) ?? 0) + delta;
        if (n > 0) {
          next.set(id, n);
        } else {
          next.delete(id);
        }
        return next;
      });
    count(1);
    setAgvNotices((m) => {
      const next = new Map(m);
      next.delete(id);
      return next;
    });
    try {
      return await link.operateAgv(id, command);
    } finally {
      count(-1);
    }
  };
  /** AGV へ操作を送り、受け付けられなかったら、カードの中に知らせる（やり直さない）。 */
  const operateWithNotice = (id: AgvId, command: AgvCommand) => {
    void operate(id, command).then((result) => {
      const notice = commandNotice(result, command.kind);
      if (notice !== null) {
        setAgvNotices((m) => new Map(m).set(id, notice));
      }
    });
  };

  /** 運転の切り替えを送る。表示は、サーバーから届いた様子で変える。送れなかったら知らせる（やり直さない）。 */
  const sendRun = async (kind: 'start' | 'stop') => {
    setSending(true);
    let result: RunCommandResult;
    try {
      result = await (kind === 'start' ? link.startSystem() : link.stopSystem());
    } finally {
      setSending(false);
    }
    if (result !== 'ok') {
      messageCount.current += 1;
      const id = `run-${messageCount.current}`;
      const notice = result === 'failed' ? commandFailed[kind] : result === 'forbidden' ? commandForbidden[kind] : START_REFUSED[result];
      setLocalMessages((ms) => [...ms, { id, at: clock(), ...notice, unread: true }]);
    }
  };
  const { identity, session } = useIdentity();
  const loggingOut = useRef(false);
  const [logoutError, setLogoutError] = useState('');
  async function logout() {
    if (loggingOut.current) return;
    loggingOut.current = true;
    setLogoutError('');
    try {
      await identity.logout();
      session.end();
    } catch (error) {
      setLogoutError(errorText(error, 'サーバーに接続できませんでした。'));
    } finally {
      loggingOut.current = false;
    }
  }
  const frame = {
    run,
    user,
    permissions,
    mapVersion: mapVersionLabel(serverMap),
    messages,
    onMarkAllSeen: markAllSeen,
    onNavigate: go,
    onChangePassword: () => window.location.assign('/login?change-password'),
    onLogout: logout,
    unreadable: server.unreadable,
    hostLink,
  };

  /** マップのほかの画面の中身（マップは、画面の全体を使うので、下で別に出す）。 */
  const content = (screen: Exclude<ScreenKey, 'map'>, target: Route['target']): ReactNode => {
    switch (screen) {
      case 'transports':
        return server.transports.kind === 'waiting' ? (
          <Loading what="搬送の一覧" />
        ) : (
          <DispatchPage
            transports={transportList}
            waiting={workWatch.waiting}
            permissions={permissions}
            offline={offline}
            onCancel={async (n) => cancelNotice(await link.cancelTransport(n))}
            onRetry={async (n) => interruptedNotice(await link.retryTransport(n))}
            onCancelInterrupted={async (n) => interruptedNotice(await link.cancelInterruptedTransport(n))}
            onCancelHeld={async (commandId) => heldCancelNotice(await link.cancelHeldRequest(commandId), commandId)}
            onRetryPermission={async (n) => permissionRetryNotice(await link.retryTransferPermission(n))}
          />
        );
      case 'devices':
        if (consumableStandard === true) {
          return <p className="m-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted">{CONSUMABLE_STANDARD_NOTE}</p>;
        }
        return equipmentStatus === null ? (
          <Loading what="装置とステーションの様子" />
        ) : (
          <DevicesPage
            devices={deviceInsides}
            selected={target}
            varieties={equipmentStatus.varieties}
            permissions={permissions}
            offline={offline}
            onSelect={(id) => navigate('devices', id)}
            stockerRevision={equipmentStatus.revisions.stocker}
            onSaveSetting={(id, rows, revision) =>
              operateConsumables({ kind: 'stockerSetting', device: id, counts: rows.map((row) => ({ variety: row.variety, count: row.target, priority: row.priority })), revision })
            }
            onSavePlaces={(id, rows, places, revision) =>
              operateConsumables({ kind: 'stockerSetting', device: id, counts: rows.map((row) => ({ variety: row.variety, count: row.target, priority: row.priority })), places, revision })
            }
            onResolvePlaceCheck={(id, place) => operateConsumables({ kind: 'resolvePlaceCheck', device: id, place })}
          />
        );
      case 'station':
        if (consumableStandard === true) {
          return <p className="m-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted">{CONSUMABLE_STANDARD_NOTE}</p>;
        }
        return equipmentStatus === null ? (
          <Loading what="装置とステーションの様子" />
        ) : (
          <StationPage
            stations={stationInventories}
            selected={target}
            varieties={equipmentStatus.varieties}
            permissions={permissions}
            offline={offline}
            onSelect={(id) => navigate('station', id)}
            onShip={(_, item) => operateConsumables({ kind: 'ship', consumable: item })}
            onCancelShipment={(_, item) => operateConsumables({ kind: 'cancelShipment', consumable: item })}
            onFix={(_, item, fix) =>
              fix.condition === null
                ? Promise.resolve(fixProblem(fix))
                : operateConsumables({ kind: 'correct', consumable: item, variety: fix.variety, condition: fix.condition })
            }
            onResetReplenishment={(variety) => operateConsumables({ kind: 'resetReplenishment', variety })}
          />
        );
      case 'consumables':
        // 今のモードが届くまでは、消耗品の記録を出すか、入れ物の一覧を出すかが決まらないので、出さない
        if (consumableStandard === null) {
          return <Loading what="消耗品の記録" />;
        }
        if (consumableStandard) {
          return server.containers.kind === 'waiting' || server.configuration.kind === 'waiting' ? (
            <Loading what="入れ物の一覧" />
          ) : (
            <ContainersPage
              containers={server.containers.snapshot.containers}
              stations={server.configuration.snapshot.stations.map((s) => s.id)}
              devices={server.configuration.snapshot.devices.map((d) => d.id)}
              permissions={permissions}
              offline={offline}
              onOperate={async (command) => containerNotice(await link.operateContainers(command))}
            />
          );
        }
        return server.consumables.kind === 'waiting' || equipmentStatus === null ? (
          <Loading what="消耗品の記録" />
        ) : (
          <ConsumablesPage
            key={target ?? ''}
            records={records}
            selected={target}
            stations={stationInventories.map((s) => s.id)}
            devices={deviceInsides}
            varieties={equipmentStatus.varieties}
            permissions={permissions}
            offline={offline}
            onOpen={(id) => navigate('consumables', id)}
            onNominate={(id, device) => operateConsumables({ kind: 'designate', consumable: id, device })}
            onCancelNomination={(id) => operateConsumables({ kind: 'cancelDesignation', consumable: id })}
            onRegister={(record) => operateConsumables({ kind: 'register', record })}
            onEdit={(record) => operateConsumables({ kind: 'edit', record })}
            onDelete={async (id) => {
              const notice = await operateConsumables({ kind: 'delete', consumable: id });
              if (notice === null) {
                navigate('consumables'); // 消したので、開いていた消耗品を閉じる
              }
              return notice;
            }}
            onLoadHistory={loadHistory}
            onLoadDiscarded={loadDiscarded}
            historyStorage={browserStorage()}
          />
        );
      case 'agvs':
        return server.fleet.kind === 'waiting' ? (
          <Loading what="AGV と AGV の種類の登録" />
        ) : (
          <FleetPage
            entries={server.fleet.snapshot.entries}
            types={server.fleet.snapshot.types}
            carriers={server.fleet.snapshot.carriers}
            defaults={server.fleet.snapshot.defaults}
            permissions={permissions}
            offline={offline}
            revisions={server.fleet.snapshot.revisions}
            onAddAgv={(draft, revision) => operateAgvRegistrations({ kind: 'add', id: draft.id, type: draft.type, carrier: draft.carrier }, revision)}
            onChangeAgv={(id, change, revision) => operateAgvRegistrations({ kind: 'change', id, ...change }, revision)}
            onAlignAgv={(id, change, revision) =>
              operateAgvRegistrations({ kind: 'align', id, type: change.type === '' ? null : change.type, carrier: change.carrier === '' ? null : change.carrier }, revision)
            }
            onDeleteAgv={(id, revision) => operateAgvRegistrations({ kind: 'delete', id }, revision)}
            onSaveType={async (original, type, revision) => agvTypeNotice(await link.operateAgvTypes({ kind: original === null ? 'add' : 'edit', type }, revision))}
            onDeleteType={async (id, revision) => agvTypeNotice(await link.operateAgvTypes({ kind: 'delete', id }, revision))}
          />
        );
      case 'consumableConfig':
        // 今のモードが届くまでは、出すタブ（レシピを出すか）が決まらないので、出さない
        return server.configuration.kind === 'waiting' || hostRole === null ? (
          <Loading what="消耗品の構成" />
        ) : (
          <ToolSettingsPage
            {...server.configuration.snapshot}
            transferPanels={transferPanels}
            permissions={permissions}
            offline={offline}
            // サーバーがもう「上位に任せている」と送っていれば（モードの様子と入れ違いに届いた）、出さない側にそろえる
            workHostRole={hostRole || server.configuration.snapshot.workDesignationSource === 'heldByHost'}
            consumableHostRole={consumableStandard === true}
            workStandard={hostLink.kind === 'known' && hostLink.work === 'standard'}
            onOperate={operateConfiguration}
          />
        );
      case 'works':
        // 今のモードが届くまでは、出す操作（上位の役割の操作を出すか）が決まらないので、出さない
        return server.works.kind === 'waiting' || hostRole === null ? (
          <Loading what="ワークの一覧" />
        ) : (
          <WorksPage
            works={server.works.snapshot.works}
            recipes={server.works.snapshot.recipes}
            sizes={server.works.snapshot.sizes}
            loaders={server.works.snapshot.loaders}
            devices={server.works.snapshot.devices}
            // 「指定する」を出すかは、サーバーが決めた扱いで決める（上位の代わりに指定できるあいだは、わけを添えて出す）
            screenDesignation={server.works.snapshot.screenDesignation}
            workHostLinked={workHostLinked(hostLink)}
            pendingDesignations={server.works.snapshot.pendingDesignations}
            // サーバーがもうワークの中身を送っていなければ（モードの様子と入れ違いに届いた）、出さない側にそろえる
            hostRole={hostRole || server.works.snapshot.contentsHeldByHost}
            watch={workWatch}
            permissions={permissions}
            offline={offline}
            onOperate={async (command) => workNotice(await link.operateWorks(command), command.kind)}
          />
        );
      case 'users':
        return <UserDirectoryPage canManage={permissions.has('userAdmin')} offline={offline} />;
      case 'mapEdit':
        if (draftView.kind === 'failed') {
          return (
            <div className="flex flex-col items-start gap-3 rounded-[10px] border border-line bg-paper p-5 text-[15px]">
              <p className="m-0">マップの下書きを読めませんでした。サーバーから応答がありません。</p>
              <button type="button" onClick={() => void reloadDraft()} className="min-h-11 rounded-md border-2 border-graphite px-4 font-bold">
                読み直す
              </button>
            </div>
          );
        }
        if (draftView.kind === 'loading') {
          return <Loading what="マップの下書き" />;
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
            equipment={editEquipment}
            heights={Object.fromEntries(layout.panels.filter((p) => holdsCarrierHeight(p.type)).map((p) => [p.id, draftView.load.heights[p.id] ?? null]))}
            running={run !== 'stopped'} // わからないときは、運転中として扱う（公開の決まりが厳しい側）
            // AGV の様子が届いていなければ（マップの閲覧がないなど）、走っている AGV がないとはみなさない
            travelingAgvs={server.agvs.kind === 'waiting' ? null : agvs.filter((a) => a.operation === 'traveling').map((a) => a.id)}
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
            onReload={() => void reloadDraft()}
            onValidate={(d) => link.validateMapDraft(d)}
            onPublish={async (d) => {
              const outcome = await link.publishMapDraft(draftView.load.revision, d);
              if (outcome.result === 'published') {
                // 下書きは消えたので、公開した版の写しから始め直す
                await reloadDraft();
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
            onDirtyChange={setMapDirty}
          />
        );
      default:
        throw new Error(`知らない画面です: ${JSON.stringify(screen satisfies never)}`);
    }
  };

  return (
    <>
      <ConnectionBanner connection={server.connection} />
      {logoutError && <p role="alert">{logoutError}</p>}
      {failed && <div role="alert">操作権限を取得できませんでした。 <button type="button" className="underline" onClick={refresh}>再取得</button></div>}
      {!canRead ? (
        <MainLayout {...frame} current={route.screen} title={!lastAccount ? '本人情報の確認' : window.location.hash ? 'この画面を閲覧する権限がありません' : '画面を選択'}>
          {screens.filter(s => visible.has(pagePermission[s.key])).map(s =>
            <button key={s.key} type="button" className="rounded border p-3 text-left" onClick={() => navigate(s.key)}>{s.title}</button>)}
        </MainLayout>
      ) : route.screen === 'map' && layout.panels.length === 0 ? (
        <MainLayout {...frame} current="map" title="全体の様子（マップ）">
          <p className="m-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted">
            {serverMap === null ? 'マップを読み込んでいます。' : 'マップがまだ公開されていません。マップの編集の画面で公開してください。'}
          </p>
        </MainLayout>
      ) : route.screen === 'map' ? (
        <MapPage
          {...frame}
          layout={layout}
          agvs={agvs}
          equipment={equipment}
          reservedPanels={overlays.reservedPanels}
          routes={overlays.routes}
          destinations={destinations}
          searchConsumables={(query) => hits.filter((c) => matchesQuery(c.id, query))}
          onOpenEquipment={(screen, id) => navigate(screen, id)}
          onOpenConsumable={(id) => navigate('consumables', id)}
          runSwitchBlocked={offline ? 'offline' : sending ? 'sending' : null}
          onStart={() => void sendRun('start')}
          onStop={() => void sendRun('stop')}
          offline={offline}
          agvSending={(id) => (sendingAgvs.get(id) ?? 0) > 0}
          agvNotice={(id) => agvNotices.get(id) ?? null}
          onEmergencyStop={(id) => operateWithNotice(id, { kind: 'emergencyStop' })}
          onChangeControl={(id, status, position) => operateWithNotice(id, { kind: 'control', status, position })}
          onAlarmClear={(id) => operateWithNotice(id, { kind: 'alarmClear' })}
          onPositionReset={(id, position) => operateWithNotice(id, { kind: 'positionReset', position })}
          onManualMove={(id, destination, arrival) => operate(id, { kind: 'manualMove', destination, arrival }).then(toManualOutcome)}
          onManualStep={(id, step) => operate(id, { kind: 'manualStep', step }).then(toManualOutcome)}
          onManualCarrier={(id, action) => operate(id, { kind: 'manualCarrier', action }).then(toManualOutcome)}
        />
      ) : (
        <MainLayout {...frame} current={route.screen} title={screens.find((s) => s.key === route.screen)?.title ?? ''}>
          <Suspense fallback={<Loading what="画面" />}>{content(route.screen, route.target)}</Suspense>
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
