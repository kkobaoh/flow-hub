import type { AgvId } from '../../../features/fleet/agv';
import type { AgvWire } from '../../../features/fleet/api/agvSnapshots';
import type { ConsumableData } from '../../../features/tool/api/consumablesSnapshot';
import type { ConsumableLocation } from '../../../features/tool/consumables';
import type { TransportData } from '../../../features/dispatch/api/transportsSnapshot';
import type { ScreenDesignation, WorkView } from '../../../features/work/api/worksSnapshot';
import type { Preposition, WorkWatch } from '../../../features/work/api/workWatch';
import type { ContainerData } from '../../../features/tool/api/containers';
import type { SnapshotKind } from '../../realtime/snapshotKinds';
import { CONFIGURATION_TABS } from '../../../features/tool/api/configurationSnapshot';
import { revisionOf, type MockWorld } from './mockWorld';

/**
 * 画面の中だけの世界から、サーバーが送るのと同じ形の様子（JSON。項目の名前も日時の文字列もサーバーと同じ）を作る。
 * モックは、これを本物と同じく、種類ごとの parse… に通してから画面へ渡す（snapshotKinds.ts の deliverSnapshot）。
 * 形は、features の parse… が読む形（＝サーバーの ScreenFeed が送る形）に合わせる。
 */
export function snapshotsOf(world: MockWorld, version: number): { readonly [K in SnapshotKind]: unknown } {
  // ワークの搬送が上位と連携しているときは、サーバーと同じく、ワークの中身を送らない（世界の持ち方は変えず、送る形にするときに落とす）
  const contentsHeldByHost = world.hostLink.workMode !== 'integrated';
  return {
    systemStatus: { version, state: world.running ? 'started' : 'stopped' },
    hostLink: { version, ...world.hostLink, ...hostLinkJudgementsOf(world) },
    agvs: { version, agvs: world.agvs.map(agvJson) },
    messages: {
      version,
      messages: [...world.messages].sort((a, b) => b.sequence - a.sequence).map((m) => ({ sequence: m.sequence, at: iso(m.at), title: m.title, detail: m.detail })),
    },
    map: mapJson(world, version),
    equipment: equipmentJson(world, version),
    // 許可を頼み直せるかは、サーバーと同じく、運転状態と搬送の一時停止から決める
    transports: { version, transports: world.transports.map((t) => transportJson(t, world.running, contentsHeldByHost)) },
    consumables: { version, consumables: world.consumables.map(consumableJson) },
    fleet: fleetJson(world, version),
    configuration: configurationJson(world, version, contentsHeldByHost),
    works: {
      version,
      works: [...world.works].sort((a, b) => a.id.localeCompare(b.id)).map((w) => (contentsHeldByHost ? workWithoutContentsJson(w) : workJson(w))),
      recipes: contentsHeldByHost ? [] : world.recipes.map((r) => r.id).sort(),
      sizes: contentsHeldByHost ? [] : [...world.workSizes].sort(),
      loaders: world.loaders.filter((l) => l.setting !== null).map((l) => l.id).sort(),
      devices: world.deviceWorkSettings.map((d) => d.device).sort(),
      designationSource: contentsHeldByHost ? 'heldByHost' : world.workDesignationSource,
      screenDesignation: contentsHeldByHost ? 'byHost' : screenDesignationOf(world),
      contentsHeldByHost,
      pendingDesignations: world.pendingDesignations.map((d) => ({ ...d, receivedAt: iso(d.receivedAt) })),
    },
    workWatch: workWatchJson(world.workWatch, version),
    containers: { version, containers: world.containers.map(containerJson) },
  };
}

/** 入れ物（サーバーの ContainerSnapshot と同じ形。所在は、種類に要らない項目を null で送る）。 */
function containerJson(c: ContainerData) {
  const place = c.place;
  return {
    id: c.id,
    kind: c.kind,
    place: {
      kind: place.kind,
      serialNumber: place.kind === 'station' || place.kind === 'device' ? place.serialNumber : null,
      transportId: place.kind === 'agv' ? place.transportId : null,
      lostReason: place.kind === 'lost' ? place.lostReason : null,
    },
  };
}

/** コネクテッドの見える化（サーバーの WorkWatchSnapshot と同じ形）。 */
/**
 * 連携の判定（サーバーの HostLinkProfile と同じ決め方。見本は、サーバーの代わりなので、モードから決めて送る。画面の部品は、モードを比べない）。
 */
