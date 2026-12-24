import { DefaultHttpClient, HttpError, type HttpRequest, HttpTransportType, HubConnectionBuilder, LogLevel, NullLogger } from '@microsoft/signalr';
import { observeScreenStatus } from '../../shared/api/screenSession';
import { sendRunCommand } from '../../features/system/api/runCommands';
import { retryDelayMs, type ServerHandlers, type ServerLink } from './link';
import { COMMAND_TIMEOUT_MS } from '../../shared/api/postCommand';
import { deliverSnapshot, snapshotKinds } from './snapshotKinds';
import { sendAgvCommand } from '../../features/fleet/api/agvCommands';
import { sendConfigurationCommand } from '../../features/tool/api/configurationSnapshot';
import { sendWorkCommand } from '../../features/work/api/worksSnapshot';
import { sendContainerCommand } from '../../features/tool/api/containers';
import { loadMapDraft, publishMapDraft, saveCarrierHeight, saveMapDraft, validateMapDraft } from '../../features/routing/api/mapDraft';
import { sendAgvRegistrationCommand, sendAgvTypeCommand } from '../../features/fleet/api/fleetSnapshot';
import { sendCancelHeldRequest, sendCancelInterruptedTransport, sendCancelTransport, sendRetryTransferPermission, sendRetryTransport } from '../../features/dispatch/api/transportCommands';
import { sendConsumableCommand } from '../../features/tool/api/consumableCommands';
import { loadConsumableHistory } from '../../features/tool/api/consumableHistory';
import { loadDiscardedConsumable } from '../../features/tool/api/discardedConsumable';
import { loadSeenMessages, markMessagesSeen } from '../../features/alarm/api/seenMessages';

/**
 * 本物のつながり。SignalR のハブ（/hubs/screen）で様子を受け取り、操作は HTTP の窓口へ送る。
 * 切れたら、間を空けてずっとつなぎ直す。初めてつなぐときに失敗しても、同じように試し続ける。
 * @param baseUrl サーバーの場所。開発用のサーバー（Vite）では、プロキシを通すので空にする。
 */
export function createSignalRLink(baseUrl = ''): ServerLink {
  return {
    connect: (handlers) => connect(baseUrl, handlers),
    startSystem: () => sendRunCommand(baseUrl, 'start', COMMAND_TIMEOUT_MS),
    stopSystem: () => sendRunCommand(baseUrl, 'stop', COMMAND_TIMEOUT_MS),
    operateAgv: (id, command) => sendAgvCommand(baseUrl, id, command, COMMAND_TIMEOUT_MS),
    operateConsumables: (command) => sendConsumableCommand(baseUrl, command, COMMAND_TIMEOUT_MS),
    cancelTransport: (number) => sendCancelTransport(baseUrl, number, COMMAND_TIMEOUT_MS),
    retryTransport: (number) => sendRetryTransport(baseUrl, number, COMMAND_TIMEOUT_MS),
    cancelInterruptedTransport: (number) => sendCancelInterruptedTransport(baseUrl, number, COMMAND_TIMEOUT_MS),
    cancelHeldRequest: (commandId) => sendCancelHeldRequest(baseUrl, commandId, COMMAND_TIMEOUT_MS),
    retryTransferPermission: (number) => sendRetryTransferPermission(baseUrl, number, COMMAND_TIMEOUT_MS),
    operateAgvTypes: (command, revision) => sendAgvTypeCommand(baseUrl, command, revision, COMMAND_TIMEOUT_MS),
    operateAgvRegistrations: (command, revision) => sendAgvRegistrationCommand(baseUrl, command, revision, COMMAND_TIMEOUT_MS),
    operateConfiguration: (command, revision) => sendConfigurationCommand(baseUrl, command, revision, COMMAND_TIMEOUT_MS),
    operateWorks: (command) => sendWorkCommand(baseUrl, command, COMMAND_TIMEOUT_MS),
    operateContainers: (command) => sendContainerCommand(baseUrl, command, COMMAND_TIMEOUT_MS),
    loadMapDraft: () => loadMapDraft(baseUrl, COMMAND_TIMEOUT_MS),
    saveMapDraft: (revision, draft) => saveMapDraft(baseUrl, revision, draft, COMMAND_TIMEOUT_MS),
    validateMapDraft: (draft) => validateMapDraft(baseUrl, draft, COMMAND_TIMEOUT_MS),
    publishMapDraft: (revision, draft) => publishMapDraft(baseUrl, revision, draft, COMMAND_TIMEOUT_MS),
    saveCarrierHeight: (panel, heightMm) => saveCarrierHeight(baseUrl, panel, heightMm, COMMAND_TIMEOUT_MS),
    loadConsumableHistory: (id, skip) => loadConsumableHistory(baseUrl, id, skip, COMMAND_TIMEOUT_MS),
    loadDiscardedConsumable: (id) => loadDiscardedConsumable(baseUrl, id, COMMAND_TIMEOUT_MS),
    loadSeenMessages: () => loadSeenMessages(baseUrl, COMMAND_TIMEOUT_MS),
    markMessagesSeen: (upTo) => markMessagesSeen(baseUrl, upTo, COMMAND_TIMEOUT_MS),
  };
}

// ネゴシエーションだけでなく、接続済みのロングポーリングの応答でも失効を検出する。
class ScreenHubHttpClient extends DefaultHttpClient {
  override async send(request: HttpRequest) {
    try {
      return await super.send(request);
    } catch (error) {
      if (error instanceof HttpError) observeScreenStatus(error.statusCode);
      throw error;
    }
  }
}

function connect(baseUrl: string, handlers: ServerHandlers): () => void {
  const connection = new HubConnectionBuilder()
    .withUrl(`${baseUrl}/hubs/screen`, { transport: HttpTransportType.LongPolling, httpClient: new ScreenHubHttpClient(NullLogger.instance) })
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (context) => retryDelayMs(context.previousRetryCount) })
    .configureLogging(LogLevel.Warning)
    .build();
  let closed = false;
  let timer: ReturnType<typeof setTimeout> | undefined;

  const start = (attempt: number) => {
    connection.start().then(
      () => {
        if (!closed) {
          handlers.onConnection('connected');
        }
      },
      (error: unknown) => {
        if (closed) {
          return;
        }
        console.warn('サーバーとつなげませんでした。間を空けて、つなぎ直します。', error);
        timer = setTimeout(() => start(attempt + 1), retryDelayMs(attempt + 1));
      },
    );
  };

  // 種類の名前で受け取る（サーバーの ScreenFeed の …Method と同じ名前）。形の正しくない様子は使わず、今の様子のままにし、最新ではないことを画面で知らせる
  for (const kind of snapshotKinds) {
    connection.on(kind, (value: unknown) => deliverSnapshot(handlers, kind, value));
  }
  connection.onreconnecting(() => handlers.onConnection('reconnecting'));
  connection.onreconnected(() => handlers.onConnection('connected'));
  connection.onclose(() => {
    // 自動のつなぎ直しはずっと続けるので、ここに来るのは、こちらから切ったときか、つなぎ直しが止まったときだけ
    if (!closed) {
      handlers.onConnection('reconnecting');
      start(0);
    }
  });

  handlers.onConnection('connecting');
  // つなぎ始めは、ひと呼吸おく。描いてすぐ消された（React の StrictMode など）ときに、交渉の途中で切らないため
  timer = setTimeout(() => start(0), 0);

  return () => {
    closed = true;
    clearTimeout(timer);
    void connection.stop();
  };
}
