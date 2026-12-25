import { say } from '../../shared/i18n/language';
import { heading, type Heading, type MapLayout, type Panel } from '../routing/model';
import type { DestinationOption } from './ManualPanel';

function labelOf(panel: Panel): string {
  switch (panel.type) {
    case 'Normal':
      return panel.id;
    case 'Transfer':
      return say({ ja: `${panel.id}（受け渡しパネル）`, en: `${panel.id} (transfer panel)` });
    case 'Standby':
      return panel.hasChargingPin ? say({ ja: `${panel.id}（待機パネル・充電ピンあり）`, en: `${panel.id} (standby panel with charging pin)` }) : say({ ja: `${panel.id}（待機パネル）`, en: `${panel.id} (standby panel)` });
    case 'SpecialTransfer':
      return say({ ja: `${panel.id}（特殊消耗品受け渡しパネル）`, en: `${panel.id} (special consumable transfer panel)` });
    default:
      throw new Error(`知らないパネルの種類です: ${JSON.stringify(panel.type satisfies never)}`);
  }
}

/**
 * 行き止まりのパネルに、前進で入ってくる向き（つながりは1本だけ。逆向きに書いてあれば、反対の向き）。行き止まりでないか、つながりがなければ undefined。
 */
function deadEndHeadingOf(layout: MapLayout, panel: Panel): Heading | undefined {
  if (panel.type !== 'Transfer' && panel.type !== 'Standby') {
    return undefined;
  }

  const connection = layout.connections.find((c) => c.from === panel.id || c.to === panel.id);
  if (connection === undefined) {
    return undefined;
  }

  return connection.to === panel.id ? connection.heading : heading((connection.heading + 180) % 360);
}

/**
 * マニュアルの行き先と、位置リセット・切り離しから戻すときに選べるパネル。マップのパネルを ID の順に並べ、種類がわかる名前にする。
 * 特殊消耗品受け渡しパネルは、着いたときの向きをキャリアを下ろす角度に決めておく。行き止まりのパネルには、入ってくる向きを付ける。
 */
export function panelOptions(layout: MapLayout): DestinationOption[] {
  return [...layout.panels]
    .sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0))
    .map((panel): DestinationOption => {
      const deadEndHeading = deadEndHeadingOf(layout, panel);
      if (deadEndHeading !== undefined) {
        return { id: panel.id, label: labelOf(panel), deadEndHeading };
      }

      return panel.type === 'SpecialTransfer' && panel.carrierLoweringHeading !== undefined
        ? { id: panel.id, label: labelOf(panel), fixedArrival: panel.carrierLoweringHeading }
        : { id: panel.id, label: labelOf(panel) };
    });
}
