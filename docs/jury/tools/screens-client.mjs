// Снимки экранов клиента и лендинга: WEB_URL, API_URL, SUFFIX. Сбрасывает демо-данные: только на отдельном стенде.
import { chromium } from 'playwright';
const B=process.env.WEB_URL||'http://localhost:3100', A=(process.env.API_URL||'http://localhost:8188')+'/api/v1', OUT='./', SFX=process.env.SUFFIX||'after';
const log=[]; const L=(...x)=>{console.log(...x);log.push(x.join(' '))};
const j=async(m,p,b,t)=>{const r=await fetch(A+p,{method:m,headers:{'Content-Type':'application/json',...(t?{Authorization:'Bearer '+t}:{})},body:b?JSON.stringify(b):undefined});return [r.status,await r.json().catch(()=>null)]};
await j('POST','/demo/reset'); await new Promise(r=>setTimeout(r,9000));
const br=await chromium.launch();
const ctx=async()=>{const c=await br.newContext({viewport:{width:1440,height:900},locale:'ru-RU',reducedMotion:'reduce'});const p=await c.newPage();p.setDefaultTimeout(12000);return p};
const shot=async(p,n,full=false)=>{await p.waitForTimeout(900);await p.screenshot({path:OUT+n+'-'+SFX+'.png',fullPage:full});L('shot',n,p.url())};
const step=async(n,f)=>{try{await f()}catch(e){L('FAIL',n,String(e).split('\n')[0])}};
// J4/J8
await step('landing',async()=>{const p=await ctx();let js=0;p.on('response',async r=>{if(/\.(js|css)$/.test(r.url()))L('landing loads',r.url().split('/').pop(),r.headers()['content-length']||'')});await p.goto(B+'/');await p.waitForTimeout(2500);const skip=p.getByRole('button',{name:/пропустить/i});if(await skip.count())await skip.first().click();await shot(p,'J4-landing');L('landing links to backoffice:',await p.locator('a[href="/backoffice"]').count());});
await step('agent',async()=>{const p=await ctx();await p.goto(B+'/agent');await p.waitForTimeout(2500);L('/agent final URL',p.url());const skip=p.getByRole('button',{name:/пропустить/i});if(await skip.count())await skip.first().click();await shot(p,'J8-agent-redirect');});
const client=async(id)=>{const p=await ctx();await p.goto(B+'/start');await p.waitForTimeout(800);return p};
const enter=async(name)=>{const p=await ctx();await p.goto(B+'/start');await p.waitForTimeout(800);L('start buttons',(await p.locator('button').allInnerTexts()).join(' | ').slice(0,400));return p};
await step('start',async()=>{const p=await enter();await shot(p,'J16-start');
 const inp=p.locator('input').first();await inp.fill('7707083893');await p.locator('button.btn.red').first().click();await p.waitForTimeout(700);await shot(p,'J6-new-inn-refused');L('new inn text:',(await p.locator('[role=alert], .error, .field-error').allInnerTexts()).join(' / '));});
// вход через localStorage-сессию и токен
const login=async(pid,inn,user,role)=>{const [s,t]=await j('POST',`/companies/${inn}/session`,{password:'alfa-demo'});const p=await ctx();await p.goto(B+'/start');const keys=await p.evaluate(()=>({l:Object.keys(localStorage),s:Object.keys(sessionStorage)}));
 await p.evaluate(([pid,user,role])=>localStorage.setItem('alfa-vovremya-session',JSON.stringify({personaId:pid,userName:user,role})),[pid,user,role]);return [p,t.accessToken]};
