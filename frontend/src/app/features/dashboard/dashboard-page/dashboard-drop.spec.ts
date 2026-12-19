import { describe, expect, it } from 'vitest';
import { dropTargetIndex } from './dashboard-page';

const r = (left: number, top: number, w: number, h = 100) => ({ left, top, right: left + w, bottom: top + h });

describe('dropTargetIndex', () => {
  // Row 1: L full width; row 2: four S cells; row 3: L.
  const rects = [r(0, 0, 1000), r(0, 110, 240), r(250, 110, 240), r(500, 110, 240), r(750, 110, 240), r(0, 220, 1000)];

  it('maps a point to the cell under it, same row both directions', () => {
    expect(dropTargetIndex(rects, { x: 600, y: 150 })).toBe(3);
    expect(dropTargetIndex(rects, { x: 100, y: 150 })).toBe(1);
  });
  it('maps across rows', () => {
    expect(dropTargetIndex(rects, { x: 500, y: 20 })).toBe(0);
    expect(dropTargetIndex(rects, { x: 500, y: 260 })).toBe(5);
  });
  it('returns -1 outside every cell', () => {
    expect(dropTargetIndex(rects, { x: 245, y: 150 })).toBe(-1);
  });
});
