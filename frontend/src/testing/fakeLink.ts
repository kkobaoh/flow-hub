import type { HistoryPage } from '../features/tool/api/consumableHistory';
import type { RunCommandResult } from '../features/system/api/runCommands';
import type { ConnectionState, ServerHandlers, ServerLink, SnapshotKind } from '../app/realtime/link';
import type { AgvId } from '../features/fleet/agv';
import { handlerName, snapshotHandler, snapshotKinds, type SnapshotTypes } from '../app/realtime/snapshotKinds';
import type { AgvCommand, AgvCommandResult } from '../features/fleet/api/agvCommands';
import type { ConfigurationCommand, ConfigurationResult } from '../features/tool/api/configurationSnapshot';
import type { MapDraftLoad, MapDraftSaveOutcome, MapPublishOutcome } from '../features/routing/api/mapDraft';
import type { MapDraft } from '../features/routing/mapEdit';
import { demoMapDraft } from '../app/demo/demo';
import type { AgvRegistrationCommand, AgvRegistrationResult, AgvTypeCommand, AgvTypeCommandResult } from '../features/fleet/api/fleetSnapshot';
import type { HeldCancelResult, InterruptedTransportResult, PermissionRetryResult, TransportCancelResult } from '../features/dispatch/api/transportCommands';
import type { ConsumableCommand, ConsumableCommandResult } from '../features/tool/api/consumableCommands';
import type { SystemStatusSnapshot } from '../features/system/api/systemStatusSnapshot';
import type { WorkCommand, WorkResult } from '../features/work/api/worksSnapshot';
import type { ContainerCommand, ContainerResult } from '../features/tool/api/containers';

type Command = 'start' | 'stop';

/** 種類ごとに、様子が届いたことにする関数（emitSystemStatus、emitAgvs …。種類は snapshotKinds.ts の表）。 */
type SnapshotEmitters = { readonly [K in SnapshotKind as `emit${Capitalize<K>}`]: (snapshot: SnapshotTypes[K]) => void };

const emitterName = (kind: SnapshotKind) => `emit${handlerName(kind).slice('on'.length)}`;

/** つないだときに、すぐ送る様子（運転状態だけは status の名前。ServerView と同じ）。 */
type InitialSnapshots = { readonly status?: SystemStatusSnapshot } & { readonly [K in Exclude<SnapshotKind, 'systemStatus'>]?: SnapshotTypes[K] };

/** 上位と連携していないサーバーの様子（つないだときに送るものに hostLink がなければ、これを送る）。 */
const INTEGRATED: SnapshotTypes['hostLink'] = { version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'notLinked', workHost: 'none', stoppedBy: 'none', workLinked: false, consumableLinked: false, workCellLinked: false, sendsReports: false };

const initialOf = (initial: InitialSnapshots, kind: SnapshotKind): SnapshotTypes[SnapshotKind] | undefined =>
  kind === 'systemStatus' ? initial.status : kind === 'hostLink' ? (initial.hostLink ?? INTEGRATED) : initial[kind];

