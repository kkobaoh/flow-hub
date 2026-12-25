import { say } from '../shared/i18n/language';
import { type Language } from '../shared/i18n/language';
import { useEffect, useState } from 'react';
import type { RunIndicator } from '../features/system/systemStatus';
import type { AgvId } from '../features/fleet/agv';
import { crossPoint, panelOf } from '../features/routing/drawing';
import type { EquipmentId } from '../features/tool/equipment';
import { MapViewport } from '../features/routing/MapViewport';
import type { Heading, MapLayout, PanelId } from '../features/routing/model';
import type { Obstruction, Size } from '../features/routing/viewport';
import type { AgvPose } from '../features/fleet/api/agvCommands';
import { AgvCard, type AgvDetail } from '../features/fleet/AgvCard';
import { placedAgvs, unplacedAgvs } from '../features/fleet/agvPlacement';
import { AppHeader, type SignedInUser } from '../app/layouts/AppHeader';
import type { SnapshotKind } from '../app/realtime/link';
import { ConsumableCard } from '../features/tool/ConsumableCard';
import { GoneCard } from '../shared/components/GoneCard';
import type { ControlStatus } from '../features/fleet/controlStatus';
import { EquipmentCard, type EquipmentDetail } from '../features/tool/EquipmentCard';
import { ListPanel, type ConsumableHit, type ListItemRef } from '../features/routing/ListPanel';
import type { ManualOutcome } from '../features/fleet/manual';
import { ManualPanel, type DestinationOption, type ManualStepCommand } from '../features/fleet/ManualPanel';
import { MessageRail, MessageTab, type Message } from '../features/alarm/MessageRail';
import type { Permissions } from '../features/auth/permissions';
import { RunSwitch, type RunSwitchProps } from '../features/system/RunSwitch';
import type { ScreenKey } from '../app/screens';
import { clickedInside } from '../shared/utils/outside';

export interface MapPageProps {
  readonly layout: MapLayout;
  readonly agvs: readonly AgvDetail[];
  readonly equipment: readonly EquipmentDetail[];
  readonly reservedPanels: readonly PanelId[];
  readonly routes: readonly (readonly PanelId[])[];
  readonly messages: readonly Message[];
  readonly run: RunIndicator;
  /** 運転の切り替えを押せないようにするか（サーバーとつながっていない、送っている途中など）。 */
  readonly runSwitchBlocked: RunSwitchProps['blocked'];
  readonly user: SignedInUser;
  readonly permissions: Permissions;
  readonly mapVersion: string;
  /** マニュアルで選べる行き先。 */
  readonly destinations: readonly DestinationOption[];
  /** 消耗品を ID で探す（一覧の消耗品のタブ）。 */
  readonly searchConsumables: (query: string) => readonly ConsumableHit[];
  /** マップを描く大きさ（テストと Storybook のため。なければ、置かれた場所の大きさを測る）。 */
  readonly mapViewportSize?: Size;
  readonly onNavigate: (screen: ScreenKey) => void;
  readonly onChangePassword: () => void;
  readonly onLogout: () => void;
  readonly onChooseLanguage: (language: Language) => void;
  /** 形が正しくなくて使えず、最新ではない様子の種類。 */
  readonly unreadable?: readonly SnapshotKind[];
  /** 上位システムとの連携（今のモードと、上位との通信の様子）。届くまでは、わからない。 */
  readonly hostLink?: import('../features/system/hostLink').HostLinkIndicator;
  readonly onStart: () => void;
  readonly onStop: () => void;
  readonly onMarkAllSeen: () => void;
  readonly onEmergencyStop: (id: AgvId) => void;
  /** position は、切り離しから戻すときに選んだ位置（ほかは null）。 */
  readonly onChangeControl: (id: AgvId, status: ControlStatus, position: AgvPose | null) => void;
  readonly onAlarmClear: (id: AgvId) => void;
  readonly onPositionReset: (id: AgvId, position: AgvPose) => void;
  /** サーバーとつながっていないか（AGV への操作を押せなくする）。 */
  readonly offline: boolean;
  /** その AGV への操作を送って、結果を待っているか。 */
  readonly agvSending: (id: AgvId) => boolean;
  /** その AGV への操作が受け付けられなかったときの知らせ（なければ null）。 */
  readonly agvNotice: (id: AgvId) => string | null;
  readonly onManualMove: (id: AgvId, destination: PanelId, arrival: Heading | null) => Promise<ManualOutcome>;
  readonly onManualStep: (id: AgvId, step: ManualStepCommand) => Promise<ManualOutcome>;
  readonly onManualCarrier: (id: AgvId, action: 'raise' | 'lower') => Promise<ManualOutcome>;
  /** 装置やステーションを、詳しい画面で開く。 */
  readonly onOpenEquipment: (screen: ScreenKey, id: EquipmentId) => void;
  /** 消耗品を「消耗品の検索と手入力」の画面で開く。 */
  readonly onOpenConsumable: (id: string) => void;
}

