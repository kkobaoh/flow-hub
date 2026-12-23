import type { HistoryPage } from '../../features/tool/api/consumableHistory';
import type { DiscardedConsumable } from '../../features/tool/api/discardedConsumable';
import type { RunCommandResult } from '../../features/system/api/runCommands';
import type { AgvId } from '../../features/fleet/agv';
import type { AgvCommand, AgvCommandResult } from '../../features/fleet/api/agvCommands';
import type { ConfigurationCommand, ConfigurationResult } from '../../features/tool/api/configurationSnapshot';
import type { CarrierHeightOutcome, MapDraftLoad, MapDraftSaveOutcome, MapPublishOutcome } from '../../features/routing/api/mapDraft';
import type { MapDraft } from '../../features/routing/mapEdit';
import type { AgvRegistrationCommand, AgvRegistrationResult, AgvTypeCommand, AgvTypeCommandResult } from '../../features/fleet/api/fleetSnapshot';
import type { HeldCancelResult, InterruptedTransportResult, PermissionRetryResult, TransportCancelResult } from '../../features/dispatch/api/transportCommands';
import type { ConsumableCommand, ConsumableCommandResult } from '../../features/tool/api/consumableCommands';
import type { WorkCommand, WorkResult } from '../../features/work/api/worksSnapshot';
import type { ContainerCommand, ContainerResult } from '../../features/tool/api/containers';
import type { SnapshotReceiver } from './snapshotKinds';

/**
 * サーバーとのつながりの様子。
 * - connecting：初めてつなごうとしている（つながるまで、間を空けて試し続ける）。
 * - connected：つながっている。
 * - reconnecting：切れたので、つなぎ直している。
 */
export type ConnectionState = 'connecting' | 'connected' | 'reconnecting';

export type { SnapshotKind } from './snapshotKinds';

/**
 * サーバーから届くものを受け取る。つながりの様子と、様子の種類ごとの受け取り口（onSystemStatus、onAgvs …。
 * 種類は snapshotKinds.ts の表）と、使えなかった様子の知らせ。
 */
export type ServerHandlers = SnapshotReceiver & {
  readonly onConnection: (state: ConnectionState) => void;
};

/**
 * 画面とサーバーのつながり（ポート）。本物は SignalR と HTTP（signalRLink.ts）、テストと Storybook は偽物（fakeLink.ts）。
 * - 様子は、サーバーから SignalR で届く（つないだとき、変わったとき）。
 * - 操作は、HTTP の窓口へ送る。
 */
export interface ServerLink {
  /** つないで、届いたものを渡す。返した関数で切る。 */
  connect(handlers: ServerHandlers): () => void;
  /** 運転状態をスタートにする。 */
  startSystem(): Promise<RunCommandResult>;
  /** 運転状態を停止にする。 */
  stopSystem(): Promise<RunCommandResult>;
  /** AGV へ操作を送る（応答がなければ、あきらめて failed。やり直さない）。 */
  operateAgv(id: AgvId, command: AgvCommand): Promise<AgvCommandResult>;
  /** 消耗品の操作を送る（ストッカーの設定（読んだときの版を添える）、出庫、要確認を直す。応答がなければ、あきらめて failed。やり直さない）。 */
  operateConsumables(command: ConsumableCommand): Promise<ConsumableCommandResult>;
  /** 搬送を取りやめる（応答がなければ、あきらめて failed。やり直さない）。 */
  cancelTransport(number: number): Promise<TransportCancelResult>;
  /** 中断した搬送をやり直す（応答がなければ、あきらめて failed。やり直さない）。 */
  retryTransport(number: number): Promise<InterruptedTransportResult>;
  /** 中断した搬送を取りやめる（応答がなければ、あきらめて failed。やり直さない）。 */
  cancelInterruptedTransport(number: number): Promise<InterruptedTransportResult>;
  /** 待たせている上位の頼み（まだ搬送になっていない）を、コマンド ID で取りやめる（応答がなければ、あきらめて failed。やり直さない）。 */
  cancelHeldRequest(commandId: string): Promise<HeldCancelResult>;
  /** 受け渡しの許可を断った搬送の、許可を頼み直す（応答がなければ、あきらめて failed。やり直さない）。 */
  retryTransferPermission(number: number): Promise<PermissionRetryResult>;
  /**
   * AGV の種類を加える・変える・消す（revision は AGV の種類の読んだときの版。ほかの人が先に保存していたら stale。
   * 応答がなければ、あきらめて failed。やり直さない）。
   */
  operateAgvTypes(command: AgvTypeCommand, revision: string): Promise<AgvTypeCommandResult>;
  /**
   * AGV の登録を加える・変える・そろえる・消す（revision は AGV の登録の読んだときの版。ほかの人が先に保存していたら stale。
   * 応答がなければ、あきらめて failed。やり直さない）。
   */
  operateAgvRegistrations(command: AgvRegistrationCommand, revision: string): Promise<AgvRegistrationResult>;
  /**
   * 消耗品の構成（加工の種類、品種、入庫の予定）を加える・変える・消す（revision はそのタブの読んだときの版。ほかの人が先に保存していたら stale。
   * 応答がなければ、あきらめて failed。やり直さない）。
   */
  operateConfiguration(command: ConfigurationCommand, revision: string): Promise<ConfigurationResult>;
  /** ワークに指定し、優先度を変え、手直しする（応答がなければ、あきらめて failed。やり直さない）。 */
  operateWorks(command: WorkCommand): Promise<WorkResult>;
  /** 消耗品の入れ物の所在を直し、取り除いたにする（消耗品のスタンダード。応答がなければ、あきらめて failed。やり直さない）。 */
  operateContainers(command: ContainerCommand): Promise<ContainerResult>;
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
  /** その ID の「廃棄した」記録を読む（応答がなければ failed。やり直さない）。 */
  loadDiscardedConsumable(id: string): Promise<DiscardedConsumable | 'notFound' | 'failed'>;
  /** ログインした人が、メッセージをどこまで見たか（番号）を読む（まだなければ 0。応答がなければ failed。やり直さない）。 */
  loadSeenMessages(): Promise<number | 'failed'>;
  /** メッセージをどこまで見たかを、その番号まで進めて残す。残した番号を返す（応答がなければ failed。やり直さない）。 */
  markMessagesSeen(upTo: number): Promise<number | 'failed'>;
}

/** 操作を送って、応答を待つ長さ。 */
export const COMMAND_TIMEOUT_MS = 10_000;

/** つなぎ直すまでの間（それまでに試した回数 → ミリ秒）。すぐ、2秒、5秒、そのあとは 10 秒ごとに、ずっと続ける。 */
export function retryDelayMs(previousRetryCount: number): number {
  const delays = [0, 2000, 5000];
  return delays[previousRetryCount] ?? 10_000;
}
