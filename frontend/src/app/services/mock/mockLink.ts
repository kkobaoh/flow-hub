import type { LocalizedText } from '../../../shared/i18n/language';
import { isAbnormal, sendWorkCommand, type WorkCommand, type WorkResult } from '../../../features/work/api/worksSnapshot';
import { holdsCarrierHeight } from '../../../features/routing/model';
import { correctable, sendContainerCommand, type ContainerCommand, type ContainerResult } from '../../../features/tool/api/containers';
import { type ServerHandlers, type ServerLink } from '../../realtime/link';
import { COMMAND_TIMEOUT_MS } from '../../../shared/api/postCommand';
import { jsonResponse, type LocalServer } from '../../../shared/api/serverTarget';
import { sendRunCommand } from '../../../features/system/api/runCommands';
import { sendAgvCommand, type AgvCommand, type AgvCommandResult } from '../../../features/fleet/api/agvCommands';
import { sendConsumableCommand, type ConsumableCommand, type ConsumableCommandResult } from '../../../features/tool/api/consumableCommands';
import {
  sendCancelHeldRequest, sendCancelInterruptedTransport, sendCancelTransport, sendRetryTransferPermission, sendRetryTransport,
  type HeldCancelResult, type InterruptedTransportResult, type PermissionRetryResult, type TransportCancelResult,
} from '../../../features/dispatch/api/transportCommands';
import {
  sendAgvRegistrationCommand, sendAgvTypeCommand, type AgvRegistrationCommand, type AgvRegistrationResult, type AgvTypeCommand, type AgvTypeCommandResult,
} from '../../../features/fleet/api/fleetSnapshot';
import {
  loadMapDraft, publishMapDraft, saveCarrierHeight, saveMapDraft, toWireDraft, validateMapDraft, type CarrierHeight, type MapPublishOutcome,
} from '../../../features/routing/api/mapDraft';
import { loadConsumableHistory } from '../../../features/tool/api/consumableHistory';
import { loadDiscardedConsumable } from '../../../features/tool/api/discardedConsumable';
import { loadSeenMessages, markMessagesSeen } from '../../../features/alarm/api/seenMessages';
import type { MapDraft } from '../../../features/routing/mapEdit';
import type { ConsumableData } from '../../../features/tool/api/consumablesSnapshot';
import type { ConsumableLocation } from '../../../features/tool/consumables';
import { demoValidate } from '../../demo/demo';
import { deliverSnapshot, snapshotKinds, type SnapshotKind } from '../../realtime/snapshotKinds';
import { deviceBusy, snapshotsOf, stationBusy, asAgvId, upstreamDesignationOf, screenDesignationOf } from './mockSnapshots';
import { createMockWorld, hasPanel, revisionOf, type MockWorld, type SettingsTab } from './mockWorld';
import {
  type ConfigurationCommand,
  type ConfigurationResult,
  type ConfigurationTab,
  sendConfigurationCommand,
} from '../../../features/tool/api/configurationSnapshot';

/**
 * サーバーなしで画面を動かすつながり（standalone）。操作は、画面の中だけの世界（{@link MockWorld}）を変え、
 * 変わったら、サーバーと同じ形の様子（JSON）を、番号を進めてすべて送り直す。読み込み直すと、元の見本に戻る。
 */
