import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { PrintDialog } from './print-dialog';
import { PrintLauncher } from './print-launcher';
import { PrintService } from './print.service';

function setup(opened = true) {
  const open = vi.fn((_type: string, _id: string, _o: object) => opened);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: PrintService, useValue: { options: () => of({ allowedFormats: ['T80', 'A4'], defaultFormat: 'T80', copies: 1, nextCopyNo: 1 }), pdf: vi.fn() } },
      { provide: PrintLauncher, useValue: { open } },
    ],
  });
  const fixture = TestBed.createComponent(PrintDialog);
  fixture.componentRef.setInput('docType', 'sales-invoice');
  fixture.componentRef.setInput('documentId', 'inv-1');
  const closed = vi.fn();
  fixture.componentInstance.closed.subscribe(closed);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, open, closed, q: (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement };
}

describe('PrintDialog preview', () => {
  it('Preview opens the print page with the chosen format and copies, without autoprint, and closes the dialog', () => {
    const { open, closed, q } = setup();
    (q('print-preview').querySelector('button') as HTMLButtonElement).click();
    expect(open).toHaveBeenCalledWith('sales-invoice', 'inv-1', { format: 'T80', copies: 1 });
    expect(open.mock.calls[0][2]).not.toHaveProperty('autoprint');
    expect(closed).toHaveBeenCalled();
  });

  it('Print still opens the page with autoprint', () => {
    const { fixture, open } = setup();
    fixture.componentInstance.print();
    expect(open).toHaveBeenCalledWith('sales-invoice', 'inv-1', { format: 'T80', copies: 1, autoprint: true });
  });

  it('tells the user when the preview tab was blocked and keeps the dialog open', () => {
    const { fixture, closed, q } = setup(false);
    (q('print-preview').querySelector('button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(q('print-error').textContent).toContain('blocked');
    expect(closed).not.toHaveBeenCalled();
  });
});
