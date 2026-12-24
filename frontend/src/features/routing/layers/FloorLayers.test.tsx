import { act } from 'react';
import { createRoot } from 'react-dom/client';
import { describe, expect, it, vi } from 'vitest';
import { drawMap, type MapDrawing } from '../drawing';
import { sampleLayout } from '../../../app/demo/sampleLayout';
import { FloorFixtures, FloorLines, FloorTiles } from './FloorLayers';

describe('床の層', () => {
  it('同じマップのままなら、上の層（AGV など）を描き直しても、床は描き直さない', () => {
    const source = drawMap(sampleLayout);
    const read = vi.fn();
    const drawing: MapDrawing = {
      ...source,
      get tiles() {
        read();
        return source.tiles;
      },
      get lines() {
        read();
        return source.lines;
      },
    };
    const floor = () => (
      <svg>
        <FloorTiles drawing={drawing} size={1000} />
        <FloorLines drawing={drawing} size={1000} />
        <FloorFixtures drawing={drawing} size={1000} />
      </svg>
    );
    const root = createRoot(document.createElement('div'));
    act(() => root.render(floor()));
    const first = read.mock.calls.length;
    expect(first).toBeGreaterThan(0);
    act(() => root.render(floor()));
    expect(read).toHaveBeenCalledTimes(first);
    act(() => root.unmount());
  });
});