/** 左に出しているもの。一覧か、一覧かマップから選んだもののカード。 */
type Drawer = { readonly kind: 'list' } | (ListItemRef & { readonly fromList: boolean }) | null;

/** 押してもカードを閉じない場所（カード、マップの AGV と装置、マップの上のボタン、メッセージの列）。 */
const KEEP_CARD = '[data-agv-card], [data-agv], [data-equipment], [data-map-controls], [data-keep-card]';

function isNarrow(): boolean {
  return typeof window !== 'undefined' && typeof window.matchMedia === 'function' && window.matchMedia('(max-width: 640px)').matches;
}

/** カードを開いたときに覆われるところ。パソコンでは左のカード（幅 380px）、スマートフォンでは下のカード（画面の 55%）。 */
function cardCovers(): Obstruction {
  if (typeof window === 'undefined') {
    return { left: 0, bottom: 0 };
  }
  return isNarrow() ? { left: 0, bottom: window.innerHeight * 0.55 } : { left: Math.min(380, window.innerWidth - 32), bottom: 0 };
}

/** AGV がいる、描いているマップの上のパネル（AGV がないか、マップの上にいなければ null）。 */
function panelOnMap(agv: AgvDetail | undefined): PanelId | null {
  return agv?.position.kind === 'onMap' ? agv.position.panel : null;
}

/**
 * 1 全体の様子（マップ）。床のいまの様子を見て、その場で対処する画面。
 * サーバーとのやり取りはしない（受け取ったものを描き、操作を知らせる）。
 */
