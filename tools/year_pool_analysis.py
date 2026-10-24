import re,statistics as st,collections
FILES=['C:/Unity/_probebench/_logs/direct_t3_m1_3.log','C:/Unity/_t3check/_logs/direct_t3_m5_7.log','C:/Unity/_scorebench/_logs/direct_t3_m9_11.log']
d=collections.defaultdict(lambda: collections.defaultdict(list))
for f in FILES:
    for line in open(f,encoding='utf-8',errors='replace'):
        m=re.match(r'\[판 주기\] 미션 (\d+) · 시드 (\d+) · 화재 (\d+) · (.*)',line)
        if not m: continue
        ms=int(m.group(1)); y=(ms+1)//2
        for tok in m.group(4).split():
            a=tok.split(':')
            if len(a)!=3: continue
            i,k,x=int(a[0]),int(a[1]),float(a[2].rstrip('*'))
            d[y][k].append((x,i))
print("연차 | k별: 개수(비율) 평균주기 판제한비율 | 첫 판 제외(i>0)")
for y in sorted(d):
    tot=sum(len(v) for v in d[y].values())
    out=[]
    for k in sorted(d[y]):
        xs=[x for x,_ in d[y][k]]
        out.append("k=%d %d(%.0f%%) EX=%.1f q=%.3f"%(k,len(xs),100*len(xs)/tot,st.mean(xs),sum(x>=480 for x in xs)/len(xs)))
    print(y,tot," | ".join(out))

# ---- 직접 러너의 건수별 주기 풀로 p를 다시 풀어 본다 (제안용 · 커밋 표는 안 건드림) ----
import random,math
random.seed(11)
S=2160
pool={y:{k:[x for x,_ in v] for k,v in d[y].items()} for y in d}
def N_of(y,p2,p3,reps=6000):
    k1=(1-p2)*(1-p3);k2=p2*(1-p3)+(1-p2)*p3;k3=p2*p3
    ks=[];ws=[]
    for k,w in ((1,k1),(2,k2),(3,k3)):
        if w>1e-12: ks.append(k);ws.append(w)
    def getpool(k):
        if k in pool[y] and len(pool[y][k])>=100: return pool[y][k]
        # 부족하면 이웃 연차 풀(같은 k)
        for yy in (y+1,y-1,y+2,y-2):
            if yy in pool and k in pool[yy] and len(pool[yy][k])>=100: return pool[yy][k]
        raise KeyError((y,k))
    P={k:getpool(k) for k in ks}
    tot=0
    for _ in range(reps):
        t=0;n=0
        while t<S:
            k=random.choices(ks,ws)[0]; t+=random.choice(P[k]); n+=1
        tot+=n
    return tot/reps
direct_N={1:62.5,2:52.3,3:44.0,4:41.6,5:27.1,6:15.2}
print("\n직접 풀 기반 재생 예측으로 현재 표 검산: ", {y:round(N_of(y,[0,.10,.20,.69,1,1][y-1],[0,0,0,0,.14,1][y-1]),1) for y in range(1,7)})
lo,hi=direct_N[1],direct_N[6]
tg={y:lo-(lo-hi)*(y-1)/5 for y in range(1,7)}
print("새 선형 목표(직접 러너 양 끝):",{y:round(v,1) for y,v in tg.items()})
def solve(y,which):
    a,b=0.0,1.0
    for _ in range(14):
        m=(a+b)/2
        n=N_of(y,m,0) if which==2 else N_of(y,1,m)
        if n>tg[y]: a=m
        else: b=m
    return (a+b)/2
sol={y:round(solve(y,2),2) for y in (2,3,4)}
sol[5]=round(solve(5,3),2)
print("재풀이 p2(연차2~4):",{y:sol[y] for y in (2,3,4)}," p3(연차5):",sol[5])
print("N(y4,p2=1)=",round(N_of(4,1,0,20000),1)," N(y4,p2=.69)=",round(N_of(4,.69,0,20000),1)," N(y3,p2=1)=",round(N_of(3,1,0,20000),1) if 2 in pool[3] else '')
