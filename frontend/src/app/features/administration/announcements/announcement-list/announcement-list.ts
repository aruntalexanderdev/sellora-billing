import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { toProblem, problemMessage } from '../../../../core/http/api-errors';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { UiAiAssist } from '../../../../shared/ai/ai-assist/ai-assist';
import { UiButton } from '../../../../shared/ui/button/button';
import { UiDataTable } from '../../../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../../../shared/ui/data-table/data-table.types';
import { UiModal } from '../../../../shared/ui/modal/modal';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { AnnouncementsService } from '../announcements.service';
import { STATUS_TONE, canRecall, notBlankValidator } from '../announcements.logic';
import { RECALL_REASON_MAX, type AnnouncementDto } from '../announcements.models';

const COLS: DataTableColumn[] = [
  { label: 'Announcement', align: 'left' },
  { label: 'Priority', align: 'left' },
  { label: 'Sender', align: 'left' },
  { label: 'Sent', align: 'left' },
  { label: 'Targets', align: 'left' },
  { label: 'Recipients', align: 'right' },
  { label: 'Status', align: 'left' },
  { label: '', align: 'right' },
];

const PAGE_SIZE = 25;

function fmt(iso?: string | null): string {
  return iso ? new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '-';
}

@Component({
  selector: 'app-announcement-list',
  standalone: true,
  imports: [ReactiveFormsModule, UiDataTable, UiButton, UiModal, UiAiAssist],
  providers: [AiAssistTracker],
  templateUrl: './announcement-list.html',
  styleUrl: '../../users/user-list/user-list.scss',
})
export class AnnouncementList implements OnInit {
  private readonly aiTracker = inject(AiAssistTracker);
  private readonly service = inject(AnnouncementsService);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);

  readonly cols = COLS;
  readonly state = signal<DataTableState>('loading');
  readonly items = signal<AnnouncementDto[]>([]);
  readonly page = signal(1);
  readonly total = signal(0);
  readonly hasPrev = computed(() => this.page() > 1);
  readonly hasNext = computed(() => this.page() * PAGE_SIZE < this.total());

  readonly recallTarget = signal<AnnouncementDto | null>(null);
  readonly recalling = signal(false);
  readonly recallError = signal<string | null>(null);
  readonly reasonMax = RECALL_REASON_MAX;
  readonly reason = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, notBlankValidator, Validators.maxLength(RECALL_REASON_MAX)],
  });

  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((a) => ({
      cells: [
        { kind: 'text', text: a.title, sub: a.message.length > 90 ? `${a.message.slice(0, 90)}...` : a.message, weight: '600', wrap: 'normal' },
        { kind: 'badge', text: a.priority, tone: a.priority === 'Warning' ? 'warn' : 'info' },
        { kind: 'text', text: a.senderName, color: 'var(--color-text-muted)' },
        { kind: 'text', text: fmt(a.scheduledAt ?? a.createdAt), sub: a.expiresAt ? `Expires ${fmt(a.expiresAt)}` : undefined },
        { kind: 'text', text: targetsText(a), color: 'var(--color-text-muted)' },
        { kind: 'text', text: a.recipientCountAtSend == null ? '-' : String(a.recipientCountAtSend), align: 'right' },
        { kind: 'badge', text: a.status, tone: STATUS_TONE[a.status] },
        {
          kind: 'actions',
          actions: canRecall(a.status) ? [{ label: 'Recall', onClick: () => this.openRecall(a) }] : [],
        },
      ],
    })),
  );

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.state.set('loading');
    this.service.list(this.page(), PAGE_SIZE).subscribe({
      next: (r) => {
        this.items.set(r.items);
        this.total.set(r.total);
        this.state.set('ready');
      },
      error: () => this.state.set('error'),
    });
  }

  goTo(delta: number): void {
    this.page.update((p) => Math.max(1, p + delta));
    this.load();
  }

  compose(): void {
    this.router.navigate(['/administration/announcements/new']);
  }

  openRecall(a: AnnouncementDto): void {
    this.reason.reset('');
    this.aiTracker.reset();
    this.recallError.set(null);
    this.recallTarget.set(a);
  }

  closeRecall(): void {
    if (this.recalling()) return;
    this.aiTracker.reset();
    this.recallTarget.set(null);
  }

  /** Reason is mandatory (AC40 audit). The server decides who may recall (403 for anyone but the sender / an Administrator). */
  confirmRecall(): void {
    const target = this.recallTarget();
    if (!target) return;
    if (this.reason.invalid) {
      this.reason.markAsTouched();
      return;
    }
    this.recalling.set(true);
    this.recallError.set(null);
    const reason = this.reason.value.trim();
    const aiList = this.aiTracker.fieldsFor({ reason });
    this.service.recall(target.id, { reason, ...(aiList.length ? { aiAssistedFields: aiList } : {}) }).subscribe({
      next: (updated) => {
        this.aiTracker.reset();
        this.recalling.set(false);
        this.recallTarget.set(null);
        this.items.update((list) => list.map((x) => (x.id === updated.id ? updated : x)));
        this.toast.show('Announcement recalled. It is removed for everyone.');
      },
      error: (err) => {
        this.recalling.set(false);
        const problem = toProblem(err);
        this.recallError.set(problem?.errors?.['reason']?.[0] ?? problemMessage(problem));
      },
    });
  }
}

function targetsText(a: AnnouncementDto): string {
  const parts: string[] = [];
  if (a.branchIds.length) parts.push(`${a.branchIds.length} ${a.branchIds.length === 1 ? 'branch' : 'branches'}`);
  if (a.roleIds.length) parts.push(`${a.roleIds.length} ${a.roleIds.length === 1 ? 'role' : 'roles'}`);
  return parts.join(', ') || '-';
}
