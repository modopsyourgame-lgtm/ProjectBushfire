"""Static mesh authoring and independent CPU preview. No Unity files are touched."""
from pathlib import Path
import json, math, hashlib
import numpy as np
from PIL import Image, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parent
MATS = {'Body': (1.00,.55,.60), 'Light': (.96,.97,.93),
        'Dark': (.045,.060,.075), 'Beacon': (.035,.25,.66)}
faces=[]

def face(points, mat, part, center=None, normal=None):
    p=np.array(points,dtype=float)
    n=np.cross(p[1]-p[0],p[2]-p[0]); n/=np.linalg.norm(n)
    if (center is not None and np.dot(n,p.mean(axis=0)-center)<0) or (normal is not None and np.dot(n,normal)<0):
        p=p[::-1]; n=-n
    for i in range(1,len(p)-1):
        faces.append(dict(p=p[[0,i,i+1]],n=n.copy(),mat=mat,part=part))

def rings_mesh(rings,mat,part):
    c=np.array(rings).reshape(-1,3).mean(axis=0); count=len(rings[0])
    face(rings[0],mat,part,c); face(rings[-1],mat,part,c)
    for a,b in zip(rings,rings[1:]):
        for i in range(count):
            j=(i+1)%count
            face([a[i],a[j],b[j],b[i]],mat,part,c)

def box(part,mat,lo,hi):
    x,y,z=lo; X,Y,Z=hi
    rings_mesh([[(x,y,z),(X,y,z),(X,y,Z),(x,y,Z)],
                [(x,Y,z),(X,Y,z),(X,Y,Z),(x,Y,Z)]],mat,part)

def plan_ring(w,back,front,y,c=.13):
    return [(-w,y,back+c),(-w+c,y,back),(w-c,y,back),(w,y,back+c),
            (w,y,front-c),(w-c,y,front),(-w+c,y,front),(-w,y,front-c)]

def chamfer_box(part,mat,lo,hi,c=.07):
    x,y,z=lo; X,Y,Z=hi; w=(X-x)/2; mid=(X+x)/2
    rings=[]
    for yy,ww,zz,ZZ in [(y,w,z,Z),(Y-c,w,z,Z),(Y,w-c,z+c,Z-c)]:
        rings.append([(xx+mid,yy,zv) for xx,_,zv in plan_ring(ww,zz,ZZ,yy,min(c,ww*.4))])
    rings_mesh(rings,mat,part)

def cylinder(part,mat,center,radius,length,axis='x',sides=8):
    c=np.array(center); rings=[]
    for t in [-length/2,length/2]:
        ring=[]
        for i in range(sides):
            a=i*math.tau/sides
            v=[t,radius*math.cos(a),radius*math.sin(a)] if axis=='x' else [radius*math.cos(a),t,radius*math.sin(a)]
            ring.append(c+v)
        rings.append(ring)
    rings_mesh(rings,mat,part)

# Full-size meters. Ground origin; +Z forward. Two-axle rural brigade tanker.
box('chassis','Dark',(-.86,.43,-4.02),(.86,.79,3.94))
box('rear_work_deck','Dark',(-1.16,.78,-4.05),(1.16,.98,-3.43))
box('cab_to_tank_gap','Dark',(-.76,.79,.19),(.76,1.04,1.65))

cab=[plan_ring(1.12,1.54,4.00,.72),plan_ring(1.19,1.54,4.00,1.46),
     plan_ring(1.10,1.62,3.72,2.30),plan_ring(1.04,1.68,3.66,2.40,.12)]
rings_mesh(cab,'Body','cab_beveled_shell')

# Window panels follow the sloped cab faces, offset 6 mm. Broad, opaque glass.
def front_z(y): return 4.00-(y-1.46)*(.28/.84)+.006
face([(-.89,1.59,front_z(1.59)),(.89,1.59,front_z(1.59)),
      (.85,2.22,front_z(2.22)),(-.85,2.22,front_z(2.22))],'Dark','windshield',normal=[0,0,1])
