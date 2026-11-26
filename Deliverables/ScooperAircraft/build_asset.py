from pathlib import Path
import sys, math, json
from collections import Counter
import numpy as np
from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent
sys.path.insert(0, str(OUT.parent / 'FireTruck_B_RedRectangular'))
from mesh_tools import faces, rings_mesh, box

colors = {'Body': (.86,.045,.025), 'Light': (.88,.90,.92), 'Dark': (.045,.060,.075), 'Beacon': (.035,.25,.66)}
def cylinder_z(part, center, radius, length):
    x,y,z=center
    rings_mesh([[(x+radius*math.cos(i*math.tau/8),y+radius*math.sin(i*math.tau/8),z+t) for i in range(8)] for t in (-length/2,length/2)],'Dark',part)

# Six-sided boat hull, narrower at bow and stern. +Z points to the nose.
def hull_ring(z,w,bottom,top):
    span=top-bottom
    return [(0,bottom,z),(-w*.78,bottom+span*.20,z),(-w,top-span*.25,z),(-w*.76,top,z),
            (w*.76,top,z),(w,top-span*.25,z),(w*.78,bottom+span*.20,z)]
rings_mesh([hull_ring(-10,.10,2.5,3.15),hull_ring(-7,1.05,1.05,4.25),
            hull_ring(-2,1.8,0,5.0),hull_ring(4,1.8,0,5.15),
            hull_ring(8,1.15,.55,4.45),hull_ring(10,.10,2.2,3.15)],'Body','hull')
box('wing_root_mount','Body',(-1.34,4.8,-1.9),(1.34,6.20,3.0))
# Flat, high-mounted tapered wing; each half is a closed volume.
for side in (-1,1):
    def section(x,front,back,base,top):
        return [(x,base,back),(x,base,front),(x,top,front),(x,top,back)]
    rings_mesh([section(side*1.3,3.0,-1.9,5.95,6.45),
                section(side*8,2.25,-1.35,6.05,6.46),
                section(side*14,1.30,-.40,6.15,6.40)],'Body','wing_'+str(side))
    cylinder_z('engine_'+str(side),(side*5.1,6.12,1.1),.72,3.0)
    cylinder_z('propeller_hub_'+str(side),(side*5.1,6.12,2.69),.23,.18)
    box('prop_horizontal_'+str(side),'Dark',(side*5.1-1.28,6.02,2.76),(side*5.1+1.28,6.22,2.86))
    box('prop_vertical_'+str(side),'Dark',(side*5.1-.10,4.84,2.76),(side*5.1+.10,7.40,2.86))
    box('float_strut_'+str(side),'Dark',(side*11.65-.09,4.45,.0),(side*11.65+.09,6.18,.2))
    box('wingtip_float_'+str(side),'Body',(side*11.65-.38,4.03,-1.05),(side*11.65+.38,4.50,1.65))
    box('stripe_'+str(side),'Light',((-1.805 if side<0 else 1.80),2.40,-4.0),((-1.80 if side<0 else 1.805),2.60,5.25))

# High T-tail: fin and tapered horizontal stabilizers.
rings_mesh([[(-.25,3.4,-9.4),(.25,3.4,-9.4),(.25,3.4,-6.4),(-.25,3.4,-6.4)],
            [(-.18,8.65,-9.20),(.18,8.65,-9.20),(.18,8.65,-7.9),(-.18,8.65,-7.9)]], 'Body','vertical_tail')
for side in (-1,1):
    def tailsection(x,front,back):
        return [(x,8.51,back),(x,8.51,front),(x,8.70,front),(x,8.70,back)]
    rings_mesh([tailsection(side*.15,-7.55,-9.25),tailsection(side*4,-8.0,-9.12)],'Body','horizontal_tail_'+str(side))
box('beacon','Beacon',(-.15,8.70,-8.68),(.15,9.0,-8.38))
# Light cabin glazing is deliberately broad and simple, without text or markings.
box('windscreen','Light',(-.94,4.68,5.65),(.94,5.02,7.1))
box('underside_keel','Dark',(-.30,0,-1.9),(.30,.12,3.9))

assert len(faces)<=1200
verts=[]; norms=[]; index={}; norm_index={}; records=[]
for f in faces:
    ids=[]
    for p in f['p']:
        key=tuple(round(float(v),6) for v in p)
        if key not in index: index[key]=len(verts)+1; verts.append(key)
        ids.append(index[key])
    n=tuple(round(float(v),7) for v in f['n'])
    if n not in norm_index: norm_index[n]=len(norms)+1; norms.append(n)
    records.append((f,ids,norm_index[n]))
