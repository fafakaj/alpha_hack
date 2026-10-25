import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { api, type CompanyProfileDto } from '../api/client';
import { Logo } from '../components/Brand';
import { Consent } from '../components/Consent';
import { ArrowIcon, ShieldIcon } from '../components/Icons';
import { PERSONAS } from '../domain/personas';
import type { Persona } from '../domain/types';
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
const CHECKS = ['ЕГРЮЛ / ЕГРИП', 'ФНС «Прозрачный бизнес»', 'Бухотчётность ГИР БО', 'Обороты по счёту'];

export function Onboarding() {
  const navigate = useNavigate();
  const { login } = useStore();
  const [step, setStep] = useState(0);
  const [inn, setInn] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [searching, setSearching] = useState(false);
  const [checksDone, setChecksDone] = useState(0);
  const [persona, setPersona] = useState<Persona | null>(null);
  const [profile, setProfile] = useState<CompanyProfileDto | null>(null);
  const [name, setName] = useState('');
  const [role, setRole] = useState(ROLES[0]);
  const [consent, setConsent] = useState({ pd: false, dbo: false });

  // Анимация «проверяем источники» — по одной галочке
  useEffect(() => {
    if (!searching) return;
    if (checksDone >= CHECKS.length) {
      const t = window.setTimeout(() => {
        setSearching(false);
        setStep(1);
      }, 450);
      return () => window.clearTimeout(t);
    }
    const t = window.setTimeout(() => setChecksDone((n) => n + 1), 420);
    return () => window.clearTimeout(t);
  }, [searching, checksDone]);

  const find = async (value = inn) => {
    const clean = value.replace(/\D/g, '');
    setInn(clean);
    setError(null);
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
    setChecksDone(0);
    setSearching(true);
    try {
      setProfile(await api.companyProfile(clean));
    } catch {
      setProfile(null); // API недоступно — показываем данные из локального справочника
    }
  };

  const finish = () => {
    if (!persona) return;
    login({ personaId: persona.id, userName: name.trim() || persona.user.name, role });
    setStep(3);
    window.setTimeout(() => navigate('/app'), 1100);
  };

  const c = persona?.company;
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
              <label htmlFor="ob-inn" className="inn-label">
                ИНН компании или ИП
              </label>
              <input id="ob-inn" inputMode="numeric" autoComplete="off" autoFocus placeholder="10 или 12 цифр" aria-describedby={error ? 'ob-inn-error' : undefined} value={inn} maxLength={12} onChange={(e) => setInn(e.target.value.replace(/\D/g, ''))} disabled={searching} />
              <button className="btn red" disabled={searching || inn.length < 10}>
                Найти <ArrowIcon size={18} />
              </button>
            </form>
            {error && (
              <p className="ob-error" id="ob-inn-error" role="alert">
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
                {PERSONAS.map((p) => (
                  <button key={p.id} type="button" onClick={() => void find(p.company.inn)}>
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
                  <span>ОГРН</span>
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
              <button className="btn red" onClick={() => setStep(2)} disabled={!name.trim()}>
                Дальше <ArrowIcon size={18} />
              </button>
            </div>
          </section>
        )}

        {step === 2 && (
          <section className="ob-card">
            <h1>Последний шаг</h1>
            <Consent id="pd" checked={consent.pd} onChange={(pd) => setConsent({ ...consent, pd })} />
            <Consent id="dbo" checked={consent.dbo} onChange={(dbo) => setConsent({ ...consent, dbo })} />
            <div className="security-note">
              <ShieldIcon size={20} />
              <span>
                В целевой версии вход — через Альфа ID или электронную подпись, с подтверждением в приложении. В прототипе вход упрощён, чтобы жюри могло
                пройти сценарий без паролей.
              </span>
            </div>
            <div className="ob-actions">
              <button className="btn ghost" onClick={() => setStep(1)}>
                Назад
              </button>
              <button className="btn red" onClick={finish} disabled={!consent.pd || !consent.dbo}>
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
