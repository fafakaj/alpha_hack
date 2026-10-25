import { Input } from '@alfalab/core-components/input';
import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { api, type CompanyProfileDto } from '../api/client';
import { Logo } from '../components/Brand';
import { ConsentCheckbox } from '../components/Consent';
import { ArrowIcon, ShieldIcon } from '../components/Icons';
import { DEMO_COMPANIES, demoByInn } from '../domain/demo';
import { useStore } from '../state/store';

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
const CHECKS = ['ЕГРЮЛ / ЕГРИП', 'ФНС «Прозрачный бизнес»', 'Реестр МСП', 'Обороты по счёту'];

export function Onboarding() {
  const navigate = useNavigate();
  const { login } = useStore();
  const [step, setStep] = useState(0);
  const [inn, setInn] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [searching, setSearching] = useState(false);
  const [checksDone, setChecksDone] = useState(0);
  const [profile, setProfile] = useState<CompanyProfileDto | null>(null);
  const [name, setName] = useState('');
  const [role, setRole] = useState(ROLES[0]);
  const [consent, setConsent] = useState({ pd: false, dbo: false });

  // Анимация «проверяем источники» — по одной галочке
  useEffect(() => {
    if (!searching) return;
    if (checksDone >= CHECKS.length && profile) {
      const t = window.setTimeout(() => {
        setSearching(false);
        setStep(1);
      }, 450);
      return () => window.clearTimeout(t);
    }
    const t = window.setTimeout(() => setChecksDone((n) => n + 1), 420);
    return () => window.clearTimeout(t);
  }, [searching, checksDone, profile]);

  const find = async (value = inn) => {
    const clean = value.replace(/\D/g, '');
    setInn(clean);
    setError(null);
    if (!isValidInn(clean)) {
      setError('Проверьте ИНН: 10 цифр для компании или 12 для ИП, контрольная сумма не сходится');
      return;
    }
    setChecksDone(0);
    setSearching(true);
    try {
      // Демо-вход по ИНН (в целевой версии — Альфа ID): токен с ИНН, затем профиль из реестров
      const me = await api.clientLogin(clean);
      const found = await api.companyProfile(clean);
      const demo = demoByInn(clean);
      setProfile(found);
      setName(demo?.user.name ?? me.name);
      setRole(demo && ROLES.includes(demo.user.role) ? demo.user.role : ROLES[0]);
    } catch (e) {
      setSearching(false);
      setError((e as Error).message);
    }
  };

  const finish = async () => {
    if (!profile) return;
    try {
      await login(profile.registration.inn, role, name.trim());
      setStep(3);
      window.setTimeout(() => navigate('/app'), 1100);
    } catch (e) {
      setError((e as Error).message);
    }
  };

  const reg = profile?.registration;

  return (
    <div className="onboarding">
      <header className="ob-head">
        <Logo />
        <Link to="/" className="small muted">
          ← На главную
        </Link>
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
            <p className="muted">Введите ИНН — остальное мы найдём сами в открытых источниках. Без паролей, визитов и бумажных анкет.</p>
            <form
              className="inn-form"
              onSubmit={(e) => {
                e.preventDefault();
                void find();
              }}
            >
              <Input
                block
                size={56}
                label="ИНН компании или ИП"
                hint="10 цифр для компании, 12 — для ИП. Подойдёт любой корректный ИНН: демо-стенд сгенерирует синтетическую компанию"
                inputMode="numeric"
                autoFocus
                value={inn}
                maxLength={12}
                onChange={(_, { value }) => setInn(value.replace(/\D/g, ''))}
                disabled={searching}
              />
              <button className="btn red" disabled={searching || inn.length < 10}>
                Найти <ArrowIcon size={18} />
              </button>
            </form>
            {error && (
              <p className="ob-error" role="alert">
                {error}
              </p>
            )}
            {searching ? (
              <ul className="checks">
                {CHECKS.map((s, i) => (
                  <li key={s} className={i < checksDone ? 'ok' : i === checksDone ? 'run' : ''}>
                    <span>{i < checksDone ? '✓' : ''}</span>
                    {s}
                  </li>
                ))}
              </ul>
            ) : (
              <div className="demo-inns">
                <span className="small muted">Демо-компании:</span>
                {DEMO_COMPANIES.map((p) => (
                  <button key={p.id} type="button" onClick={() => void find(p.inn)}>
                    {p.shortName}
                  </button>
                ))}
              </div>
            )}
          </section>
        )}

        {step === 1 && reg && (
          <section className="ob-card">
            <div className="found">
              <span className="found-badge">✓ Нашли в {reg.form === 'ИП' ? 'ЕГРИП' : 'ЕГРЮЛ'}</span>
              <h2>{reg.name}</h2>
              <div className="found-grid">
                <div>
                  <span>ИНН</span>
                  {reg.inn}
                </div>
                <div>
                  <span>ОГРН</span>
                  {reg.ogrn}
                </div>
                <div>
                  <span>Руководитель</span>
                  {reg.director}
                </div>
                <div>
                  <span>Регион</span>
                  {reg.region}
                </div>
                <div className="wide">
                  <span>Вид деятельности</span>
                  {reg.okved}
                </div>
              </div>
            </div>
            <h3 id="role-title">Кто вы в компании?</h3>
            <div className="role-grid" role="radiogroup" aria-labelledby="role-title">
              {ROLES.map((r) => (
                <button key={r} role="radio" aria-checked={r === role} className={r === role ? 'on' : ''} onClick={() => setRole(r)}>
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
              <button className="btn red" onClick={() => setStep(2)} disabled={!name.trim()}>
                Дальше <ArrowIcon size={18} />
              </button>
            </div>
          </section>
        )}

        {step === 2 && (
          <section className="ob-card">
            <h1>Последний шаг</h1>
            <div className="stack" style={{ gap: 14, margin: '8px 0 16px' }}>
              <ConsentCheckbox kind="pd" checked={consent.pd} onChange={(v) => setConsent({ ...consent, pd: v })} label="Согласие на обработку персональных данных (152-ФЗ)" />
              <ConsentCheckbox kind="dbo" checked={consent.dbo} onChange={(v) => setConsent({ ...consent, dbo: v })} label="Условия дистанционного банковского обслуживания" />
            </div>
            <div className="security-note">
              <ShieldIcon size={20} />
              <span>
                Вход по ИНН выдаёт токен только на эту компанию: чужие заявки и данные недоступны. В целевой версии вход — через Альфа ID с
                подтверждением в приложении; в прототипе без пароля, чтобы жюри прошло сценарий без учётных данных.
              </span>
            </div>
            <div className="ob-actions">
              <button className="btn ghost" onClick={() => setStep(1)}>
                Назад
              </button>
              <button className="btn red" onClick={() => void finish()} disabled={!consent.pd || !consent.dbo}>
                Открыть кабинет <ArrowIcon size={18} />
              </button>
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