export function MapPage(props: MapPageProps) {
  const { layout, agvs, equipment, messages, permissions } = props;
  const [drawer, setDrawer] = useState<Drawer>(null);
  // マップの上か一覧の行でマウスを乗せているもの
  const [hovered, setHovered] = useState<ListItemRef | null>(null);
  const unreadCount = messages.filter((m) => m.unread).length;
  // null のあいだは、まだ見ていないメッセージがあれば開いておく（スマートフォンでは、たたんでおく）
  const [railChoice, setRailChoice] = useState<boolean | null>(null);
  const railOpen = railChoice ?? (unreadCount > 0 && !isNarrow());

  const agv = drawer?.kind === 'agv' ? (agvs.find((a) => a.id === drawer.id) ?? null) : null;
  const chosenEquipment = drawer?.kind === 'equipment' ? (equipment.find((e) => e.id === drawer.id) ?? null) : null;
  // 消耗品は ID だけ持ち、描くたびに今の記録から引き直す（動いたら所在が変わり、消えたら「記録にありません」）
  const consumableOf = (id: string): ConsumableHit | null => props.searchConsumables(id).find((c) => c.id === id) ?? null;
  const chosenConsumable = drawer?.kind === 'consumable' ? consumableOf(drawer.id) : null;
  const back = drawer && drawer.kind !== 'list' && drawer.fromList ? () => setDrawer({ kind: 'list' }) : undefined;

  // 消耗品は、ある場所（AGV か、装置かステーション）を、マップで目立たせる
  const located = (ref: ListItemRef | null): ListItemRef | null => (ref?.kind === 'consumable' ? (consumableOf(ref.id)?.at ?? null) : ref);
  // 所在不明や、積んでいる AGV がわからない消耗品は、マップで示さない
  const place = chosenConsumable?.at ?? null;
  const emphasis = located(hovered) ?? place;
  const carrier = place?.kind === 'agv' ? agvs.find((a) => a.id === place.id) : undefined;
  const standing = place?.kind === 'equipment' ? equipment.find((e) => e.id === place.id) : undefined;
  // カードに隠れないように見せるパネル：選んだ AGV・装置・ステーションか、選んだ消耗品のある場所
  const focusPanel = panelOnMap(agv ?? carrier) ?? (chosenEquipment ?? standing)?.panel ?? null;

  const close = () => {
    setDrawer(null);
    setHovered(null);
  };

  useEffect(() => {
    if (!drawer) {
      return undefined;
    }
    const closeOutside = (e: MouseEvent) => {
      if (!clickedInside(e, KEEP_CARD)) {
        setDrawer(null);
        setHovered(null);
      }
    };
    document.addEventListener('click', closeOutside);
    return () => document.removeEventListener('click', closeOutside);
  }, [drawer]);

  const listOpen = drawer?.kind === 'list';

  return (
    <div className="flex min-h-screen flex-col bg-ground font-sans text-graphite">
      <AppHeader
        run={props.run}
        user={props.user}
        current="map"
        mapVersion={props.mapVersion}
        onNavigate={props.onNavigate}
        onChangePassword={props.onChangePassword}
        onLogout={props.onLogout}
        onChooseLanguage={props.onChooseLanguage}
        unreadable={props.unreadable ?? []}
        {...(props.hostLink === undefined ? {} : { hostLink: props.hostLink })}
      />
      <main className="flex min-h-0 flex-1">
        <section aria-label={say({ ja: 'マップ', en: 'Map' })} className="relative min-h-[420px] min-w-0 flex-1 bg-floor">
          <div className="absolute inset-0">
            <MapViewport
              layout={layout}
              agvs={placedAgvs(agvs)}
              unplacedAgvs={unplacedAgvs(agvs)}
              reservedPanels={props.reservedPanels}
              routes={props.routes}
              selectedAgv={agv?.id ?? null}
              highlightedAgv={emphasis?.kind === 'agv' ? emphasis.id : null}
              onSelectAgv={(id) => setDrawer({ kind: 'agv', id, fromList: false })}
              onHighlightAgv={(id) => setHovered(id ? { kind: 'agv', id } : null)}
              equipment={equipment}
              selectedEquipment={chosenEquipment?.id ?? null}
              highlightedEquipment={emphasis?.kind === 'equipment' ? emphasis.id : null}
              onSelectEquipment={(id) => {
                const item = equipment.find((entry) => entry.id === id);
                if (item && (props.user.visible?.has(item.kind === 'station' ? 'viewStation' : 'viewDevices') ?? true)) {
                  setDrawer({ kind: 'equipment', id, fromList: false });
                }
              }}
              onHighlightEquipment={(id) => setHovered(id ? { kind: 'equipment', id } : null)}
              focus={focusPanel ? crossPoint(panelOf(layout, focusPanel), layout.panelSizeMm) : null}
              covered={cardCovers()}
              controls={
                <button
                  type="button"
                  aria-label={say({ ja: '一覧', en: 'List' })}
                  title={say({ ja: '一覧', en: 'List' })}
                  aria-pressed={listOpen}
                  onClick={() => (listOpen ? close() : setDrawer({ kind: 'list' }))}
                  className={`flex size-11 items-center justify-center rounded-lg border border-control-border focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus ${listOpen ? 'bg-graphite text-white' : 'bg-white text-graphite'}`}
                >
                  <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                    <path d="M9 6h11" />
                    <path d="M9 12h11" />
                    <path d="M9 18h11" />
                    <circle cx="4.5" cy="6" r="1.5" />
                    <circle cx="4.5" cy="12" r="1.5" />
                    <circle cx="4.5" cy="18" r="1.5" />
                  </svg>
                </button>
              }
              {...(props.mapViewportSize ? { size: props.mapViewportSize } : {})}
            />
          </div>
          <div data-keep-card="" className="absolute top-3 right-0 max-sm:top-auto max-sm:right-auto max-sm:bottom-0 max-sm:left-1/2 max-sm:-translate-x-1/2">
            <MessageTab open={railOpen} unreadCount={unreadCount} onToggle={() => setRailChoice(!railOpen)} />
          </div>
          <div data-keep-card="" className="absolute right-3 bottom-3 max-sm:bottom-14">
            <RunSwitch run={props.run} blocked={props.runSwitchBlocked} canStart={permissions.has('systemStart')} canStop={permissions.has('systemStop')} onStart={props.onStart} onStop={props.onStop} />
          </div>
        </section>
        {railOpen && (
          <aside
            id="message-rail"
            data-keep-card=""
            className="w-[300px] shrink-0 overflow-y-auto bg-paper border-l border-line max-sm:fixed max-sm:inset-x-0 max-sm:bottom-0 max-sm:z-24 max-sm:h-[55vh] max-sm:w-auto max-sm:animate-sheet-in max-sm:rounded-t-2xl max-sm:border-t max-sm:border-l-0 max-sm:shadow-[0_-6px_20px_rgba(35,38,43,0.18)]"
          >
            <MessageRail messages={messages} onMarkAllSeen={props.onMarkAllSeen} onClose={() => setRailChoice(false)} />
          </aside>
        )}
      </main>
      {drawer && (
        <div
          data-agv-card=""
          className="fixed inset-y-0 left-0 z-25 w-[380px] max-w-[calc(100vw-32px)] animate-drawer-in overflow-y-auto border-r border-line bg-paper shadow-[6px_0_20px_rgba(35,38,43,0.18)] motion-reduce:animate-none max-sm:top-auto max-sm:right-0 max-sm:h-[55vh] max-sm:w-auto max-sm:max-w-none max-sm:animate-sheet-in max-sm:rounded-t-2xl max-sm:border-t max-sm:border-r-0"
        >
          {drawer.kind === 'list' ? (
            <ListPanel
              visible={props.user.visible}
              agvs={agvs}
              equipment={equipment}
              searchConsumables={props.searchConsumables}
              isChargingPanel={(panel) => panelOf(layout, panel).hasChargingPin}
              onSelect={(item) => {
                setHovered(null);
                setDrawer({ ...item, fromList: true });
              }}
              onHighlight={setHovered}
              onClose={close}
            />
          ) : agv ? (
            <AgvCard
              agv={agv}
              onChargingPin={agv.position.kind === 'onMap' && panelOf(layout, agv.position.panel).hasChargingPin}
              permissions={permissions}
              onClose={close}
              onBack={back}
              onEmergencyStop={props.onEmergencyStop}
              onChangeControl={props.onChangeControl}
              onAlarmClear={props.onAlarmClear}
              onPositionReset={props.onPositionReset}
              panels={props.destinations}
              offline={props.offline}
              sending={props.agvSending(agv.id)}
              notice={props.agvNotice(agv.id)}
              manual={
                <ManualPanel
                  permissions={permissions}
                  input={{ operation: agv.operation, activity: agv.manualActivity ?? 'none', heading: agv.position.kind === 'unknown' ? 'unknown' : agv.position.heading }}
                  destinations={props.destinations}
                  onMove={(destination, arrival) => props.onManualMove(agv.id, destination, arrival)}
                  onStep={(step) => props.onManualStep(agv.id, step)}
                  onCarrier={(action) => props.onManualCarrier(agv.id, action)}
                  offline={props.offline}
                />
              }
            />
          ) : chosenEquipment ? (
            <EquipmentCard equipment={chosenEquipment} permissions={permissions} onClose={close} onBack={back} onOpen={props.onOpenEquipment} />
          ) : drawer.kind === 'consumable' ? (
            <ConsumableCard id={drawer.id} consumable={chosenConsumable} onClose={close} onBack={back} onOpen={props.onOpenConsumable} />
          ) : (
            // カードを開いているあいだに、様子から消えた AGV か装置（空の枠を残さない）
            <GoneCard id={drawer.id} onClose={close} onBack={back} />
          )}
        </div>
      )}
    </div>
  );
}