export function createMockLink(world: MockWorld = createMockWorld()): ServerLink {
  const listeners = new Set<ServerHandlers>();
  let version = 0;
  let seenUpTo = 0;

  /**
   * 今の様子を、番号を進めて送る。本物と同じく、サーバーと同じ形の JSON を作り、種類ごとの parse… に通して渡す
   * （形が読めなければ、本物と同じく「最新ではない」と知らせる）。
   */
  const publish = () => {
    version += 1;
    // 文字にして読み直し、サーバーから届くのと同じ、ただの JSON にする（日時は文字列）
    const snapshots = JSON.parse(JSON.stringify(snapshotsOf(world, version))) as Record<SnapshotKind, unknown>;
    for (const h of listeners) {
      for (const kind of snapshotKinds) {
        deliverSnapshot(h, kind, snapshots[kind]);
      }
    }
  };

  /** 世界を変えて、受け付けたなら様子を送り直す。変えた結果を返す。 */
  const changeNow = <T>(operation: () => T, accepted: (result: T) => boolean): T => {
    const result = operation();
    if (accepted(result)) {
      publish();
    }
    return result;
  };

  /**
   * 見本のサーバー：頼まれたら世界を変え（受け付けたなら様子を送り直し）、結果を、本物のサーバーと同じ形の答えにして返す
   * （R4。答えは、本物と同じ送る関数・読み方に通す）。
   */
  const serve = <T>(operation: () => T, accepted: (result: T) => boolean, answer: (result: T) => Response = resultResponse as (result: T) => Response): LocalServer =>
    () => answer(changeNow(operation, accepted));

  /**
   * 設定を保存する（サーバーの SettingsRevisions と同じ決まり）。読んだときの版が今の版と違えば、何も変えずに stale。
   * 変えたら（changed）、そのタブの版を進めてから様子を送り直す。
   */
  const saveSetting = <T extends string>(tab: SettingsTab, revision: string, operation: () => T, changed: (result: T) => boolean, accepted: (result: T) => boolean = changed): LocalServer =>
    serve<T | 'stale'>(() => {
      if (revision !== revisionOf(world, tab)) {
        return 'stale';
      }
      const result = operation();
      if (changed(result)) {
        world.revisions[tab] = (world.revisions[tab] ?? 0) + 1;
      }
      return result;
    }, (r) => r !== 'stale' && accepted(r));

  /** 見本のデータを変えたことを、メッセージで知らせる。 */
  const notice = (title: LocalizedText) => {
    world.messages.push({ sequence: world.nextMessage++, at: world.clock(), title, detail: { ja: '画面の中だけの見本のデータです。', en: 'This is sample data kept only in this screen.' } });
  };

  return {
    connect(handlers) {
      listeners.add(handlers);
      handlers.onConnection('connected');
      publish();
      return () => listeners.delete(handlers);
    },
    startSystem: () => sendRunCommand(serve(() => { switchRun(world, true); return 'started'; }, () => true), 'start', TIMEOUT_MS),
    stopSystem: () => sendRunCommand(serve(() => { switchRun(world, false); return 'stopped'; }, () => true, () => jsonResponse({})), 'stop', TIMEOUT_MS),
    operateAgv: (id, command) => sendAgvCommand(serve(() => operateAgv(world, id, command), (r) => r === 'accepted'), id, command, TIMEOUT_MS),
    operateConsumables: (command) => {
      const accepted = (r: ConsumableCommandResult) => !['notAtStation', 'notNeedingCheck', 'notDesignatable', 'alreadyRegistered', 'notFound', 'notEditable', 'slotTaken', 'noPlateAtPlace', 'exceedsSlots', 'inAssignedTransport', 'alreadyRequested', 'notWaiting'].includes(r);
      const server = command.kind === 'stockerSetting'
        ? saveSetting('stocker', command.revision, () => operateConsumables(world, command), (r) => r === 'saved', accepted)
        : serve(() => operateConsumables(world, command), accepted);
      return sendConsumableCommand(server, command, TIMEOUT_MS);
    },
    cancelTransport: (number) => sendCancelTransport(
      serve(
        (): TransportCancelResult => {
          const transport = world.transports.find((t) => t.id === number);
          if (transport === undefined) {
            return 'notCancelable';
          }
          world.transports = world.transports.filter((t) => t !== transport);
          notice({ ja: `搬送 ${number} を取りやめました`, en: `Transport ${number} canceled` });
          return 'canceled';
        },
        (r) => r === 'canceled',
      ), number, TIMEOUT_MS),
    retryTransport: (number) => sendRetryTransport(
      serve(
        (): InterruptedTransportResult => {
          const transport = world.transports.find((t) => t.id === number);
          if (transport === undefined || (transport.stage !== 'interrupted' && transport.stage !== 'interruptedDuringTransfer')) {
            return 'notInterrupted';
          }
          // 上位の頼みの搬送は、サーバーと同じく、やり直しを断る（何も変えない。取りやめは受ける）
          if (transport.hostRequested) {
            return 'hostRequested';
          }
          if (transport.notReady !== null) {
            return 'agvNotReady';
          }
          if (transport.stage === 'interruptedDuringTransfer') {
            return 'cannotRetryDuringTransfer';
          }
          world.transports = world.transports.map((t) => (t === transport ? { ...t, stage: 'movingToSource' } : t));
          return 'resumed';
        },
        (r) => r === 'resumed',
      ), number, TIMEOUT_MS),
    retryTransferPermission: (number) => sendRetryTransferPermission(
      serve(
        (): PermissionRetryResult => {
          const transport = world.transports.find((t) => t.id === number);
          if (transport?.refusal == null) {
            return { kind: 'notRefused' };
          }
          if (!world.running) {
            return { kind: 'notNow', reason: 'systemStopped' };
          }
          world.transports = world.transports.map((t) => (t === transport ? { ...t, refusal: null } : t));
          notice({ ja: `搬送 ${number} の受け渡しの許可を出しました`, en: `Transfer for transport ${number} permitted` });
          return { kind: 'granted' };
        },
        (r) => r.kind === 'granted',
        (r) => (r.kind === 'notNow' ? jsonResponse({ result: r.kind, reason: r.reason }) : jsonResponse({ result: r.kind })),
      ), number, TIMEOUT_MS),
    cancelInterruptedTransport: (number) => sendCancelInterruptedTransport(
      serve(
        (): InterruptedTransportResult => {
          const transport = world.transports.find((t) => t.id === number);
          if (transport === undefined || (transport.stage !== 'interrupted' && transport.stage !== 'interruptedDuringTransfer')) {
            return 'notInterrupted';
          }
          if (transport.notReady !== null) {
            return 'agvNotReady';
          }
          world.transports = world.transports.filter((t) => t !== transport);
          notice({ ja: `中断した搬送 ${number} を取りやめました`, en: `Interrupted transport ${number} canceled` });
          return 'canceled';
        },
        (r) => r === 'canceled',
      ), number, TIMEOUT_MS),
    cancelHeldRequest: (commandId) => sendCancelHeldRequest(
      serve(
        (): HeldCancelResult => {
          // 見本は、搬送を進めないので、「もう待っていない」（notHeld）は起きない。待っている一覧にない頼みは、知らない頼み
          const request = world.workWatch.waiting.find((w) => w.commandId === commandId);
          if (request === undefined) {
            return 'unknownCommand';
          }
          world.workWatch = { ...world.workWatch, waiting: world.workWatch.waiting.filter((w) => w !== request) };
          notice({ ja: `上位の頼み ${commandId} を取りやめました`, en: `Host request ${commandId} canceled` });
          return 'canceled';
        },
        (r) => r === 'canceled',
      ), commandId, TIMEOUT_MS),
    operateAgvTypes: (command, revision) =>
      sendAgvTypeCommand(saveSetting('agvType', revision, () => operateAgvTypes(world, command), (r) => r === 'saved' || r === 'deleted'), command, revision, TIMEOUT_MS),
    operateAgvRegistrations: (command, revision) =>
      sendAgvRegistrationCommand(saveSetting('agv', revision, () => operateAgvRegistrations(world, command), (r) => r === 'saved' || r === 'deleted'), command, revision, TIMEOUT_MS),
    operateConfiguration: (command, revision) =>
      sendConfigurationCommand(saveSetting(configurationTabOf(command), revision, () => operateConfiguration(world, command), (r) => r === 'saved'), command, revision, TIMEOUT_MS),
    operateWorks: (command) =>
      sendWorkCommand(serve(() => operateWorks(world, command), (r) => r === 'saved' || r === 'designated' || r === 'corrected' || r === 'accepted'), command, TIMEOUT_MS),
    operateContainers: (command) => sendContainerCommand(serve(() => operateContainers(world, command), (r) => r === 'saved' || r === 'corrected'), command, TIMEOUT_MS),
    // 見本では、これまでの動きを記録しない
    loadConsumableHistory: (id, skip) => loadConsumableHistory(() => jsonResponse({ entries: [], hasMore: false }), id, skip, TIMEOUT_MS),
    // 見本では、廃棄品を排出しない
    loadDiscardedConsumable: (id) => loadDiscardedConsumable(() => jsonResponse({ result: 'notFound' }), id, TIMEOUT_MS),
    // 見本では、どこまで見たかを、画面を開いているあいだだけ覚える（サーバーと同じく、戻さない）
    loadSeenMessages: () => loadSeenMessages(() => jsonResponse({ seenUpTo }), TIMEOUT_MS),
    markMessagesSeen: (upTo) =>
      markMessagesSeen(() => {
        seenUpTo = Math.max(seenUpTo, upTo);
        return jsonResponse({ seenUpTo });
      }, upTo, TIMEOUT_MS),
    loadMapDraft: () =>
      loadMapDraft(() => jsonResponse({
        revision: world.draft.revision,
        savedAt: world.draft.savedAt?.toISOString() ?? null,
        publishedVersion: world.map.version,
        draft: toWireDraft(world.draft.draft ?? { layout: world.map.layout, outlines: { ...world.map.outlines } }),
        heights: Object.entries(world.heights).map(([panel, h]) => heightView(panel, h)),
      }), TIMEOUT_MS),
    saveMapDraft: (revision, draft) =>
      saveMapDraft(() => {
        if (revision !== world.draft.revision) {
          return jsonResponse({ result: 'stale', revision: world.draft.revision });
        }
        world.draft = { revision: revision + 1, savedAt: world.clock(), draft };
        return jsonResponse({ result: 'saved', revision: world.draft.revision });
      }, revision, draft, TIMEOUT_MS),
    validateMapDraft: (draft) => validateMapDraft(() => jsonResponse({ problems: validate(world, draft) }), draft, TIMEOUT_MS),
    publishMapDraft: (revision, draft) =>
      publishMapDraft(serve(() => publishMap(world, revision, draft), (r) => r.result === 'published', publishedResponse), revision, draft, TIMEOUT_MS),
    saveCarrierHeight: (panel, heightMm) =>
      saveCarrierHeight(() => {
        if (!world.map.layout.panels.some((p) => p.id === panel && holdsCarrierHeight(p.type))) {
          return jsonResponse({ result: 'notTransferPanel', height: null });
        }
        if (heightMm === null) {
          delete world.heights[panel];
          return jsonResponse({ result: 'saved', height: null });
        }
        const height = { heightMm, source: 'manual' as const, at: world.clock() };
        world.heights[panel] = height;
        return jsonResponse({ result: 'saved', height: heightView(panel, height) });
      }, panel, heightMm, TIMEOUT_MS),
  };
}