const [p1]=await login('coffee','165552601875','Анна Смирнова','Владелец');
await step('cabinet',async()=>{await p1.goto(B+'/app');await p1.waitForTimeout(3500);await shot(p1,'J1-client-home',true);});
await step('calc',async()=>{await p1.goto(B+'/app/simulator?product=overdraft&amount=600000&term=12');await p1.waitForTimeout(3000);await shot(p1,'J16-4-5-calc-overdraft',true);});
await step('apply',async()=>{await p1.goto(B+'/app/apply/growth');await p1.waitForTimeout(2000);await shot(p1,'J2-apply-no-tranches',true);});
const [p3]=await login('factory','5260913900','Марина Ларина','Финансовый директор');
await step('calc5m',async()=>{await p3.goto(B+'/app/simulator?product=overdraft&amount=5000000&term=12');await p3.waitForTimeout(3000);await shot(p3,'J16-6-calc-factory-5m',true);});
await step('applications',async()=>{await p3.goto(B+'/app/applications');await p3.waitForTimeout(2000);await shot(p3,'J3-client-applications');});
// выдача овердрафта логистике (разрыва нет) и кредита — для J3 и J16-2
await step('disburse',async()=>{const inn='6316159084';const [,t]=await j('POST',`/companies/${inn}/session`,{password:'alfa-demo'});const tok=t.accessToken;
 const [,c]=await j('GET',`/companies/${inn}/cashflow`,null,tok);L('logistics gap',JSON.stringify(c.gap),'radar',c.radarOffer?'yes':'no');
 const make=async(b)=>{const [s,a]=await j('POST',`/companies/${inn}/applications`,{...b,consents:{creditBureau:true,personalData:true,taxData:true},source:'MANUAL'},tok);L('submit',s,a?.status,a?.detail||'');let x=a;for(let i=0;i<40&&!['APPROVED','COUNTER_OFFER','MANUAL_REVIEW','REJECTED'].includes(x.status);i++){await new Promise(r=>setTimeout(r,700));[,x]=await j('GET',`/companies/${inn}/applications/${a.id}`,null,tok)}L('decision',x.status);await j('POST',`/companies/${inn}/applications/${a.id}/offer/accept`,{},tok);await j('POST',`/companies/${inn}/applications/${a.id}/sign`,{},tok);for(let i=0;i<20&&x.status!=='DISBURSED';i++){await new Promise(r=>setTimeout(r,700));[,x]=await j('GET',`/companies/${inn}/applications/${a.id}`,null,tok)}L('final',x.status,JSON.stringify(Object.keys(x)),JSON.stringify(x.nextStep));return a.id};
 const od=await make({product:'OVERDRAFT',amount:600000,termMonths:12,purpose:'Запас',collateral:false,umbrella:false});
 const [p,]=await login('logistics',inn,'Игорь Белов','Генеральный директор');await p.goto(B+'/app/applications/'+od);await p.waitForTimeout(2500);await shot(p,'J16-2-overdraft-gap-closed',true);
 const [,c2]=await j('GET',`/companies/${inn}/cashflow`,null,tok);const last=c=>c.points.filter(x=>x.isForecast).at(-1).balance;L('forecast last before/after overdraft',last(c),last(c2));
 const ex=await make({product:'EXPRESS',amount:500000,termMonths:24,purpose:'Закупка товара',collateral:false,umbrella:false});
 await p.goto(B+'/app/applications/'+ex);await p.waitForTimeout(2500);await shot(p,'J3-after-disbursement',true);
 for(const u of [`/companies/${inn}/loans`,`/companies/${inn}/offers`]){const [s]=await j('GET',u,null,tok);L('GET',u,s)}
 const [,tb]=await j('POST','/backoffice/login',{login:'analyst',password:'alfa-demo'});for(const u of ['/backoffice/loans','/backoffice/offers']){const [s]=await j('GET',u,null,tb.accessToken);L('GET',u,s)}
 for(const [m,u] of [['GET',`/companies/${inn}/loans`]])0;});
const bank=async(l)=>{const p=await ctx();await p.goto(B+'/backoffice');await p.waitForTimeout(1200);await p.locator('input').nth(0).fill(l);await p.locator('input[type=password]').fill('alfa-demo');await p.locator('button[type=submit]').click();await p.waitForTimeout(2500);return p};
await step('analyst',async()=>{const p=await bank('analyst');await shot(p,'J1-J8-analyst-queue',true);const l=p.locator('tbody a').first();await p.locator('tbody a',{hasText:'A-'}).first().click();await p.waitForTimeout(2500);await shot(p,'J5-analyst-card',true);
 L('buttons disabled on card:',(await p.locator('button:disabled').allInnerTexts()).join(' | '),'titles:',(await p.locator('button[title]').evaluateAll(x=>x.map(b=>b.title))).join(' | '));
 await p.goto(B+'/backoffice/feed');await p.waitForTimeout(1500);await shot(p,'J5-analyst-feed');});
await step('marketing',async()=>{const p=await ctx();await p.goto(B+'/backoffice');await p.waitForTimeout(1000);await p.locator('input').nth(0).fill('marketing');await p.locator('input[type=password]').fill('alfa-demo');await p.locator('button[type=submit]').click();await p.waitForTimeout(2000);await p.goto(B+'/backoffice');await p.waitForTimeout(2000);L('marketing /backoffice ->',p.url());await shot(p,'J5-marketing-redirect');
 await p.goto(B+'/backoffice/00000000-0000-0000-0000-000000000001');await p.waitForTimeout(1500);L('marketing card ->',p.url());await shot(p,'J5-marketing-card');});
await step('sign',async()=>{const [p]=await login('coffee','165552601875','Анна Смирнова','Владелец');await p.goto(B+'/app/simulator?product=overdraft');await p.waitForTimeout(2500);const before=await p.locator('.calc-fixed b').allInnerTexts();await p.locator('.calc-products button, .calc-products [role=tab], .calc-products-grid button').filter({hasText:'На развитие'}).first().click();await p.waitForTimeout(1800);const vals=await p.locator('.calc-form input').evaluateAll(x=>x.map(i=>i.value));L('J16-8 overdraft term',before.join(),'after switching to growth inputs',JSON.stringify(vals));await shot(p,'J16-8-term-kept');
 await p.goto(B+'/app/simulator?product=growth');await p.waitForTimeout(2000);L('growth opened directly',JSON.stringify(await p.locator('.calc-form input').evaluateAll(x=>x.map(i=>i.value))));
 await p.goto(B+'/app/simulator?product=overdraft');await p.waitForTimeout(2000);L('overdraft slider max',JSON.stringify(await p.locator('.calc-form [max], .calc-form [aria-valuemax]').evaluateAll(x=>x.map(i=>i.getAttribute('max')||i.getAttribute('aria-valuemax')))));});
await br.close();
import fs from 'fs';fs.writeFileSync('../raw/after-browser.txt',log.join('\n'));
