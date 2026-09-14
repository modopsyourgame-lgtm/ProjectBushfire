"""Urban pump appliance; output restricted to this Deliverables folder."""
from pathlib import Path
import json, math, hashlib
from collections import Counter
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from mesh_tools import faces, face, box, rings_mesh, plan_ring, cylinder

OUT=Path(__file__).resolve().parent
MATS={'Body':(.86,.045,.025),'Light':(.88,.90,.92),'Dark':(.045,.060,.075),'Beacon':(.035,.25,.66)}
NAMES=list(MATS)
box('chassis','Dark',(-.86,.43,-4.07),(.86,.79,4.02))
box('cab_equipment_gap','Dark',(-1.09,.79,.20),(1.09,1.85,.93))
for side in [-1,1]:
    a,b=sorted([side*1.09,side*1.17])
    box('continuous_body_sills','Body',(a,.72,.18),(b,1.84,.91))
cab=[plan_ring(1.16,.79,4.05,.70,.045),plan_ring(1.18,.79,4.05,1.42,.045),
     plan_ring(1.17,.81,4.025,2.32,.045),plan_ring(1.13,.85,3.985,2.37,.035)]
rings_mesh(cab,'Body','upright_flat_front_cab')
def fz(y): return 4.05-(y-1.42)*(.025/.90)+.006
face([(-.99,1.56,fz(1.56)),(.99,1.56,fz(1.56)),(.98,2.24,fz(2.24)),(-.98,2.24,fz(2.24))],
     'Dark','front_windshield',normal=[0,0,1])
for side in [-1,1]:
    def wx(y): return side*(1.18-(y-1.42)*(.01/.90)+.006)
    face([(wx(1.57),1.57,1.00),(wx(1.57),1.57,3.91),(wx(2.23),2.23,3.89),(wx(2.23),2.23,1.02)],
         'Dark','side_windows',normal=[side,0,0])
    face([(wx(1.57)+side*.002,1.57,2.53),(wx(1.57)+side*.002,1.57,2.65),
          (wx(2.23)+side*.002,2.23,2.65),(wx(2.23)+side*.002,2.23,2.53)],'Body','window_pillars',normal=[side,0,0])

# Rear half is a continuous rectangular locker block, not a water tank.
rings_mesh([plan_ring(1.18,-4.03,.24,.72,.04),plan_ring(1.18,-4.03,.24,2.18,.04),
            plan_ring(1.14,-3.99,.20,2.22,.025)],'Body','equipment_block')
for side in [-1,1]:
    x=side*1.184
    for i,(a,b) in enumerate([(-3.90,-2.64),(-2.50,-1.24),(-1.10,.10)]):
        face([(x,.98,a),(x,.98,b),(x,2.075,b),(x,2.075,a)],'Light',f'shutter_{i+1}',normal=[side,0,0])
        for y in [1.17,1.41,1.65,1.89]:
            face([(x+side*.003,y,a),(x+side*.003,y,b),(x+side*.003,y+.014,b),(x+side*.003,y+.014,a)],
                 'Dark','shutter_recess_lines',normal=[side,0,0])
    for a,b in [(-3.94,.15),(.89,3.99)]:
        face([(x,.79,a),(x,.79,b),(x,.94,b),(x,.94,a)],'Light','lower_continuous_stripe',normal=[side,0,0])
    face([(side*1.173,.79,.15),(side*1.173,.79,.89),(side*1.173,.94,.89),(side*1.173,.94,.15)],
         'Light','lower_continuous_stripe',normal=[side,0,0])

# A smaller rear pump-access shutter, consistent with the side equipment body.
face([(-.91,.99,-4.036),(.91,.99,-4.036),(.91,2.075,-4.036),(-.91,2.075,-4.036)],
     'Light','rear_pump_shutter',normal=[0,0,-1])
for y in [1.17,1.41,1.65,1.89]:
    face([(-.91,y,-4.039),(.91,y,-4.039),(.91,y+.014,-4.039),(-.91,y+.014,-4.039)],
         'Dark','shutter_recess_lines',normal=[0,0,-1])
for z,n in [(4.057,[0,0,1]),(-4.037,[0,0,-1])]:
    face([(-1.07,.79,z),(1.07,.79,z),(1.07,.94,z),(-1.07,.94,z)],'Light','lower_continuous_stripe',normal=n)

for side in [-1,1]:
    for z in [-2.59,2.88]:
        cylinder('tires','Dark',(side*1.075,.55,z),.55,.35,'x',8)
        lo,hi=sorted([side*.99,side*1.235])
        box('wheel_guards','Body',(lo,.94,z-.61),(hi,1.12,z+.61))
