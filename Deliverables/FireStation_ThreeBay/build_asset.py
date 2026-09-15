"""Three-bay station, meters, +Z doors. All writes stay in this Deliverables folder."""
from pathlib import Path
from collections import Counter
import json, math, hashlib
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from mesh_tools import faces,box,face,rings_mesh,chamfer_box
from preview_tools import camera,project,raster,measure,linear,srgb,MATS,NAMES
OUT=Path(__file__).resolve().parent
PAD=(.95,.95,.98)

# Envelope: X +/-12, Z +/-7 (includes thresholds), Y 0..6.4.
box('main_wall_shell','Wall',(-11.7,0,-6.75),(11.7,5.23,5.55))
box('foundation_plinth','Wall',(-11.82,0,-6.83),(11.82,.18,5.65))
# Low gable; ridge parallel to the long front facade.
profile=[(-7.,5.20),(-7.,5.25),(-.60,6.40),(5.8,5.25),(5.8,5.20)]
rings_mesh([[(x,y,z) for z,y in profile] for x in [-12.,12.]],'Roof','gable_roof')
# Broad painted roof-edge band survives the near-top-down view.
def front_roof_y(z): return 6.4-(z+.6)*(1.15/6.4)
face([(-12,front_roof_y(5.02)+.007,5.02),(12,front_roof_y(5.02)+.007,5.02),
      (12,5.257,5.8),(-12,5.257,5.8)],'Trim','front_roof_color_band',normal=[0,1,1])
box('front_fascia','Trim',(-12,5.02,5.56),(12,5.25,5.81))

for i,cx in enumerate([-7.,0.,7.],1):
    box(f'bay_{i}_door','BayDoor',(cx-2.5,.17,5.556),(cx+2.5,4.67,5.60))
    # Short dark threshold pads, not a new station marker or giant ground base.
    chamfer_box(f'bay_{i}_threshold','BayDoor',(cx-2.62,.005,5.48),(cx+2.62,.085,7.),.035)
    for edge in [-1,1]:
        a=cx+edge*2.65
        box(f'bay_{i}_jambs','Trim',(a-.14,.17,5.59),(a+.14,4.95,5.83))
    box(f'bay_{i}_lintel','Trim',(cx-2.79,4.67,5.59),(cx+2.79,4.95,5.83))
    # Coarse horizontal segmentation is for close zoom only.
    for y in [1.23,2.33,3.43]:
        face([(cx-2.43,y,5.603),(cx+2.43,y,5.603),(cx+2.43,y+.055,5.603),(cx-2.43,y+.055,5.603)],
             'Wall','door_panel_divisions',normal=[0,0,1])

# One side service door is a large shape, without handles, signage or glazing clutter.
box('side_service_door','BayDoor',(11.701,.18,-4.7),(11.735,2.55,-3.45))

assert len(faces)<=600
def export():
    vertices=[];normals=[];vmap={};nmap={};items=[]
    for f in faces:
        idx=[]
        for p in f['p']:
            t=tuple(round(float(x),6) for x in p)
            if t not in vmap:vmap[t]=len(vertices)+1;vertices.append(t)
            idx.append(vmap[t])
        n=tuple(round(float(x),7) for x in f['n'])
        if n not in nmap:nmap[n]=len(normals)+1;normals.append(n)
        items.append((f,idx,nmap[n]))
    out=['# FireStation ThreeBay | meters | front +Z | up +Y | ground y=0',
         'mtllib FireStation_ThreeBay.mtl','o FireStation_ThreeBay']
    out+=['v '+' '.join(f'{x:.6f}' for x in p) for p in vertices]
    out+=['vn '+' '.join(f'{x:.7f}' for x in n) for n in normals]+['s off']
    for name in NAMES:
        out.append('usemtl '+name);last=None
        for f,idx,n in items:
            if f['mat']!=name:continue
            if f['part']!=last:out.append('# part: '+f['part']);last=f['part']
            out.append('f '+' '.join(f'{i}//{n}' for i in idx))
    (OUT/'FireStation_ThreeBay.obj').write_text('\n'.join(out)+'\n',encoding='ascii')
    out=['# Preview sRGB swatches only; final colors belong to the project palette.']
    for name,c in MATS.items():
        out+=['','newmtl '+name,'Ka 0 0 0','Kd '+' '.join(map(str,c)),'Ks 0 0 0','Ns 1','d 1','illum 1']
    (OUT/'FireStation_ThreeBay.mtl').write_text('\n'.join(out)+'\n',encoding='ascii')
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
            ids=[list(map(int,i.split('//'))) for i in t[1:]]
            fs.append(dict(p=np.array([vs[v-1] for v,n in ids]),n=np.array(ns[ids[0][1]-1]),mat=mat,part=part))
    return fs,np.array(vs)
