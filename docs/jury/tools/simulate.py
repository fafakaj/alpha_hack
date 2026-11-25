import json,urllib.request as u,urllib.error
import os
B=os.environ.get("API_URL","http://localhost:8088")+"/api/v1"
def call(m,p,b=None,t=None):
    r=u.Request(B+p,method=m,data=json.dumps(b).encode() if b is not None else None,headers={"Content-Type":"application/json",**({"Authorization":"Bearer "+t} if t else {})})
    try:
        x=u.urlopen(r); return x.status,json.loads(x.read() or b'null')
    except urllib.error.HTTPError as e: return e.code,e.read().decode()[:300]
for n,inn in dict(coffee="165552601875",logistics="6316159084",constr="7704301663",retail="667013186014",factory="5260913900").items():
    s,t=call("POST",f"/companies/{inn}/session",{"password":"alfa-demo"}); t=t["accessToken"]
    s,apps=call("GET",f"/companies/{inn}/applications",t=t); print("==",n,[(a["product"],a["amount"],a["status"]) for a in apps])
    s,c=call("GET",f"/companies/{inn}/cashflow",t=t); print("  radar",c.get("radarOffer"),"active",c.get("activeOverdraft")) if s==200 else print(s,c)
    for am in (100_000,600_000,5_000_000,20_000_000):
        s,d=call("POST",f"/companies/{inn}/simulations",{"product":"OVERDRAFT","amount":am,"termMonths":12,"collateral":False,"umbrella":False},t)
        if s!=200: print("  ",am,s,d); continue
        o=d.get("offer"); print("  ",f"{am:>10,}",d["outcome"],"lim",d["limit"],"dscr",d["dscr"],"byDscr",d["maxAmountByDscr"],"offer",o and {k:o[k] for k in o},"alts",[(a["offer"]["amount"],a["offer"]["termMonths"],a["offer"]["monthlyPayment"]) for a in d["alternatives"]],d["stopFactors"])