for side in [-1,1]:
    def xx(y): return side*(1.19-(y-1.46)*(.09/.84)+.006)
    face([(xx(1.59),1.59,1.84),(xx(1.59),1.59,3.69),
          (xx(2.21),2.21,3.46),(xx(2.21),2.21,1.89)],'Dark','side_windows',normal=[side,0,0])
    # Door division is a broad painted pillar, visible only at close zoom.
    face([(xx(1.59)+side*.002,1.59,2.29),(xx(1.59)+side*.002,1.59,2.40),
          (xx(2.21)+side*.002,2.21,2.40),(xx(2.21)+side*.002,2.21,2.29)],'Body','cab_window_pillars',normal=[side,0,0])

# Lower flank lockers remain narrower than tire envelope, with beveled top edges.
for side in [-1,1]:
    lo,hi=sorted([side*.83,side*1.18])
    chamfer_box('side_equipment_lockers','Body',(lo,.82,-3.49),(hi,1.38,.21),.065)
    x=side*1.181
    face([(x,.96,-3.23),(x,.96,-.08),(x,1.22,-.08),(x,1.22,-3.23)],'Light','locker_broad_panels',normal=[side,0,0])

# Octagonal, shouldered water tank: full top plane plus broad lit bevels.
profile=[(-.77,1.08),(.77,1.08),(1.03,1.32),(1.03,1.83),
         (.70,2.12),(-.70,2.12),(-1.03,1.83),(-1.03,1.32)]
tank=[]
for z,scale in [(-3.48,.86),(-3.28,1.0),(-.01,1.0),(.21,.86)]:
    tank.append([(x*scale,1.60+(y-1.60)*scale,z) for x,y in profile])
rings_mesh(tank,'Light','water_tank')
cylinder('tank_filler_hatch','Light',(0,2.145,-1.02),.24,.05,'y',8)

for side in [-1,1]:
    for z in [-2.64,2.86]:
        cylinder('tires','Dark',(side*1.075,.55,z),.55,.35,'x',8)
        # Low broad guards break the outline near each axle.
        lo,hi=sorted([side*.96,side*1.225])
        chamfer_box('wheel_guards','Body',(lo,.94,z-.64),(hi,1.20,z+.64),.06)

box('front_bumper','Dark',(-1.17,.63,4.00),(1.17,.91,4.25))
box('rear_bumper','Light',(-1.17,.60,-4.25),(1.17,.79,-4.02))
box('rear_pump_housing','Body',(-.62,.98,-4.03),(.62,1.34,-3.52))
cylinder('rear_hose_reel','Dark',(0,1.47,-3.77),.26,.95,'x',8)
for x in [-.88,.64]:
    face([(x,1.08,4.007),(x+.24,1.08,4.007),(x+.24,1.28,4.007),(x,1.28,4.007)],'Light','headlamps',normal=[0,0,1])
box('lightbar_mount','Dark',(-.79,2.398,2.52),(.79,2.46,2.90))
rings_mesh([plan_ring(.75,2.54,2.88,2.46,.065),plan_ring(.75,2.54,2.88,2.60,.065)],'Beacon','roof_lightbar')

assert len(faces)<=800, len(faces)

def export():
    lines=['# Brigade tanker B | meters | +Z forward | +Y up | ground y=0',
           '# Static triangle mesh. Four semantic materials. No textures or vertex colors.',
           'mtllib BrigadeTanker_B.mtl','o BrigadeTanker_B']
    verts=[]; norms=[]; vmap={}; nmap={}; fs=[]
    for f in faces:
        ids=[]
        for p in f['p']:
            key=tuple(round(float(x),6) for x in p)
            if key not in vmap: vmap[key]=len(verts)+1; verts.append(key)
            ids.append(vmap[key])
        nk=tuple(round(float(x),7) for x in f['n'])
        if nk not in nmap: nmap[nk]=len(norms)+1; norms.append(nk)
        fs.append((f,ids,nmap[nk]))
    lines += ['v '+' '.join(f'{x:.6f}' for x in p) for p in verts]
    lines += ['vn '+' '.join(f'{x:.7f}' for x in n) for n in norms]
    lines += ['s off']
    for mat in MATS:
        lines += ['usemtl '+mat]; old=None
        for f,ids,n in fs:
            if f['mat']!=mat: continue
            if old!=f['part']: lines.append('# part: '+f['part']); old=f['part']
            lines.append('f '+' '.join(f'{i}//{n}' for i in ids))
    (OUT/'BrigadeTanker_B.obj').write_text('\n'.join(lines)+'\n',encoding='ascii')
    mtl=['# PREVIEW swatches only. Application palette owns final colors.',
         '# Kd values are artist sRGB swatches; verify color-space handling on import.',
         '# Body preview matches planned FireTruckColor (1.00, 0.55, 0.60).']
    for mat,col in MATS.items():
        mtl += ['', 'newmtl '+mat,'Ka 0 0 0','Kd '+' '.join(f'{c:.4f}' for c in col),
                'Ks 0 0 0','Ns 1','d 1','illum 1']
    (OUT/'BrigadeTanker_B.mtl').write_text('\n'.join(mtl)+'\n',encoding='ascii')