/** 見本の答えを待つ長さ（見本はすぐ答えるので、本物と同じ長さで足りる）。 */
const TIMEOUT_MS = COMMAND_TIMEOUT_MS;

/**
 * 見本の世界の結果を、本物のサーバーと同じ形の答えにする：断り（invalid は 400、forbidden は 403）、
 * 今の状態では受け付けない（refused は 200 の notAllowed）、ほかは 200 の `{ "result": … }`。
 */
function resultResponse(result: string): Response {
  switch (result) {
    case 'invalid':
      return jsonResponse({}, 400);
    case 'forbidden':
      return jsonResponse({}, 403);
    case 'refused':
      return jsonResponse({ result: 'notAllowed' });
    default:
      return jsonResponse({ result });
  }
}

/** サーバーと同じ形の、キャリアの高さ（MapDraftEndpoints の HeightView）。 */
function heightView(panel: string, height: CarrierHeight): Record<string, unknown> {
  return { panel, heightMm: height.heightMm, source: height.source, setAt: height.at.toISOString() };
}

/** 見本のマップを公開した結果（検証の問題は、サーバーと同じに、言語ごとの文で返す）。 */
type MockPublishOutcome = Exclude<MapPublishOutcome, { readonly result: 'problems' }> | { readonly result: 'problems'; readonly problems: readonly LocalizedText[] };

/** サーバーと同じ形の、公開の答え（problems と agvs は、いつも並び）。 */
function publishedResponse(outcome: MockPublishOutcome): Response {
  switch (outcome.result) {
    case 'published':
      return jsonResponse({ result: 'published', version: outcome.version, problems: [], agvs: outcome.agvs });
    case 'agvMoving':
      return jsonResponse({ result: 'agvMoving', version: 0, problems: [], agvs: outcome.agvs });
    case 'problems':
      return jsonResponse({ result: 'problems', version: 0, problems: outcome.problems, agvs: [] });
    case 'noSavedDraft':
    case 'stale':
    case 'running':
      return jsonResponse({ result: outcome.result, version: 0, problems: [], agvs: [] });
    default:
      return resultResponse(outcome.result);
  }
}

