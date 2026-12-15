import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { BranchSection } from '../../scope/branch-scope';
import { UiBranchSwitch } from './branch-switch';

@Component({ imports: [UiBranchSwitch], template: `<ui-branch-switch [branches]="branches()" [(selected)]="selected" />` })
class Host {
  readonly branches = signal<BranchSection<unknown>[]>([]);
  readonly selected = signal<string | null>(null);
}

describe('UiBranchSwitch', () => {
  function mount(branches: BranchSection<unknown>[]) {
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.branches.set(branches);
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('renders nothing without branches', () => {
    expect(mount([]).el.querySelector('.branch-switch')).toBeNull();
  });

  it('marks the first branch by default and selects another on click', () => {
    const { fixture, el } = mount([
      { branchId: 'b1', branchCode: 'BLR', branchName: null, report: {} },
      { branchId: 'b2', branchCode: null, branchName: 'Main', report: {} },
    ]);
    const chips = Array.from(el.querySelectorAll<HTMLButtonElement>('button.chip'));
    expect(chips.map((c) => c.textContent?.trim())).toEqual(['BLR', 'Main']);
    expect(chips[0].getAttribute('aria-pressed')).toBe('true');
    chips[1].click();
    fixture.detectChanges();
    expect(fixture.componentInstance.selected()).toBe('b2');
    expect(chips[1].getAttribute('aria-pressed')).toBe('true');
    expect(el.textContent).toContain('no combined total');
  });
});
