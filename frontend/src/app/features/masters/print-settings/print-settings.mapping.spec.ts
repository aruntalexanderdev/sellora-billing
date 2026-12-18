import { DOC_TYPE_ROWS, borderLuminance, formValueFromRow, fromTri, inheritPlaceholder, logoWarnings, requestFromFormValue, textOrNull, toTri, validateLogoFile } from './print-settings.mapping';
import type { PrintSettingsRow } from './print-settings.models';

const row = (o: Partial<PrintSettingsRow> = {}): PrintSettingsRow => ({
  id: 'r1', branchId: null, headerLines: null, footerText: null, termsText: null, signatureLabel: null, bankAccountName: null, bankName: null, bankAccountNumber: null,
  bankIfsc: null, bankBranchName: null, upiFinancialAccountId: null, logoId: null, logoSha256: null, showLogo: null, showBankDetails: null, showUpiQr: null, showHsn: null,
  showDiscount: null, showYouSaved: null, showSignature: null, showTerms: null, challanShowValue: null, updatedAt: null, documentTypes: [], ...o,
});

describe('print settings tri-state mapping (PD-D19)', () => {
  it('maps null/true/false to inherit/on/off and back', () => {
    expect([null, true, false].map(toTri)).toEqual(['inherit', 'on', 'off']);
    expect((['inherit', 'on', 'off'] as const).map(fromTri)).toEqual([null, true, false]);
  });

  it('a level without a row inherits everything and lists every document type', () => {
    const v = formValueFromRow(null);
    expect([v.showLogo, v.showHsn, v.challanShowValue]).toEqual(['inherit', 'inherit', 'inherit']);
    expect(v.footerText).toBe('');
    expect(v.documentTypes.length).toBe(DOC_TYPE_ROWS.length);
    expect(v.documentTypes.every((d) => d.defaultFormat === '' && d.copies === '' && d.copyLabels === 'inherit')).toBe(true);
  });

  it('round-trips a stored row, keeping Off distinct from Inherit', () => {
    const stored = row({ footerText: 'Thanks', showYouSaved: false, showHsn: true, upiFinancialAccountId: 'acc',
      documentTypes: [{ documentType: 'SalesInvoice', defaultFormat: 'T80', copies: 2, copyLabelsEnabled: false }] });
    const v = formValueFromRow(stored);
    expect(v.showYouSaved).toBe('off');
    expect(v.showHsn).toBe('on');
    expect(v.showDiscount).toBe('inherit');
    const req = requestFromFormValue(v);
    expect(req).toMatchObject({ footerText: 'Thanks', showYouSaved: false, showHsn: true, showDiscount: null, upiFinancialAccountId: 'acc' });
    expect(req.documentTypes).toEqual([{ documentType: 'SalesInvoice', defaultFormat: 'T80', copies: 2, copyLabelsEnabled: false }]);
  });

  it('blank text and "" selects become null; untouched document types are not sent; MRP inherits', () => {
    const v = formValueFromRow(null);
    v.footerText = '   ';
    v.headerLines = ' Line 1 ';
    const req = requestFromFormValue(v);
    expect(req.footerText).toBeNull();
    expect(req.headerLines).toBe('Line 1');
    expect(req.upiFinancialAccountId).toBeNull();
    expect(req.documentTypes).toEqual([]);
    expect(req.showMrp).toBeNull();
    expect(req.showPriceLevel).toBeNull();
    expect(textOrNull(undefined)).toBeNull();
  });

  it('validates the logo client-side: PNG/JPG up to 512 KB', () => {
    expect(validateLogoFile({ name: 'a.png', type: 'image/png', size: 1000 })).toBeNull();
    expect(validateLogoFile({ name: 'a.jpg', type: 'image/jpeg', size: 512 * 1024 })).toBeNull();
    expect(validateLogoFile({ name: 'a.png', type: 'image/png', size: 512 * 1024 + 1 })).toContain('512 KB');
    expect(validateLogoFile({ name: 'a.gif', type: 'image/gif', size: 10 })).toContain('PNG or JPG');
  });
});

describe('print settings: Powered by, copy labels and logo checks', () => {
  it('round-trips showPriceLevel (R3b) as a tri-state', () => {
    const v = formValueFromRow({ showPriceLevel: true } as never);
    expect(v.showPriceLevel).toBe('on');
    expect(requestFromFormValue(v).showPriceLevel).toBe(true);
    expect(formValueFromRow({} as never).showPriceLevel).toBe('inherit');
  });

  it('round-trips showMrp (R3a) as a tri-state', () => {
    const v = formValueFromRow({ showMrp: false } as never);
    expect(v.showMrp).toBe('off');
    expect(requestFromFormValue(v).showMrp).toBe(false);
    expect(formValueFromRow({ showMrp: true } as never).showMrp).toBe('on');
  });

  it('round-trips showPoweredBy as a tri-state', () => {
    const v = formValueFromRow({ showPoweredBy: false } as never);
    expect(v.showPoweredBy).toBe('off');
    expect(requestFromFormValue(v).showPoweredBy).toBe(false);
    expect(requestFromFormValue(formValueFromRow(null)).showPoweredBy).toBeNull();
  });

  it('keeps the copy-labels toggle at inherit for types that print no labels, even if a stale value was stored', () => {
    const v = formValueFromRow({ documentTypes: [{ documentType: 'Shipment', defaultFormat: null, copies: null, copyLabelsEnabled: true }] } as never);
    expect(v.documentTypes.find((d) => d.documentType === 'Shipment')?.copyLabels).toBe('inherit');
    expect(DOC_TYPE_ROWS.filter((d) => !d.hasCopyLabels).map((d) => d.type)).toEqual(['Shipment', 'StockAdjustment', 'Expense']);
  });

  it('warns about wide, small and dark-background logos', () => {
    expect(logoWarnings({ width: 600, height: 300, borderLuminance: 0.95 })).toEqual([]);
    expect(logoWarnings({ width: 1000, height: 200, borderLuminance: null })[0]).toContain('Very wide');
    expect(logoWarnings({ width: 100, height: 80, borderLuminance: null })[0]).toContain('Low resolution');
    expect(logoWarnings({ width: 400, height: 400, borderLuminance: 0.1 })[0]).toContain('Dark background');
  });

  it('measures the border luminance of opaque pixels and ignores a transparent edge', () => {
    const px = (w: number, h: number, rgba: number[]) => new Uint8ClampedArray(Array.from({ length: w * h }, () => rgba).flat());
    expect(borderLuminance(px(4, 4, [255, 255, 255, 255]), 4, 4)).toBeCloseTo(1);
    expect(borderLuminance(px(4, 4, [0, 0, 0, 255]), 4, 4)).toBeCloseTo(0);
    expect(borderLuminance(px(4, 4, [0, 0, 0, 0]), 4, 4)).toBeNull();
  });

  it('describes what a blank text field prints', () => {
    expect(inheritPlaceholder(null, false)).toBe('Blank = none');
    expect(inheritPlaceholder(null, true)).toBe('Blank = inherit (company has none)');
    expect(inheritPlaceholder('Line 1\nLine 2', true)).toBe('Blank = inherit: Line 1 / Line 2');
    expect(inheritPlaceholder(null, false, 'Authorised Signatory')).toBe('Blank = default: Authorised Signatory');
    expect(inheritPlaceholder('x'.repeat(80), false).endsWith('…')).toBe(true);
  });
});
