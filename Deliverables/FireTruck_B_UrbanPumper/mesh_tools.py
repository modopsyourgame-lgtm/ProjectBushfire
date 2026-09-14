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


