import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../environments/environment';
import { ContextService } from '../../core/context/context.service';
import { AiCapabilitiesService } from './ai-capabilities.service';
import type { AiCapabilities } from './ai.models';

const URL = `${environment.apiBaseUrl}/ai/capabilities`;
const caps = (over: Partial<AiCapabilities> = {}): AiCapabilities => ({
  textAssist: true, voiceMode: 'Off', languages: ['en'], modes: ['CorrectEnglish', 'Shorter'], maxInputLength: 500, unavailableReason: null, ...over,
});

function setup() {
  const version = signal(0);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), { provide: ContextService, useValue: { contextVersion: version.asReadonly() } }],
  });
  const service = TestBed.inject(AiCapabilitiesService);
  const http = TestBed.inject(HttpTestingController);
  TestBed.tick();
  return { service, http, version };
}

describe('AiCapabilitiesService', () => {
  it('construction_noConsumer_doesNotCallTheApi', () => {
    const { service, http } = setup();
    http.expectNone(URL);
    expect(service.textAssist()).toBe(false);
    http.verify();
  });

  it('ensureLoaded_calledRepeatedly_loadsOnce', () => {
    const { service, http } = setup();
    service.ensureLoaded();
    service.ensureLoaded();
    http.expectOne(URL).flush(caps());
    service.ensureLoaded();
    http.verify();
    expect(service.textAssist()).toBe(true);
    expect(service.modes()).toEqual(['CorrectEnglish', 'Shorter']);
    expect(service.maxInputLength()).toBe(500);
    expect(service.loading()).toBe(false);
  });

  it('ensureLoaded_httpError_failsClosed', () => {
    const { service, http } = setup();
    service.ensureLoaded();
    http.expectOne(URL).flush({}, { status: 500, statusText: 'Server Error' });
    expect(service.textAssist()).toBe(false);
    expect(service.modes()).toEqual([]);
    expect(service.maxInputLength()).toBe(0);
    expect(service.loading()).toBe(false);
  });

  it('unavailable_reason_isExposedAndTextAssistIsFalse', () => {
    const { service, http } = setup();
    service.ensureLoaded();
    http.expectOne(URL).flush(caps({ textAssist: false, modes: [], unavailableReason: 'company_disabled' }));
    expect(service.textAssist()).toBe(false);
    expect(service.unavailableReason()).toBe('company_disabled');
  });

  it('contextChange_afterLoad_dropsAnswerAndReloads', () => {
    const { service, http, version } = setup();
    service.ensureLoaded();
    http.expectOne(URL).flush(caps());
    version.update((v) => v + 1);
    TestBed.tick();
    expect(service.textAssist()).toBe(false);
    http.expectOne(URL).flush(caps({ textAssist: false, unavailableReason: 'company_disabled' }));
    expect(service.unavailableReason()).toBe('company_disabled');
  });

  it('contextChange_neverRequested_doesNotLoad', () => {
    const { http, version } = setup();
    version.update((v) => v + 1);
    TestBed.tick();
    http.verify();
  });

  it('contextChange_staleResponse_isIgnored', () => {
    const { service, http, version } = setup();
    service.ensureLoaded();
    const first = http.expectOne(URL);
    version.update((v) => v + 1);
    TestBed.tick();
    const second = http.expectOne(URL);
    first.flush(caps({ maxInputLength: 111 }));
    expect(service.capabilities()).toBeNull();
    second.flush(caps({ maxInputLength: 222 }));
    expect(service.maxInputLength()).toBe(222);
  });

  it('invalidate_afterLoad_clearsAndReloads', () => {
    const { service, http } = setup();
    service.ensureLoaded();
    http.expectOne(URL).flush(caps({ textAssist: false, unavailableReason: 'company_disabled' }));
    service.invalidate();
    expect(service.capabilities()).toBeNull();
    http.expectOne(URL).flush(caps());
    expect(service.textAssist()).toBe(true);
  });

  it('invalidate_beforeAnyLoad_loadsAndLaterEnsureLoadedIsNoop', () => {
    const { service, http } = setup();
    service.invalidate();
    http.expectOne(URL).flush(caps());
    service.ensureLoaded();
    http.verify();
  });

  it('ensureLoaded_beforeFirstEffectRun_issuesExactlyOneRequest', () => {
    // A component calls ensureLoaded() in its constructor, before the service's context effect has run once.
    const version = signal(0);
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: ContextService, useValue: { contextVersion: version.asReadonly() } }],
    });
    const service = TestBed.inject(AiCapabilitiesService);
    const http = TestBed.inject(HttpTestingController);
    service.ensureLoaded();
    TestBed.tick();
    expect(http.match(URL).length).toBe(1);
  });
});
