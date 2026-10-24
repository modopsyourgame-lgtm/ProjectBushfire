import sys
import os; sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from shop_prices import *
PREFIX=['Truck','MediumHeli','Crew','MediumHeli','Tank','Tank','Truck','LightHeli','Crew']
def build(items,year,budgets):
    d={n:(b,g,m,u) for n,b,g,m,u in items}
    lv={n:0 for n in d}
    pts=0; pi=0
    def price(n,cur):
        b,g,m,u=d[n]
        if lv[n]>=m: return -1
        if cur<u: return -1
        return price_at(b,g,lv[n])
    def buy(n,cur):
        nonlocal pts
        p=price(n,cur); pts-=p; lv[n]+=1
    for done in range(1,min(max(year,1),6)):
        cur=done+1   # ShopUnlockYearFor(false,done)=done+1
        pts+=budgets[done-1]
        # prefix
        stop=False
        while pi<len(PREFIX):
            k=PREFIX[pi]
            if k in EXCL or lv[k]>=d[k][2]: pi+=1; continue
            p=price(k,cur)
            if p<0: pi+=1; continue
            if pts<p: stop=True; break
            buy(k,cur); pi+=1
        if not stop:
            while True:
                best=None;bp=10**18
                for n in d:
                    if n in EXCL or lv[n]>=d[n][2]: continue
                    p=price(n,cur)
                    if p<0 or p>pts or p>=bp: continue
                    best=n;bp=p
                if best is None: break
                buy(best,cur)
    return lv,pts
def table(items,budgets,label):
    print("==",label)
    print("연차 | 소방차 대원 경헬 중형 물탱크 살수 이동 | 남은점수")
    for y in range(1,7):
        lv,pts=build(items,y,budgets)
        print(y,"| %d %d %d %d %d %d %d | %d"%(3+lv['Truck'],1+lv['Crew'],lv['LightHeli'],lv['MediumHeli'],lv['Tank'],lv['Spray'],lv['Move'],pts))
if __name__=='__main__':
    games=[62.5,52.3,44.0,41.6,27.1,15.2]; er=[16418,17274,17479,22332,24956,26215]
    budgets=[g*r for g,r in zip(games,er)]
    print("연차 예산:",[round(b) for b in budgets], "누계",[round(sum(budgets[:i+1])) for i in range(6)])
    table(OLD,budgets,"옛 가격")
    new=scaled(14.5)
    table(new,budgets,"새 가격 ×14.5(500단위)")
    po=pools(OLD);pn=pools(new)
    cum=0
    print("\n새 가격 비율표: 연차 | B_y | 실게임풀 P_y | 벤치풀 | B_y/P_real | B_y/P_bench | 누계B_y/P_real | (상점 방문 직전) 누계B_{y-1}/P_y real | bench")
    prev=0
    for y in range(1,7):
        B=budgets[y-1];cum+=B
        pr,pb=pn[y]
        print(y,"%9.0f %9d %9d | %.2f %.2f | %.2f | %s %s"%(B,pr,pb,B/pr,B/pb,cum/pr,("%.2f"%(prev/pr) if y>1 else "-"),("%.2f"%(prev/pb) if y>1 else "-")))
        prev=cum
    cum=0;prev=0
    print("\n옛 가격(참고):")
    for y in range(1,7):
        B=budgets[y-1];cum+=B
        pr,pb=po[y]
        print(y,"%.2f %.2f | %.2f | %s %s"%(B/pr,B/pb,cum/pr,("%.2f"%(prev/pr) if y>1 else "-"),("%.2f"%(prev/pb) if y>1 else "-")))
        prev=cum