fs,vs=read_obj(OUT/'FireStation_ThreeBay.obj')
parsed={};name=None
for line in (OUT/'FireStation_ThreeBay.mtl').read_text().splitlines():
    t=line.split()
    if t and t[0]=='newmtl':name=t[1]
    elif t and t[0]=='Kd':parsed[name]=tuple(map(float,t[1:]))
assert parsed==MATS and list(parsed)==NAMES

# All image backgrounds are the actual white station marker swatch, not gray.
# The building casts no shadow, so contrast does not depend on one.
def render(scene,vertices,cam,gray=False,size=None,fit=False,ss=8,colors=None):
    colors=MATS if colors is None else colors
    xy,_=project(vertices,cam);lo=xy.min(0);hi=xy.max(0);center=(lo+hi)/2
    if size is None:size=tuple(np.ceil(hi-lo).astype(int)+4)
    w,h=size;span=np.array(size,dtype=float)
    if fit:span=span/min(w/(hi[0]-lo[0]),h/(hi[1]-lo[1]))/.90
    owner=raster(scene,cam,center-span/2,span,w*ss,h*ss,cull=True)
    sun=np.array([-.40,.86,.31]);sun/=np.linalg.norm(sun)
    table=[]
    for f in scene:
        col=linear(colors[f['mat']])
        if f['mat'] not in ['Marker','Border']:
            col=col*(.34+.66*max(0,float(f['n']@sun)))
        table.append(col)
    table.append(linear(PAD))
    table=np.array(table)
    if gray:table=np.repeat((table@[.2126,.7152,.0722])[:,None],3,axis=1)
    rgb=table[owner].reshape(h,ss,w,ss,3).mean((1,3))
    return Image.fromarray(np.uint8(np.clip(srgb(rgb)*255+.5,0,255)))

cam=camera(48,180,75)
images={}
for zoom,cells in [('normal',48),('max',6)]:
    for gray in [False,True]:
        name=f'{zoom}_75deg'+('_gray' if gray else '')+'.png'
        im=render(fs,vs,camera(cells,180,75),gray=gray,ss=16 if cells==48 else 4)
        im.save(OUT/name);images[name]=im.size
render(fs,vs,camera(6,145,55),size=(1100,760),fit=True,ss=2).save(OUT/'overview_white_marker.png')
render(fs,vs,camera(6,145,75),size=(1000,680),fit=True,ss=2).save(OUT/'oblique_75deg_white_marker.png')
render(fs,vs,camera(48,0,75),ss=16).save(OUT/'normal_rear_75deg.png')

# Context: exact 140x140m marker, navy border swatch, roadway and existing truck.
# These are preview context only and are NOT exported as building geometry.
original=faces.copy();faces.clear()
box('marker_plane','Marker',(-70,-.04,-70),(70,-.025,70))
for lo,hi in [((-70,-.024,-70),(70,-.018,-69)),((-70,-.024,69),(70,-.018,70)),((-70,-.024,-70),(-69,-.018,70)),((69,-.024,-70),(70,-.018,70))]:
    box('marker_border','Border',lo,hi)
context=faces.copy();faces.clear();faces.extend(original)
contextcolors=dict(MATS,Marker=PAD,Border=(.12,.16,.45))
contextvs=np.array([p for f in context for p in f['p']])
# Marker render background stays white; no generic gray floor.
render(context+fs,np.concatenate([contextvs,vs]),cam,size=(220,205),ss=4,colors=contextcolors).save(OUT/'marker_context_normal.png')

