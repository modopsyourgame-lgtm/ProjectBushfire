from pathlib import Path
import math
from collections import Counter
import numpy as np
from PIL import Image
NAMES=['Roof','Wall','BayDoor','Trim']
MATS={'Roof':(.19,.23,.28),'Wall':(.60,.57,.52),'BayDoor':(.07,.09,.12),'Trim':(.72,.085,.055)}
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
    eye,right,up,out=cam;rel=p-eye;depth=-rel@out
    focal=540/math.tan(math.radians(45/2))
    return np.stack([rel@right,-rel@up],axis=-1)/depth[:,None]*focal,depth

def raster(fs,cam,lo,span,width,height,cull=False):
    depthbuf=np.full((height,width),np.inf);owner=np.full((height,width),-1,dtype=np.int32)
    for idx,f in enumerate(fs):
        if cull and np.dot(f['n'],cam[0]-f['p'].mean(0))<=0:continue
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


