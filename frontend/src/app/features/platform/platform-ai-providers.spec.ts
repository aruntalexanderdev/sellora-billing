import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import type { AiConnection, AiPlatformStatus } from '../../shared/ai/ai.models';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { CONCURRENCY_MESSAGE, KEY_RING_WARNING, PlatformAiProviders } from './platform-ai-providers';
import { PlatformService } from './platform.service';

const conn = (over: Partial<AiConnection> = {}): AiConnection => ({
  id: 'c1', name: 'Main', providerType: 'OpenAi', capability: 'Text', endpointUrl: null, modelName: 'gpt-x', hasApiKey: true, apiKeyHint: 'f3a9',
  timeoutSeconds: 15, maxConcurrentRequests: 4, isEnabled: true, isDefault: true, lastTestedAt: null, lastTestResult: null, lastLatencyMs: null,
  lastError: null, lastErrorAt: null, createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-01T00:00:00Z', version: 7, ...over,
});
const status = (over: Partial<AiPlatformStatus> = {}): AiPlatformStatus => ({ deploymentEnabled: true, allowCustomEndpoints: false, keyRingProtected: true, ...over });

function mount(opts: { status?: AiPlatformStatus; items?: AiConnection[]; update?: () => unknown; create?: () => unknown; test?: () => unknown } = {}) {
  const service = {
    aiStatus: vi.fn().mockReturnValue(of(opts.status ?? status())),
    aiConnections: vi.fn().mockReturnValue(of(opts.items ?? [conn()])),
    createAiConnection: vi.fn(opts.create ?? (() => of(conn()))),
    updateAiConnection: vi.fn(opts.update ?? (() => of(conn()))),
    testAiConnection: vi.fn(opts.test ?? (() => of({ ok: true, latencyMs: 120, error: null }))),
  };
  const toast = { show: vi.fn(), error: vi.fn() };
  TestBed.configureTestingModule({ providers: [{ provide: PlatformService, useValue: service }, { provide: ToastService, useValue: toast }] });
  const f = TestBed.createComponent(PlatformAiProviders);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  const providerOptions = () => Array.from(el.querySelectorAll('#ai-provider option')).map((o) => (o as HTMLOptionElement).value);
  const pickProvider = (value: string) => {
    const sel = el.querySelector('#ai-provider') as HTMLSelectElement;
    sel.value = value;
    sel.dispatchEvent(new Event('change'));
    f.detectChanges();
  };
  return { f, c: f.componentInstance, el, q, service, toast, providerOptions, pickProvider };
}