truck,truckvs=read_obj(OUT.parent/'FireTruck_B_RedRectangular'/'BrigadeTanker_B.obj')
for f in truck:
    f['p']=f['p']*1.5+[0,0,17];f['mat']='Truck'+f['mat']
truckcolors=dict(contextcolors,TruckBody=(.86,.045,.025),TruckLight=(.88,.90,.92),TruckDark=(.045,.060,.075),TruckBeacon=(.035,.25,.66))
comparevs=np.array([p for f in fs+truck for p in f['p']])
render(fs+truck,comparevs,camera(48,145,75),ss=16,colors=truckcolors).save(OUT/'station_truck_normal.png')
render(fs+truck,comparevs,camera(6,145,75),ss=4,colors=truckcolors).save(OUT/'station_truck_max.png')

assert np.allclose(vs.min(0),[-12,0,-7]) and np.allclose(vs.max(0),[12,6.4,7])
parts={}
for part in sorted(set(f['part'] for f in fs)):
    selected=[f for f in fs if f['part']==part];edges=Counter();volume=0
    for f in selected:
        n=np.cross(f['p'][1]-f['p'][0],f['p'][2]-f['p'][0]);assert np.linalg.norm(n)>1e-8 and n@f['n']>0
        p=[tuple(v) for v in f['p']]
        for a,b in zip(p,p[1:]+p[:1]):edges[tuple(sorted([a,b]))]+=1
        volume+=f['p'][0]@np.cross(f['p'][1],f['p'][2])/6
    panel=part in ['front_roof_color_band','door_panel_divisions']
    if not panel:assert all(c==2 for c in edges.values()) and volume>0,part
    parts[part]={'triangles':len(selected),'slot':selected[0]['mat'],'intentional_surface_panel':panel,'boundary_edges':sum(c==1 for c in edges.values())}
measurements={}
for label,cells,yaw in [('normal_front',48,180),('max_front',6,180),('normal_oblique',48,145),('normal_rear',48,0)]:
    measurements[label]=measure(fs,vs,camera(cells,yaw,75),160)
measurements['normal_front_640']=measure(fs,vs,cam,640)
candidatecolors={
    'A_slate_warm_wall':MATS,
    'B_terracotta_stone':{'Roof':(.46,.19,.14),'Wall':(.67,.64,.58),'BayDoor':(.07,.09,.12),'Trim':(.78,.80,.81)},
    'C_navy_cool_wall':{'Roof':(.14,.20,.34),'Wall':(.57,.60,.60),'BayDoor':(.07,.09,.12),'Trim':(.72,.085,.055)}}
schemes={name:{slot:{'srgb':c,'relative_luminance':float(linear(c)@[.2126,.7152,.0722])} for slot,c in values.items()} for name,values in candidatecolors.items()}
for label,colors in candidatecolors.items():
    render(fs,vs,camera(6,145,75),size=(680,470),fit=True,ss=2,colors=colors).save(OUT/(label+'.png'))
slots={name:{'triangles':sum(f['mat']==name for f in fs),'parts':sorted(set(f['part'] for f in fs if f['mat']==name)),**schemes['A_slate_warm_wall'][name]} for name in NAMES}
report={'triangles':len(fs),'triangle_limit':600,'positions':len(vs),'bounds_min_xyz_m':vs.min(0).tolist(),'bounds_max_xyz_m':vs.max(0).tolist(),
        'front':'+Z (bay doors)','up':'+Y','ground_y':0,'baked_scale':1,'preview_display_scale':1,
        'slots':slots,'parts':parts,'render_predictions':measurements,'image_pixel_dimensions':images,
        'size_candidates_m':{'A_two_bay':[18,12,5.5],'B_selected_three_bay':[24,14,6.4],'C_large_three_bay':[30,16,7]},
        'palette_candidates':schemes,'marker':{'srgb':PAD,'relative_luminance':float(linear(PAD)@[.2126,.7152,.0722]),'size_m':[140,140],'included_in_obj':False},
        'camera':{'tilt_degrees':75,'fov_degrees':45,'screen_height_pixels':1080,'normal_visible_cells':48,'max_visible_cells':6,'cell_meters':20,'primary_view':'front, camera on +Z side'},
        'method':'Independent CPU projection using repository camera-height formula. Nearest-depth owner, 160x160 grid, 640x640 check. No shadow; white marker swatch exact. Not a Unity render.',
        'validation':{'triangles_non_degenerate':True,'winding_matches_normals':True,'closed_solid_parts':True,'exact_bounds':True,'slot_sum_equals_whole_ink':True,'mtl_reparsed':True},
        'sha256':{name:hashlib.sha256((OUT/name).read_bytes()).hexdigest() for name in ['FireStation_ThreeBay.obj','FireStation_ThreeBay.mtl']}}
