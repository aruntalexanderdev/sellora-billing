import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { FormControl } from '@angular/forms';
import { environment } from '../../../../environments/environment';
import { ContextService } from '../../../core/context/context.service';
import { AiAssistTracker } from '../ai-assist-tracker';
import type { AiCapabilities, ImproveTextResponse } from '../ai.models';
import { AI_LIMIT_MESSAGE, AI_UNAVAILABLE_MESSAGE, UiAiAssist } from './ai-assist';

const CAPS_URL = `${environment.apiBaseUrl}/ai/capabilities`;
const IMPROVE_URL = `${environment.apiBaseUrl}/ai/text/improve`;

const caps = (over: Partial<AiCapabilities> = {}): AiCapabilities => ({
  textAssist: true, voiceMode: 'Off', languages: ['en'], modes: ['CorrectEnglish', 'TranslateToEnglish', 'Shorter'], maxInputLength: 20, unavailableReason: null, ...over,
});
const response = (over: Partial<ImproveTextResponse> = {}): ImproveTextResponse => ({
  suggestion: 'Damaged goods.', changed: true, warnings: [], detectedLanguage: 'en', ...over,
});

@Component({
  standalone: true,
  imports: [UiAiAssist],
  template: `<ui-ai-assist field="reason" [control]="control" [maxLength]="500" />`,
})
class ControlHost {
  control = new FormControl<string | null>('damaged gods');
}

@Component({
  standalone: true,
  imports: [UiAiAssist],
  template: `<ui-ai-assist field="notes" [(value)]="text" />`,
})
class ModelHost {
  text = signal('damaged gods');
}

function mount<T extends ControlHost | ModelHost>(host: new () => T, capsOver: Partial<AiCapabilities> | null = {}) {
  const tracker = new AiAssistTracker();
  const mark = vi.spyOn(tracker, 'mark');
  const unmark = vi.spyOn(tracker, 'unmark');
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), { provide: AiAssistTracker, useValue: tracker },
      { provide: ContextService, useValue: { contextVersion: signal(0).asReadonly() } },
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture: ComponentFixture<T> = TestBed.createComponent(host);
  fixture.detectChanges();
  // Known product bug (see ai-capabilities.service.spec 'firstEffectRun'): the first mount can issue the load twice, so answer all.
  const reqs = http.match(CAPS_URL);
  expect(reqs.length).toBeGreaterThan(0);
  for (const req of reqs) {
    if (capsOver === null) req.flush({}, { status: 500, statusText: 'err' });
    else req.flush(caps(capsOver));
  }
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  const click = (id: string) => {
    q(id)!.click();
    fixture.detectChanges();
  };
  /** Opens the menu, picks the mode and answers the improve call. */
  const improve = (mode: 'CorrectEnglish' | 'TranslateToEnglish' | 'Shorter', res: ImproveTextResponse | { status: number } = response()) => {
    click('ai-improve');
    click(`ai-mode-${mode}`);
    const r = http.expectOne(IMPROVE_URL);
    if ('status' in res) r.flush({ code: 'x' }, { status: res.status, statusText: 'err' });
    else r.flush(res);
    fixture.detectChanges();
    return r;
  };
  return { fixture, host: fixture.componentInstance, tracker, mark, unmark, http, el, q, click, improve };
}

