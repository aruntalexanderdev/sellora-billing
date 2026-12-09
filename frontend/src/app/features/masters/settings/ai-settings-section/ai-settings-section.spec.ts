import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../../core/auth/auth.service';
import { AiCapabilitiesService } from '../../../../shared/ai/ai-capabilities.service';
import type { AiSettings } from '../../../../shared/ai/ai.models';
import { AiService } from '../../../../shared/ai/ai.service';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { AI_CONSENT_BODY, AiSettingsSection } from './ai-settings-section';

const settings = (over: Partial<AiSettings> = {}): AiSettings => ({
  isEnabled: false, voiceMode: 'Off', monthlyRequestCap: null, monthlyTokenCap: null, enabledAt: null, enabledByName: null,
  requestsThisMonth: 12, providerConfigured: true, deploymentEnabled: true, ...over,
});

function mount(opts: { perms?: string[]; settings?: AiSettings; update?: (req: unknown) => unknown } = {}) {
  const perms = opts.perms ?? ['Masters.View', 'Masters.Edit'];
  const api = {
    settings: vi.fn().mockReturnValue(of(opts.settings ?? settings())),
    updateSettings: vi.fn(opts.update ?? ((r: { isEnabled: boolean }) => of(settings({ isEnabled: r.isEnabled })))),
  };
  const capabilities = { invalidate: vi.fn() };
  const toast = { show: vi.fn(), error: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      { provide: AiService, useValue: api },
      { provide: AiCapabilitiesService, useValue: capabilities },
      { provide: AuthService, useValue: { hasPermission: (c: string) => perms.includes(c) } },
      { provide: ToastService, useValue: toast },
    ],
  });
  const confirm = TestBed.inject(ConfirmDialogService);
  const f = TestBed.createComponent(AiSettingsSection);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  const toggle = async (checked: boolean) => {
    const box = q('ai-enabled') as HTMLInputElement;
    box.checked = checked;
    box.dispatchEvent(new Event('change'));
    f.detectChanges();
    await Promise.resolve();
  };
  const answer = async (ok: boolean) => {
    confirm.respond(ok);
    await Promise.resolve();
    await Promise.resolve();
    f.detectChanges();
  };
  const submit = () => {
    f.componentInstance.save();
    f.detectChanges();
  };
  return { f, c: f.componentInstance, el, q, api, capabilities, toast, confirm, toggle, answer, submit };
}

