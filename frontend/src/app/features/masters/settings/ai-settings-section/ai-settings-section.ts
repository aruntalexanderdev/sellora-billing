import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { AuthService } from '../../../../core/auth/auth.service';
import { applyProblem, toProblem } from '../../../../core/http/api-errors';
import { AiCapabilitiesService } from '../../../../shared/ai/ai-capabilities.service';
import type { AiSettings } from '../../../../shared/ai/ai.models';
import { AiService } from '../../../../shared/ai/ai.service';
import { UiButton } from '../../../../shared/ui/button/button';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';

export const AI_CONSENT_BODY =
  'When AI assist is on, the text users choose to improve (for example a reason or a note) is sent to the AI provider configured by the platform administrator. Only that single field is sent. Sellora does not store the text you send or the suggestion. Who switched AI on and when is recorded.';

/** Whole numbers >= 1; empty = no cap. */
const capValidators = [Validators.min(1), Validators.pattern(/^\d*$/)];

/** Company settings: "AI assist" (opt-in, caps, usage). View needs Masters.View, change needs Masters.Edit. */
@Component({
  selector: 'app-ai-settings-section',
  standalone: true,
  imports: [ReactiveFormsModule, DatePipe, UiButton],
  templateUrl: './ai-settings-section.html',
  styleUrl: '../../../administration/users/user-form/user-form.scss',
})
export class AiSettingsSection implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(AiService);
  private readonly capabilities = inject(AiCapabilitiesService);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly toast = inject(ToastService);
  private readonly auth = inject(AuthService);

  readonly canView = computed(() => this.auth.hasPermission('Masters.View'));
  readonly canEdit = computed(() => this.auth.hasPermission('Masters.Edit'));
  readonly loading = signal(true);
  readonly failed = signal(false);
  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  readonly settings = signal<AiSettings | null>(null);
  /** The user confirmed the notice in this session; sent as `consentAccepted` with the switch-on save. */
  private readonly consent = signal(false);

  readonly form = this.fb.nonNullable.group({
    isEnabled: [false],
    monthlyRequestCap: [null as number | null, capValidators],
    monthlyTokenCap: [null as number | null, capValidators],
  });

  ngOnInit(): void {
    if (!this.canView()) {
      this.loading.set(false);
      return;
    }
    this.api.settings().subscribe({
      next: (s) => {
        this.apply(s);
        this.loading.set(false);
      },
      error: () => {
        this.failed.set(true);
        this.loading.set(false);
      },
    });
  }

  /** Turning AI on asks for consent first; declining puts the switch back. */
  async onToggle(checked: boolean): Promise<void> {
    const control = this.form.controls.isEnabled;
    if (!checked) {
      this.consent.set(false);
      return;
    }
    const ok = await this.confirm.ask({ title: 'Turn on AI assist?', body: AI_CONSENT_BODY, confirmLabel: 'Turn on' });
    this.consent.set(ok);
    if (!ok) control.setValue(false);
  }

  save(): void {
    this.serverError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const num = (x: unknown) => (x === null || x === '' ? null : Number(x));
    this.saving.set(true);
    this.api
      .updateSettings({
        isEnabled: v.isEnabled,
        voiceMode: 'Off',
        monthlyRequestCap: num(v.monthlyRequestCap),
        monthlyTokenCap: num(v.monthlyTokenCap),
        consentAccepted: v.isEnabled && this.consent(),
      })
      .subscribe({
        next: (s) => {
          this.saving.set(false);
          this.apply(s);
          this.toast.show('AI assist settings saved.');
          this.capabilities.invalidate();
        },
        error: (err: HttpErrorResponse) => {
          this.saving.set(false);
          this.serverError.set(applyProblem(this.form, toProblem(err), { consentAccepted: 'isEnabled' }));
        },
      });
  }

  private apply(s: AiSettings): void {
    this.settings.set(s);
    this.consent.set(false);
    this.form.reset({ isEnabled: s.isEnabled, monthlyRequestCap: s.monthlyRequestCap, monthlyTokenCap: s.monthlyTokenCap });
    if (this.canEdit()) this.form.enable();
    else this.form.disable();
  }
}