describe('PlatformAiProviders', () => {
  describe('api key is write-only (AC5)', () => {
    it('edit_existingKey_isNeverPrefilledOrRendered', () => {
      const { f, c, q, el } = mount();
      c.startEdit(conn());
      f.detectChanges();
      const key = q('ai-key') as HTMLInputElement;
      expect(key.type).toBe('password');
      expect(key.value).toBe('');
      expect(c.form.controls.apiKey.value).toBe('');
      expect(el.innerHTML).not.toContain('sk-');
    });

    it('edit_existingKey_placeholderShowsHintOnly', () => {
      const { f, c, q } = mount();
      c.startEdit(conn({ apiKeyHint: 'f3a9' }));
      f.detectChanges();
      expect((q('ai-key') as HTMLInputElement).placeholder).toContain('f3a9');
      expect((q('ai-key') as HTMLInputElement).placeholder).toContain('leave blank');
    });

    it('create_hasNoPlaceholderHint', () => {
      const { f, c, q } = mount();
      c.startCreate();
      f.detectChanges();
      expect((q('ai-key') as HTMLInputElement).placeholder).toBe('');
    });

    it('list_showsMaskedHintNeverTheKey', () => {
      const { el } = mount();
      expect(el.textContent).toContain('•••• f3a9');
    });

    it('save_blankKeyOnEdit_sendsNullKeyAndVersion', () => {
      const { f, c, service } = mount();
      c.startEdit(conn());
      f.detectChanges();
      c.save();
      expect(service.updateAiConnection).toHaveBeenCalledTimes(1);
      const [id, body] = service.updateAiConnection.mock.calls[0] as unknown as [string, Record<string, unknown>];
      expect(id).toBe('c1');
      expect(body['apiKey']).toBeNull();
      expect(body['version']).toBe(7);
      expect(body['capability']).toBe('Text');
    });

    it('save_newKeyOnEdit_sendsTheTrimmedKey', () => {
      const { f, c, service } = mount();
      c.startEdit(conn());
      f.detectChanges();
      c.form.controls.apiKey.setValue('  sk-new  ');
      c.save();
      expect((service.updateAiConnection.mock.calls[0] as unknown as unknown[])[1]).toMatchObject({ apiKey: 'sk-new' });
    });

    it('save_blankKeyOnCreate_isRejectedWithoutCallingTheApi', () => {
      const { f, c, service } = mount();
      c.startCreate();
      c.form.patchValue({ name: 'New', modelName: 'gpt' });
      c.save();
      expect(service.createAiConnection).not.toHaveBeenCalled();
      expect(c.form.controls.apiKey.errors?.['required']).toBeTruthy();
      f.detectChanges();
    });

    it('close_clearsTheKeyControl', () => {
      const { f, c } = mount();
      c.startCreate();
      c.form.controls.apiKey.setValue('sk-typed');
      c.close();
      f.detectChanges();
      expect(c.form.controls.apiKey.value).toBe('');
    });
  });

  describe('endpoint url and provider options', () => {
    it('endpointField_hiddenForOpenAiAnthropicGemini_shownForAzureAndCompatible', () => {
      const { f, c, el, pickProvider } = mount({ status: status({ allowCustomEndpoints: true }) });
      c.startCreate();
      f.detectChanges();
      for (const hidden of ['OpenAi', 'Anthropic', 'Gemini']) {
        pickProvider(hidden);
        expect(el.querySelector('#ai-endpoint')).toBeNull();
      }
      for (const shown of ['AzureOpenAi', 'OpenAiCompatible']) {
        pickProvider(shown);
        expect(el.querySelector('#ai-endpoint')).not.toBeNull();
      }
    });

    it('save_azureWithoutEndpoint_isRejected', () => {
      const { f, c, service, pickProvider } = mount();
      c.startCreate();
      f.detectChanges();
      pickProvider('AzureOpenAi');
      c.form.patchValue({ name: 'Az', modelName: 'dep', apiKey: 'k' });
      c.save();
      expect(service.createAiConnection).not.toHaveBeenCalled();
      expect(c.form.controls.endpointUrl.errors?.['required']).toBeTruthy();
    });

    it('save_azureWithEndpoint_sendsEndpointAndOpenAiSendsNull', () => {
      const { f, c, service, pickProvider } = mount();
      c.startCreate();
      f.detectChanges();
      pickProvider('AzureOpenAi');
      c.form.patchValue({ name: 'Az', modelName: 'dep', apiKey: 'k', endpointUrl: ' https://x.openai.azure.com ' });
      c.save();
      expect((service.createAiConnection.mock.calls[0] as unknown as unknown[])[0]).toMatchObject({ providerType: 'AzureOpenAi', endpointUrl: 'https://x.openai.azure.com', apiKey: 'k' });
      pickProvider('OpenAi');
      c.form.patchValue({ endpointUrl: 'https://ignored', name: 'Oa', modelName: 'gpt', apiKey: 'k2' });
      c.save();
      expect((service.createAiConnection.mock.calls[1] as unknown as unknown[])[0]).toMatchObject({ providerType: 'OpenAi', endpointUrl: null });
    });

    it('openAiCompatible_hiddenWhenCustomEndpointsNotAllowed', () => {
      const { f, c, providerOptions } = mount({ status: status({ allowCustomEndpoints: false }) });
      c.startCreate();
      f.detectChanges();
      expect(providerOptions()).toEqual(['OpenAi', 'Anthropic', 'Gemini', 'AzureOpenAi']);
    });

    it('openAiCompatible_offeredWhenCustomEndpointsAllowed', () => {
      const { f, c, providerOptions } = mount({ status: status({ allowCustomEndpoints: true }) });
      c.startCreate();
      f.detectChanges();
      expect(providerOptions()).toContain('OpenAiCompatible');
    });

    it('openAiCompatible_existingConnectionStaysEditableWhenNotAllowed', () => {
      const { f, c, providerOptions } = mount({ status: status({ allowCustomEndpoints: false }) });
      c.startEdit(conn({ providerType: 'OpenAiCompatible', endpointUrl: 'https://llm.local' }));
      f.detectChanges();
      expect(providerOptions()).toContain('OpenAiCompatible');
    });
  });

  describe('test connection', () => {
    it('test_ok_showsLatencyInTableAndToast', () => {
      const { c, toast, service } = mount({ test: () => of({ ok: true, latencyMs: 120, error: null }) });
      c.test(conn());
      TestBed.tick();
      expect(service.testAiConnection).toHaveBeenCalledWith('c1');
      expect(toast.show).toHaveBeenCalledWith(expect.stringContaining('120 ms'));
      expect(c.tests()['c1']).toEqual({ ok: true, latencyMs: 120, error: null });
    });

    it('test_failed_showsErrorToastAndFailedRow', () => {
      const { f, c, el, toast } = mount({ test: () => of({ ok: false, latencyMs: 0, error: 'Unauthorized' }) });
      c.test(conn());
      f.detectChanges();
      expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('Unauthorized'));
      expect(el.textContent).toContain('Failed: Unauthorized');
    });

    it('test_okRow_rendersOkWithLatency', () => {
      const { f, c, el } = mount();
      c.test(conn());
      f.detectChanges();
      expect(el.textContent).toContain('OK · 120 ms');
    });

    it('test_httpError_showsErrorToastAndReleasesTheButton', () => {
      const { c, toast } = mount({ test: () => throwError(() => new HttpErrorResponse({ status: 500, error: {} })) });
      c.test(conn());
      expect(toast.error).toHaveBeenCalled();
      expect(c.testing()).toBeNull();
    });
  });

  describe('banners', () => {
    it('deploymentDisabled_showsDeploymentBanner', () => {
      const { q } = mount({ status: status({ deploymentEnabled: false }) });
      expect(q('banner-deployment')).not.toBeNull();
      expect(q('banner-keyring')).toBeNull();
    });

    it('keyRingUnprotected_showsKeyRingWarning', () => {
      const { q } = mount({ status: status({ keyRingProtected: false }) });
      expect(q('banner-keyring')!.textContent).toContain(KEY_RING_WARNING);
      expect(q('banner-deployment')).toBeNull();
    });

    it('healthyDeployment_showsNoBanner', () => {
      const { q } = mount();
      expect(q('banner-deployment')).toBeNull();
      expect(q('banner-keyring')).toBeNull();
    });
  });

  describe('save errors', () => {
    it('save_409_showsConcurrencyMessageWithReloadAndKeepsModalOpen', () => {
      const { f, c, q, service } = mount({ update: () => throwError(() => new HttpErrorResponse({ status: 409, error: { title: 'conflict' } })) });
      c.startEdit(conn());
      f.detectChanges();
      c.save();
      f.detectChanges();
      expect(q('ai-banner')!.textContent).toContain(CONCURRENCY_MESSAGE);
      expect(q('ai-banner')!.querySelector('button')).not.toBeNull();
      expect(c.open()).toBe(true);
      expect(c.saving()).toBe(false);
      c.reload();
      expect(c.open()).toBe(false);
      expect(service.aiConnections).toHaveBeenCalledTimes(2);
    });

    it('save_400FieldError_mapsOntoTheControl', () => {
      const problem = { title: 'Validation failed', errors: { ModelName: ['Model is not allowed.'] } };
      const { f, c } = mount({ update: () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })) });
      c.startEdit(conn());
      f.detectChanges();
      c.save();
      expect(c.form.controls.modelName.errors?.['server']).toBe('Model is not allowed.');
    });

    it('save_success_closesToastsAndReloads', () => {
      const { f, c, toast, service } = mount();
      c.startEdit(conn());
      f.detectChanges();
      c.save();
      expect(toast.show).toHaveBeenCalledWith('AI provider updated.');
      expect(c.open()).toBe(false);
      expect(service.aiConnections).toHaveBeenCalledTimes(2);
    });
  });
});
