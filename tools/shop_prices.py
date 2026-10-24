import ctypes, math, sys
f32=lambda x: ctypes.c_float(x).value
def price_at(base,growth,lvl):
    g=f32(max(1.0,f32(growth)))
    p=f32(math.pow(g,max(0,lvl)))
    v=f32(f32(base)*p)
    return int(round(v))   # python round = banker's, same as Math.Round
# kind: (name, base, growth, maxLevel, unlockYear)
OLD=[('Truck',6000,1.6,3,1),('Crew',3000,1.6,3,1),('Dozer',4500,1.6,3,1),('Tank',1700,1.5,5,1),('Spray',2000,1.6,4,1),
     ('Move',1900,1.6,4,1),('Firebreak',1700,1.6,4,1),('LightHeli',5000,1.6,3,4),('MediumHeli',9000,1.6,2,4),('Seat',14000,1.7,0,1),('Lat',15000,1.8,2,1)]
EXCL={'Dozer','Seat','Lat','Firebreak'}
def nice(x,unit=500): return int(round(x/unit))*unit
def scaled(mult,unit=500): return [(n,nice(b*mult,unit),g,m,u) for n,b,g,m,u in OLD]
def total(items,pred):
    return sum(price_at(b,g,l) for n,b,g,m,u in items if pred(n,u) for l in range(m))
def pools(items):
    out={}
    for y in range(1,7):
        out[y]=(total(items,lambda n,u:u<=y), total(items,lambda n,u:u<=y and n not in EXCL))
    return out
if __name__=='__main__':
    mult=float(sys.argv[1]) if len(sys.argv)>1 else 14.5
    new=scaled(mult)
    print("새 basePrice:",[(n,b) for n,b,*_ in new])
    po=pools(OLD); pn=pools(new)
    print("연차 | 옛 실게임풀 옛 벤치풀 | 새 실게임풀 새 벤치풀 | 실효배수(실게임/벤치)")
    for y in range(1,7):
        print(y,po[y],pn[y],"%.3f %.3f"%(pn[y][0]/po[y][0],pn[y][1]/po[y][1]))
    print("연차1~3 풀(옛):",po[3][0],"(새):",pn[3][0],"배수 %.3f"%(pn[3][0]/po[3][0]))
