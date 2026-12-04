import { DOC_TYPE_ROWS, formValueFromRow, fromTri, requestFromFormValue, textOrNull, toTri, validateLogoFile } from './print-settings.mapping';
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

  it('blank text and "" selects become null; untouched document types are not sent; there is no MRP field', () => {
    const v = formValueFromRow(null);
    v.footerText = '   ';
    v.headerLines = ' Line 1 ';
    const req = requestFromFormValue(v);
    expect(req.footerText).toBeNull();
    expect(req.headerLines).toBe('Line 1');
    expect(req.upiFinancialAccountId).toBeNull();
    expect(req.documentTypes).toEqual([]);
    expect(Object.keys(req).some((k) => /mrp/i.test(k))).toBe(false);
    expect(textOrNull(undefined)).toBeNull();
  });

  it('validates the logo client-side: PNG/JPG up to 512 KB', () => {
    expect(validateLogoFile({ name: 'a.png', type: 'image/png', size: 1000 })).toBeNull();
    expect(validateLogoFile({ name: 'a.jpg', type: 'image/jpeg', size: 512 * 1024 })).toBeNull();
    expect(validateLogoFile({ name: 'a.png', type: 'image/png', size: 512 * 1024 + 1 })).toContain('512 KB');
    expect(validateLogoFile({ name: 'a.gif', type: 'image/gif', size: 10 })).toContain('PNG or JPG');
  });
});