(OUT/'validation.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
print(json.dumps({'triangles':len(fs),'slots':slots,'predictions':measurements,'schemes':schemes,'image_sizes':images},indent=2))

def font(n):return ImageFont.truetype('C:/Windows/Fonts/malgun.ttf',n)
sheet=Image.new('RGB',(1440,1180),tuple(round(x*255) for x in PAD));d=ImageDraw.Draw(sheet)
d.text((30,18),'THREE-BAY FIRE STATION / WHITE MARKER',font=font(30),fill='#1e2935')
d.text((30,64),'24 × 14 × 6.4 m / display scale 1.0 / +Z bay doors / no text or logo on mesh',font=font(19),fill='#414f5a')
im=Image.open(OUT/'overview_white_marker.png');im.thumbnail((810,540));sheet.paste(im,(10,100))
d.text((835,115),f'{len(fs)} / 600 triangles',font=font(29),fill='#1e2935')
d.text((835,162),'4 semantic slots / 3 bay doors',font=font(21),fill='#1e2935')
for i,n in enumerate(NAMES):
    y=216+i*58;d.rectangle((840,y,875,y+28),fill=tuple(round(x*255) for x in MATS[n]));d.text((893,y),f'{n}: {slots[n]["triangles"]} tris',font=font(21),fill='#1e2935')
d.text((835,473),'Background: (0.95, 0.95, 0.98)',font=font(20),fill='#414f5a')
d.text((835,513),'55° shape view; 75° checks below',font=font(19),fill='#414f5a')
for col,gray in enumerate([False,True]):
    x=30+col*710;y=670;suffix='_gray' if gray else ''
    d.text((x,y),'LUMINANCE ONLY' if gray else 'COLOUR',font=font(24),fill='#1e2935')
    small=Image.open(OUT/f'normal_75deg{suffix}.png');big=Image.open(OUT/f'max_75deg{suffix}.png')
    d.text((x,y+40),f'Normal {small.width}×{small.height} canvas / 8× nearest',font=font(17),fill='#414f5a')
    sheet.paste(small.resize((small.width*8,small.height*8),Image.Resampling.NEAREST),(x,y+72))
    d.text((x+345,y+40),f'Max {big.width}×{big.height} / 1×',font=font(17),fill='#414f5a')
    sheet.paste(big,(x+360,y+72))
d.text((30,1110),'White plate is existing game context, not part of the exported building. No cast shadow used.',font=font(18),fill='#414f5a')
sheet.save(OUT/'preview_sheet.png')

palette_sheet=Image.new('RGB',(1440,545),tuple(round(x*255) for x in PAD));pd=ImageDraw.Draw(palette_sheet)
pd.text((25,12),'PALETTE OPTIONS / ALL ON THE SAME WHITE MARKER',font=font(25),fill='#1e2935')
for i,(label,values) in enumerate(candidatecolors.items()):
    im=Image.open(OUT/(label+'.png'));im=im.resize((460,318),Image.Resampling.LANCZOS)
    x=10+i*480;palette_sheet.paste(im,(x,64))
    pd.text((x+10,393),label,font=font(19),fill='#1e2935')
    for j,(slot,c) in enumerate(values.items()):
        pd.text((x+10,425+j*26),f'{slot}: Y={schemes[label][slot]["relative_luminance"]:.3f}',font=font(17),fill='#414f5a')
palette_sheet.save(OUT/'palette_options.png')