box('front_bumper','Light',(-1.17,.61,4.055),(1.17,.77,4.25))
box('rear_bumper','Dark',(-1.17,.59,-4.25),(1.17,.77,-4.03))
face([(-.64,1.015,4.058),(.64,1.015,4.058),(.64,1.275,4.058),(-.64,1.275,4.058)],'Dark','front_grille',normal=[0,0,1])
for x in [-1.00,.76]:
    face([(x,1.065,4.059),(x+.24,1.065,4.059),(x+.24,1.30,4.059),(x,1.30,4.059)],'Light','headlamps',normal=[0,0,1])

# Two separate compact blue roof beacons. No connecting light bar.
for side in [-1,1]:
    cx=side*.77
    box('beacon_bases','Dark',(cx-.27,2.368,3.04),(cx+.27,2.41,3.61))
    rings=[]
    for y,w,back,front in [(2.41,.24,3.07,3.58),(2.60,.22,3.09,3.56)]:
        rings.append([(x+cx,yy,z) for x,yy,z in plan_ring(w,back,front,y,.055)])
    rings_mesh(rings,'Beacon','separate_blue_beacons')

# Longitudinal ladder: sparse solid rails and eight rungs, roof remains Body.
for z in [-3.43,-.53]:
    box('ladder_mounts','Body',(-.58,2.215,z-.09),(.58,2.30,z+.09))
for x in [-.47,.36]:
    box('ladder_longitudinal_rails','Light',(x,2.29,-3.67),(x+.11,2.42,-.24))
for z in np.linspace(-3.44,-.48,8):
    box('ladder_rungs','Light',(-.36,2.315,z-.04),(.36,2.395,z+.04))

assert len(faces)<=800,len(faces)
def export():
    lines=['# European urban pump appliance | BrigadeTanker_B revision RedRectangular',
           '# meters | +Z front | +Y up | ground y=0 | no scale baked',
           'mtllib BrigadeTanker_B.mtl','o BrigadeTanker_B']
    vs=[]; ns=[]; vi={}; ni={}; records=[]
    for f in faces:
        ids=[]
        for p in f['p']:
            key=tuple(round(float(v),6) for v in p)
            if key not in vi: vi[key]=len(vs)+1; vs.append(key)
            ids.append(vi[key])
        n=tuple(round(float(v),7) for v in f['n'])
        if n not in ni: ni[n]=len(ns)+1; ns.append(n)
        records.append((f,ids,ni[n]))
    lines+=['v '+' '.join(f'{v:.6f}' for v in p) for p in vs]
    lines+=['vn '+' '.join(f'{v:.7f}' for v in n) for n in ns]+['s off']
    for mat in NAMES:
        lines.append('usemtl '+mat); previous=None
        for f,ids,n in records:
            if f['mat']!=mat:continue
            if previous!=f['part']: lines.append('# part: '+f['part']);previous=f['part']
            lines.append('f '+' '.join(f'{v}//{n}' for v in ids))
    (OUT/'BrigadeTanker_B.obj').write_text('\n'.join(lines)+'\n',encoding='ascii')
    mtl=['# Palette owns final colors; Kd are sRGB preview swatches, all opaque.']
    for mat,c in MATS.items():
        mtl+=['','newmtl '+mat,'Ka 0 0 0','Kd '+' '.join(map(str,c)),'Ks 0 0 0','Ns 1','d 1','illum 1']
    (OUT/'BrigadeTanker_B.mtl').write_text('\n'.join(mtl)+'\n',encoding='ascii')
export()

def read_obj(path):
    vs=[];ns=[];fs=[];mat=None;part=None
    for line in path.read_text().splitlines():
        t=line.split()
        if not t:continue
        if t[0]=='v':vs.append(list(map(float,t[1:])))
        elif t[0]=='vn':ns.append(list(map(float,t[1:])))
        elif t[0]=='usemtl':mat=t[1]
        elif line.startswith('# part: '):part=line[8:]
        elif t[0]=='f':
            assert len(t)==4
            ids=[list(map(int,s.split('//'))) for s in t[1:]]
            fs.append(dict(p=np.array([vs[v-1] for v,n in ids]),n=np.array(ns[ids[0][1]-1]),mat=mat,part=part))
    return fs,np.array(vs)