function hostLinkJudgementsOf(world: MockWorld) {
  const workLinked = world.hostLink.workMode !== 'integrated';
  const consumableLinked = world.hostLink.consumableMode !== 'integrated';
  const workCellLinked = !workLinked && world.hostLink.workHost === 'linked';
  return { workLinked, consumableLinked, workCellLinked, sendsReports: workLinked || consumableLinked || workCellLinked };
}

/** 入庫の指定をするもとに「上位」を選べるか（サーバーと同じく、上位とつながないインテグレーテッドでは選べない）。 */
export function upstreamDesignationOf(world: MockWorld): 'selectable' | 'noHostLink' {
  return world.hostLink.workMode === 'integrated' && world.hostLink.workHost === 'none' ? 'noHostLink' : 'selectable';
}

/**
 * 画面からの入庫の指定の扱い（サーバーの HostScreenDesignationRules と同じ決め方）：もとが「画面」なら画面で、「上位」なら上位が指定する。
 * 「上位」でも、上位とつないでいないか、通信が切れているあいだは、上位の代わりに画面で指定できる。
 */
export function screenDesignationOf(world: MockWorld): ScreenDesignation {
  if (world.workDesignationSource === 'screen') {
    return 'onScreen';
  }
  return world.hostLink.workHost === 'linked' && world.hostLink.hostConnection === 'connected' ? 'byHost' : 'standingIn';
}

function workWatchJson(watch: WorkWatch, version: number) {
  return {
    version,
    devices: watch.devices.map((d) => ({
      serialNumber: d.serialNumber,
      acceptSignals: d.acceptSignals,
      finishSignals: d.finishSignals,
      accepting: d.accepting,
      processing: [...d.processing],
      finished: [...d.finished],
      expectedFinishAt: d.expectedFinishAt === null ? null : iso(d.expectedFinishAt),
      pickupWaits: {
        todayCount: d.pickupWaits.todayCount,
        todayAverageSeconds: d.pickupWaits.todayAverageSeconds,
        latestSeconds: d.pickupWaits.latest?.seconds ?? null,
        latestAt: d.pickupWaits.latest === null ? null : iso(d.pickupWaits.latest.at),
      },
    })),
    loaders: watch.loaders.map((l) => ({ serialNumber: l.serialNumber, signals: l.signals, accepting: l.accepting, entered: [...l.entered] })),
    waiting: watch.waiting.map((w) => ({ commandId: w.commandId, workId: w.workId, source: { ...w.source }, destination: { ...w.destination }, reason: w.reason })),
    prepositions: watch.prepositions.map(prepositionJson),
  };
}

function prepositionJson(p: Preposition) {
  return {
    deviceSerialNumber: p.deviceSerialNumber,
    agv: p.agv,
    workId: p.workId,
    expectedFinishAt: p.basis.kind === 'forecast' ? iso(p.basis.expectedFinishAt) : null,
    finishedAt: p.basis.kind === 'finished' ? iso(p.basis.finishedAt) : null,
  };
}

const iso = (date: Date) => date.toISOString();

function agvJson(a: AgvWire) {
  const waiting = a.waiting === undefined ? undefined : a.waiting.kind === 'turn' ? { kind: 'turn', agvSerialNumber: a.waiting.agv, panel: a.waiting.panel } : { kind: a.waiting.kind };
  return {
    serialNumber: a.id,
    panel: a.panel,
    heading: a.heading,
    state: a.state,
    control: a.control,
    carrierMoving: a.carrierMoving,
    batteryPercent: a.batteryPercent,
    reservedPanels: [...a.reservedPanels],
    route: [...a.route],
    transport: a.transport === null ? null : { ...a.transport },
    manual: a.manual,
    waiting,
    charging: a.charging,
  };
}

function mapJson(world: MockWorld, version: number) {
  const { layout, outlines } = world.map;
  const equipment = [
    ...world.stations.map((s) => ({ id: s.id, kind: 'station' as const, panel: s.panel })),
    ...world.devices.map((d) => ({ id: d.id, kind: 'device' as const, panel: d.panel })),
  ].filter((e) => outlines[e.panel] !== undefined && layout.panels.some((p) => p.id === e.panel));
  return {
    version,
    mapVersion: world.map.version,
    panelSizeMm: layout.panelSizeMm,
    panels: layout.panels.map((p) => ({
      id: p.id,
      type: p.type,
      hasChargingPin: p.hasChargingPin,
      column: p.column,
      row: p.row,
      crossOffsetEastMm: p.crossOffsetMm.x,
      crossOffsetSouthMm: p.crossOffsetMm.y,
      carrierLoweringHeading: p.carrierLoweringHeading ?? null,
    })),
    connections: layout.connections.map((c) => ({ from: c.from, to: c.to, distanceMm: c.distanceMm, heading: c.heading, oneWay: c.oneWay })),
    equipment: equipment.map((e) => {
      const outline = outlines[e.panel]!;
      return { serialNumber: e.id, kind: e.kind, panel: e.panel, outline: { xMm: outline.x, yMm: outline.y, widthMm: outline.width, heightMm: outline.height } };
    }),
  };
}

