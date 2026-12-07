/**
 * The manuals shipped with the app (MN-D1). Content lives in `frontend/public/manuals/en/<file>`; add a row here and
 * the file in the same PR as the feature it documents (MR1).
 */
export interface ManualDef {
  /** URL segment: /manuals/<slug>. Never reuse a slug for different content (help links point at it). */
  slug: string;
  title: string;
  description: string;
  /** Markdown file under /manuals/en/. */
  file: string;
  /** Extra words the Manuals page filter matches (section names, synonyms). */
  topics: string[];
  /** Permission code at the working branch; '' = every signed-in user. UX only, the files are public (MR2). */
  permission: string;
  audience: 'Everyone' | 'Administrators';
}

export const MANUALS: ManualDef[] = [
  {
    slug: 'printing-daily',
    title: 'Printing: daily use',
    description: 'Print and reprint bills, pick thermal or A4/A5, set up the browser print dialog, print reports and download PDFs.',
    file: 'printing-daily.md',
    topics: ['print', 'reprint', 'duplicate', 'thermal', '80 mm', '112 mm', 'A4', 'A5', 'PDF', 'margins', 'scale', 'headers', 'footers', 'pop-up', 'report', 'landscape', 'portrait'],
    permission: '',
    audience: 'Everyone',
  },
  {
    slug: 'printing-setup',
    title: 'Printing: setup',
    description: 'Configure print settings for the company and per branch: header, logo, bank and UPI details, columns, default format and copies.',
    file: 'printing-setup.md',
    topics: ['print settings', 'branch override', 'inherit', 'logo', 'header', 'footer', 'terms', 'bank', 'UPI', 'QR', 'copies', 'copy labels', 'HSN', 'GST', 'default format'],
    permission: 'PrintSettings.Manage',
    audience: 'Administrators',
  },
  {
    slug: 'printer-test-checklist',
    title: 'Printer test checklist',
    description: 'Step-by-step checks for a new printer or a new branch: thermal, A4/A5, reports, reprints, and how to report a problem.',
    file: 'printer-test-checklist.md',
    topics: ['test', 'checklist', 'QA', 'new printer', 'new branch', 'troubleshooting'],
    permission: 'PrintSettings.Manage',
    audience: 'Administrators',
  },
];

export interface HelpTarget {
  manual: string;
  section: string;
}

/** Every contextual "How to set up" link (MR4). manuals.content.spec.ts checks each section id exists. */
export const HELP_TARGETS = {
  printSettings: { manual: 'printing-setup', section: 'print-settings-page' },
  printDialog: { manual: 'printing-daily', section: 'browser-settings' },
  reportPrint: { manual: 'printing-daily', section: 'reports' },
} as const satisfies Record<string, HelpTarget>;

export function findManual(slug: string): ManualDef | undefined {
  return MANUALS.find((m) => m.slug === slug);
}