new,verts=read_obj(OUT/'BrigadeTanker_B.obj')
old,oldverts=read_obj(OUT.parent/'FireTruck_B_UrbanPumper'/'BrigadeTanker_B.obj')
parsed_mats={};current=None
for line in (OUT/'BrigadeTanker_B.mtl').read_text().splitlines():
    t=line.split()
    if t and t[0]=='newmtl':current=t[1]
    elif t and t[0]=='Kd':parsed_mats[current]=tuple(map(float,t[1:]))
assert parsed_mats==MATS and list(parsed_mats)==NAMES
MATS=parsed_mats
oldmats={'Body':(1.,.55,.60),'Light':(.88,.91,.94),'Dark':MATS['Dark'],'Beacon':MATS['Beacon']}
def linear(c):
    c=np.asarray(c);return np.where(c<=.04045,c/12.92,((c+.055)/1.055)**2.4)
def srgb(c):
    c=np.clip(c,0,1);return np.where(c<=.0031308,c*12.92,1.055*c**(1/2.4)-.055)

# Same camera equation as SimConfig.CameraHeightForVisibleCells/AimProbeCamera.
def camera(cells=48,yaw=0,tilt=75):
    t=math.radians(tilt);a=math.radians(yaw)
    height=cells*20*math.sin(t)**2/math.radians(45)
    out=np.array([math.sin(a)*math.cos(t),math.sin(t),-math.cos(a)*math.cos(t)])
    eye=out*height/math.sin(t);right=np.array([math.cos(a),0,math.sin(a)]);up=np.cross(right,out)
    return eye,right,up,out
def project(p,cam):
    eye,right,up,out=cam;rel=p*1.5-eye;depth=-rel@out
    focal=540/math.tan(math.radians(45/2))
    return np.stack([rel@right,-rel@up],axis=-1)/depth[:,None]*focal,depth

def raster(fs,cam,lo,span,width,height,cull=False):
    depthbuf=np.full((height,width),np.inf);owner=np.full((height,width),-1,dtype=np.int32)
    for idx,f in enumerate(fs):
        if cull and np.dot(f['n'],cam[0]-f['p'].mean(0)*1.5)<=0:continue
        xy,depth=project(f['p'],cam);xy=(xy-lo)/span*[width,height]
        x0,y0=np.maximum(np.floor(xy.min(0)).astype(int),[0,0]);x1,y1=np.minimum(np.ceil(xy.max(0)).astype(int),[width-1,height-1])
        if x1<x0 or y1<y0:continue
        yy,xx=np.mgrid[y0:y1+1,x0:x1+1];xx=xx+.5;yy=yy+.5
        a,b,c=xy;den=(b[1]-c[1])*(a[0]-c[0])+(c[0]-b[0])*(a[1]-c[1])
        if abs(den)<1e-10:continue
        u=((b[1]-c[1])*(xx-c[0])+(c[0]-b[0])*(yy-c[1]))/den
        v=((c[1]-a[1])*(xx-c[0])+(a[0]-c[0])*(yy-c[1]))/den;q=1-u-v
        z=1/(u/depth[0]+v/depth[1]+q/depth[2])
        region=depthbuf[y0:y1+1,x0:x1+1];mask=(u>=-1e-7)&(v>=-1e-7)&(q>=-1e-7)&(z<region)
        region[mask]=z[mask];owner[y0:y1+1,x0:x1+1][mask]=idx
    return owner

def measure(fs,vs,cam,steps=160):
    xy,_=project(vs,cam);lo=xy.min(0);span=xy.max(0)-lo
    owner=raster(fs,cam,lo,span,steps,steps,cull=False)
    cellarea=float(np.prod(span))/(steps*steps)
    counts=Counter(owner[owner>=0].tolist());slots={n:0. for n in NAMES};parts={}
    for idx,count in counts.items():
        f=fs[idx];area=count*cellarea;slots[f['mat']]+=area;parts[f['part']]=parts.get(f['part'],0)+area
    assert abs(sum(slots.values())-np.count_nonzero(owner>=0)*cellarea)<1e-8
    return {'visible_px2':slots,'sum_px2':sum(slots.values()),'actual_vertex_bounds_px':span.tolist(),'part_visible_px2':parts,'steps':steps}

