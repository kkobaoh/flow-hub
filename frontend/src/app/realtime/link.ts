import type { HistoryPage } from '../../features/tool/api/consumableHistory';
import type { CommandResult } from '../../shared/api/postCommand';
import type { AgvId } from '../../features/fleet/agv';
import type { AgvCommand, AgvCommandResult } from '../../features/fleet/api/agvCommands';
import type { AgvsSnapshot } from '../../features/fleet/api/agvSnapshots';
import type { MapSnapshot } from '../../features/routing/api/mapSnapshot';
import type { EquipmentStatusSnapshot } from '../../features/tool/api/equipmentStatus';
import type { TransportsSnapshot } from '../../features/dispatch/api/transportsSnapshot';
import type { ConsumablesSnapshot } from '../../features/tool/api/consumablesSnapshot';
import type { ConfigurationCommand, ConfigurationResult, ConfigurationSnapshot } from '../../features/tool/api/configurationSnapshot';
import type { CarrierHeightOutcome, MapDraftLoad, MapDraftSaveOutcome, MapPublishOutcome } from '../../features/routing/api/mapDraft';
import type { MapDraft } from '../../features/routing/mapEdit';
import type { AgvRegistrationCommand, AgvRegistrationResult, AgvTypeCommand, AgvTypeCommandResult, FleetSnapshot } from '../../features/fleet/api/fleetSnapshot';
import type { InterruptedTransportResult, PermissionRetryResult, TransportCancelResult } from '../../features/dispatch/api/transportCommands';
import type { ConsumableCommand, ConsumableCommandResult } from '../../features/tool/api/consumableCommands';
import type { MessagesSnapshot } from '../../features/alarm/api/messages';
import type { SystemStatusSnapshot } from '../../features/system/systemStatus';
import type { WorkCommand, WorkResult, WorksSnapshot } from '../../features/work/api/worksSnapshot';

/**
 * サーバーとのつながりの様子。
 * - connecting：初めてつなごうとしている（つながるまで、間を空けて試し続ける）。
 * - connected：つながっている。
 * - reconnecting：切れたので、つなぎ直している。
 */
export type ConnectionState = 'connecting' | 'connected' | 'reconnecting';

/** サーバーから届くものを受け取る。 */
/** サーバーから届く様子の種類。 */
export type SnapshotKind = 'systemStatus' | 'agvs' | 'messages' | 'map' | 'equipment' | 'transports' | 'consumables' | 'fleet' | 'configuration' | 'works';

export interface ServerHandlers {
  readonly onConnection: (state: ConnectionState) => void;
  readonly onSystemStatus: (snapshot: SystemStatusSnapshot) => void;
  readonly onAgvs: (snapshot: AgvsSnapshot) => void;
  readonly onMessages: (snapshot: MessagesSnapshot) => void;
  readonly onMap: (snapshot: MapSnapshot) => void;
  readonly onEquipment: (snapshot: EquipmentStatusSnapshot) => void;
  readonly onTransports: (snapshot: TransportsSnapshot) => void;
  readonly onConsumables: (snapshot: ConsumablesSnapshot) => void;
  readonly onFleet: (snapshot: FleetSnapshot) => void;
  readonly onConfiguration: (snapshot: ConfigurationSnapshot) => void;
  readonly onWorks: (snapshot: WorksSnapshot) => void;
  /** 届いた様子の形が正しくなくて、使えなかった（前の様子のまま。画面で「最新ではない」と知らせる）。 */
  readonly onUnreadable: (kind: SnapshotKind) => void;
}

/**
 * 画面とサーバーのつながり（ポート）。本物は SignalR と HTTP（signalRLink.ts）、テストと Storybook は偽物（fakeLink.ts）。
 * - 様子は、サーバーから SignalR で届く（つないだとき、変わったとき）。
 * - 操作は、HTTP の窓口へ送る。
 */
