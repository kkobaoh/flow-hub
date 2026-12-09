import { panelId } from '../../../features/routing/model';
import { equipmentId } from '../../../features/tool/equipment';
import type { MapSnapshot } from '../../../features/routing/api/mapSnapshot';
import type { EquipmentStatusSnapshot, HeldStatus, StationItemStatus } from '../../../features/tool/api/equipmentStatus';
import type { FleetSnapshot } from '../../../features/fleet/api/fleetSnapshot';
import type { ConfigurationSnapshot } from '../../../features/tool/api/configurationSnapshot';
import type { ConsumableData } from '../../../features/tool/api/consumablesSnapshot';
import type { AgvId } from '../../../features/fleet/agv';
import type { MockWorld } from './mockWorld';

/** 画面の中だけの世界から、サーバーが送るのと同じ形の様子を作る（版の番号は呼ぶ側が付ける）。 */

export function mapOf(world: MockWorld, version: number): MapSnapshot {
  const equipment = [
    ...world.stations.map((s) => ({ id: s.id, kind: 'station' as const, panel: s.panel })),
    ...world.devices.map((d) => ({ id: d.id, kind: 'device' as const, panel: d.panel })),
  ]
    .filter((e) => world.map.outlines[e.panel] !== undefined && world.map.layout.panels.some((p) => p.id === e.panel))
    .map((e) => ({ id: equipmentId(e.id), kind: e.kind, panel: panelId(e.panel), outlineMm: world.map.outlines[e.panel]!, attentions: [] }));
  return { version, mapVersion: world.map.version, layout: world.map.layout, equipment };
}

const held = (c: ConsumableData): HeldStatus => ({
  id: c.id,
  variety: c.variety,
  condition: c.condition,
  mismatched: false,
  discardRequested: false,
  recovery: c.reservation?.kind === 'recovery' ? { state: 'requested' } : { state: 'none' },
});

export function equipmentOf(world: MockWorld, version: number): EquipmentStatusSnapshot {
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
      id: d.id,
      panel: d.panel,
      shortage: stocker.reduce((sum, line) => sum + Math.max(0, line.target - line.have), 0),
      collectWaiting: inStocker.filter((c) => c.reservation?.kind === 'recovery').length,
      mismatchedSlots: [],
      setupErrors: [],
      stocker,
      slots: { total, free: Math.max(0, total - inStocker.length - delivering), delivering },
      processing: world.consumables.filter((c) => c.location.kind === 'processing' && c.location.device === d.id).map(held),
      stockerSlots: d.slots.flatMap((count, i) =>
        Array.from({ length: count }, (_, j) => {
          const c = inStocker.find((x) => x.location.kind === 'slot' && x.location.stocker === i + 1 && x.location.slot === j + 1);
          return { stocker: i + 1, slot: j + 1, consumable: c === undefined ? null : held(c) };
        }),
      ),
      handover: world.consumables.filter((c) => c.location.kind === 'handover' && c.location.device === d.id).map(held),
      platePlaces: [],
    };
  });
  const stations = world.stations.map((s) => {
    const here = world.consumables.filter((c) => c.location.kind === 'station' && c.location.station === s.id);
    const items = here.map((c) => ({
      id: c.id,
      variety: c.variety,
      condition: c.condition,
      arrivedAt: world.arrivedAt[c.id] ?? new Date(),
      state: stationState(c),
    }));
    const varieties = [...new Set(here.flatMap((c) => (c.variety === null ? [] : [c.variety])))].sort();
    return {
      id: s.id,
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
  return { version, devices, stations, varieties: world.varieties.map((v) => v.name).sort() };
}

function stationState(c: ConsumableData): StationItemStatus {
  if (c.checkReason !== null) {
    return { kind: 'needsCheck', reason: c.checkReason };
  }
  if (c.shipping) {
    return { kind: 'shipping' };
  }
  if (c.reservation?.kind === 'delivery' && c.reservation.device !== null) {
    return { kind: 'reserved', device: c.reservation.device };
  }
  if (c.designation !== null) {
    return { kind: 'designated', device: c.designation.device };
  }
  return c.condition === 'new' && c.variety !== null ? { kind: 'deliverable' } : { kind: 'notDeliverable' };
}

export function fleetOf(world: MockWorld, version: number): FleetSnapshot {
  return {
    version,
    types: world.agvTypes,
    entries: world.agvEntries.map((e) => ({ ...e, control: world.agvs.find((a) => a.id === e.id)?.control ?? null })),
    defaults: world.chargeDefaults,
    carriers: [...new Set(world.kinds.flatMap((k) => (k.setup?.carriage === 'carrier' ? [k.setup.carrier] : [])))].sort(),
  };
}

export function configurationOf(world: MockWorld, version: number): ConfigurationSnapshot {
  const inUse = (variety: string) =>
    world.consumables.some((c) => c.variety === variety) || world.devices.some((d) => (d.setting[variety] ?? 0) > 0);
  return {
    version,
    processKinds: world.processKinds.map((k) => ({ ...k })),
    workSizes: [...world.workSizes].sort(),
    frameTypes: [...world.frameTypes].sort(),
    deviceWorkSettings: [...world.deviceWorkSettings].sort((a, b) => a.device.localeCompare(b.device)),
    loaders: [...world.loaders].sort((a, b) => a.id.localeCompare(b.id)),
    recipes: [...world.recipes].sort((a, b) => a.id.localeCompare(b.id)),
    kinds: world.kinds.map((k) => ({ ...k, hasVarieties: world.varieties.some((v) => v.kind === k.id) })),
    plateTypes: world.plateTypes.map((p) => ({
      ...p,
      usedBy: world.kinds.filter((k) => k.setup?.carriage === 'plate' && k.setup.plate === p.id).map((k) => k.id),
      emptyPlates: [],
    })),
    varieties: world.varieties.map((v) => {
      const stocked = world.consumables.filter((c) => c.variety === v.name).map((c) => c.id).sort();
      return { name: v.name, kind: v.kind, ids: [...v.expected, ...stocked], stockedIds: stocked, inUse: inUse(v.name) };
    }),
    devices: world.devices.map((d) => ({
      id: d.id,
      panel: d.panel,
      slots: d.slots,
      occupied: d.slots.map((_, i) =>
        world.consumables.flatMap((c) => (c.location.kind === 'slot' && c.location.device === d.id && c.location.stocker === i + 1 ? [c.location.slot] : [])),
      ),
      busy: deviceBusy(world, d.id),
      ranks: d.ranks.map((r) => ({ ...r })),
      platePlaces: d.platePlaces ?? 0,
      kind: d.kind ?? '',
    })),
    stations: world.stations.map((s) => ({ id: s.id, panel: s.panel, busy: stationBusy(world, s.id), kinds: [...s.kinds] })),
    stationSelection: world.stationSelection,
    plateCarrier: world.plateCarrier,
    workCarriers: { ...world.workCarriers },
    workDesignationSource: world.workDesignationSource,
  };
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