def render(fs,vs,cam,size=None,gray=False,fit=False,ss=8,mats=MATS):
    xy,_=project(vs,cam);lo=xy.min(0);hi=xy.max(0);center=(lo+hi)/2
    if size is None:size=tuple(np.ceil(hi-lo).astype(int)+2)
    w,h=size
    # Physical pixel scale for measurement renders; uniform fitting ONLY for inspection.
    span=np.array(size,dtype=float)
    if fit:span=span/min(w/(hi[0]-lo[0]),h/(hi[1]-lo[1]))/.90
    lo=center-span/2
    owner=raster(fs,cam,lo,span,w*ss,h*ss,cull=True)
    sun=np.array([-.45,.84,-.30]);sun/=np.linalg.norm(sun)
    colors=[]
    for f in fs:
        col=linear(mats[f['mat']])*(.34+.66*max(0,float(f['n']@sun)))
        if gray:col=np.repeat(col@[.2126,.7152,.0722],3)
        colors.append(col)
    colors=np.array(colors+[[0,0,0]])
    alpha=(owner>=0).astype(float);rgb=colors[owner]
    rgb=rgb.reshape(h,ss,w,ss,3).mean((1,3));alpha=alpha.reshape(h,ss,w,ss).mean((1,3))
    rgb=np.divide(rgb,alpha[:,:,None],out=np.zeros_like(rgb),where=alpha[:,:,None]>0)
    return Image.fromarray(np.uint8(np.clip(np.dstack([srgb(rgb),alpha])*255+.5,0,255)))

cam=camera()
for label,fs,vs,mats in [('new',new,verts,MATS),('old',old,oldverts,oldmats)]:
    for gray in [False,True]:
        render(fs,vs,cam,size=(5,15),gray=gray,ss=32,mats=mats).save(OUT/f'{label}_normal_5x15{"_gray" if gray else ""}.png')
        # Requested landscape 122x46 view is a lossless 90-degree turn of 46x122.
        im=render(fs,vs,camera(6),size=(46,122),gray=gray,ss=8,mats=mats)
        im.transpose(Image.Transpose.ROTATE_90).save(OUT/f'{label}_max_122x46{"_gray" if gray else ""}.png')
render(new,verts,camera(6,145,50),size=(1000,720),fit=True,ss=2).save(OUT/'overview.png')
render(new,verts,camera(6,145,75),size=(1000,650),fit=True,ss=2).save(OUT/'view_75deg.png')
render(new,verts,camera(6,90,75),size=(122,46),ss=8).save(OUT/'max_side_122x46.png')

assert len(new)<=800
assert np.allclose(verts.min(0),[-1.25,0,-4.25]) and np.allclose(verts.max(0),[1.25,2.60,4.25])
partcheck={}
panelparts={'front_windshield','side_windows','window_pillars','shutter_1','shutter_2','shutter_3','rear_pump_shutter','shutter_recess_lines','lower_continuous_stripe','headlamps','front_grille'}
for part in sorted(set(f['part'] for f in new)):
    fs=[f for f in new if f['part']==part];edges=Counter();volume=0
    for f in fs:
        n=np.cross(f['p'][1]-f['p'][0],f['p'][2]-f['p'][0]);assert np.linalg.norm(n)>1e-8 and n@f['n']>0
        p=[tuple(v) for v in f['p']]
        for a,b in zip(p,p[1:]+p[:1]):edges[tuple(sorted([a,b]))]+=1
        volume+=f['p'][0]@np.cross(f['p'][1],f['p'][2])/6
    if part not in panelparts:assert all(c==2 for c in edges.values()) and volume>0,part
    partcheck[part]={'triangles':len(fs),'material':fs[0]['mat'],'intentional_surface_panel':part in panelparts,'boundary_edges':sum(c==1 for c in edges.values()),'nonmanifold_edges':sum(c>2 for c in edges.values())}
measurements={}
for zoom,cells in [('normal',48),('max',6)]:
    measurements[zoom]={label:measure(fs,vs,camera(cells)) for label,fs,vs in [('old',old,oldverts),('new',new,verts)]}
measurements['normal']['new_640grid']=measure(new,verts,camera(),640)
measurements['normal']['old_640grid']=measure(old,oldverts,camera(),640)
slots={n:{'triangles':sum(f['mat']==n for f in new),'parts':sorted(set(f['part'] for f in new if f['mat']==n)),
          'preview_srgb':MATS[n],'relative_luminance':float(linear(MATS[n])@[.2126,.7152,.0722])} for n in NAMES}