/** テストと Storybook で使う、偽物のつながり。届くものを手で送り、送られた操作を覚える。 */
export interface FakeLink extends ServerLink, SnapshotEmitters {
  /** 送られた操作。 */
  readonly sent: readonly Command[];
  /** AGV へ送られた操作。 */
  readonly agvCommands: readonly { readonly id: AgvId; readonly command: AgvCommand }[];
  /** AGV への操作の結果を決める（既定は accepted）。holdResponses で止めておける。 */
  respondToAgv(result: AgvCommandResult): void;
  /** 消耗品へ送られた操作。 */
  readonly consumableCommands: readonly ConsumableCommand[];
  /** 消耗品の操作の結果を決める（既定は、受け付けたときの結果）。holdResponses で止めておける。 */
  respondToConsumables(result: ConsumableCommandResult): void;
  /** 今つないでいるか。 */
  readonly connected: boolean;
  /** 操作の結果を決める（既定は ok）。 */
  respondWith(result: RunCommandResult): void;
  /** 操作の結果を、release を呼ぶまで返さずにおく。 */
  holdResponses(): void;
  /** 返さずにおいた操作の結果を返す。 */
  release(): void;
  emitConnection(state: ConnectionState): void;
  /** ワークへ送られた操作。 */
  readonly workCommands: readonly WorkCommand[];
  /** ワークの操作の結果を決める（既定は saved）。 */
  respondToWorks(result: WorkResult): void;
  /** 入れ物へ送られた操作（消耗品のスタンダード）。 */
  readonly containerCommands: readonly ContainerCommand[];
  /** 入れ物の操作の結果を決める（既定は、受け付けたときの結果）。 */
  respondToContainers(result: ContainerResult): void;
  /** 形の正しくない様子が届いたことにする。 */
  emitUnreadable(kind: SnapshotKind): void;
  /** 消耗品の構成へ送られた操作。 */
  readonly configurationCommands: readonly ConfigurationCommand[];
  /** 設定の保存（消耗品の構成、AGV の種類、AGV の登録）に添えられた版（送られた順）。 */
  readonly settingRevisions: readonly string[];
  /** 消耗品の構成の操作の結果を決める（既定は saved）。 */
  respondToConfiguration(result: ConfigurationResult): void;
  /** 保存を頼まれたマップの下書き（読んだときの番号と、中身）。 */
  readonly savedMapDrafts: readonly { readonly revision: number; readonly draft: MapDraft }[];
  /** マップの下書きを読んだときの答えを決める（既定は、番号 0 の見本の下書き）。 */
  respondToMapDraftLoad(result: MapDraftLoad | 'failed'): void;
  /** マップの下書きを保存したときの答えを決める（既定は、番号を1つ進めて saved）。 */
  respondToMapDraftSave(result: MapDraftSaveOutcome): void;
  /** 検証を頼まれたマップの下書き。 */
  readonly validatedMapDrafts: readonly MapDraft[];
  /** マップの下書きを検証したときの問題を決める（既定は、問題なし）。 */
  respondToMapDraftValidation(problems: readonly string[]): void;
  /** 公開を頼まれたマップの下書き（読んだときの番号と、中身）。 */
  readonly publishedMapDrafts: readonly { readonly revision: number; readonly draft: MapDraft | null }[];
  /** マップの下書きを公開したときの答えを決める（既定は、版2として published）。 */
  respondToMapPublish(result: MapPublishOutcome): void;
  /** 入れるよう頼まれたキャリアの高さ。 */
  readonly savedCarrierHeights: readonly { readonly panel: string; readonly heightMm: number | null }[];
  /** AGV の種類へ送られた操作。 */
  readonly agvTypeCommands: readonly AgvTypeCommand[];
  /** AGV の種類の操作の結果を決める（既定は、受け付けたときの結果）。 */
  respondToAgvTypes(result: AgvTypeCommandResult): void;
  /** AGV の登録へ送られた操作。 */
  readonly agvRegistrationCommands: readonly AgvRegistrationCommand[];
  /** AGV の登録の操作の結果を決める（既定は、受け付けたときの結果）。 */
  respondToAgvRegistrations(result: AgvRegistrationResult): void;
  /** 取りやめを頼まれた搬送（頼まれた順）。 */
  readonly canceledTransports: readonly number[];
  /** やり直した中断した搬送（送った順）。 */
  readonly retriedTransports: readonly number[];
  /** 許可を頼み直した搬送の番号。 */
  readonly permissionRetriedTransports: readonly number[];
  /** 取りやめた中断した搬送（送った順）。 */
  readonly canceledInterruptedTransports: readonly number[];
  /** 中断した搬送のやり直し・取りやめに返す結果を決める。 */
  respondToInterrupted(result: InterruptedTransportResult): void;
  /** 取りやめを頼まれた、待たせている上位の頼みのコマンド ID（頼まれた順）。 */
  readonly canceledHeldRequests: readonly string[];
  /** 待たせている上位の頼みの取りやめに返す結果を決める（既定は canceled）。 */
  respondToHeldCancel(result: HeldCancelResult): void;
  /** 取りやめの結果を決める（既定は canceled）。holdResponses で止めておける。 */
  respondToCancel(result: TransportCancelResult): void;
  /** 読むよう頼まれた、これまでの動き（消耗品の ID と、読み飛ばす件数）。 */
  readonly historyRequests: readonly { readonly id: string; readonly skip: number }[];
  /** これまでの動きを読んだときの答えを決める（既定は、記録なし）。 */
  respondToHistory(result: HistoryPage | 'failed'): void;
  /** サーバーに残っている、どこまで見たか（読んだときの答え。既定は 0）を決める。 */
  respondToSeen(upTo: number | 'failed'): void;
  /** 進めるよう頼まれた、どこまで見たか（頼まれた順）。 */
  readonly seenMarks: readonly number[];
}

/**
 * 偽物のつながりを作る。
 * @param initial つないだときに、すぐ送るもの（Storybook で、つながった形を見るため）。
 *   上位との連携（hostLink）は、渡さなければ「連携していない」を送る（本物のサーバーは、つないだときに必ず送るため）。
 */