const heldJson = (c: ConsumableData) => ({
  id: c.id,
  variety: c.variety,
  condition: c.condition,
  mismatched: false,
  discardRequested: false,
  recovery: c.reservation?.kind === 'recovery' ? { state: 'requested' } : { state: 'none' },
});

function equipmentJson(world: MockWorld, version: number) {
  const devices = world.devices.map((d) => {
    const inStocker = world.consumables.filter((c) => c.location.kind === 'slot' && c.location.device === d.id);
    const delivering = world.consumables.filter((c) => c.reservation?.kind === 'delivery' && c.reservation.device === d.id).length;
    const varieties = [...new Set([...Object.keys(d.setting), ...inStocker.flatMap((c) => (c.variety === null ? [] : [c.variety]))])].sort();
    const stocker = varieties.map((variety) => ({
      variety,
      target: d.setting[variety] ?? 0,
      have: inStocker.filter((c) => c.variety === variety && c.condition === 'new').length,
      priority: d.priorities?.[variety] ?? null,
    }));
    const total = d.slots.reduce((a, b) => a + b, 0);
    return {
      serialNumber: d.id,
      panel: d.panel,
      shortage: stocker.reduce((sum, line) => sum + Math.max(0, line.target - line.have), 0),
      collectWaiting: inStocker.filter((c) => c.reservation?.kind === 'recovery').length,
      mismatchedSlots: [],
      setupErrors: [],
      stocker,
      slots: { total, free: Math.max(0, total - inStocker.length - delivering), delivering },
      processing: world.consumables.filter((c) => c.location.kind === 'processing' && c.location.device === d.id).map(heldJson),
      stockerSlots: d.slots.flatMap((count, i) =>
        Array.from({ length: count }, (_, j) => {
          const c = inStocker.find((x) => x.location.kind === 'slot' && x.location.stocker === i + 1 && x.location.slot === j + 1);
          return { stocker: i + 1, slot: j + 1, consumable: c === undefined ? null : heldJson(c) };
        }),
      ),
      handover: world.consumables.filter((c) => c.location.kind === 'handover' && c.location.device === d.id).map(heldJson),
      platePlaces: [],
    };
  });
  const stations = world.stations.map((s) => {
    const here = world.consumables.filter((c) => c.location.kind === 'station' && c.location.station === s.id);
    const items = here.map((c) => ({ id: c.id, variety: c.variety, condition: c.condition, arrivedAt: iso(world.arrivedAt[c.id] ?? world.clock()), state: stationStateJson(c) }));
    const varieties = [...new Set(here.flatMap((c) => (c.variety === null ? [] : [c.variety])))].sort();
    return {
      serialNumber: s.id,
      panel: s.panel,
      needsCheck: here.filter((c) => c.checkReason !== null).length,
      replenishWaiting: 0,
      stock: varieties.map((variety) => ({
        variety,
        available: items.filter((i) => i.variety === variety && i.state.kind === 'deliverable').length,
        reserved: items.filter((i) => i.variety === variety && i.state.kind === 'reserved').length,
        replenishWaiting: 0,
      })),
      items,
      emptyPlates: [],
      plateRequests: [],
    };
  });
  return { version, devices, stations, varieties: world.varieties.map((v) => v.name).sort(), revisions: { stocker: revisionOf(world, 'stocker') } };
}

function stationStateJson(c: ConsumableData): { readonly kind: string; readonly deviceSerialNumber?: string; readonly reason?: string; readonly shipmentRequested?: boolean } {
  if (c.checkReason !== null) {
    return { kind: 'needsCheck', reason: c.checkReason, shipmentRequested: c.shipping };
  }
  if (c.shipping) {
    return { kind: 'shipping' };
  }
  if (c.reservation?.kind === 'delivery' && c.reservation.device !== null) {
    return { kind: 'reserved', deviceSerialNumber: c.reservation.device };
  }
  if (c.designation !== null) {
    return { kind: 'designated', deviceSerialNumber: c.designation.device };
  }
  return c.condition === 'new' && c.variety !== null ? { kind: 'deliverable' } : { kind: 'notDeliverable' };
}