export()

# Re-read the DELIVERED OBJ/MTL for checks and previews, not the authoring arrays.
def read_obj():
    vs=[]; ns=[]; parsed=[]; mat=None; part=None
    for line in (OUT/'BrigadeTanker_B.obj').read_text().splitlines():
        t=line.split()
        if not t: continue
        if t[0]=='v': vs.append(list(map(float,t[1:])))
        elif t[0]=='vn': ns.append(list(map(float,t[1:])))
        elif t[0]=='usemtl': mat=t[1]
        elif line.startswith('# part: '): part=line[8:]
        elif t[0]=='f':
            assert len(t)==4
            ids=[list(map(int,s.split('//'))) for s in t[1:]]
            parsed.append(dict(p=np.array([vs[v-1] for v,n in ids]),n=np.array(ns[ids[0][1]-1]),mat=mat,part=part))
    return parsed, np.array(vs)

faces,vertices=read_obj()
parsed_mats={}; current=None
for line in (OUT/'BrigadeTanker_B.mtl').read_text().splitlines():
    t=line.split()
    if t and t[0]=='newmtl': current=t[1]
    elif t and t[0]=='Kd': parsed_mats[current]=tuple(map(float,t[1:]))
assert parsed_mats==MATS
MATS=parsed_mats
assert np.allclose(vertices.min(0),[-1.25,0,-4.25])
assert np.allclose(vertices.max(0),[1.25,2.6,4.25])
for f in faces:
    n=np.cross(f['p'][1]-f['p'][0],f['p'][2]-f['p'][0])
    assert np.linalg.norm(n)>1e-8 and np.dot(n,f['n'])>0
assert set(f['mat'] for f in faces)==set(MATS)

def linear(c):
    c=np.array(c); return np.where(c<=.04045,c/12.92,((c+.055)/1.055)**2.4)
def srgb(c):
    c=np.clip(c,0,1); return np.where(c<=.0031308,c*12.92,1.055*c**(1/2.4)-.055)

def camera(heading=0,tilt=75,distance=200):
    a=math.radians(heading); t=math.radians(tilt)
    out=np.array([math.sin(a)*math.cos(t),math.sin(t),math.cos(a)*math.cos(t)])
    right=np.array([math.cos(a),0,-math.sin(a)]); up=np.cross(out,right)
    eye=np.array([0,1.3,0])+out*distance
    return eye,right,up,out

def project(p,cam):
    eye,right,up,out=cam; rel=p-eye; depth=-rel@out
    # Rotate the screen 90 degrees: +Z/front appears toward the right.
    return np.stack([-rel@up/depth,rel@right/depth],axis=-1),depth