lines=['# Scooper aircraft | metres | +Z forward | +Y up | bottom y=0 | scale 1','mtllib ScooperAircraft.mtl','o ScooperAircraft']
lines+=['v '+' '.join(f'{v:.6f}' for v in p) for p in verts]
lines+=['vn '+' '.join(f'{v:.7f}' for v in n) for n in norms]+['s off']
for mat in colors:
    lines.append('usemtl '+mat)
    for f,ids,n in records:
        if f['mat']==mat: lines.append('f '+' '.join(f'{i}//{n}' for i in ids))
(OUT/'ScooperAircraft.obj').write_text('\n'.join(lines)+'\n',encoding='ascii')
mtl=['# Preview colors only. Runtime palette owns final colors.']
for mat,c in colors.items():
    mtl += ['', 'newmtl '+mat, 'Ka 0 0 0', 'Kd '+' '.join(map(str,c)), 'Ks 0 0 0', 'Ns 1', 'd 1', 'illum 1']
(OUT/'ScooperAircraft.mtl').write_text('\n'.join(mtl)+'\n',encoding='ascii')

# Validate winding and manifold edges independently for each closed component.
edges=Counter(); directions=Counter(); volumes=Counter(); bad_normals=0; degenerate=0
for f in faces:
    p=f['p']; cross=np.cross(p[1]-p[0],p[2]-p[0]); area=np.linalg.norm(cross)
    volumes[f['part']]+=float(np.dot(p[0],np.cross(p[1],p[2])))/6
    if area<1e-9: degenerate+=1
    elif np.dot(cross,f['n'])<=0: bad_normals+=1
    v=[tuple(round(float(q),6) for q in a) for a in p]
    for a,b in zip(v,v[1:]+v[:1]):
        key=(f['part'],tuple(sorted((a,b)))); edges[key]+=1; directions[key]+=1 if a<b else -1
open_edges=sum(1 for n in edges.values() if n==1)
nonmanifold=sum(1 for n in edges.values() if n>2)
bad_winding=sum(1 for k,n in edges.items() if n==2 and directions[k]!=0)
assert (open_edges,nonmanifold,bad_winding,bad_normals,degenerate)==(0,0,0,0,0), (open_edges,nonmanifold,bad_winding,bad_normals,degenerate)
assert all(volume>0 for volume in volumes.values()), dict(volumes)
v=np.array(verts); assert np.allclose(v.min(axis=0),[-14,0,-10]) and np.allclose(v.max(axis=0),[14,9,10])
counts=Counter(f['mat'] for f in faces)

# Orthographic previews with depth sorting; explanatory previews, not Unity captures.
for name,axes,depth in [('top',(0,2),1),('side',(2,1),0),('front',(0,1),2)]:
    image=Image.new('RGB',(1200,800),(239,240,242)); draw=ImageDraw.Draw(image)
    span=v[:,axes].max(axis=0)-v[:,axes].min(axis=0); scale=min(1050/span[0],650/span[1]); mid=(v[:,axes].max(axis=0)+v[:,axes].min(axis=0))/2
    for f in sorted(faces,key=lambda f:float(np.mean(f['p'][:,depth]))):
        p=f['p']; pts=[(600+(q[axes[0]]-mid[0])*scale,400-(q[axes[1]]-mid[1])*scale) for q in p]
        shade=.60+.40*abs(float(f['n'][depth])); rgb=tuple(int(255*min(1,c*shade)) for c in colors[f['mat']]); draw.polygon(pts,fill=rgb)
    image.save(OUT/('preview_'+name+'.png'))

data={'bounds_min':v.min(axis=0).tolist(),'bounds_max':v.max(axis=0).tolist(),'triangles':len(faces),'triangles_by_slot':dict(counts),'component_count':len(volumes),'components_with_nonpositive_signed_volume':sum(1 for volume in volumes.values() if volume<=0),'open_edges_by_component':open_edges,'nonmanifold_edges_by_component':nonmanifold,'inconsistent_winding_edges':bad_winding,'normals_opposed':bad_normals,'degenerate_triangles':degenerate}
(OUT/'validation.json').write_text(json.dumps(data,indent=2)+'\n',encoding='utf-8')
print(json.dumps(data,indent=2))