function transportJson(t: TransportData, running: boolean, contentsHeldByHost: boolean) {
  // 中身を上位が持つときは、運んでいるワークを ID だけにして、印を付ける（サーバーの TransportWorkView.WithoutContents と同じ）
  const work =
    t.work === undefined
      ? null
      : contentsHeldByHost
        ? { id: t.work.id, recipe: null, completedSteps: 0, totalSteps: 0, contentsHeldByHost: true }
        : { ...t.work, contentsHeldByHost: false };
  return {
    id: t.id,
    source: t.source,
    destination: t.destination,
    neededBy: iso(t.neededBy),
    purpose: t.purpose,
    method: t.method,
    cargo: t.cargo.map((c) => ({ ...c })),
    stage: t.stage,
    agvSerialNumber: t.agv,
    paused: t.paused,
    notReady: t.notReady,
    plate: t.plate === null ? null : { plateType: t.plate.plateType, deviceSerialNumber: t.plate.device, place: t.plate.place },
    refusal: t.refusal == null ? null : { reason: t.refusal.reason, consumables: [...t.refusal.consumables], retry: !running ? 'systemStopped' : t.paused ? 'paused' : 'ready' },
    work,
    container: t.container === undefined ? null : { ...t.container },
    hostRequested: t.hostRequested,
  };
}

function locationJson(l: ConsumableLocation) {
  switch (l.kind) {
    case 'station':
      return { kind: l.kind, stationSerialNumber: l.station };
    case 'slot':
      return { kind: l.kind, deviceSerialNumber: l.device, stocker: l.stocker, slot: l.slot };
    case 'plate':
      return { kind: l.kind, deviceSerialNumber: l.device, place: l.place };
    case 'processing':
    case 'handover':
      return { kind: l.kind, deviceSerialNumber: l.device };
    case 'agv':
      return { kind: l.kind, agvSerialNumber: l.agv };
    case 'unknown':
      return { kind: l.kind };
    default:
      throw new Error(`知らない所在です: ${JSON.stringify(l satisfies never)}`);
  }
}

function consumableJson(c: ConsumableData) {
  return {
    id: c.id,
    variety: c.variety,
    processType: c.processType,
    condition: c.condition,
    location: locationJson(c.location),
    checkReason: c.checkReason,
    reservation: c.reservation === null ? null : { kind: c.reservation.kind, deviceSerialNumber: c.reservation.device, transport: c.reservation.transport, assigned: c.reservation.assigned },
    designation: c.designation === null ? null : { deviceSerialNumber: c.designation.device, assigned: c.designation.assigned },
    shipping: c.shipping,
  };
}

function fleetJson(world: MockWorld, version: number) {
  return {
    version,
    types: world.agvTypes.map((t) => ({ ...t })),
    agvs: world.agvEntries.map((e) => ({ serialNumber: e.id, type: e.type, carrier: e.carrier, control: world.agvs.find((a) => a.id === e.id)?.control ?? null, registration: e.registration })),
    defaults: { ...world.chargeDefaults },
    carriers: [...new Set(world.kinds.flatMap((k) => (k.setup?.carriage === 'carrier' ? [k.setup.carrier] : [])))].sort(),
    revisions: { agv: revisionOf(world, 'agv'), agvType: revisionOf(world, 'agvType') },
  };
}

