import re,sys,random,statistics as st,collections
random.seed(7)
LOGS=['C:/Unity/_probebench/_logs/money_a_y123.log','C:/Unity/_t3check/_logs/money_b_y456.log']
cyc={};mon={}
for f in LOGS:
    for line in open(f,encoding='utf-8',errors='replace'):
        m=re.match(r'\[끝점 (수익 )?원자료\] 모드=(\S+) 기준시드=(\d+) 연차(\d+) 동시(\d) n=(\d+) (.*?): (.*)$',line)
        if not m: continue
        kind=m.group(1); y=int(m.group(4)); k=int(m.group(5)); n=int(m.group(6)); body=m.group(8).split()
        if kind:
            mon[(y,k)]=[tuple(float(x) for x in t.split('|')) for t in body]
        else:
            cyc[(y,k)]=[(float(t.rstrip('*')),t.endswith('*')) for t in body]
assert set(cyc)==set(mon),(set(cyc),set(mon))
cells=sorted(cyc)
print("칸별: n, q(판제한), E[X], E[R], E[R]/E[X], 잡은판 E[R], 못잡은판 E[R], 통제 E[R|t<=20]")
cell={}
for c in cells:
    X=[a for a,_ in cyc[c]]; fail=[b for _,b in cyc[c]]; R=[r[0] for r in mon[c]]
    assert len(X)==len(R)
    n=len(X); q=sum(fail)/n
    ok=[r for r,f in zip(R,fail) if not f]; bad=[r for r,f in zip(R,fail) if f]
    cell[c]=(X,fail,R)
    print(c,n,"q=%.3f EX=%.1f ER=%.0f ER/EX=%.0f ok=%.0f bad=%s"%(q,st.mean(X),st.mean(R),st.mean(R)/st.mean(X),st.mean(ok),("%.0f(n=%d)"%(st.mean(bad),len(bad)) if bad else '-')))
# T3 table
P2=[0,.10,.20,.69,1,1]; P3=[0,0,0,0,.14,1]
def kw(y):
    p2=P2[y-1];p3=P3[y-1]
    w={1:(1-p2)*(1-p3),2:p2*(1-p3)+(1-p2)*p3,3:p2*p3}
    return {k:v for k,v in w.items() if v>1e-12}
SUMMER=2160
def year_stats(y,rng,boot):
    # cells resampled by seed index? seeds across cells are paired by index (same base) but n differ; resample per cell independently (conservative)
    ER=0;EX=0;ERf=0
    for k,w in kw(y).items():
        X,fail,R=cell[(y,k)]
        if boot:
            idx=[rng.randrange(len(X)) for _ in X]
            X=[X[i] for i in idx];R=[R[i] for i in idx]
        ER+=w*st.mean(R);EX+=w*st.mean(X)
    return ER,EX
print("\n연차 | 혼합 E[R] | 혼합 E[X] | S/E[X] | 재생 근사 한 해 총액 = S/E[X]*E[R] [90%]")
res={}
for y in range(1,7):
    ER,EX=year_stats(y,None,False)
    bs=[]
    for _ in range(4000):
        a,b=year_stats(y,random,True); bs.append(a/b*SUMMER)
    bs.sort()
    res[y]=(ER,EX)
    print(y,"%.0f %.1f %.1f %.0f [%.0f, %.0f]"%(ER,EX,SUMMER/EX,SUMMER/EX*ER,bs[200],bs[3800]))

# ---- renewal 재생 시뮬 vs 한 해 러너 직접 ----
import re as _re,math
direct={}
for f in ['C:/Unity/_probebench/_logs/direct_t3_m1_3.log','C:/Unity/_t3check/_logs/direct_t3_m5_7.log','C:/Unity/_scorebench/_logs/direct_t3_m9_11.log']:
    grp=[];cur=[]
    for line in open(f,encoding='utf-8',errors='replace'):
        m=_re.match(r'\[한 해\] (\d+)/\d+ · 시드 (\d+) · 화재 (\d+) · 정산 (\d+)',line)
        if m:
            if int(m.group(1))==1 and cur: grp.append(cur);cur=[]
            cur.append(int(m.group(4)))
    grp.append(cur)
    return_years={'_probebench':(1,2),'_t3check':(3,4),'_scorebench':(5,6)}
    key=[v for k,v in return_years.items() if k in f][0]
    for y,g in zip(key,grp): direct[y]=g
def sim(y,reps=20000):
    ks=kw(y); kl=list(ks); wl=[ks[k] for k in kl]
    tot=[]
    for _ in range(reps):
        t=0;n=0;
        while t<SUMMER:
            k=random.choices(kl,wl)[0]
            X=cell[(y,k)][0]; t+=X[random.randrange(len(X))]; n+=1
        tot.append(n)
    return st.mean(tot),st.pstdev(tot)
print("\n연차 | 직접(정산) 평균±SE SD | 재생 예측 평균 SD | 목표 | 차이/합성SE")
tgt={1:60.4,2:50.9,3:41.3,4:31.8,5:22.2,6:12.6}
dN={}
for y in range(1,7):
    g=direct[y]; m=st.mean(g); sd=st.stdev(g); se=sd/math.sqrt(len(g))
    pm,psd=sim(y); dN[y]=m
    print(y,"%.1f±%.1f SD %.1f | %.1f SD %.1f | %.1f | %+.1f / %.1f"%(m,se,sd,pm,psd,tgt[y],m-pm,se))
print("\n연차 | 한 해 총액 = 직접 N × E[R]")
cum=0
for y in range(1,7):
    tot=dN[y]*res[y][0]; cum+=tot
    print(y,"N=%.1f ER=%.0f total=%.0f cum=%.0f"%(dN[y],res[y][0],tot,cum))
print("연차1~3 누계 %.0f / 해금풀 185912 = %.1f배"%(sum(dN[y]*res[y][0] for y in (1,2,3)),sum(dN[y]*res[y][0] for y in (1,2,3))/185912))