def render(size,heading=0,tilt=75,ss=4,gray=False,fit=.985,distance=200):
    w,h=size; cam=camera(heading,tilt,distance)
    allp,_=project(vertices,cam); lo=allp.min(0); hi=allp.max(0)
    scale=min(w/(hi[0]-lo[0]),h/(hi[1]-lo[1]))*fit
    center=(lo+hi)/2; W,H=w*ss,h*ss
    rgb=np.zeros((H,W,3)); alpha=np.zeros((H,W)); zbuf=np.full((H,W),np.inf)
    sun=np.array([-.45,.84,.30]); sun/=np.linalg.norm(sun)
    for f in faces:
        if np.dot(f['n'],cam[0]-f['p'].mean(0))<=0: continue
        xy,depth=project(f['p'],cam); xy=(xy-center)*scale*ss+[W/2,H/2]
        x0,y0=np.maximum(np.floor(xy.min(0)).astype(int),[0,0]); x1,y1=np.minimum(np.ceil(xy.max(0)).astype(int),[W-1,H-1])
        if x1<x0 or y1<y0: continue
        yy,xx=np.mgrid[y0:y1+1,x0:x1+1]; xx=xx+.5; yy=yy+.5
        a,b,c=xy; den=(b[1]-c[1])*(a[0]-c[0])+(c[0]-b[0])*(a[1]-c[1])
        if abs(den)<1e-12: continue
        u=((b[1]-c[1])*(xx-c[0])+(c[0]-b[0])*(yy-c[1]))/den
        v=((c[1]-a[1])*(xx-c[0])+(a[0]-c[0])*(yy-c[1]))/den; q=1-u-v
        zz=1/(u/depth[0]+v/depth[1]+q/depth[2])
        region=zbuf[y0:y1+1,x0:x1+1]; mask=(u>=-1e-8)&(v>=-1e-8)&(q>=-1e-8)&(zz<region)
        illumination=.34+.66*max(0,float(np.dot(f['n'],sun)))
        col=linear(MATS[f['mat']])*illumination
        if gray: col=np.repeat(np.dot(col,[.2126,.7152,.0722]),3)
        region[mask]=zz[mask]; rgb[y0:y1+1,x0:x1+1][mask]=col; alpha[y0:y1+1,x0:x1+1][mask]=1
    rgb=rgb.reshape(h,ss,w,ss,3).mean((1,3)); alpha=alpha.reshape(h,ss,w,ss).mean((1,3))
    rgb=np.divide(rgb,alpha[:,:,None],out=np.zeros_like(rgb),where=alpha[:,:,None]>0)
    rgba=np.dstack([srgb(rgb),alpha]); return Image.fromarray(np.uint8(np.clip(rgba*255+.5,0,255)))

for name,size in [('normal_14x4',(14,4)),('max_112x32',(112,32))]:
    for gray in [False,True]:
        render(size,gray=gray,ss=12 if size[0]==14 else 4).save(OUT/(name+('_gray' if gray else '')+'.png'))
render((1000,650),heading=38,tilt=52,fit=.84,ss=2).save(OUT/'overview.png')
render((900,440),heading=0,tilt=75,fit=.9,ss=2).save(OUT/'view_75deg.png')

fontpath='C:/Windows/Fonts/malgun.ttf'
def font(n): return ImageFont.truetype(fontpath,n)
sheet=Image.new('RGB',(1400,940),'#e9e8e3'); d=ImageDraw.Draw(sheet)
d.text((35,20),'BRIGADE TANKER B  /  75° PIXEL CHECK',font=font(30),fill='#202b32')
d.text((35,65),'OBJ-rendered preview · coral Body · no cast shadows · +Z front →',font=font(18),fill='#45535c')
overview=Image.open(OUT/'overview.png'); overview.thumbnail((780,480)); sheet.paste(overview,(15,110),overview)
d.text((805,120),f'{len(faces)} / 800 triangles',font=font(27),fill='#202b32')
d.text((805,165),'8.50 L × 2.50 W × 2.60 H m',font=font(23),fill='#202b32')
for i,(name,c) in enumerate(MATS.items()):
    y=220+i*56; d.rectangle((810,y,850,y+30),fill=tuple(int(x*255) for x in c)); d.text((870,y),name,font=font(22),fill='#202b32')
d.text((805,465),'Above: shape inspection (52° tilt)',font=font(17),fill='#45535c')
for i,(label,bg) in enumerate([('neutral','#747b72'),('vegetation','#52634a'),('burnt','#282529')]):
    x=35+i*455; y=560
    d.rectangle((x,y,x+430,y+325),fill=bg)
    d.text((x+14,y+12),label+' / 75°',font=font(18),fill='white')
    for j,(fname,title) in enumerate([('normal_14x4.png','14 × 4 px, enlarged 16×'),('max_112x32.png','112 × 32 px, enlarged 3×')]):
        im=Image.open(OUT/fname); factor=16 if j==0 else 3; im=im.resize((im.width*factor,im.height*factor),Image.Resampling.NEAREST)
        sheet.paste(im,(x+20,y+65+j*138),im); d.text((x+14,y+42+j*138),title,font=font(16),fill='white')