function configurationJson(world: MockWorld, version: number, contentsHeldByHost: boolean) {
  const inUse = (variety: string) => world.consumables.some((c) => c.variety === variety) || world.devices.some((d) => (d.setting[variety] ?? 0) > 0);
  return {
    version,
    processTypes: world.processKinds.map((k) => k.name),
    kinds: world.kinds.map((k) => ({
      id: k.id,
      name: k.name,
      carriage: k.carriage,
      processType: k.setup?.processKind ?? null,
      plate: k.setup?.carriage === 'plate' ? k.setup.plate : null,
      carrier: k.setup?.carriage === 'carrier' ? k.setup.carrier : null,
      capacity: k.setup?.carriage === 'carrier' ? k.setup.capacity : null,
      hasVarieties: world.varieties.some((v) => v.kind === k.id),
    })),
    plateTypes: world.plateTypes.map((p) => ({
      id: p.id,
      capacity: p.capacity,
      usedBy: world.kinds.filter((k) => k.setup?.carriage === 'plate' && k.setup.plate === p.id).map((k) => k.id),
      emptyPlates: [],
    })),
    varieties: world.varieties.map((v) => ({
      id: v.name,
      kind: v.kind,
      expected: [...v.expected],
      stocked: world.consumables.filter((c) => c.variety === v.name).map((c) => c.id).sort(),
      inUse: inUse(v.name),
    })),
    devices: world.devices.map((d) => ({
      serialNumber: d.id,
      panel: d.panel,
      slots: [...d.slots],
      occupied: world.consumables.flatMap((c) => (c.location.kind === 'slot' && c.location.device === d.id ? [{ stocker: c.location.stocker, slot: c.location.slot }] : [])),
      inUse: deviceBusy(world, d.id),
      ranks: d.ranks.map((r) => ({ ...r })),
      platePlaces: d.platePlaces ?? 0,
      kind: d.kind ?? '',
    })),
    stations: world.stations.map((s) => ({ serialNumber: s.id, panel: s.panel, inUse: stationBusy(world, s.id), kinds: [...s.kinds] })),
    stationSelection: world.stationSelection,
    plateCarrier: world.plateCarrier,
    workSizes: [...world.workSizes].sort(),
    frameTypes: [...world.frameTypes].sort(),
    deviceWorkSettings: [...world.deviceWorkSettings].sort((a, b) => a.device.localeCompare(b.device)).map((w) => ({ serialNumber: w.device, input: w.input, output: w.output, capacity: w.capacity })),
    loaders: [...world.loaders]
      .sort((a, b) => a.id.localeCompare(b.id))
      .map((l) => ({ serialNumber: l.id, panel: l.panel, kind: l.kind, input: l.setting?.input ?? null, output: l.setting?.output ?? null, capacity: l.setting?.capacity ?? null })),
    // 上位に任せているときは、レシピと、入庫の指定をするもとを送らない（装置のワークの設定とローダーは送る）
    recipes: contentsHeldByHost
      ? []
      : [...world.recipes]
          .sort((a, b) => a.id.localeCompare(b.id))
          .map((r) => ({ id: r.id, steps: r.steps.map((step) => step.map((d) => ({ serialNumber: d.device, deviceData: d.data }))) })),
    workDesignationSource: contentsHeldByHost ? 'heldByHost' : world.workDesignationSource,
    upstreamDesignation: upstreamDesignationOf(world),
    framedWorkCarrier: world.workCarriers.framed,
    bareWorkCarrier: world.workCarriers.bare,
    revisions: Object.fromEntries(CONFIGURATION_TABS.map((tab) => [tab, revisionOf(world, tab)])),
  };
}

function workJson(w: WorkView) {
  const d = w.designation;
  return {
    id: w.id,
    temporary: w.temporary,
    location: { ...w.location },
    form: w.form,
    entrySource: { ...w.entrySource },
    stage: d === null ? 'awaiting' : 'designated',
    recipe: d?.recipe ?? null,
    size: d?.size ?? null,
    priority: d?.priority ?? null,
    completedSteps: d?.completedSteps ?? null,
    totalSteps: d?.totalSteps ?? null,
    enteredAt: iso(w.enteredAt),
    waitingSince: iso(w.waitingSince),
  };
}

/**
 * 中身を上位が持つときのワーク（サーバーの WorkWire.WithoutContents と同じ）：段階は heldByHost、レシピ・サイズ・優先度・工程の数を送らず、
 * 装置の上は場所だけ（notTracked）。要確認は、そのまま送る。ID、仮の ID か、所在、形、入庫のもと、時刻は送る。
 */
function workWithoutContentsJson(w: WorkView) {
  const location = w.location.kind === 'device' && w.location.phase !== 'needsCheck' ? { ...w.location, phase: 'notTracked' } : { ...w.location };
  return { ...workJson({ ...w, designation: null }), location, stage: 'heldByHost', completedSteps: 0, totalSteps: 0 };
}

export function deviceBusy(world: MockWorld, device: string): boolean {
  return world.consumables.some(
    (c) =>
      ('device' in c.location && c.location.device === device) ||
      (c.reservation?.kind === 'delivery' && c.reservation.device === device) ||
      c.designation?.device === device,
  );
}

export function stationBusy(world: MockWorld, station: string): boolean {
  return world.consumables.some((c) => (c.location.kind === 'station' && c.location.station === station) || c.reservation !== null || c.location.kind === 'agv');
}

/** 見本の AGV のシリアルナンバー（型をそろえるため）。 */
export const asAgvId = (id: string) => id as AgvId;
