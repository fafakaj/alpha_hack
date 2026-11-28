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
import type { Industry, Persona } from '../../shared/domain/types';
import { WELCOME_KEY, useStore } from '../../shared/state/store';
import { ProgressBar } from '../../shared/ui/Loading';
import { Mascot } from '../../shared/ui/Mascot';
import { Simulated } from '../../shared/ui/Simulated';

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
  const [step, setStepRaw] = useState(0);
  // Направление перехода: вперёд карточка въезжает справа, назад — слева
  const [dir, setDir] = useState<'fwd' | 'back'>('fwd');
  const setStep = (next: number) => {
    setDir(next >= step ? 'fwd' : 'back');
    setStepRaw(next);
  };
  // Какую демо-компанию нажали: на её чипе — индикатор входа
  const [pressed, setPressed] = useState<string | null>(null);
  const [inn, setInn] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [lookup, setLookup] = useState<Lookup>('idle');
  const [selectedInn, setSelectedInn] = useState<string | null>(null);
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

  // Кот на экране «Готово» показывается секунду — грузим кадр заранее, пока человек ставит согласия
  useEffect(() => {
    if (step !== 2 || window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return;
    new Image().src = '/mascot/alfakot-hello-wave.webp';
  }, [step]);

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
    setSelectedInn(null);
    setProfile(null);
    setConsent({ pd: false, dbo: false });
    setPersona(null);
    setSoftBureau(false);
    setInitialBureau(null);
    if (!isValidInn(clean)) {
      setError('Проверьте ИНН: 10 цифр для компании или 12 для ИП, контрольная сумма не сходится');
      return;
    }
    const found = PERSONAS.find((p) => p.company.inn === clean);
    setSelectedInn(clean);
    setPersona(found ?? null);
    setName(found?.user.name ?? '');
    setRole(found && ROLES.includes(found.user.role) ? found.user.role : ROLES[0]);
    setMode(found ? 'login' : 'register');
    setPressed(demo && found ? clean : null);
    if (demo && found) void enter(clean, 'login', DEMO_PASSWORD);
    else setPassword('');
  };

  /** Вход или новый кабинет, затем — проверка источников и профиль компании уже с токеном кабинета */
  const enter = async (accountInn: string, how: 'login' | 'register', secret: string) => {
    setAuthError(null);
    setAuthBusy(true);
    try {
      if (how === 'register') await api.clientRegister(accountInn, secret, softBureau);
      else await api.clientLogin(accountInn, secret);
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
      const [company, preferences] = await Promise.all([api.companyProfile(accountInn), offersApi.preferences(accountInn).catch(() => null)]);
      const reg = company.registration;
      if (reg.inn !== accountInn) throw new Error('В профиле указан другой ИНН. Повторите вход.');
      if (!PERSONAS.some((p) => p.company.inn === accountInn)) {
        setPersona({
          id: accountInn, shortName: reg.name, story: '', user: { name: reg.director, role: ROLES[0] },
          company: { ...reg, industry: reg.industry.toLowerCase() as Industry },
          hasStatements: company.bankSeesTurnover,
        });
        setName(reg.director);
      }
      setProfile(company);
      setInitialBureau(preferences?.softBureau ?? null);
      setSoftBureau(preferences?.softBureau ?? false);
      setLookup('done');
    } catch (e) {
      if (PERSONAS.some((p) => p.company.inn === accountInn)) setLookup('failed');
      else {
        setLookup('idle');
        setMode('login');
        setAuthError(`Не удалось загрузить карточку компании. Повторите вход. ${(e as Error).message}`);
      }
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
    try {
      sessionStorage.setItem(WELCOME_KEY, '1');
    } catch {
      // приватный режим — приветствие просто не покажем
    }
    login({ personaId: persona.id, registeredPersona: persona.id === selectedInn ? persona : undefined, userName: name.trim() || persona.user.name, role });
    setStep(3);
    window.setTimeout(() => navigate(typeof state?.returnTo === 'string' && state.returnTo.startsWith('/app/') ? state.returnTo : '/app/', { replace: true }), 1100);
  };

  const c = persona?.company;
  const reg = profile?.registration;
  const accountLabel = persona ? `«${persona.shortName.replace(/«([^»]*)»/g, '„$1“')}»` : `по ИНН ${selectedInn}`;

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
            <span key={s} className={i < step ? 'done' : i === step ? 'on' : ''} aria-current={i === step ? 'step' : undefined}>
              <i>{i < step ? '✓' : i + 1}</i>
              {s}
            </span>
          ))}
        </div>

        {step === 0 && (
          <section className={`ob-card ${dir}`}>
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
                setSelectedInn(null);
                setPersona(null);
                setAuthError(null);
                setError(null);
              }} disabled={searching || authBusy} />
              <GatedNativeButton className="btn red" disabled={searching || authBusy} reason={innReason(inn)}>
                Найти <ArrowIcon size={18} />
              </GatedNativeButton>
            </form>
            {selectedInn && !searching && (
              <form
                className="inn-form"
                onSubmit={(e) => {
                  e.preventDefault();
                  void enter(selectedInn, mode, password);
                }}
              >
                <label htmlFor="ob-password" className="inn-label">
                  {mode === 'login' ? `Пароль кабинета ${accountLabel}` : 'Придумайте пароль — от 8 символов'}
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
                      {persona && <>Демо-пароль: <b>{DEMO_PASSWORD}</b>.{' '}</>}
                      <button type="button" disabled={authBusy} className="link-btn" onClick={() => setMode('register')}>
                        Кабинета ещё нет — создать
                      </button>
                    </>
                  ) : (
                    <button type="button" disabled={authBusy} className="link-btn" onClick={() => setMode('login')}>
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
              <div className="ob-lookup">
              <div className="ob-lookup-head" aria-hidden="true">
                <img className="ob-lookup-cat" src="/mascot/alfakot-wait-still.webp" alt="" width={70} height={61} draggable={false} />
                <ProgressBar value={lookup === 'loading' ? 0.62 : 1} className={lookup === 'loading' ? 'grow' : ''} />
              </div>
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
              </div>
            ) : (
              <div className="demo-inns">
                <span className="small muted">Демо-компании:</span>
                {PERSONAS.map((p, i) => (
                  <button
                    key={p.id}
                    type="button"
                    disabled={authBusy}
                    aria-busy={authBusy && pressed === p.company.inn ? true : undefined}
                    className={authBusy && pressed === p.company.inn ? 'busy' : ''}
                    style={{ animationDelay: `${120 + i * 60}ms` }}
                    onClick={() => find(p.company.inn, true)}
                  >
                    {p.shortName}
                  </button>
                ))}
              </div>
            )}
          </section>
        )}

        {step === 1 && persona && c && (
          <section className={`ob-card ${dir}`}>
            <div className="found">
              <span className="found-badge">✓ Нашли в {c.form === 'ИП' ? 'ЕГРИП' : 'ЕГРЮЛ'}</span>
              <Simulated what="реестров">ЕГРЮЛ, ФНС, ГИР БО, БКИ и выписка отвечают из сервиса-эмулятора, данные синтетические.</Simulated>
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
          <section className={`ob-card ${dir}`}>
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
          <section className="ob-card done fwd" aria-busy="true">
            <div className="done-stage">
              <span className="done-burst" aria-hidden="true" />
              <div className="done-check">✓</div>
              <Mascot pose="hello" height={120} className="done-cat" />
            </div>
            <h1>Готово, {name.split(' ')[0]}!</h1>
            <p className="muted" role="status">
              Собираем ленту и прогноз по счёту…
            </p>
            <ProgressBar className="done-bar" />
          </section>
        )}
      </main>
    </div>
  );
}