function operateAgv(world: MockWorld, id: string, command: AgvCommand): AgvCommandResult {
  const index = world.agvs.findIndex((a) => a.id === id);
  const agv = world.agvs[index];
  if (agv === undefined) {
    return 'refused';
  }
  const update = (patch: Partial<typeof agv>) => {
    world.agvs[index] = { ...agv, ...patch };
  };
  switch (command.kind) {
    case 'emergencyStop':
      update({ state: 'emergencyStopped' });
      return 'accepted';
    case 'alarmClear':
      update({ state: agv.panel === null ? 'unregistered' : 'idle' });
      return 'accepted';
    case 'positionReset':
      update({ panel: command.position.panel, heading: command.position.heading, state: 'idle', reservedPanels: [command.position.panel] });
      return 'accepted';
    case 'control':
      if (command.position !== null) {
        update({ control: command.status, panel: command.position.panel, heading: command.position.heading, state: 'idle', reservedPanels: [command.position.panel] });
      } else {
        update({ control: command.status });
      }
      return 'accepted';
    case 'manualMove':
      if (agv.panel === command.destination) {
        return 'alreadyThere';
      }
      // 走る動きは真似ず、行き先に着いたことにする
      update({ panel: command.destination, heading: command.arrival ?? agv.heading, reservedPanels: [command.destination] });
      return 'accepted';
    case 'manualStep':
    case 'manualCarrier':
      return 'accepted';
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}


function operateConsumables(world: MockWorld, command: ConsumableCommand): ConsumableCommandResult {
  const find = (id: string) => world.consumables.find((c) => c.id === id);
  const replace = (id: string, patch: Partial<ConsumableData>) => {
    world.consumables = world.consumables.map((c) => (c.id === id ? { ...c, ...patch } : c));
  };
  const processTypeOf = (variety: string) => {
    const kind = world.varieties.find((v) => v.name === variety)?.kind;
    return world.kinds.find((k) => k.id === kind)?.setup?.processKind ?? null;
  };
  const slotTaken = (location: ConsumableLocation, except: string | null) =>
    location.kind === 'slot' &&
    world.consumables.some((c) => c.id !== except && c.location.kind === 'slot' && c.location.device === location.device && c.location.stocker === location.stocker && c.location.slot === location.slot);
  switch (command.kind) {
    case 'stockerSetting': {
      const device = world.devices.find((d) => d.id === command.device);
      if (device === undefined) {
        return 'failed';
      }
      if (command.counts.reduce((sum, c) => sum + c.count, 0) > device.slots.reduce((a, b) => a + b, 0)) {
        return 'exceedsSlots';
      }
      device.setting = Object.fromEntries(command.counts.map((c) => [c.variety, c.count]));
      device.priorities = Object.fromEntries(command.counts.flatMap((c) => (c.priority === null ? [] : [[c.variety, c.priority]])));
      return 'saved';
    }
    case 'ship': {
      const c = find(command.consumable);
      if (c === undefined || c.location.kind !== 'station') {
        return 'notAtStation';
      }
      world.consumables = world.consumables.filter((x) => x !== c); // 出したことにする
      return 'requested';
    }
    case 'cancelShipment': {
      const c = find(command.consumable);
      if (c === undefined || !c.shipping) {
        return 'notRequested';
      }
      world.consumables = world.consumables.map((x) => (x === c ? { ...c, shipping: false } : x));
      return 'canceled';
    }
    case 'correct': {
      const c = find(command.consumable);
      if (c === undefined || c.checkReason === null) {
        return 'notNeedingCheck';
      }
      replace(c.id, { variety: command.variety, processType: processTypeOf(command.variety), condition: command.condition, checkReason: null });
      return 'corrected';
    }
    case 'designate': {
      const c = find(command.consumable);
      if (c === undefined || c.location.kind !== 'station' || c.condition !== 'new' || c.checkReason !== null || c.reservation !== null || c.designation !== null) {
        return 'notDesignatable';
      }
      replace(c.id, { designation: { device: command.device, assigned: false } });
      return 'designated';
    }
    case 'cancelDesignation':
      replace(command.consumable, { designation: null });
      return 'canceled';
    case 'register': {
      if (find(command.record.id) !== undefined) {
        return 'alreadyRegistered';
      }
      if (slotTaken(command.record.location, null)) {
        return 'slotTaken';
      }
      if (command.record.location.kind === 'plate') {
        return 'noPlateAtPlace'; // 見本の現場には、プレートを置いた置き場所がない
      }
      world.consumables = [
        ...world.consumables,
        {
          id: command.record.id,
          variety: command.record.variety,
          processType: processTypeOf(command.record.variety),
          condition: command.record.condition,
          location: command.record.location,
          checkReason: null,
          reservation: null,
          designation: null,
          shipping: false,
        },
      ];
      if (command.record.location.kind === 'station') {
        world.arrivedAt[command.record.id] = world.clock();
      }
      return 'saved';
    }
    case 'edit': {
      if (find(command.record.id) === undefined) {
        return 'notFound';
      }
      if (slotTaken(command.record.location, command.record.id)) {
        return 'slotTaken';
      }
      if (command.record.location.kind === 'plate') {
        return 'noPlateAtPlace';
      }
      replace(command.record.id, {
        variety: command.record.variety,
        processType: processTypeOf(command.record.variety),
        condition: command.record.condition,
        location: command.record.location,
        checkReason: null,
        reservation: null,
        designation: null,
      });
      return 'saved';
    }
    case 'delete':
      if (find(command.consumable) === undefined) {
        return 'notFound';
      }
      world.consumables = world.consumables.filter((c) => c.id !== command.consumable);
      return 'saved';
    case 'resetReplenishment':
      return 'notWaiting'; // 見本のサーバーは補充を頼まないので、待っている品種はない
    case 'resolvePlaceCheck':
      return 'notNeedingCheck'; // 見本のサーバーはプレートを運ばないので、確かめてくださいの置き場所はない
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

function operateAgvTypes(world: MockWorld, command: AgvTypeCommand): AgvTypeCommandResult {
  switch (command.kind) {
    case 'add':
      if (world.agvTypes.some((t) => t.id === command.type.id)) {
        return 'idTaken';
      }
      if (world.agvTypes.some((t) => t.name === command.type.name)) {
        return 'nameTaken';
      }
      world.agvTypes = [...world.agvTypes, command.type];
      return 'saved';
    case 'edit':
      if (!world.agvTypes.some((t) => t.id === command.type.id)) {
        return 'notFound';
      }
      if (world.agvTypes.some((t) => t.id !== command.type.id && t.name === command.type.name)) {
        return 'nameTaken';
      }
      world.agvTypes = world.agvTypes.map((t) => (t.id === command.type.id ? command.type : t));
      return 'saved';
    case 'delete':
      if (!world.agvTypes.some((t) => t.id === command.id)) {
        return 'notFound';
      }
      if (world.agvEntries.some((e) => e.type === command.id)) {
        return 'inUse';
      }
      world.agvTypes = world.agvTypes.filter((t) => t.id !== command.id);
      return 'deleted';
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

function operateAgvRegistrations(world: MockWorld, command: AgvRegistrationCommand): AgvRegistrationResult {
  const entry = world.agvEntries.find((e) => e.id === command.id);
  const control = world.agvs.find((a) => a.id === command.id)?.control;
  switch (command.kind) {
    case 'add':
      if (entry !== undefined) {
        return 'idTaken';
      }
      world.agvEntries = [...world.agvEntries, { id: asAgvId(command.id), type: command.type, carrier: command.carrier, registration: 'both' }];
      world.agvs = [
        ...world.agvs,
        { id: command.id, panel: null, heading: null, state: 'unregistered', control: 'detached', carrierMoving: false, batteryPercent: null, reservedPanels: [], route: [], transport: null, manual: 'none' },
      ];
      return 'saved';
    case 'change':
    case 'align':
      if (entry === undefined) {
        return 'notFound';
      }
      if (control !== undefined && control !== 'detached') {
        return 'notDetached';
      }
      world.agvEntries = world.agvEntries.map((e) =>
        e.id === command.id ? { ...e, type: command.type ?? e.type, carrier: command.carrier ?? e.carrier, registration: 'both' } : e,
      );
      return 'saved';
    case 'delete':
      if (entry === undefined) {
        return 'notFound';
      }
      if (control !== undefined && control !== 'detached') {
        return 'notDetached';
      }
      world.agvEntries = world.agvEntries.filter((e) => e.id !== command.id);
      world.agvs = world.agvs.filter((a) => a.id !== command.id);
      return 'deleted';
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/** ワークの操作（見本なので、形の確かめはしない）。 */
/**
 * 入れ物の現場の操作（消耗品のスタンダード）。サーバーと同じく、所在を直せるのは所在不明か AGV の中の入れ物だけで、
 * 直す先は登録にあるステーションか装置だけ。取り除いたら、記録から外す。
 */
function operateContainers(world: MockWorld, command: ContainerCommand): ContainerResult {
  const target = world.containers.find((c) => c.id === command.container);
  if (target === undefined) {
    return 'notFound';
  }
  switch (command.kind) {
    case 'remove':
      world.containers = world.containers.filter((c) => c !== target);
      return 'saved';
    case 'place': {
      if (!correctable(target.place)) {
        return 'notCorrectable';
      }
      const known = command.place.kind === 'station' ? world.stations.some((s) => s.id === command.place.serialNumber) : world.devices.some((d) => d.id === command.place.serialNumber);
      if (!known) {
        return 'placeNotRegistered';
      }
      world.containers = world.containers.map((c) => (c === target ? { ...c, place: { ...command.place } } : c));
      return 'corrected';
    }
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/** 画面から運転を切り替える。上位とつなぐインテグレーテッドでは、画面で止めたことも残す（上位からは、スタートできなくなる）。 */
function switchRun(world: MockWorld, running: boolean): void {
  world.running = running;
  if (world.hostLink.workHost === 'linked') {
    world.hostLink = { ...world.hostLink, stoppedBy: running ? 'none' : 'screen' };
  }
}

function operateWorks(world: MockWorld, command: WorkCommand): WorkResult {
  const work = world.works.find((w) => w.id === command.work);
  if (work === undefined) {
    return 'notFound';
  }
  const others = world.works.filter((w) => w.id !== command.work);
  // ワークの搬送が上位と連携しているときは、サーバーと同じく、上位の役割の操作を断る（何も変えない）
  if (world.hostLink.workMode !== 'integrated' && (command.kind === 'designate' || command.kind === 'priority' || command.kind === 'retryProcessing')) {
    return 'hostRole';
  }
  switch (command.kind) {
    case 'designate':
      if (work.designation !== null) {
        return 'alreadyDesignated';
      }
      if (screenDesignationOf(world) === 'byHost') {
        return 'hostRole';
      }
      world.works = [...others, { ...work, designation: { recipe: command.recipe, size: command.size, priority: command.priority, completedSteps: 0, totalSteps: world.recipes.find((r) => r.id === command.recipe)?.steps.length ?? 0 } }];
      return 'designated';
    case 'priority':
      if (work.designation === null) {
        return 'notDesignated';
      }
      world.works = [...others, { ...work, designation: { ...work.designation, priority: command.priority } }];
      return 'saved';
    case 'rename':
      if (!work.temporary) {
        return 'notTemporary';
      }
      if (others.some((w) => w.id === command.id)) {
        return 'alreadyRegistered';
      }
      world.works = [...others, { ...work, id: command.id, temporary: false }];
      return 'saved';
    case 'remove':
      world.works = others;
      return 'saved';
    case 'location':
      if (!isAbnormal(work)) {
        return 'notAbnormal';
      }
      world.works = [
        ...others,
        {
          ...work,
          location: command.place.kind === 'loader' ? { kind: 'loader', loader: command.place.loader } : { kind: 'device', device: command.place.device, phase: command.place.phase },
          designation: work.designation === null ? null : { ...work.designation, completedSteps: command.completedSteps },
        },
      ];
      return 'corrected';
    case 'place':
      // 上位と連携しているときの、所在だけの手直し（装置の上は「加工中」として持つ）
      if (!isAbnormal(work)) {
        return 'notAbnormal';
      }
      world.works = [
        ...others,
        { ...work, location: command.place.kind === 'loader' ? { kind: 'loader', loader: command.place.serialNumber } : { kind: 'device', device: command.place.serialNumber, phase: 'processing' } },
      ];
      return 'corrected';
    case 'retryProcessing':
      if (work.location.kind !== 'device' || work.location.phase !== 'needsCheck') {
        return 'notNeedsCheck';
      }
      world.works = [...others, { ...work, location: { ...work.location, phase: 'processing' } }];
      return 'accepted';
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/** 上位の役割の設定（レシピ、入庫の指定をするもと）。ワークの搬送が上位と連携しているときは、サーバーと同じく断る。 */
const HOST_ROLE_SETTINGS: ReadonlySet<ConfigurationCommand['kind']> = new Set(['addRecipe', 'editRecipe', 'deleteRecipe', 'setDesignationSource']);

/** 消耗品の構成の操作が、どのタブの設定か（サーバーの SettingsRevisions の、保存の口とタブの表と同じ）。 */
function configurationTabOf(command: ConfigurationCommand): ConfigurationTab {
  switch (command.kind) {
    case 'addProcessKind':
    case 'deleteProcessKind':
      return 'process';
    case 'editKind':
      return 'kind';
    case 'addPlateType':
    case 'editPlateType':
    case 'deletePlateType':
    case 'setPlateCarrier':
      return 'plate';
    case 'addVariety':
    case 'editVariety':
    case 'deleteVariety':
    case 'addId':
    case 'removeId':
      return 'variety';
    case 'addDevice':
    case 'editDevice':
    case 'deleteDevice':
      return 'device';
    case 'addStation':
    case 'editStation':
    case 'deleteStation':
    case 'setStationSelection':
      return 'station';
    case 'addDeviceWork':
    case 'editDeviceWork':
    case 'deleteDeviceWork':
    case 'setWorkCarrier':
      return 'deviceWork';
    case 'addLoader':
    case 'editLoader':
    case 'deleteLoader':
      return 'loader';
    case 'addRecipe':
    case 'editRecipe':
    case 'deleteRecipe':
    case 'setDesignationSource':
      return 'recipe';
    case 'addWorkSize':
    case 'deleteWorkSize':
      return 'workSize';
    case 'addFrameType':
    case 'deleteFrameType':
      return 'frameType';
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

function operateConfiguration(world: MockWorld, command: ConfigurationCommand): ConfigurationResult {
  if (world.hostLink.workMode !== 'integrated' && HOST_ROLE_SETTINGS.has(command.kind)) {
    return 'hostRole';
  }
  const variety = (name: string) => world.varieties.find((v) => v.name === name);
  const varietyInUse = (name: string) => world.consumables.some((c) => c.variety === name) || world.devices.some((d) => (d.setting[name] ?? 0) > 0);
  const panelFree = (panel: string, self: string) =>
    hasPanel(world, panel) && ![...world.devices, ...world.stations, ...world.loaders].some((e) => e.id !== self && e.panel === panel);
  switch (command.kind) {
    case 'addProcessKind':
      if (world.processKinds.some((k) => k.name === command.name)) {
        return 'alreadyRegistered';
      }
      world.processKinds = [...world.processKinds, { name: command.name }];
      return 'saved';
    case 'deleteProcessKind':
      if (!world.processKinds.some((k) => k.name === command.name)) {
        return 'notFound';
      }
      if (world.kinds.some((k) => k.setup?.processKind === command.name)) {
        return 'inUse';
      }
      world.processKinds = world.processKinds.filter((k) => k.name !== command.name);
      return 'saved';
    case 'addWorkSize':
    case 'addFrameType': {
      const names = command.kind === 'addWorkSize' ? world.workSizes : world.frameTypes;
      if (names.includes(command.name)) {
        return 'alreadyRegistered';
      }
      names.push(command.name);
      return 'saved';
    }
    case 'deleteWorkSize':
    case 'deleteFrameType': {
      const names = command.kind === 'deleteWorkSize' ? world.workSizes : world.frameTypes;
      const index = names.indexOf(command.name);
      if (index < 0) {
        return 'notFound';
      }
      if (command.kind === 'deleteWorkSize' && world.works.some((w) => w.designation?.size === command.name)) {
        return 'inUse';
      }
      names.splice(index, 1);
      return 'saved';
    }
    case 'addLoader': {
      if (world.loaders.some((l) => l.id === command.loader.id)) {
        return 'alreadyRegistered';
      }
      if (!panelFree(command.loader.panel, command.loader.id)) {
        return 'panelUnavailable';
      }
      const { id, panel, kind, ...setting } = command.loader;
      world.loaders = [...world.loaders, { id, panel, kind: kind === '' ? id.slice(0, 2) : kind, setting }];
      return 'saved';
    }
    case 'editLoader': {
      const before = world.loaders.find((l) => l.id === command.loader.id);
      if (before === undefined) {
        return 'notFound';
      }
      if (before.panel !== command.loader.panel && !panelFree(command.loader.panel, command.loader.id)) {
        return 'panelUnavailable';
      }
      const { id, panel, kind, ...setting } = command.loader;
      world.loaders = world.loaders.map((l) => (l.id === id ? { id, panel, kind: kind === '' ? before.kind : kind, setting } : l));
      return 'saved';
    }
    case 'deleteLoader':
      if (!world.loaders.some((l) => l.id === command.id)) {
        return 'notFound';
      }
      world.loaders = world.loaders.filter((l) => l.id !== command.id);
      return 'saved';
    case 'addRecipe':
      if (world.recipes.some((r) => r.id === command.recipe.id)) {
        return 'alreadyRegistered';
      }
      world.recipes = [...world.recipes, command.recipe];
      return 'saved';
    case 'editRecipe':
      if (!world.recipes.some((r) => r.id === command.recipe.id)) {
        return 'notFound';
      }
      world.recipes = world.recipes.map((r) => (r.id === command.recipe.id ? command.recipe : r));
      return 'saved';
    case 'deleteRecipe':
      if (!world.recipes.some((r) => r.id === command.id)) {
        return 'notFound';
      }
      world.recipes = world.recipes.filter((r) => r.id !== command.id);
      return 'saved';
    case 'addDeviceWork':
      if (world.deviceWorkSettings.some((w) => w.device === command.setting.device)) {
        return 'alreadyRegistered';
      }
      if (!world.devices.some((d) => d.id === command.setting.device)) {
        return 'notFound';
      }
      world.deviceWorkSettings = [...world.deviceWorkSettings, command.setting];
      return 'saved';
    case 'editDeviceWork': {
      const device = command.setting.device;
      if (!world.deviceWorkSettings.some((w) => w.device === device)) {
        return 'notFound';
      }
      world.deviceWorkSettings = [...world.deviceWorkSettings.filter((w) => w.device !== device), command.setting];
      return 'saved';
    }
    case 'deleteDeviceWork':
      if (!world.deviceWorkSettings.some((w) => w.device === command.device)) {
        return 'notFound';
      }
      world.deviceWorkSettings = world.deviceWorkSettings.filter((w) => w.device !== command.device);
      return 'saved';
    case 'editKind': {
      const kind = world.kinds.find((k) => k.id === command.consumableKind);
      if (kind === undefined || !world.processKinds.some((p) => p.name === command.setup.processKind)) {
        return 'notFound';
      }
      const setup = command.setup;
      if (setup.carriage === 'plate' && !world.plateTypes.some((p) => p.id === setup.plate)) {
        return 'notFound';
      }
      if (kind.setup !== null && kind.setup.processKind !== command.setup.processKind && world.varieties.some((v) => v.kind === kind.id)) {
        return 'inUse';
      }
      kind.setup = { ...setup };
      return 'saved';
    }
    case 'addPlateType':
      if (world.plateTypes.some((p) => p.id === command.id)) {
        return 'alreadyRegistered';
      }
      world.plateTypes = [...world.plateTypes, { id: command.id, capacity: command.capacity }];
      return 'saved';
    case 'editPlateType': {
      const plate = world.plateTypes.find((p) => p.id === command.id);
      if (plate === undefined) {
        return 'notFound';
      }
      plate.capacity = command.capacity;
      return 'saved';
    }
    case 'deletePlateType':
      if (!world.plateTypes.some((p) => p.id === command.id)) {
        return 'notFound';
      }
      if (world.kinds.some((k) => k.setup?.carriage === 'plate' && k.setup.plate === command.id)) {
        return 'inUse';
      }
      world.plateTypes = world.plateTypes.filter((p) => p.id !== command.id);
      return 'saved';
    case 'setPlateCarrier':
      world.plateCarrier = command.carrier;
      return 'saved';
    case 'setWorkCarrier':
      world.workCarriers[command.form] = command.carrier;
      return 'saved';
    case 'setDesignationSource':
      // 上位とつながないインテグレーテッドでは、サーバーと同じく「上位」にするのを断る（何も変えない）
      if (command.source === 'upstream' && upstreamDesignationOf(world) === 'noHostLink') {
        return 'noHostLink';
      }
      world.workDesignationSource = command.source;
      return 'saved';
    case 'addVariety':
      if (variety(command.name) !== undefined) {
        return 'alreadyRegistered';
      }
      if ((world.kinds.find((k) => k.id === command.consumableKind)?.setup ?? null) === null) {
        return 'notFound';
      }
      world.varieties = [...world.varieties, { name: command.name, kind: command.consumableKind, expected: [] }];
      return 'saved';
    case 'editVariety':
      if (variety(command.name) === undefined) {
        return 'notFound';
      }
      if ((world.kinds.find((k) => k.id === command.consumableKind)?.setup ?? null) === null) {
        return 'notFound';
      }
      if (variety(command.name)!.kind !== command.consumableKind && varietyInUse(command.name)) {
        return 'inUse';
      }
      world.varieties = world.varieties.map((v) => (v.name === command.name ? { ...v, kind: command.consumableKind } : v));
      return 'saved';
    case 'deleteVariety':
      if (variety(command.name) === undefined) {
        return 'notFound';
      }
      if (varietyInUse(command.name)) {
        return 'inUse';
      }
      world.varieties = world.varieties.filter((v) => v.name !== command.name);
      return 'saved';
    case 'addId': {
      const target = variety(command.variety);
      if (target === undefined) {
        return 'notFound';
      }
      if (world.varieties.some((v) => v.expected.includes(command.id)) || world.consumables.some((c) => c.id === command.id)) {
        return 'alreadyRegistered';
      }
      target.expected = [...target.expected, command.id];
      return 'saved';
    }
    case 'removeId': {
      const owner = world.varieties.find((v) => v.expected.includes(command.id));
      if (owner === undefined) {
        return 'notFound';
      }
      owner.expected = owner.expected.filter((i) => i !== command.id);
      return 'saved';
    }
    case 'addDevice':
      if (world.devices.some((d) => d.id === command.device.id)) {
        return 'alreadyRegistered';
      }
      if (!panelFree(command.device.panel, command.device.id)) {
        return 'panelUnavailable';
      }
      world.devices = [...world.devices, { id: command.device.id, panel: command.device.panel, slots: [...command.device.slots], setting: {}, ranks: command.device.slotRanks.map((r) => ({ ...r })), platePlaces: command.device.platePlaces, kind: command.device.kind }];
      return 'saved';
    case 'editDevice': {
      const device = world.devices.find((d) => d.id === command.device.id);
      if (device === undefined) {
        return 'notFound';
      }
      if (device.panel !== command.device.panel && (deviceBusy(world, device.id) || !panelFree(command.device.panel, device.id))) {
        return deviceBusy(world, device.id) ? 'inUse' : 'panelUnavailable';
      }
      device.panel = command.device.panel;
      device.slots = [...command.device.slots];
      device.ranks = command.device.slotRanks.map((r) => ({ ...r }));
      return 'saved';
    }
    case 'deleteDevice':
      if (deviceBusy(world, command.id) || world.deviceWorkSettings.some((w) => w.device === command.id)) {
        return 'inUse';
      }
      world.devices = world.devices.filter((d) => d.id !== command.id);
      return 'saved';
    case 'addStation':
      if (world.stations.some((s) => s.id === command.station.id)) {
        return 'alreadyRegistered';
      }
      if (!panelFree(command.station.panel, command.station.id)) {
        return 'panelUnavailable';
      }
      world.stations = [...world.stations, { ...command.station, kinds: [...command.station.kinds] }];
      return 'saved';
    case 'editStation': {
      const station = world.stations.find((s) => s.id === command.station.id);
      if (station === undefined) {
        return 'notFound';
      }
      if (station.panel !== command.station.panel && (stationBusy(world, station.id) || !panelFree(command.station.panel, station.id))) {
        return stationBusy(world, station.id) ? 'inUse' : 'panelUnavailable';
      }
      station.panel = command.station.panel;
      station.kinds = [...command.station.kinds];
      return 'saved';
    }
    case 'deleteStation':
      if (stationBusy(world, command.id)) {
        return 'inUse';
      }
      world.stations = world.stations.filter((s) => s.id !== command.id);
      return 'saved';
    case 'setStationSelection':
      world.stationSelection = command.rule;
      return 'saved';
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/** 下書きの検証（見本の検証と、装置・ステーションの受け渡しパネルがあるか）。 */
function validate(world: MockWorld, draft: MapDraft): readonly LocalizedText[] {
  const transfer = new Set(draft.layout.panels.filter((p) => p.type === 'Transfer' || p.type === 'SpecialTransfer').map((p) => p.id as string));
  const missing = [...world.devices, ...world.stations]
    .filter((e) => !transfer.has(e.panel))
    .map((e) => ({ ja: `${e.id} の受け渡しパネル ${e.panel} が、この版にないか、受け渡しパネルではありません。`, en: `The transfer panel ${e.panel} of ${e.id} is not in this version or is not a transfer panel.` }));
  return [...demoValidate(draft), ...missing];
}

function publishMap(world: MockWorld, revision: number, draft: MapDraft | null): MockPublishOutcome {
  if (revision !== world.draft.revision) {
    return { result: 'stale' };
  }
  if (world.running) {
    return { result: 'running' };
  }
  const moving = world.agvs.filter((a) => a.state === 'moving').map((a) => a.id);
  if (moving.length > 0) {
    return { result: 'agvMoving', agvs: moving };
  }
  const published = draft ?? world.draft.draft;
  if (published === null) {
    return { result: 'problems', problems: [{ ja: '公開する下書きがありません。', en: 'There is no draft to publish.' }] };
  }
  const problems = validate(world, published);
  if (problems.length > 0) {
    return { result: 'problems', problems };
  }
  const panels = new Set(published.layout.panels.map((p) => p.id as string));
  const detached = world.agvs.filter((a) => a.panel !== null && !panels.has(a.panel)).map((a) => a.id);
  world.agvs = world.agvs.map((a) =>
    detached.includes(a.id) ? { ...a, panel: null, heading: null, state: 'unregistered', control: 'detached', reservedPanels: [], route: [] } : a,
  );
  world.map = { version: world.map.version + 1, layout: published.layout, outlines: { ...published.outlines } };
  // 受け渡しパネルでなくなったパネルのキャリアの高さは消す（同じ ID で置き直したときに、前の高さを使わないため）
  const holders = new Set(published.layout.panels.filter((p) => holdsCarrierHeight(p.type)).map((p) => p.id as string));
  world.heights = Object.fromEntries(Object.entries(world.heights).filter(([panel]) => holders.has(panel)));
  world.draft = { revision: world.draft.revision + 1, savedAt: null, draft: null };
  return { result: 'published', version: world.map.version, agvs: detached };
}
