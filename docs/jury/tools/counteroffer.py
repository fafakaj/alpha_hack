"""J16-1: платёж овердрафта в оферте сервера, 500 тыс. под 25%. Нужна заявка ТехПрофиля на овердрафт у аналитика (её создаёт screens-bank.mjs); решение подтверждает второй аналитик."""
import json,urllib.request as u,urllib.error,time
import os
B=os.environ.get("API_URL","http://localhost:8188")+"/api/v1"
def c(m,p,b=None,t=None):
    r=u.Request(B+p,method=m,data=json.dumps(b).encode() if b is not None else None,headers={"Content-Type":"application/json",**({"Authorization":"Bearer "+t} if t else {})})
    try: x=u.urlopen(r); return x.status,json.loads(x.read() or b'null')
    except urllib.error.HTTPError as e: return e.code,json.loads(e.read() or b'null')
t=[c("POST","/backoffice/login",{"login":l,"password":"alfa-demo"})[1]["accessToken"] for l in("analyst","analyst2")]
q=[a for a in c("GET","/backoffice/applications?status=MANUAL_REVIEW",t=t[0])[1] if a["product"]=="OVERDRAFT"][0]
d={"verdict":"COUNTER_OFFER","comment":"проверка","amount":500000,"termMonths":12,"rate":0.25}
s,a=c("GET",f"/backoffice/applications/{q['id']}",t=t[0]); print("ждёт второй подписи:",a.get("pendingDecision",{}).get("verdict"))
s,a=c("POST",f"/backoffice/applications/{q['id']}/decision",d,t[1]); print("J16-1 сервер после второй подписи:",s,a.get("status"),json.dumps(a.get("decision",{}).get("offer") if s==200 else a,ensure_ascii=False))
