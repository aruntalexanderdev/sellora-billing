import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { problemMessage, toProblem } from '../../core/http/api-errors';
import { GATEWAY_LABELS, type PlatformGateway, type PlatformGatewayCompany } from '../../shared/payments/gateway.models';
import { UiDataTable } from '../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../shared/ui/data-table/data-table.types';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { ReasonPrompt } from '../administration/access-ui/reason-prompt';
import { PlatformService } from './platform.service';

export const PAYMENT_GATEWAY_FEATURE = 'PaymentGateway';

const GATEWAY_COLS: DataTableColumn[] = [
  { label: 'Gateway', align: 'left' },
  { label: 'Status', align: 'left' },
  { label: '', align: 'right' },
];

const COMPANY_COLS: DataTableColumn[] = [
  { label: 'Company', align: 'left' },
  { label: 'Feature', align: 'left' },
  { label: 'Gateway', align: 'left' },
  { label: 'Mode', align: 'left' },
  { label: 'Status', align: 'left' },
  { label: 'Last webhook', align: 'left' },
  { label: 'Payments this month', align: 'right' },
  { label: 'Open items', align: 'right' },
  { label: '', align: 'right' },
];

type Target = { kind: 'gateway'; item: PlatformGateway } | { kind: 'company'; item: PlatformGatewayCompany };

/**
 * Platform console, "Payment gateways" (docs/features/payment-gateway.md, PG-D12): which gateways are offered, and which companies
 * have the feature. Platform admins never see merchant keys: nothing here carries key data. Every change needs an audited reason.
 */
@Component({
  selector: 'app-platform-payment-gateways',
  standalone: true,
  imports: [UiDataTable, ReasonPrompt],
  providers: [DatePipe],
  templateUrl: './platform-payment-gateways.html',
  styleUrl: './platform.scss',
})
export class PlatformPaymentGateways implements OnInit {
  private readonly service = inject(PlatformService);
  private readonly toast = inject(ToastService);
  private readonly date = inject(DatePipe);

  readonly gatewayCols = GATEWAY_COLS;
  readonly companyCols = COMPANY_COLS;
  readonly gateways = signal<PlatformGateway[]>([]);
  readonly companies = signal<PlatformGatewayCompany[]>([]);
  readonly gatewayState = signal<DataTableState>('loading');
  readonly companyState = signal<DataTableState>('loading');
  readonly search = signal('');
  readonly target = signal<Target | null>(null);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  /** At least one gateway is offered: without one the feature cannot be switched on for a company (AC2). */
  readonly anyOffered = computed(() => this.gateways().some((g) => g.isOffered));

  readonly gatewayRows = computed<DataTableRow[]>(() =>
    this.gateways().map((g) => ({
      cells: [
        { kind: 'text', text: g.label || GATEWAY_LABELS[g.provider] || g.provider, weight: '600' },
        g.isPlanned ? { kind: 'badge', text: 'Planned', tone: 'mute' } : { kind: 'badge', text: g.isOffered ? 'Offered' : 'Not offered', tone: g.isOffered ? 'good' : 'warn' },
        {
          kind: 'actions',
          actions: g.isPlanned ? [] : [{ label: g.isOffered ? 'Stop offering' : 'Offer', onClick: () => this.ask({ kind: 'gateway', item: g }) }],
        },
      ],
    })),
  );

  readonly companyRows = computed<DataTableRow[]>(() =>
    this.companies().map((c) => ({
      cells: [
        { kind: 'text', text: c.name, weight: '600' },
        { kind: 'badge', text: c.featureEnabled ? 'On' : 'Off', tone: c.featureEnabled ? 'good' : 'mute' },
        { kind: 'text', text: c.provider ? GATEWAY_LABELS[c.provider] ?? c.provider : '—', color: 'var(--color-text-muted)' },
        { kind: 'text', text: c.mode ?? '—', color: 'var(--color-text-muted)' },
        c.status ? { kind: 'badge', text: c.status, tone: c.status === 'Enabled' ? 'good' : c.status === 'Draft' ? 'info' : 'mute' } : { kind: 'text', text: '—', color: 'var(--color-text-muted)' },
        {
          kind: 'text',
          text: c.lastWebhookAt ? `${this.date.transform(c.lastWebhookAt, 'medium')}${c.lastWebhookFailed ? ' · failed' : ''}` : '—',
          color: c.lastWebhookFailed ? 'var(--color-danger-text)' : 'var(--color-text-muted)',
        },
        { kind: 'text', text: String(c.paymentsThisMonth), align: 'right' },
        { kind: 'text', text: String(c.openItems), align: 'right' },
        {
          kind: 'actions',
          actions: [{ label: c.featureEnabled ? 'Switch off' : 'Switch on', onClick: () => this.ask({ kind: 'company', item: c }), disabled: !c.featureEnabled && !this.anyOffered() }],
        },
      ],
    })),
  );

  readonly promptTitle = computed(() => {
    const t = this.target();
    if (!t) return '';
    if (t.kind === 'gateway') return `${t.item.isOffered ? 'Stop offering' : 'Offer'} ${t.item.label}`;
    return `${t.item.featureEnabled ? 'Switch off' : 'Switch on'} payment gateway for ${t.item.name}`;
  });
  readonly promptDestructive = computed(() => {
    const t = this.target();
    return !!t && (t.kind === 'gateway' ? t.item.isOffered : t.item.featureEnabled);
  });

  ngOnInit(): void {
    this.loadGateways();
    this.loadCompanies();
  }

  loadGateways(): void {
    this.gatewayState.set('loading');
    this.service.paymentGateways().subscribe({
      next: (g) => {
        this.gateways.set(g);
        this.gatewayState.set('ready');
      },
      error: () => this.gatewayState.set('error'),
    });
  }

  loadCompanies(): void {
    this.companyState.set('loading');
    this.service.paymentGatewayCompanies(this.search().trim() || undefined).subscribe({
      next: (c) => {
        this.companies.set(c);
        this.companyState.set('ready');
      },
      error: () => this.companyState.set('error'),
    });
  }

  onSearch(value: string): void {
    this.search.set(value);
    this.loadCompanies();
  }

  ask(t: Target): void {
    this.error.set(null);
    this.target.set(t);
  }

  confirm(reason: string): void {
    const t = this.target();
    if (!t || this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    const call =
      t.kind === 'gateway'
        ? this.service.setPaymentGatewayOffered(t.item.provider, !t.item.isOffered, reason)
        : this.service.setCompanyFeature(t.item.companyId, PAYMENT_GATEWAY_FEATURE, { isEnabled: !t.item.featureEnabled, reason });
    call.subscribe({
      next: () => {
        this.busy.set(false);
        this.target.set(null);
        this.toast.show('Saved.');
        this.loadGateways();
        this.loadCompanies();
      },
      error: (err) => {
        this.busy.set(false);
        const problem = toProblem(err);
        // 400 `Provider` / `Reason`, or "no gateway is offered" when switching a company on (AC2): the server's own sentence.
        this.error.set(Object.values(problem?.errors ?? {})[0]?.[0] ?? problemMessage(problem, 'Could not save the change.'));
      },
    });
  }
}
