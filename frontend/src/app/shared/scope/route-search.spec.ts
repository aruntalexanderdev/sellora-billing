import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { useRouteSearch } from './route-search';

@Component({ template: '' })
class Host {
  readonly search = signal('');
  reloads = 0;
  readonly bind = useRouteSearch(this.search, () => this.reloads++);
}

describe('useRouteSearch ("See all", BR10)', () => {
  it('starts with ?search= prefilled and re-runs when the same list gets another term', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'list', component: Host }])] });
    const router = TestBed.inject(Router);
    await router.navigateByUrl('/list?search=INV-9');
    const f = TestBed.createComponent(Host);
    f.detectChanges();
    expect(f.componentInstance.search()).toBe('INV-9');
    expect(f.componentInstance.reloads).toBe(0);
    await router.navigateByUrl('/list?search=INV-10');
    expect(f.componentInstance.search()).toBe('INV-10');
    expect(f.componentInstance.reloads).toBe(1);
  });

  it('leaves the box empty without a term', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'list', component: Host }])] });
    await TestBed.inject(Router).navigateByUrl('/list');
    const f = TestBed.createComponent(Host);
    f.detectChanges();
    expect(f.componentInstance.search()).toBe('');
  });
});