export function createFakeLink(initial?: { readonly connection: ConnectionState } & InitialSnapshots): FakeLink {
  let handlers: ServerHandlers | null = null;
  let result: RunCommandResult = 'ok';
  let holding = false;
  let held: (() => void)[] = [];
  const sent: Command[] = [];
  const agvCommands: { id: AgvId; command: AgvCommand }[] = [];
  let agvResult: AgvCommandResult = 'accepted';
  const consumableCommands: ConsumableCommand[] = [];
  const canceledTransports: number[] = [];
  const retriedTransports: number[] = [];
  const permissionRetriedTransports: number[] = [];
  const canceledInterruptedTransports: number[] = [];
  let interruptedResult: InterruptedTransportResult = 'resumed';
  const canceledHeldRequests: string[] = [];
  let heldCancelResult: HeldCancelResult = 'canceled';
  const agvTypeCommands: AgvTypeCommand[] = [];
  let agvTypeResult: AgvTypeCommandResult | null = null;
  const agvRegistrationCommands: AgvRegistrationCommand[] = [];
  let agvRegistrationResult: AgvRegistrationResult | null = null;
  let cancelResult: TransportCancelResult = 'canceled';
  let consumableResult: ConsumableCommandResult | null = null;
  const historyRequests: { id: string; skip: number }[] = [];
  let historyResult: HistoryPage | 'failed' = { entries: [], hasMore: false };
  let seen: number | 'failed' = 0;
  const seenMarks: number[] = [];
  const accepted = { stockerSetting: 'saved', ship: 'requested', cancelShipment: 'canceled', correct: 'corrected', designate: 'designated', cancelDesignation: 'canceled', register: 'saved', edit: 'saved', delete: 'saved', resetReplenishment: 'reset', resolvePlaceCheck: 'resolved' } as const;

  const send = (command: Command): Promise<RunCommandResult> => {
    sent.push(command);
    const answer = result;
    if (!holding) {
      return Promise.resolve(answer);
    }
    return new Promise((resolve) => held.push(() => resolve(answer)));
  };

  const operate = (id: AgvId, command: AgvCommand): Promise<AgvCommandResult> => {
    agvCommands.push({ id, command });
    const answer = agvResult;
    if (!holding) {
      return Promise.resolve(answer);
    }
    return new Promise((resolve) => held.push(() => resolve(answer)));
  };

  const configurationCommands: ConfigurationCommand[] = [];
  const settingRevisions: string[] = [];
  const workCommands: WorkCommand[] = [];
  const savedMapDrafts: { revision: number; draft: MapDraft }[] = [];
  let mapDraftLoad: MapDraftLoad | 'failed' = { revision: 0, savedAt: null, publishedVersion: 1, draft: demoMapDraft, heights: {} };
  const savedCarrierHeights: { panel: string; heightMm: number | null }[] = [];
  let mapDraftSave: MapDraftSaveOutcome | null = null;
  const validatedMapDrafts: MapDraft[] = [];
  let mapDraftProblems: readonly string[] = [];
  const publishedMapDrafts: { revision: number; draft: MapDraft | null }[] = [];
  let mapPublish: MapPublishOutcome = { result: 'published', version: 2, agvs: [] };
  let configurationResult: ConfigurationResult = 'saved';
  let workResult: WorkResult = 'saved';
  const containerCommands: ContainerCommand[] = [];
  let containerResult: ContainerResult | null = null;

  const emitters = Object.fromEntries(
    snapshotKinds.map((kind) => [emitterName(kind), (snapshot: never) => handlers && snapshotHandler(handlers, kind)(snapshot)]),
  ) as unknown as SnapshotEmitters;

  const operateConsumables = (command: ConsumableCommand): Promise<ConsumableCommandResult> => {
    consumableCommands.push(command);
    const answer = consumableResult ?? accepted[command.kind];
    if (!holding) {
      return Promise.resolve(answer);
    }
    return new Promise((resolve) => held.push(() => resolve(answer)));
  };

  return {
    sent,
    agvCommands,
    consumableCommands,
    canceledTransports,
    retriedTransports,
    permissionRetriedTransports,
    canceledInterruptedTransports,
    agvTypeCommands,
    agvRegistrationCommands,
    respondToAgvRegistrations(next) {
      agvRegistrationResult = next;
    },
    operateAgvRegistrations(command, revision) {
      agvRegistrationCommands.push(command);
      settingRevisions.push(revision);
      const answer = agvRegistrationResult ?? (command.kind === 'delete' ? 'deleted' : 'saved');
      if (!holding) {
        return Promise.resolve(answer);
      }
      return new Promise((resolve) => held.push(() => resolve(answer)));
    },
    respondToAgvTypes(next) {
      agvTypeResult = next;
    },
    operateAgvTypes(command, revision) {
      agvTypeCommands.push(command);
      settingRevisions.push(revision);
      const answer = agvTypeResult ?? (command.kind === 'delete' ? 'deleted' : 'saved');
      if (!holding) {
        return Promise.resolve(answer);
      }
      return new Promise((resolve) => held.push(() => resolve(answer)));
    },
    respondToCancel(next) {
      cancelResult = next;
    },
    cancelTransport(number) {
      canceledTransports.push(number);
      const answer = cancelResult;
      if (!holding) {
        return Promise.resolve(answer);
      }
      return new Promise((resolve) => held.push(() => resolve(answer)));
    },
    respondToInterrupted(next) {
      interruptedResult = next;
    },
    retryTransport(number) {
      retriedTransports.push(number);
      return Promise.resolve(interruptedResult);
    },
    retryTransferPermission(number) {
      permissionRetriedTransports.push(number);
      return Promise.resolve<PermissionRetryResult>({ kind: 'granted' });
    },
    cancelInterruptedTransport(number) {
      canceledInterruptedTransports.push(number);
      return Promise.resolve(interruptedResult);
    },
    canceledHeldRequests,
    respondToHeldCancel(next) {
      heldCancelResult = next;
    },
    cancelHeldRequest(commandId) {
      canceledHeldRequests.push(commandId);
      return Promise.resolve(heldCancelResult);
    },
    respondToConsumables(next) {
      consumableResult = next;
    },
    configurationCommands,
    settingRevisions,
    savedMapDrafts,
    respondToMapDraftLoad(next) {
      mapDraftLoad = next;
    },
    respondToMapDraftSave(next) {
      mapDraftSave = next;
    },
    loadMapDraft: () => Promise.resolve(mapDraftLoad),
    historyRequests,
    respondToHistory(next) {
      historyResult = next;
    },
    loadConsumableHistory(id, skip) {
      historyRequests.push({ id, skip });
      return Promise.resolve(historyResult);
    },
    loadDiscardedConsumable: () => Promise.resolve('notFound'),
    seenMarks,
    respondToSeen(next) {
      seen = next;
    },
    loadSeenMessages: () => Promise.resolve(seen),
    markMessagesSeen(upTo) {
      seenMarks.push(upTo);
      // サーバーと同じく、前より小さければ戻さない
      seen = seen === 'failed' ? upTo : Math.max(seen, upTo);
      return Promise.resolve(seen);
    },
    savedCarrierHeights,
    saveCarrierHeight(panel, heightMm) {
      savedCarrierHeights.push({ panel, heightMm });
      return Promise.resolve({ result: 'saved', height: heightMm === null ? null : { heightMm, source: 'manual', at: new Date('2026-11-26T09:00:00Z') } });
    },
    publishedMapDrafts,
    respondToMapPublish(next) {
      mapPublish = next;
    },
    publishMapDraft(revision, draft) {
      publishedMapDrafts.push({ revision, draft });
      return Promise.resolve(mapPublish);
    },
    validatedMapDrafts,
    respondToMapDraftValidation(next) {
      mapDraftProblems = next;
    },
    validateMapDraft(draft) {
      validatedMapDrafts.push(draft);
      return Promise.resolve(mapDraftProblems);
    },
    saveMapDraft(revision, draft) {
      savedMapDrafts.push({ revision, draft });
      return Promise.resolve(mapDraftSave ?? { result: 'saved', revision: revision + 1 });
    },
    respondToConfiguration(next) {
      configurationResult = next;
    },
    workCommands,
    respondToWorks(next) {
      workResult = next;
    },
    operateWorks(command) {
      workCommands.push(command);
      const answer = workResult;
      if (!holding) {
        return Promise.resolve(answer);
      }
      return new Promise((resolve) => held.push(() => resolve(answer)));
    },
    containerCommands,
    respondToContainers(next) {
      containerResult = next;
    },
    operateContainers(command) {
      containerCommands.push(command);
      return Promise.resolve(containerResult ?? (command.kind === 'place' ? 'corrected' : 'saved'));
    },
    operateConfiguration(command, revision) {
      configurationCommands.push(command);
      settingRevisions.push(revision);
      const answer = configurationResult;
      if (!holding) {
        return Promise.resolve(answer);
      }
      return new Promise((resolve) => held.push(() => resolve(answer)));
    },
    operateConsumables,
    respondToAgv(next) {
      agvResult = next;
    },
    operateAgv: operate,
    get connected() {
      return handlers !== null;
    },
    connect(h) {
      handlers = h;
      if (initial) {
        h.onConnection(initial.connection);
        for (const kind of snapshotKinds) {
          const snapshot = initialOf(initial, kind);
          if (snapshot) {
            snapshotHandler(h, kind)(snapshot as never);
          }
        }
      }
      return () => {
        if (handlers === h) {
          handlers = null;
        }
      };
    },
    startSystem: () => send('start'),
    stopSystem: () => send('stop'),
    respondWith(next) {
      result = next;
    },
    holdResponses() {
      holding = true;
    },
    release() {
      holding = false;
      const pending = held;
      held = [];
      pending.forEach((resolve) => resolve());
    },
    emitConnection(state) {
      handlers?.onConnection(state);
    },
    ...emitters,
    emitUnreadable(kind) {
      handlers?.onUnreadable(kind);
    },
  };
}