export interface ServerLink {
  /** つないで、届いたものを渡す。返した関数で切る。 */
  connect(handlers: ServerHandlers): () => void;
  /** 運転状態をスタートにする。 */
  startSystem(): Promise<CommandResult>;
  /** 運転状態を停止にする。 */
  stopSystem(): Promise<CommandResult>;
  /** AGV へ操作を送る（応答がなければ、あきらめて failed。やり直さない）。 */
  operateAgv(id: AgvId, command: AgvCommand): Promise<AgvCommandResult>;
  /** 消耗品の操作を送る（ストッカーの設定、出庫、要確認を直す。応答がなければ、あきらめて failed。やり直さない）。 */
  operateConsumables(command: ConsumableCommand): Promise<ConsumableCommandResult>;
  /** 搬送を取りやめる（応答がなければ、あきらめて failed。やり直さない）。 */
  cancelTransport(number: number): Promise<TransportCancelResult>;
  /** 中断した搬送をやり直す（応答がなければ、あきらめて failed。やり直さない）。 */
  retryTransport(number: number): Promise<InterruptedTransportResult>;
  /** 中断した搬送を取りやめる（応答がなければ、あきらめて failed。やり直さない）。 */
  cancelInterruptedTransport(number: number): Promise<InterruptedTransportResult>;
  /** 受け渡しの許可を断った搬送の、許可を頼み直す（応答がなければ、あきらめて failed。やり直さない）。 */
  retryTransferPermission(number: number): Promise<PermissionRetryResult>;
  /** AGV の種類を加える・変える・消す（応答がなければ、あきらめて failed。やり直さない）。 */
  operateAgvTypes(command: AgvTypeCommand): Promise<AgvTypeCommandResult>;
  /** AGV の登録を加える・変える・そろえる・消す（応答がなければ、あきらめて failed。やり直さない）。 */
  operateAgvRegistrations(command: AgvRegistrationCommand): Promise<AgvRegistrationResult>;
  /** 消耗品の構成（加工の種類、品種、入庫の予定）を加える・変える・消す（応答がなければ、あきらめて failed。やり直さない）。 */
  operateConfiguration(command: ConfigurationCommand): Promise<ConfigurationResult>;
  /** ワークに指定し、優先度を変え、手直しする（応答がなければ、あきらめて failed。やり直さない）。 */
  operateWorks(command: WorkCommand): Promise<WorkResult>;
  /** マップの下書きを読む（なければ公開中の版の写し。応答がなければ failed。やり直さない）。 */
  loadMapDraft(): Promise<MapDraftLoad | 'failed'>;
  /** マップの下書きを保存する（読んだときの番号を渡す。応答がなければ failed。やり直さない）。 */
  saveMapDraft(revision: number, draft: MapDraft): Promise<MapDraftSaveOutcome>;
  /** マップの下書きをサーバーで検証し、見つかった問題を返す（検証できなければ、そのことを問題として返す）。 */
  validateMapDraft(draft: MapDraft): Promise<readonly string[]>;
  /** マップの下書きを公開する（読んだときの番号を渡す。応答がなければ failed。やり直さない）。 */
  publishMapDraft(revision: number, draft: MapDraft | null): Promise<MapPublishOutcome>;
  /** 受け渡しパネルのキャリアの高さを入れる（null で設定なし。応答がなければ failed。やり直さない）。 */
  saveCarrierHeight(panel: string, heightMm: number | null): Promise<CarrierHeightOutcome>;
  /** 消耗品のこれまでの動きを、新しいほうから skip 件読み飛ばして読む（応答がなければ failed。やり直さない）。 */
  loadConsumableHistory(id: string, skip: number): Promise<HistoryPage | 'failed'>;
}

/** 操作を送って、応答を待つ長さ。 */
export const COMMAND_TIMEOUT_MS = 10_000;

/** つなぎ直すまでの間（それまでに試した回数 → ミリ秒）。すぐ、2秒、5秒、そのあとは 10 秒ごとに、ずっと続ける。 */
export function retryDelayMs(previousRetryCount: number): number {
  const delays = [0, 2000, 5000];
  return delays[previousRetryCount] ?? 10_000;
}
