import { useEffect, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { api, ApiError, DEMO_PASSWORD, type CompanyProfileDto } from '../../shared/api/client';
import { Logo } from '../../shared/ui/Brand';
import { GatedNativeButton } from '../../shared/access/Gated';
import { consentsReason, innReason, requiredText } from '../../shared/domain/reasons';
import { offersApi } from '../../shared/api/offers';
import { Consent } from '../../shared/ui/Consent';
import { ArrowIcon, ShieldIcon } from '../../shared/ui/Icons';
import { PERSONAS } from '../../shared/domain/personas';
import type { Persona } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';

const K10 = [2, 4, 10, 3, 5, 9, 4, 6, 8];
const K11 = [7, 2, 4, 10, 3, 5, 9, 4, 6, 8];
const K12 = [3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8];

/** Та же проверка контрольной суммы ИНН, что и в домене бэкенда (Inn.cs) */
export function isValidInn(v: string): boolean {
  if (!/^\d{10}$|^\d{12}$/.test(v)) return false;
  const digit = (k: number[]) => (k.reduce((s, w, i) => s + w * Number(v[i]), 0) % 11) % 10;
  return v.length === 10 ? digit(K10) === Number(v[9]) : digit(K11) === Number(v[10]) && digit(K12) === Number(v[11]);
}

const ROLES = ['Владелец', 'Генеральный директор', 'Финансовый директор', 'Бухгалтер'];
/** Реестр по форме: у ИП (ИНН из 12 цифр) — ЕГРИП */
const registryOf = (inn: string) => (inn.length === 12 ? 'ЕГРИП' : 'ЕГРЮЛ');
/** Профиль компании: идёт запрос, ответ пришёл, API не ответило. Галочки ставит ответ, а не таймер */
type Lookup = 'idle' | 'loading' | 'done' | 'failed';

export function Onboarding() {
  const navigate = useNavigate();
  const { state } = useLocation();
  const { login } = useStore();
  const [step, setStep] = useState(0);
  const [inn, setInn] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [lookup, setLookup] = useState<Lookup>('idle');
  const [persona, setPersona] = useState<Persona | null>(null);
  const [profile, setProfile] = useState<CompanyProfileDto | null>(null);
  const [name, setName] = useState('');
  const [role, setRole] = useState(ROLES[0]);
  const [consent, setConsent] = useState({ pd: false, dbo: false });
  // Вход в кабинет найденной компании: пароль не храним, у демо-компаний — демо-пароль стенда
  const [password, setPassword] = useState('');
  const [mode, setMode] = useState<'login' | 'register'>('login');
  const [authError, setAuthError] = useState<string | null>(null);
  const [authBusy, setAuthBusy] = useState(false);

  const [softBureau, setSoftBureau] = useState(false);
  const [initialBureau, setInitialBureau] = useState<boolean | null>(null);

  const searching = lookup !== 'idle';

  // Ответ профиля пришёл — даём увидеть галочки и переходим к карточке компании
  useEffect(() => {
    if (lookup !== 'done' && lookup !== 'failed') return;
    const t = window.setTimeout(() => {
      setLookup('idle');
      setStep(1);
    }, 900);
    return () => window.clearTimeout(t);
  }, [lookup]);

  const find = (value = inn, demo = false) => {
    const clean = value.replace(/\D/g, '');
    setInn(clean);
    setError(null);
    setAuthError(null);
    setPersona(null);
    setSoftBureau(false);
    setInitialBureau(null);
    if (!isValidInn(clean)) {
      setError('Проверьте ИНН: 10 цифр для компании или 12 для ИП, контрольная сумма не сходится');
      return;
    }
    const found = PERSONAS.find((p) => p.company.inn === clean);
    if (!found) {
      setError('Не нашли компанию в реестре. В демо-версии доступны 5 синтетических компаний — выберите одну ниже');
      return;
    }
    setPersona(found);
    setName(found.user.name);
    setRole(ROLES.includes(found.user.role) ? found.user.role : ROLES[0]);
    setMode('login');
    // Кнопка демо-компании входит сама: жюри ничего не вводит
    if (demo) void enter(found, 'login', DEMO_PASSWORD);
    else setPassword('');
  };

  /** Вход или новый кабинет, затем — проверка источников и профиль компании уже с токеном кабинета */
  const enter = async (found: Persona, how: 'login' | 'register', secret: string) => {
    setAuthError(null);
    setAuthBusy(true);
    try {
      if (how === 'register') await api.clientRegister(found.company.inn, secret, softBureau);
      else await api.clientLogin(found.company.inn, secret);
    } catch (e) {
      const status = e instanceof ApiError ? e.status : 0;
      if (status === 409) {
        setMode('login');
        setAuthError('Кабинет уже есть — войдите с паролем');
      } else setAuthError((e as Error).message);
      return;
    } finally {
      setAuthBusy(false);
    }
    setProfile(null);
    setLookup('loading');
    try {
      const [company, preferences] = await Promise.all([api.companyProfile(found.company.inn), offersApi.preferences(found.company.inn).catch(() => null)]);
      setProfile(company);
      setInitialBureau(preferences?.softBureau ?? null);
      setSoftBureau(preferences?.softBureau ?? false);
      setLookup('done');
    } catch {
      setLookup('failed'); // API недоступно — показываем данные из локального справочника
    }
  };

  const finish = async () => {
    if (!persona || authBusy) return;
    if (initialBureau !== null && softBureau !== initialBureau) {
      setAuthBusy(true);
      setAuthError(null);
      try {
        const current = await offersApi.preferences(persona.company.inn);
        await offersApi.setPreferences(persona.company.inn, { ...current, softBureau });
        setInitialBureau(softBureau);
      } catch (e) {
        setAuthError((e as Error).message);
        return;
      } finally {
        setAuthBusy(false);
      }
    }
    login({ personaId: persona.id, userName: name.trim() || persona.user.name, role });
    setStep(3);
    window.setTimeout(() => navigate(typeof state?.returnTo === 'string' && state.returnTo.startsWith('/app/') ? state.returnTo : '/app/', { replace: true }), 1100);
  };

  const c = persona?.company;
  const reg = profile?.registration;

  return (
    <div className="onboarding">
      <header className="ob-head">
        <Logo />
        <a href="/" className="small muted">
          ← На главную
        </a>
      </header>
      <main className="ob-main">
        <div className="ob-progress">
          {['Компания', 'Кто вы', 'Согласия'].map((s, i) => (
            <span key={s} className={i < step ? 'done' : i === step ? 'on' : ''}>
              <i>{i < step ? '✓' : i + 1}</i>
              {s}
            </span>
          ))}
        </div>

        {step === 0 && (
          <section className="ob-card">
            <h1>Подключите бизнес за минуту</h1>
            <p className="muted">Введите ИНН — остальное мы найдём сами в открытых источниках. Без визитов и бумажных анкет.</p>
            <form
              className="inn-form"
              onSubmit={(e) => {
                e.preventDefault();
                find();
              }}
            >
              <label htmlFor="ob-inn" className="inn-label">
                ИНН компании или ИП
              </label>
              <input id="ob-inn" inputMode="numeric" autoComplete="username" autoFocus placeholder="10 или 12 цифр" aria-describedby={error ? 'ob-inn-error' : undefined} aria-invalid={error ? true : undefined} value={inn} maxLength={12} onChange={(e) => {
                setInn(e.target.value.replace(/\D/g, ''));
                setPersona(null);
              }} disabled={searching} />
              <GatedNativeButton className="btn red" disabled={searching} reason={innReason(inn)}>
                Найти <ArrowIcon size={18} />
              </GatedNativeButton>
            </form>
            {persona && !searching && (
              <form
                className="inn-form"
                onSubmit={(e) => {
                  e.preventDefault();
                  void enter(persona, mode, password);
                }}
              >
                <label htmlFor="ob-password" className="inn-label">
                  {mode === 'login' ? `Пароль кабинета «${persona.shortName.replace(/«([^»]*)»/g, '„$1“')}»` : 'Придумайте пароль — от 8 символов'}
                </label>
                <input
                  id="ob-password"
                  type="password"
                  autoComplete={mode === 'login' ? 'current-password' : 'new-password'}
                  autoFocus
                  aria-describedby="ob-password-hint"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  disabled={authBusy}
                />
                {mode === 'register' && <Consent id="softBureau" checked={softBureau} onChange={setSoftBureau} />}
                <GatedNativeButton className="btn red" disabled={authBusy} reason={mode === 'register' && password.length < 8 ? 'Пароль — не короче 8 символов' : password ? null : 'Введите пароль'}>
                  {mode === 'login' ? 'Войти' : 'Создать кабинет'} <ArrowIcon size={18} />
                </GatedNativeButton>
                <p className="small muted" id="ob-password-hint" style={{ margin: 0 }}>
                  {mode === 'login' ? (
                    <>
                      Демо-пароль: <b>{DEMO_PASSWORD}</b>.{' '}
                      <button type="button" className="link-btn" onClick={() => setMode('register')}>
                        Кабинета ещё нет — создать
                      </button>
                    </>
                  ) : (
                    <button type="button" className="link-btn" onClick={() => setMode('login')}>
                      Кабинет уже есть — войти
                    </button>
                  )}
                </p>
              </form>
            )}
            {authError && (
              <p className="ob-error" role="alert">
                {authError}
              </p>
            )}
            {error && (
              <p className="ob-error" id="ob-inn-error" role="alert">
                {error}
              </p>
            )}
            {searching ? (
              <ul className="checks" aria-live="polite">
                <li className={lookup === 'loading' ? 'run' : lookup === 'done' ? 'ok' : 'fail'}>
                  <span>{lookup === 'done' ? '✓' : lookup === 'failed' ? '!' : ''}</span>
                  {lookup === 'failed' ? `${registryOf(inn)} не ответил — покажем данные справочника` : registryOf(inn)}
                </li>
                <li className={lookup === 'loading' ? 'run' : profile?.bankSeesTurnover ? 'ok' : 'skip'}>
                  <span>{lookup === 'done' && profile?.bankSeesTurnover ? '✓' : lookup === 'loading' ? '' : '–'}</span>
                  {lookup === 'failed'
                    ? 'Обороты по счёту проверим при заявке'
                    : lookup === 'loading' || profile?.bankSeesTurnover
                      ? 'Обороты по счёту в Альфа-Банке'
                      : 'Счёта в Альфа-Банке нет — обороты возьмём из выписки при заявке'}
                </li>
                <li className="later small muted">
                  ФНС «Прозрачный бизнес», {inn.length === 12 ? 'декларацию ИП' : 'бухотчётность ГИР БО'} и кредитную историю проверим при
                  заявке — с вашего согласия
                </li>
              </ul>
            ) : (
              <div className="demo-inns">
                <span className="small muted">Демо-компании:</span>
                {PERSONAS.map((p) => (
                  <button key={p.id} type="button" onClick={() => find(p.company.inn, true)}>
                    {p.shortName}
                  </button>
                ))}
              </div>
            )}
          </section>
        )}

        {step === 1 && persona && c && (
          <section className="ob-card">
            <div className="found">
              <span className="found-badge">✓ Нашли в {c.form === 'ИП' ? 'ЕГРИП' : 'ЕГРЮЛ'}</span>
              <h2>
                {reg?.name ?? c.name}
              </h2>
              <div className="found-grid">
                <div>
                  <span>ИНН</span>
                  {c.inn}
                </div>
                <div>
                  <span>{c.form === 'ИП' ? 'ОГРНИП' : 'ОГРН'}</span>
                  {reg?.ogrn ?? c.ogrn}
                </div>
                <div>
                  <span>Руководитель</span>
                  {reg?.director ?? c.director}
                </div>
                <div>
                  <span>Регион</span>
                  {reg?.region ?? c.region}
                </div>
                <div className="wide">
                  <span>Вид деятельности</span>
                  {reg?.okved ?? c.okved}
                </div>
              </div>
            </div>
            <h3>Кто вы в компании?</h3>
            <div className="role-grid">
              {ROLES.map((r) => (
                <button key={r} className={r === role ? 'on' : ''} onClick={() => setRole(r)}>
                  {r}
                </button>
              ))}
            </div>
            <label className="ob-field">
              <span>Как к вам обращаться</span>
              <input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} />
            </label>
            {role === 'Бухгалтер' && <p className="small muted">Бухгалтер готовит заявки, а подписывает руководитель или держатель доверенности (МЧД) — так в целевой версии.</p>}
            <div className="ob-actions">
              <button className="btn ghost" onClick={() => setStep(0)}>
                Назад
              </button>
              <GatedNativeButton className="btn red" onClick={() => setStep(2)} reason={requiredText(name, 'Заполните, как к вам обращаться')}>
                Далее <ArrowIcon size={18} />
              </GatedNativeButton>
            </div>
          </section>
        )}

        {step === 2 && (
          <section className="ob-card">
            <h1>Последний шаг</h1>
            <Consent id="pd" checked={consent.pd} onChange={(pd) => setConsent({ ...consent, pd })} />
            <Consent id="dbo" checked={consent.dbo} onChange={(dbo) => setConsent({ ...consent, dbo })} />
            {mode === 'login' && initialBureau !== null && <Consent id="softBureau" checked={softBureau} onChange={setSoftBureau} />}
            {authError && <p className="ob-error" role="alert">{authError}</p>}
            <div className="security-note">
              <ShieldIcon size={20} />
              <span>
                В целевой версии вход — через Альфа ID или электронную подпись, с подтверждением в приложении. В прототипе — пароль кабинета, у демо-компаний
                общий пароль стенда.
              </span>
            </div>
            <div className="ob-actions">
              <button className="btn ghost" onClick={() => setStep(1)}>
                Назад
              </button>
              <GatedNativeButton className="btn red" onClick={finish} disabled={authBusy} reason={consentsReason([consent.pd, consent.dbo])}>
                Открыть кабинет <ArrowIcon size={18} />
              </GatedNativeButton>
            </div>
          </section>
        )}

        {step === 3 && (
          <section className="ob-card done">
            <div className="done-check">✓</div>
            <h1>Готово, {name.split(' ')[0]}!</h1>
            <p className="muted">Собираем ленту и прогноз по счёту…</p>
          </section>
        )}
      </main>
    </div>
  );
}
