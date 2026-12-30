"""Drive a separate unmodified release process on its own 1622x1012, 96 dpi Xvfb."""
from PIL import ImageGrab
import ctypes as c, os, time, sys, subprocess
from pathlib import Path
from hashlib import sha256
version=sys.argv[1] if len(sys.argv)>1 else '4.6.9'
exe=Path('run')/('OfficeDiff-'+version+'-Windows-x64.exe')
print('exe',sha256(exe.read_bytes()).hexdigest(), flush=True)
x=c.CDLL('libX11.so.6'); xt=c.CDLL('libXtst.so.6')
x.XOpenDisplay.restype=c.c_void_p
d=c.c_void_p(x.XOpenDisplay(None))
if not d.value: raise RuntimeError('An isolated Xvfb is required')
x.XKeysymToKeycode.restype=c.c_ubyte
def move(a,b):
    xt.XTestFakeMotionEvent(d,0,left+a,top+b,0)
def flush():
    x.XFlush(d)
    time.sleep(.08)
def press(k,on):
    code=x.XKeysymToKeycode(d,x.XStringToKeysym(k.encode()))
    if not code: raise ValueError(k)
    xt.XTestFakeKeyEvent(d,code,on,0)
def key(*ks):
    for k in ks: press(k,1)
    for k in reversed(ks):press(k,0)
    flush()
def click(a,b,button=1,modifier=None):
    move(a,b);flush()
    if modifier:press(modifier,1);flush()
    xt.XTestFakeButtonEvent(d,button,1,0)
    xt.XTestFakeButtonEvent(d,button,0,0)
    flush()
    if modifier:press(modifier,0)
    move(800,800);flush()
def grab(): return ImageGrab.grab(xdisplay=os.environ['DISPLAY'])
def rect(x0,y0,x1,y1):return left+x0,top+y0,left+x1,top+y1
def pixels(im,r):return im.crop(rect(*r)).tobytes()
def color(im,a,b):return im.getpixel((left+a,top+b))
def wait(name,predicate):
    t=time.monotonic()
    while proc.poll() is None:
        time.sleep(.15)
        im=grab()
        if predicate(im):
            print('PASS',name,flush=True)
            return im
        if time.monotonic()-t>55:
            im.save('shots/fail-'+name+'.png')
            raise TimeoutError(name)
    raise RuntimeError('application unexpectedly exited '+str(proc.returncode))
def changed(a,b,region):return pixels(a,region)!=pixels(b,region)
def same(a,b,region):return pixels(a,region)==pixels(b,region)
def ready(im):
    return color(im,98,128)==(39,71,104) and color(im,600,128)==(39,71,104)
def inky(im,region):
    return sum(v<150 for v in pixels(im,region)[::3])>45
def until_change(name,im,region):return wait(name,lambda m:changed(im,m,region) and inky(m,region))
def close_form():
    # Xvfb has no window manager to translate Alt+F4. Request normal close
    # on the one client advertising WM_DELETE_WINDOW with our screen size.
    class Event(c.Structure):
        _fields_=[('type',c.c_int),('serial',c.c_ulong),('sent',c.c_int),
            ('display',c.c_void_p),('window',c.c_ulong),('kind',c.c_ulong),
            ('format',c.c_int),('payload',c.c_long*5),('padding',c.c_long*24)]
    x.XDefaultRootWindow.restype=c.c_ulong
    root=x.XDefaultRootWindow(d)
    parent=c.c_ulong(); ancestor=c.c_ulong(); n=c.c_uint()
    wins=c.POINTER(c.c_ulong)()
    if not x.XQueryTree(d,root,c.byref(ancestor),c.byref(parent),c.byref(wins),c.byref(n)):
        raise RuntimeError('missing root')
    candidates=[]
    for i in range(n.value):
        args=[c.c_int() for j in range(6)]
        if x.XGetGeometry(d,wins[i],c.byref(ancestor),*[c.byref(v) for v in args]):
            if [v.value for v in args][2:4]==[1320,820]:
                candidates.append(wins[i])
    x.XFree(wins)
    if len(candidates)!=1:raise RuntimeError('expected one application window '+str(candidates))
    e=Event(type=33,sent=1,display=d,window=candidates[0],kind=x.XInternAtom(d,b'WM_PROTOCOLS',0),format=32)
    e.payload[0]=x.XInternAtom(d,b'WM_DELETE_WINDOW',0)
    x.XSendEvent(d,e.window,0,0,c.byref(e))
    flush()

