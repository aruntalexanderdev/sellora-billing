import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { TimeoutError } from 'rxjs';
import { environment } from '../../../environments/environment';
import { AI_CLIENT_TIMEOUT_MS, AiService } from './ai.service';

const BASE = `${environment.apiBaseUrl}/ai`;

describe('AiService', () => {
  let service: AiService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(AiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    vi.useRealTimers();
    http.verify();
  });

  it('improve_validRequest_postsExactBodyToImproveEndpoint', () => {
    const body = { text: 'helo wrld', mode: 'CorrectEnglish' as const, maxLength: 500 };
    let result: unknown;
    service.improve(body).subscribe((r) => (result = r));
    const req = http.expectOne(`${BASE}/text/improve`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual(body);
    req.flush({ suggestion: 'hello world', changed: true, warnings: [], detectedLanguage: 'en' });
    expect(result).toEqual({ suggestion: 'hello world', changed: true, warnings: [], detectedLanguage: 'en' });
  });

  it('improve_noResponseWithin20s_errorsWithTimeoutError', () => {
    vi.useFakeTimers();
    expect(AI_CLIENT_TIMEOUT_MS).toBe(20_000);
    let error: unknown;
    service.improve({ text: 'a', mode: 'Shorter' }).subscribe({ error: (e) => (error = e) });
    http.expectOne(`${BASE}/text/improve`);
    vi.advanceTimersByTime(19_999);
    expect(error).toBeUndefined();
    vi.advanceTimersByTime(2);
    expect(error).toBeInstanceOf(TimeoutError);
  });

  it('capabilities_called_getsCapabilitiesEndpoint', () => {
    service.capabilities().subscribe();
    const req = http.expectOne(`${BASE}/capabilities`);
    expect(req.request.method).toBe('GET');
    req.flush({});
  });

  it('settings_and_updateSettings_useSettingsAiEndpoint', () => {
    service.settings().subscribe();
    http.expectOne({ method: 'GET', url: `${environment.apiBaseUrl}/settings/ai` }).flush({});
    const body = { isEnabled: true, voiceMode: 'Off' as const, monthlyRequestCap: null, monthlyTokenCap: null, consentAccepted: true };
    service.updateSettings(body).subscribe();
    const put = http.expectOne({ method: 'PUT', url: `${environment.apiBaseUrl}/settings/ai` });
    expect(put.request.body).toEqual(body);
    put.flush({});
  });
});