describe('UiAiAssist', () => {
  afterEach(() => vi.useRealTimers());

  describe('visibility and enablement', () => {
    it('textAssistFalse_rendersNothing', () => {
      const { q, el } = mount(ControlHost, { textAssist: false, unavailableReason: 'company_disabled' });
      expect(q('ai-improve')).toBeNull();
      expect(el.querySelector('button')).toBeNull();
    });

    it('capabilitiesRequestFails_rendersNothing', () => {
      const { q } = mount(ControlHost, null);
      expect(q('ai-improve')).toBeNull();
    });

    it('textAssistTrue_showsEnabledImproveButton', () => {
      const { q } = mount(ControlHost);
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(false);
    });

    it('emptyOrBlankText_disablesImprove', () => {
      const { q, host, fixture } = mount(ControlHost);
      host.control.setValue('');
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(true);
      host.control.setValue('   ');
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(true);
    });

    it('textLongerThanMaxInputLength_disablesImprove', () => {
      const { q, host, fixture } = mount(ControlHost);
      host.control.setValue('x'.repeat(21));
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(true);
      expect(q('ai-improve')!.getAttribute('title')).toContain('Too long');
      host.control.setValue('x'.repeat(20));
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(false);
    });

    it('disabledControl_disablesImprove', () => {
      const { q, host, fixture } = mount(ControlHost);
      host.control.disable();
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(true);
      host.control.enable();
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(false);
    });

    it('menu_listsOnlyModesTheServerOffers', () => {
      const { click, q } = mount(ControlHost, { modes: ['Shorter'] });
      click('ai-improve');
      expect(q('ai-mode-Shorter')).not.toBeNull();
      expect(q('ai-mode-CorrectEnglish')).toBeNull();
    });
  });

  describe('preview, accept, keep, revert (control variant)', () => {
    it('improve_sendsTextModeAndMaxLength', () => {
      const { improve } = mount(ControlHost);
      const r = improve('Shorter');
      expect(r.request.body).toEqual({ text: 'damaged gods', mode: 'Shorter', maxLength: 500 });
    });

    it('preview_beforeAccept_leavesControlUntouchedAndPristine', () => {
      const { improve, host, q, mark } = mount(ControlHost);
      improve('CorrectEnglish');
      expect(q('ai-preview')).not.toBeNull();
      expect(q('ai-suggestion')!.textContent).toContain('Damaged goods.');
      expect(host.control.value).toBe('damaged gods');
      expect(host.control.dirty).toBe(false);
      expect(mark).not.toHaveBeenCalled();
    });

    it('accept_setsValueMarksDirtyAndTracksFieldAndMode', () => {
      const { improve, host, click, q, mark } = mount(ControlHost);
      improve('CorrectEnglish');
      click('ai-accept');
      expect(host.control.value).toBe('Damaged goods.');
      expect(host.control.dirty).toBe(true);
      expect(mark).toHaveBeenCalledWith('reason', 'CorrectEnglish', 'en');
      expect(q('ai-preview')).toBeNull();
      expect(q('ai-revert')).not.toBeNull();
    });

    it('accept_unsupportedDetectedLanguage_marksWithoutLanguage', () => {
      const { improve, click, mark } = mount(ControlHost);
      improve('TranslateToEnglish', response({ detectedLanguage: 'fr' }));
      click('ai-accept');
      expect(mark).toHaveBeenCalledWith('reason', 'TranslateToEnglish', null);
    });

    it('keepOriginal_changesNothing', () => {
      const { improve, host, click, q, mark, unmark } = mount(ControlHost);
      improve('CorrectEnglish');
      click('ai-keep');
      expect(host.control.value).toBe('damaged gods');
      expect(host.control.dirty).toBe(false);
      expect(q('ai-preview')).toBeNull();
      expect(q('ai-revert')).toBeNull();
      expect(mark).not.toHaveBeenCalled();
      expect(unmark).not.toHaveBeenCalled();
    });

    it('revert_afterAccept_restoresOriginalAndUnmarks', () => {
      const { improve, host, click, q, unmark, tracker } = mount(ControlHost);
      improve('CorrectEnglish');
      click('ai-accept');
      click('ai-revert');
      expect(host.control.value).toBe('damaged gods');
      expect(unmark).toHaveBeenCalledWith('reason');
      expect(tracker.count()).toBe(0);
      expect(q('ai-revert')).toBeNull();
    });

    it('revert_afterEditFollowingAccept_stillRestoresTheOriginalWording', () => {
      const { improve, host, click, fixture } = mount(ControlHost);
      improve('CorrectEnglish');
      click('ai-accept');
      host.control.setValue('Damaged goods, 3 boxes.');
      fixture.detectChanges();
      click('ai-revert');
      expect(host.control.value).toBe('damaged gods');
    });

    it('editAfterAccept_keepsMarkerAndRevertButton_G_API5', () => {
      const { improve, host, click, q, tracker, fixture, unmark } = mount(ControlHost);
      improve('CorrectEnglish');
      click('ai-accept');
      host.control.setValue('Damaged goods, 3 boxes.');
      fixture.detectChanges();
      expect(tracker.has('reason')).toBe(true);
      expect(unmark).not.toHaveBeenCalled();
      expect(q('ai-revert')).not.toBeNull();
    });

    it('revertButton_staysAfterSecondImproveUntilTrackerReset', () => {
      const { improve, click, q, tracker, fixture } = mount(ControlHost);
      improve('CorrectEnglish');
      click('ai-accept');
      improve('Shorter', response({ suggestion: 'Damaged.' }));
      click('ai-keep');
      expect(q('ai-revert')).not.toBeNull();
      tracker.reset();
      fixture.detectChanges();
      expect(q('ai-revert')).toBeNull();
    });

    it('secondAccept_keepsTheOriginalBeforeAnyAiChange', () => {
      const { improve, host, click } = mount(ControlHost);
      improve('CorrectEnglish');
      click('ai-accept');
      improve('Shorter', response({ suggestion: 'Damaged.' }));
      click('ai-accept');
      expect(host.control.value).toBe('Damaged.');
      click('ai-revert');
      expect(host.control.value).toBe('damaged gods');
    });

    it('changedFalse_showsNoChangesAndNoAccept', () => {
      const { improve, q, host } = mount(ControlHost);
      improve('CorrectEnglish', response({ changed: false, suggestion: 'damaged gods' }));
      expect(q('ai-no-change')!.textContent).toContain('No changes suggested');
      expect(q('ai-accept')).toBeNull();
      expect(q('ai-keep')).not.toBeNull();
      expect(host.control.value).toBe('damaged gods');
    });

    it('identicalSuggestion_treatedAsNoChange', () => {
      const { improve, q } = mount(ControlHost);
      improve('CorrectEnglish', response({ changed: true, suggestion: 'damaged gods' }));
      expect(q('ai-no-change')).not.toBeNull();
    });

    it('warnings_numbersChangedAndExceedsMaxLength_showReadableText', () => {
      const { improve, q } = mount(ControlHost);
      improve('Shorter', response({ warnings: ['numbers_changed', 'exceeds_max_length'] }));
      const text = q('ai-preview')!.textContent ?? '';
      expect(text).toContain('numbers in the suggestion differ');
      expect(text).toContain('longer than this field allows');
      expect(q('ai-accept')).not.toBeNull();
    });
  });

  describe('failures keep the original (AC4)', () => {
    it('http429_showsLimitMessageAndKeepsText', () => {
      const { improve, q, host, mark } = mount(ControlHost);
      improve('CorrectEnglish', { status: 429 });
      expect(q('ai-error')!.textContent).toContain(AI_LIMIT_MESSAGE);
      expect(q('ai-preview')).toBeNull();
      expect(host.control.value).toBe('damaged gods');
      expect(mark).not.toHaveBeenCalled();
    });

    it('http503_showsUnavailableMessageAndKeepsText', () => {
      const { improve, q, host } = mount(ControlHost);
      improve('CorrectEnglish', { status: 503 });
      expect(q('ai-error')!.textContent).toContain(AI_UNAVAILABLE_MESSAGE);
      expect(host.control.value).toBe('damaged gods');
    });

    it('http503AiDisabledCode_refreshesCapabilities', () => {
      const { click, http, fixture } = mount(ControlHost);
      click('ai-improve');
      click('ai-mode-CorrectEnglish');
      http.expectOne(IMPROVE_URL).flush({ code: 'ai_disabled' }, { status: 503, statusText: 'x' });
      fixture.detectChanges();
      http.expectOne(CAPS_URL).flush(caps({ textAssist: false, unavailableReason: 'company_disabled' }));
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('[data-testid="ai-improve"]')).toBeNull();
    });

    it('clientTimeout20s_showsUnavailableMessageAndKeepsText', () => {
      vi.useFakeTimers();
      const { click, q, host, fixture, http } = mount(ControlHost);
      click('ai-improve');
      click('ai-mode-CorrectEnglish');
      http.expectOne(IMPROVE_URL);
      vi.advanceTimersByTime(20_001);
      fixture.detectChanges();
      expect(q('ai-error')!.textContent).toContain(AI_UNAVAILABLE_MESSAGE);
      expect(host.control.value).toBe('damaged gods');
    });

    it('newAttempt_clearsThePreviousError', () => {
      const { improve, q, click } = mount(ControlHost);
      improve('CorrectEnglish', { status: 429 });
      expect(q('ai-error')).not.toBeNull();
      click('ai-improve');
      expect(q('ai-error')).toBeNull();
    });
  });

  describe('dropping a stale preview', () => {
    it('textChangedWhilePreviewIsOpen_dropsThePreview', () => {
      const { improve, host, q, fixture } = mount(ControlHost);
      improve('CorrectEnglish');
      expect(q('ai-preview')).not.toBeNull();
      host.control.setValue('something else');
      fixture.detectChanges();
      expect(q('ai-preview')).toBeNull();
      expect(host.control.value).toBe('something else');
    });

    it('textChangedWhileLoading_dropsTheLateResponse', () => {
      const { click, host, q, fixture, http } = mount(ControlHost);
      click('ai-improve');
      click('ai-mode-CorrectEnglish');
      const r = http.expectOne(IMPROVE_URL);
      host.control.setValue('typed meanwhile');
      fixture.detectChanges();
      expect(r.cancelled).toBe(true);
      expect(q('ai-preview')).toBeNull();
    });
  });

  describe('[(value)] model variant', () => {
    it('accept_setsTheModelAndTracksTheNotesField', () => {
      const { improve, host, click, mark } = mount(ModelHost);
      const r = improve('CorrectEnglish');
      expect(r.request.body).toEqual({ text: 'damaged gods', mode: 'CorrectEnglish', maxLength: null });
      expect(host.text()).toBe('damaged gods');
      click('ai-accept');
      expect(host.text()).toBe('Damaged goods.');
      expect(mark).toHaveBeenCalledWith('notes', 'CorrectEnglish', 'en');
    });

    it('revert_restoresTheModelValue', () => {
      const { improve, host, click } = mount(ModelHost);
      improve('CorrectEnglish');
      click('ai-accept');
      click('ai-revert');
      expect(host.text()).toBe('damaged gods');
    });

    it('emptyModel_disablesImproveAndFollowsModelChanges', () => {
      const { host, q, fixture } = mount(ModelHost);
      host.text.set('');
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(true);
      host.text.set('hello');
      fixture.detectChanges();
      expect((q('ai-improve') as HTMLButtonElement).disabled).toBe(false);
    });
  });
});