d.text((35,910),'Exact-size transparent PNGs and luminance-only versions are included. Enlargements use nearest-neighbor.',font=font(16),fill='#45535c')
sheet.save(OUT/'preview_sheet.png')

gray_sheet=Image.new('RGB',(1050,430),'#747b72'); gd=ImageDraw.Draw(gray_sheet)
gd.text((25,20),'75° / luminance only / no cast shadows',font=font(25),fill='white')
for i,(file,label,mult) in enumerate([('normal_14x4_gray.png','14 × 4 px / 24× nearest',24),('max_112x32_gray.png','112 × 32 px / 4× nearest',4)]):
    x=25+i*510; im=Image.open(OUT/file); im=im.resize((im.width*mult,im.height*mult),Image.Resampling.NEAREST)
    gd.text((x,90),label,font=font(20),fill='white'); gray_sheet.paste(im,(x,145),im)
gd.text((25,325),'Tank → dark gap → cab. Pixel contrast comes from materials and geometry.',font=font(20),fill='white')
gray_sheet.save(OUT/'luminance_sheet.png')
angles=Image.new('RGB',(1280,850),'#d9dcd7'); ad=ImageDraw.Draw(angles)
ad.text((25,15),'75° TILT / FOUR CAMERA AZIMUTHS',font=font(27),fill='#202b32')
for i,az in enumerate([0,45,90,180]):
    im=render((600,340),heading=az,tilt=75,ss=2,fit=.9)
    x=20+(i%2)*630; y=85+(i//2)*380
    angles.paste(im,(x,y),im); ad.text((x,y-25),f'azimuth {az}°',font=font(19),fill='#202b32')
angles.save(OUT/'angles_75deg.png')

from collections import Counter
open_parts={'windshield','side_windows','cab_window_pillars','locker_broad_panels','headlamps'}
shell_validation={}
for part in sorted(set(f['part'] for f in faces)):
    selected=[f for f in faces if f['part']==part]; edges=Counter(); volume=0.
    for f in selected:
        pts=[tuple(p) for p in f['p']]
        for a,b in zip(pts,pts[1:]+pts[:1]): edges[tuple(sorted((a,b)))]+=1
        volume+=float(np.dot(f['p'][0],np.cross(f['p'][1],f['p'][2])))/6
    if part not in open_parts:
        assert all(c==2 for c in edges.values()),part
        assert volume>0,part
    shell_validation[part]={'triangles':len(selected),'surface_type':'intentional opaque surface panel' if part in open_parts else 'closed shell(s)',
                            'boundary_edges':sum(c==1 for c in edges.values()),'nonmanifold_edges':sum(c>2 for c in edges.values())}

slots={}
for mat in MATS:
    selected=[f for f in faces if f['mat']==mat]
    slots[mat]={'triangles':len(selected),'parts':sorted(set(f['part'] for f in selected)),
                'preview_srgb':MATS[mat],'relative_luminance':float(np.dot(linear(MATS[mat]),[.2126,.7152,.0722]))}
report={'triangles':len(faces),'triangle_limit':800,'positions':len(vertices),
        'bounds_min_xyz_m':vertices.min(0).tolist(),'bounds_max_xyz_m':vertices.max(0).tolist(),
        'front':'+Z','up':'+Y','ground_y':0,'baked_scale':1,'slots':slots,
        'validation':{'all_faces_triangles':True,'nondegenerate_triangles':True,'normal_winding_agreement':True,'exact_bounds':True,'four_materials':True,'mtl_reparsed':True,'closed_solid_shells_and_positive_volume':True},
        'part_validation':shell_validation,
        'preview':{'source':'reparsed delivered OBJ','tilt_degrees':75,'projection':'perspective, weak at distance 200m; fitted uniformly to requested canvas','lighting':'linear Lambert: 0.34 ambient + 0.66 directional; no shadows, no bloom, no outlines','not_unity_render':True},
        'sha256':{n:hashlib.sha256((OUT/n).read_bytes()).hexdigest() for n in ['BrigadeTanker_B.obj','BrigadeTanker_B.mtl']}}
(OUT/'validation.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
print(json.dumps(report,indent=2))