describe('AiSettingsSection', () => {
  it('rendersNothingWithoutMastersView', () => {
    const { q, api } = mount({ perms: [] });
    expect(q('ai-settings')).toBeNull();
    expect(api.settings).not.toHaveBeenCalled();
  });

  it('loadedSettings_showUsageAndSwitchState', () => {
    const { q } = mount({ settings: settings({ isEnabled: true, requestsThisMonth: 12 }) });
    expect(q('ai-usage')!.textContent).toContain('12');
    expect((q('ai-enabled') as HTMLInputElement).checked).toBe(true);
  });

  it('noProviderConfigured_showsInfoMessage', () => {
    const { q } = mount({ settings: settings({ providerConfigured: false }) });
    expect(q('ai-no-provider')).not.toBeNull();
  });

  it('providerConfigured_hidesNoProviderInfo', () => {
    expect(mount().q('ai-no-provider')).toBeNull();
  });

  it('deploymentOff_showsDeploymentNoticeInsteadOfNoProvider', () => {
    const { q } = mount({ settings: settings({ deploymentEnabled: false, providerConfigured: false }) });
    expect(q('ai-deployment-off')).not.toBeNull();
    expect(q('ai-no-provider')).toBeNull();
  });

  describe('consent', () => {
    it('switchOn_opensConsentDialogWithNotice', async () => {
      const { toggle, confirm } = mount();
      await toggle(true);
      expect(confirm.active()?.body).toBe(AI_CONSENT_BODY);
      expect(confirm.active()?.title).toContain('AI assist');
    });

    it('consentCancelled_revertsTheToggleAndSavesNothing', async () => {
      const { toggle, answer, c, q, api } = mount();
      await toggle(true);
      await answer(false);
      expect(c.form.controls.isEnabled.value).toBe(false);
      expect((q('ai-enabled') as HTMLInputElement).checked).toBe(false);
      expect(api.updateSettings).not.toHaveBeenCalled();
    });

    it('consentConfirmed_saveSendsConsentAcceptedTrue', async () => {
      const { toggle, answer, submit, api } = mount();
      await toggle(true);
      await answer(true);
      submit();
      expect(api.updateSettings).toHaveBeenCalledWith({
        isEnabled: true, voiceMode: 'Off', monthlyRequestCap: null, monthlyTokenCap: null, consentAccepted: true,
      });
    });

    it('switchOff_asksNoConsentAndSendsConsentFalse', async () => {
      const { toggle, submit, api, confirm } = mount({ settings: settings({ isEnabled: true }) });
      await toggle(false);
      expect(confirm.active()).toBeNull();
      submit();
      expect(api.updateSettings).toHaveBeenCalledWith(expect.objectContaining({ isEnabled: false, consentAccepted: false }));
    });

    it('alreadyOnAndCapsChanged_savesWithoutConsentFlag', () => {
      const { c, submit, api } = mount({ settings: settings({ isEnabled: true }) });
      c.form.controls.monthlyRequestCap.setValue(100);
      submit();
      expect(api.updateSettings).toHaveBeenCalledWith(expect.objectContaining({ isEnabled: true, consentAccepted: false }));
    });

    it('consentIsNotReusedAfterASuccessfulSave', async () => {
      const { toggle, answer, submit, api, c } = mount();
      await toggle(true);
      await answer(true);
      submit();
      c.form.controls.monthlyRequestCap.setValue(5);
      submit();
      expect(api.updateSettings).toHaveBeenLastCalledWith(expect.objectContaining({ isEnabled: true, consentAccepted: false }));
    });
  });

  describe('save', () => {
    it('caps_areSentAsNumbersAndBlankAsNull', () => {
      const { c, submit, api } = mount();
      c.form.controls.monthlyRequestCap.setValue(500);
      c.form.controls.monthlyTokenCap.setValue(null);
      submit();
      expect(api.updateSettings).toHaveBeenCalledWith(expect.objectContaining({ monthlyRequestCap: 500, monthlyTokenCap: null }));
    });

    it('invalidCap_isNotSent', () => {
      const { c, submit, api } = mount();
      c.form.controls.monthlyRequestCap.setValue(0);
      submit();
      expect(api.updateSettings).not.toHaveBeenCalled();
    });

    it('success_invalidatesCapabilitiesAndToasts', () => {
      const { c, submit, capabilities, toast } = mount();
      c.form.controls.monthlyRequestCap.setValue(10);
      submit();
      expect(capabilities.invalidate).toHaveBeenCalledTimes(1);
      expect(toast.show).toHaveBeenCalled();
    });

    it('failure_doesNotInvalidateCapabilitiesAndShowsFieldError', () => {
      const problem = { title: 'Validation failed', errors: { consentAccepted: ['Consent is required.'] } };
      const { c, submit, capabilities } = mount({ update: () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })) });
      c.form.controls.isEnabled.setValue(true);
      submit();
      expect(capabilities.invalidate).not.toHaveBeenCalled();
      expect(c.form.controls.isEnabled.errors?.['server']).toBe('Consent is required.');
    });
  });

  describe('permissions', () => {
    it('saveButton_hiddenWithoutMastersEdit', () => {
      const { el, c } = mount({ perms: ['Masters.View'] });
      expect(el.querySelector('button[type="submit"]')).toBeNull();
      expect(c.form.disabled).toBe(true);
    });

    it('saveButton_shownWithMastersEdit', () => {
      const { el } = mount();
      expect(el.querySelector('button[type="submit"]')).not.toBeNull();
    });
  });
});