def test():
    global left,top
    end=time.monotonic()+30
    while time.monotonic()<end:
        box=grab().getbbox()
        if box and box[2]-box[0]==1320 and box[3]-box[1]==820:break
        time.sleep(.2)
    else:raise Exception('unexpected window size '+str(box))
    left,top=box[:2]
    print('frame',box,flush=True)
    a=wait('open-two-files',lambda m:ready(m) and inky(m,(1060,147,1290,210)) and inky(m,(15,744,119,772)))
    a.save('shots/desktop-start.png')
    print('samples',color(a,98,128),color(a,302,237),color(a,820,237),flush=True)
    tab=(19,746,115,770);view=(50,122,500,405);zoom=(916,14,972,32)
    click(120,330)
    key('Control_L','Next')
    b=wait('next-sheet',lambda m:ready(m) and changed(a,m,tab) and changed(a,m,view) and inky(m,tab))
    key('Control_L','Prior')
    wait('previous-sheet',lambda m:same(m,a,tab) and same(m,a,view))
    click(90,755)
    wait('open-sheet-menu',lambda m:changed(a,m,(18,630,130,715)) and color(m,21,668)==(255,255,255))
    key('Escape')
    wait('dismiss-menu',lambda m:same(m,a,(18,630,130,715)))
    click(280,312,5)
    wait('wheel-scroll',lambda m:changed(a,m,view) and changed(a,m,(566,122,980,400)) and not ready(m))
    key('Control_L','Home')
    wait('return-home',lambda m:same(m,a,view))
    click(280,312,4,'Control_L')
    until_change('wheel-zoom',a,zoom)
    key('Control_L','0')
    wait('reset-zoom',lambda m:same(m,a,zoom) and same(m,a,view))
    key('Control_L','g')
    for k in ('j','2','4','Return'):key(k)
    wait('go-to-j24',lambda m:changed(m,a,view) and changed(m,a,(270,744,333,768)) and not ready(m))
    key('Control_L','Home')
    wait('pan-back-to-a1',lambda m:same(m,a,view))
    click(323,25)
    h=wait('hide-marks',lambda m:color(m,310,238)!=color(a,310,238) and ready(m))
    click(323,25)
    wait('restore-marks',lambda m:same(m,a,view))
    click(1296,69)
    wait('hide-list',lambda m:color(m,1100,120)==(39,71,104) and color(m,675,120)!=(39,71,104))
    key('Control_L','f')
    wait('open-list-search',lambda m:ready(m) and color(m,1100,120)!=(39,71,104))
    for k in ('c','5','Return'):key(k)
    wait('select-first-match',lambda m:color(m,1210,184)==(238,238,255) and changed(m,a,(238,219,337,251)))
    key('Escape')
    key('F3')
    wait('next-difference',lambda m:color(m,1210,260)==(238,238,255) and color(m,1210,184)!=(238,238,255))
    key('Shift_L','F3')
    wait('previous-difference',lambda m:color(m,1210,184)==(238,238,255) and color(m,1210,260)!=(238,238,255))
    key('Control_L','Home')
    wait('clear-pan',lambda m:same(m,a,(80,120,195,405)))
    click(520,69)
    wait('swap',lambda m:ready(m) and changed(m,a,(100,54,293,81)) and changed(m,a,(245,224,283,245)))
    click(520,69)
    wait('swap-back',lambda m:same(m,a,view) and same(m,a,(100,54,293,81)))
    click(24,24)
    home=wait('back-to-picker',lambda m:not ready(m) and inky(m,(390,461,538,497)))
    click(1292,24)
    wait('dark-theme',lambda m:color(m,550,16)==(26,32,48))
    click(1292,24)
    wait('light-theme',lambda m:color(m,550,16)==(255,255,255))
    home=wait('picker-ready',lambda m:inky(m,(390,461,538,497)) and inky(m,(888,461,1056,497)) and
        color(m,660,412)==(245,247,252) and pixels(m,(594,570,725,600)).count(bytes((86,82,223)))>1500)
    wait('no-whitespace-toggle-on-picker',lambda m:not inky(m,(260,559,389,602)))
    click(1222,24)
    settings=wait('settings-command',lambda m:inky(m,(384,392,911,438)) and
        pixels(m,(670,460,1030,550)).count(bytes((86,82,223)))>1600 and inky(m,(389,284,700,316)))
    settings.save('shots/settings.png')
    key('Escape')
    wait('close-settings',lambda m:same(m,home,(625,365,722,499)) and
        same(m,home,(740,475,950,540)) and changed(m,settings,(740,475,950,540)))
    click(85,24)
    wait('open-sample',lambda m:changed(m,home,(100,54,345,82)) and inky(m,(1060,147,1290,210)))
    time.sleep(.6)
    close_form()
    if proc.wait(timeout=35)!=0:raise RuntimeError('abnormal exit')
    print('PASS normal-exit',flush=True)
proc=subprocess.Popen(['mono-sgen',str(exe),'demo/在庫管理表_更新前.xlsx','demo/在庫管理表_更新後.xlsx'])
try:test()
finally:
    if proc.poll() is None:proc.terminate();proc.wait()
    x.XCloseDisplay(d)