report={'triangles':len(new),'triangle_limit':800,'positions':len(verts),'bounds_min_xyz_m':verts.min(0).tolist(),'bounds_max_xyz_m':verts.max(0).tolist(),
        'front':'+Z','up':'+Y','ground_y':0,'baked_scale':1,'slots':slots,'parts':partcheck,
        'validation':{'all_faces_triangular':True,'nondegenerate':True,'normals_match_winding':True,'closed_solids_positive_volume':True,'four_named_slots':True,'visible_sum_equals_whole_ink':True},
        'render_predictions':measurements,'baseline':'FireTruck_B_UrbanPumper, previous coral urban design',
        'camera':{'tilt_degrees':75,'fov_degrees':45,'viewport_height':1080,'aspect':16/9,'normal_visible_cells':48,'max_visible_cells':6,'cell_meters':20,'display_scale':1.5,'heading_degrees':0,'surface':'flat, vehicle origin at camera ground target'},
        'prediction_method':'Same repository camera-height formula. 160x160 grid over projected actual vertices, nearest depth owner only, no backface rejection (matching probe). Supplementary 640x640 check. Not a Unity render.',
        'sha256':{n:hashlib.sha256((OUT/n).read_bytes()).hexdigest() for n in ['BrigadeTanker_B.obj','BrigadeTanker_B.mtl']}}
(OUT/'validation.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')

def font(n):return ImageFont.truetype('C:/Windows/Fonts/malgun.ttf',n)
sheet=Image.new('RGB',(1460,1170),'#e6e8e2');d=ImageDraw.Draw(sheet)
d.text((35,20),'BRIGADE TANKER B / RED RECTANGULAR',font=font(31),fill='#202c34')
d.text((35,67),'Red paint · continuous rectangular body · silver shutters · twin blue beacons',font=font(19),fill='#4c5961')
im=Image.open(OUT/'overview.png');im.thumbnail((770,560));sheet.paste(im,(20,104),im)
d.text((830,125),f'{len(new)} / 800 triangles',font=font(28),fill='#202c34')
d.text((830,168),'8.50 L × 2.50 W × 2.60 H m',font=font(21),fill='#202c34')
for i,name in enumerate(NAMES):
    y=225+i*53;d.rectangle((835,y,869,y+27),fill=tuple(int(x*255) for x in MATS[name]))
    d.text((887,y),f'{name}: {slots[name]["triangles"]} tris',font=font(22),fill='#202c34')
d.text((830,464),'75° / normal / visible px² prediction',font=font(19),fill='#202c34')
v=measurements['normal']['new']['visible_px2']
d.text((830,500),f'Body {v["Body"]:.2f}   Light {v["Light"]:.2f}',font=font(21),fill='#202c34')
d.text((830,537),f'Dark {v["Dark"]:.2f}   Beacon {v["Beacon"]:.2f}',font=font(21),fill='#202c34')
d.text((35,655),'Shape view above: 50° tilt. All pixel checks below: 75° tilt, no shadows or bloom.',font=font(17),fill='#4c5961')
for col,(label,bg) in enumerate([('COLOUR','#72776e'),('LUMINANCE ONLY','#72776e')]):
    x=35+col*715;y=706;d.rectangle((x,y,x+685,y+395),fill=bg)
    d.text((x+15,y+12),label,font=font(22),fill='white')
    for row,prefix in enumerate(['old','new']):
        yy=y+63+row*151;suffix='_gray' if col else ''
        small=Image.open(OUT/f'{prefix}_normal_5x15{suffix}.png').transpose(Image.Transpose.ROTATE_90)
        small=small.resize((240,80),Image.Resampling.NEAREST)
        d.text((x+16,yy),prefix.upper()+' / 5×15 raster, 16×',font=font(16),fill='white');sheet.paste(small,(x+16,yy+33),small)
        large=Image.open(OUT/f'{prefix}_max_122x46{suffix}.png').resize((366,138),Image.Resampling.NEAREST)
        d.text((x+290,yy),'122×46 raster, 3×',font=font(16),fill='white');sheet.paste(large,(x+290,yy+26),large)
d.text((35,1130),'Normal canvas represents the 4.9×14.9 px budget; geometry is not stretched. +Z faces left in rotated pixel views.',font=font(16),fill='#4c5961')
sheet.save(OUT/'preview_sheet.png')

# A clean detail card shows the shutters at the requested maximum pixel budget.
detail=Image.new('RGB',(1200,320),'#72776e');dd=ImageDraw.Draw(detail)
dd.text((25,15),'75° / maximum zoom / side azimuth 90° / 122×46 pixels enlarged 5×',font=font(22),fill='white')
im=Image.open(OUT/'max_side_122x46.png').resize((610,230),Image.Resampling.NEAREST)
detail.paste(im,(25,65),im)
dd.text((690,105),'Silver shutters ×3',font=font(23),fill='white')
dd.text((690,155),'Light: shutters / ladder / lower stripe',font=font(19),fill='white')
detail.save(OUT/'max_side_detail.png')
print(json.dumps({'triangles':len(new),'slots':slots,'predictions':measurements},indent=2))
