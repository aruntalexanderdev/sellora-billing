import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import type { Observable } from 'rxjs';
import { problemMessage, toProblem } from '../../../../core/http/api-errors';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import { LoadError } from '../../../../shared/scope/load-error';
import { UiBadge } from '../../../../shared/ui/badge/badge';
import { UiButton } from '../../../../shared/ui/button/button';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { ReasonPrompt } from '../../../administration/access-ui/reason-prompt';
import type { OfferAction, OfferDetail as OfferDetailModel } from '../offers.models';
import { OffersService } from '../offers.service';
import { appliesToText, branchesText, daysText, discountText, isLineOffer, kindLabel, levelsText, statusLabel, statusTone, targetText, wallTime } from '../offer-text';

const HISTORY_LABELS: Record<string, string> = {
  'offer.created': 'Created', 'offer.updated': 'Edited', 'offer.submitted': 'Submitted', 'offer.approved': 'Approved', 'offer.rejected': 'Rejected',
  'offer.paused': 'Paused', 'offer.resumed': 'Resumed', 'offer.ended': 'Ended',
};

/** One offer with its terms, history and the buttons the server says the user may press (R5a). */
@Component({
  selector: 'app-offer-detail',
  standalone: true,
  imports: [DatePipe, RouterLink, UiBadge, UiButton, LoadError, ReasonPrompt],
  templateUrl: './offer-detail.html',
  styleUrl: './offer-detail.scss',
})
export class OfferDetail implements OnInit {
  private readonly service = inject(OffersService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly toast = inject(ToastService);
  private readonly priceLevels = inject(PriceLevelsService);

  readonly detail = signal<OfferDetailModel | null>(null);
  readonly offer = computed(() => this.detail()?.offer ?? null);
  readonly loadError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly rejecting = signal(false);
  readonly levels = signal(PriceLevelsService.fallback());

  /** A company offer read by a branch user: nothing can be done here. */
  readonly readOnlyCompanyOffer = computed(() => {
    const o = this.offer();
    return !!o && !o.branch && o.actions.length === 0 && o.status !== 'Ended';
  });

  readonly discount = discountText;
  readonly appliesTo = appliesToText;
  readonly days = daysText;
  readonly where = branchesText;
  readonly kind = kindLabel;
  readonly line = isLineOffer;
  readonly time = wallTime;
  readonly target = targetText;
  readonly status = statusLabel;
  readonly tone = statusTone;
  readonly levelsOf = levelsText;
  readonly historyLabel = (action: string): string => HISTORY_LABELS[action] ?? action;

  can(action: OfferAction): boolean {
    return this.offer()?.actions.includes(action) ?? false;
  }

  ngOnInit(): void {
    this.priceLevels.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    this.load();
  }

  load(): void {
    this.loadError.set(null);
    this.service.get(this.route.snapshot.paramMap.get('id') ?? '').subscribe({
      next: (d) => this.detail.set(d),
      error: (err) => this.loadError.set(problemMessage(toProblem(err))),
    });
  }

  submit(): void {
    this.run((id, v) => this.service.command(id, 'submit', v), (d) => (d.offer.status === 'Pending' ? 'Sent to the company for approval.' : 'The offer is live from its start time.'));
  }

  approve(): void {
    this.run((id, v) => this.service.command(id, 'approve', v), () => 'Approved.');
  }

  reject(reason: string | null): void {
    if (reason) this.run((id, v) => this.service.reject(id, v, reason), () => 'Rejected. The branch is told why.');
  }

  pause(): void {
    this.run((id, v) => this.service.command(id, 'pause', v), () => 'Paused. It no longer applies at billing.');
  }

  resume(): void {
    this.run((id, v) => this.service.command(id, 'resume', v), () => 'Resumed.');
  }

  async end(): Promise<void> {
    const ok = await this.confirm.ask({
      title: `End ${this.offer()?.name}?`, body: 'It stops applying at billing at once and cannot be started again. Bills already made do not change.', confirmLabel: 'End offer', destructive: true,
    });
    if (ok) this.run((id, v) => this.service.command(id, 'end', v), () => 'Ended.');
  }

  async remove(): Promise<void> {
    const o = this.offer();
    if (!o || this.busy()) return;
    if (!(await this.confirm.ask({ title: `Delete ${o.name}?`, body: 'This draft was never submitted. It will be removed.', confirmLabel: 'Delete draft', destructive: true }))) return;
    this.busy.set(true);
    this.service.delete(o.id).subscribe({
      next: () => {
        this.toast.show('Draft deleted.');
        this.router.navigate(['/sales/offers']);
      },
      error: (err) => this.fail(err),
    });
  }

  private run(call: (id: string, version: number) => Observable<OfferDetailModel>, done: (d: OfferDetailModel) => string): void {
    const o = this.offer();
    if (!o || this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    call(o.id, o.version).subscribe({
      next: (d) => {
        this.busy.set(false);
        this.rejecting.set(false);
        this.detail.set(d);
        this.toast.show(done(d));
      },
      error: (err) => this.fail(err),
    });
  }

  private fail(err: unknown): void {
    this.busy.set(false);
    const problem = toProblem(err);
    this.error.set(problemMessage(problem));
    if (problem?.status === 409) {
      this.rejecting.set(false);
      this.load(); // someone else changed it: show the new state under the message
    }
  }
}
