import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Subject, catchError, debounceTime, map, of, switchMap, tap } from 'rxjs';
import { ContextService } from '../../../../core/context/context.service';
import { applyProblem, toProblem } from '../../../../core/http/api-errors';
import { IdempotentSubmission } from '../../../../core/idempotency';
import type { HasUnsavedChanges } from '../../../../core/unsaved-changes.guard';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { UiAiAssist } from '../../../../shared/ai/ai-assist/ai-assist';
import { UiButton } from '../../../../shared/ui/button/button';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { RolesService } from '../../roles/roles.service';
import type { RoleListItem } from '../../roles/roles.models';
import {
  HTML_MESSAGE,
  expiryAfterScheduleValidator,
  noHtmlValidator,
  notBlankValidator,
  reachText,
  scheduledInFutureValidator,
  toIso,
} from '../announcements.logic';
import { MESSAGE_MAX, TITLE_MAX, type AnnouncementPriority, type CreateAnnouncementRequest } from '../announcements.models';
import { AnnouncementsService } from '../announcements.service';

export const PREVIEW_DEBOUNCE_MS = 300;

@Component({
  selector: 'app-announcement-form',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, UiButton, UiAiAssist],
  providers: [AiAssistTracker],
  templateUrl: './announcement-form.html',
  styleUrl: '../../users/user-form/user-form.scss',
})
export class AnnouncementForm implements OnInit, OnDestroy, HasUnsavedChanges {
  private readonly aiTracker = inject(AiAssistTracker);
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(AnnouncementsService);
  private readonly rolesService = inject(RolesService);
  private readonly context = inject(ContextService);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);

  readonly titleMax = TITLE_MAX;
  readonly messageMax = MESSAGE_MAX;
  readonly htmlMessage = HTML_MESSAGE;

  /** Only branches the caller can act in; company-level users get every branch through the same list (AC35/AC36). */
  readonly branches = computed(() => this.context.allowedBranches());
  readonly roles = signal<RoleListItem[]>([]);

  readonly form = this.fb.nonNullable.group({
    title: ['', [Validators.required, notBlankValidator, Validators.maxLength(TITLE_MAX), noHtmlValidator]],
    message: ['', [Validators.required, notBlankValidator, Validators.maxLength(MESSAGE_MAX), noHtmlValidator]],
    priority: ['Info' as AnnouncementPriority, Validators.required],
    branchIds: new FormControl<string[]>([], { nonNullable: true }),
    roleIds: new FormControl<string[]>([], { nonNullable: true }),
    scheduledAt: ['', scheduledInFutureValidator()],
    expiresAt: ['', expiryAfterScheduleValidator('scheduledAt')],
  });

  private readonly messageValue = toSignal(this.form.controls.message.valueChanges, { initialValue: '' });
  readonly messageLength = computed(() => this.messageValue().length);

  readonly selectedBranchIds = signal<string[]>([]);
  readonly selectedRoleIds = signal<string[]>([]);

  /** null = nothing chosen yet / not loaded; number = server preview (sender excluded). */
  readonly recipientCount = signal<number | null>(null);
  readonly previewLoading = signal(false);
  readonly previewError = signal<string | null>(null);
  readonly reach = computed(() => reachText(this.recipientCount()));
  readonly hasTargets = computed(() => this.selectedBranchIds().length > 0 || this.selectedRoleIds().length > 0);
  /** AC37a: why Send is disabled, shown next to the button. */
  readonly sendBlockedReason = computed<string | null>(() => {
    if (!this.hasTargets()) return 'Choose at least one branch or role.';
    if (this.previewLoading()) return 'Checking who will receive this...';
    if (this.previewError()) return 'The recipient check failed. Change the targets or try again.';
    if (this.recipientCount() === 0) return 'No users match these targets.';
    if (this.recipientCount() === null) return 'Checking who will receive this...';
    return null;
  });

  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  private saved = false;
  private readonly submission = new IdempotentSubmission();
  private readonly targets$ = new Subject<{ branchIds: string[]; roleIds: string[] }>();

  constructor() {
    this.targets$
      .pipe(
        tap(() => {
          this.recipientCount.set(null);
          this.previewError.set(null);
        }),
        debounceTime(PREVIEW_DEBOUNCE_MS),
        switchMap((t) => {
          if (t.branchIds.length === 0 && t.roleIds.length === 0) {
            this.previewLoading.set(false);
            return of(null);
          }
          this.previewLoading.set(true);
          return this.service.preview(t).pipe(
            map((r) => r.recipientCount),
            catchError((err) => {
              this.previewError.set(applyProblem(this.form, toProblem(err)) ?? 'Those targets are not allowed.');
              return of(null);
            }),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((count) => {
        this.previewLoading.set(false);
        this.recipientCount.set(count);
      });
    this.form.controls.scheduledAt.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => {
      this.form.controls.expiresAt.updateValueAndValidity({ emitEvent: false });
    });
  }

  ngOnInit(): void {
    // Company roles; branch holders without Roles.View simply get no role targeting.
    this.rolesService.list().subscribe({
      next: (r) => this.roles.set(r.filter((x) => x.isActive)),
      error: () => this.roles.set([]),
    });
  }

  ngOnDestroy(): void {
    this.targets$.complete();
  }

  hasUnsavedChanges(): boolean {
    return !this.saved && this.form.dirty;
  }

  toggleBranch(id: string, checked: boolean): void {
    this.toggle(this.selectedBranchIds, this.form.controls.branchIds, id, checked);
  }

  toggleRole(id: string, checked: boolean): void {
    this.toggle(this.selectedRoleIds, this.form.controls.roleIds, id, checked);
  }

  private toggle(sig: ReturnType<typeof signal<string[]>>, control: FormControl<string[]>, id: string, checked: boolean): void {
    const next = checked ? [...new Set([...sig(), id])] : sig().filter((x) => x !== id);
    sig.set(next);
    control.setValue(next);
    control.markAsDirty();
    this.targets$.next({ branchIds: this.selectedBranchIds(), roleIds: this.selectedRoleIds() });
  }

  get canSend(): boolean {
    return this.sendBlockedReason() === null && !this.saving();
  }

  submit(): void {
    this.serverError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    if (!this.canSend) return;
    const v = this.form.getRawValue();
    const request: CreateAnnouncementRequest = {
      title: v.title.trim(),
      message: v.message.trim(),
      priority: v.priority,
      branchIds: v.branchIds,
      roleIds: v.roleIds,
      scheduledAt: toIso(v.scheduledAt),
      expiresAt: toIso(v.expiresAt),
    };
    const aiList = this.aiTracker.fieldsFor({ title: request.title, message: request.message }); // D16 message, D17 title
    if (aiList.length) request.aiAssistedFields = aiList;
    this.saving.set(true);
    this.service.create(request, this.submission.keyFor(request)).subscribe({
      next: () => {
        this.submission.succeeded();
        this.aiTracker.reset();
        this.saving.set(false);
        this.saved = true;
        this.toast.show(request.scheduledAt ? 'Announcement scheduled.' : 'Announcement sent.');
        this.router.navigateByUrl('/administration/announcements');
      },
      error: (err) => {
        this.submission.failed(err);
        this.saving.set(false);
        const problem = toProblem(err);
        // `recipients` (0 users) has no control: it falls through to the banner.
        this.serverError.set(applyProblem(this.form, problem));
      },
    });
  }
}
