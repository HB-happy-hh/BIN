"""User-session end-to-end tests. Only operate on the synthetic foreground test window."""
import ctypes as c
u=c.windll.user32
u.SetProcessDpiAwarenessContext(-4)
import sys,os,subprocess,json,time
from pathlib import Path
from contextlib import contextmanager
root=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(root/'.tools/qa-python'))
import win32gui as gui,win32api as api,win32con as wc,win32process as proc
from pywinauto import Desktop
from PIL import ImageGrab
from playwright.sync_api import sync_playwright
sys.stdout.reconfigure(encoding='utf-8')
out=root/'artifacts'
out.mkdir(exist_ok=True)
default=root/'src/QuickTranslate/bin/Release/net10.0-windows/win-x64/BIN.exe'
app=Path(os.environ.get('TRANSLATE_EXE',default)).resolve()
baseline=json.loads((root/'tests/Fixtures/baseline.json').read_text(encoding='utf8'))
ui=Desktop(backend='uia')
def windows(pid=None):
    result=[]
    def cb(h,p):
        if gui.IsWindowVisible(h) and (not pid or proc.GetWindowThreadProcessId(h)[1]==pid):result.append(h)
    gui.EnumWindows(cb,None)
    return result
def wait(pred,sec=3):
    start=time.perf_counter()
    while time.perf_counter()-start<sec:
        v=pred()
        if v:return v
        time.sleep(.016)
def snap(h,name):
    assert gui.IsWindowVisible(h)
    ImageGrab.grab(window=h).save(out/name)
def bring(h):
    if gui.GetForegroundWindow()!=h:
        try:gui.SetForegroundWindow(h)
        except:pass
        if gui.GetForegroundWindow()!=h:
            flags=wc.SWP_NOMOVE|wc.SWP_NOSIZE|wc.SWP_NOACTIVATE
            gui.SetWindowPos(h,wc.HWND_TOPMOST,0,0,0,0,flags)
            time.sleep(.22)
            try:
                left,top,right,bottom=gui.GetWindowRect(h)
                click(h,(left+(right-left)//2,top+20))
            finally:
                gui.SetWindowPos(h,wc.HWND_NOTOPMOST,0,0,0,0,flags)
    assert wait(lambda:gui.GetForegroundWindow()==h,2),'test fixture did not reach foreground'
def owner(pt):
    return gui.GetAncestor(gui.WindowFromPoint(pt),2)
last_cursor=None
def verify_mouse():
    if last_cursor and gui.GetCursorPos()!=last_cursor:raise RuntimeError("Pointer moved outside of this test. Stopping.")
def click(h,p,twice=False):
    global last_cursor
    verify_mouse()
    assert owner(p)==h,('not our window',p)
    api.SetCursorPos(p);last_cursor=p;time.sleep(.055)
    for i in range(2 if twice else 1):
        verify_mouse()
        assert owner(p)==h
        api.mouse_event(wc.MOUSEEVENTF_LEFTDOWN,0,0);time.sleep(.045);api.mouse_event(wc.MOUSEEVENTF_LEFTUP,0,0)
        if twice and i==0:time.sleep(.06)
def select(h,pt,end,double=False):
    global last_cursor
    verify_mouse()
    assert gui.GetForegroundWindow()==h and owner(pt)==h,('not our test window at point',pt)
    if double:click(h,pt,True);return
    api.SetCursorPos(pt);last_cursor=pt;time.sleep(.06);verify_mouse()
    assert owner(pt)==h and gui.GetForegroundWindow()==h
    api.mouse_event(wc.MOUSEEVENTF_LEFTDOWN,0,0)
    try:
        time.sleep(.04)
        for n in range(1,13):
            verify_mouse()
            last_cursor=tuple(round(x+(y-x)*n/12) for x,y in zip(pt,end))
            api.SetCursorPos(last_cursor)
            time.sleep(.012)
        time.sleep(.055)
    finally:
        api.mouse_event(wc.MOUSEEVENTF_LEFTUP,0,0)
def escape(h):
    verify_mouse()
    assert gui.GetForegroundWindow()==h
    api.keybd_event(27,0,0,0)
    time.sleep(.09)
    api.keybd_event(27,0,2,0)
    time.sleep(.08)
def launcher(pid):
    return next((h for h in windows(pid) if gui.GetWindowText(h)=='BIN'),None)
def panel(pid):
    return next((h for h in windows(pid) if gui.GetWindowText(h)=='BIN · 划词'),None)
def bounds(h):
    x,y,r,b=gui.GetWindowRect(h)
    return (x,y,r-x,b-y)
def center(h):
    x,y,w,b=bounds(h)
    return (round(x+w/2),round(y+b/2))
@contextmanager
def translation():
    pos=gui.GetCursorPos()
    p=subprocess.Popen([str(app)],cwd=app.parent,stdout=sys.stdout,stderr=sys.stderr)
    try:
        w=wait(lambda:launcher(p.pid),5)
        assert w,('no app window',p.poll())
        time.sleep(.4)
        print('home',p.pid,bounds(w))
        snap(w,'home.png')
        gui.PostMessage(w,wc.WM_CLOSE,0,0)
        time.sleep(.15)
        yield p.pid
    finally:
        if p.poll() is None:
            try:
                subprocess.run([str(app)],timeout=3)
                w=wait(lambda:launcher(p.pid),2)
                if w:ui.window(handle=w).child_window(auto_id='ExitButton',control_type='Button').wrapper_object().invoke()
                p.wait(timeout=4)
            except Exception as exc:
                print('closing own test instance',type(exc).__name__)
                if p.poll() is None:p.terminate()
        if gui.GetCursorPos()==last_cursor:api.SetCursorPos(pos)
        print('exit',p.wait(timeout=4),flush=True)
def test_browser(pid,mode):
    with sync_playwright() as pl:
        browser=pl.chromium.launch(channel='chrome',headless=False,args=['--window-size=1140,930','--window-position=60,24','--no-first-run'])
        page=browser.new_page(no_viewport=True)
        page.goto((root/'tests/Fixtures/selection.html').as_uri())
        page.bring_to_front();time.sleep(.6)
        h=wait(lambda:next((k for k in windows() if gui.GetWindowText(k).startswith('划词测试页') and gui.GetClassName(k)=='Chrome_WidgetWin_1'),0))
        assert h
        bring(h)
        v=page.evaluate('[window.screenX,window.screenY,outerWidth,innerWidth,outerHeight,innerHeight,devicePixelRatio]')
        l,t,r,b=gui.GetWindowRect(h)
        scale=v[6]
        border=(r-l-v[3]*scale)/2
        x0=l+border;y0=b-border-v[5]*scale
        host=[]
        def collect(k,x):
            if gui.GetClassName(k)=='Chrome_RenderWidgetHostHWND':host.append(gui.GetWindowRect(k))
        gui.EnumChildWindows(h,collect,None)
        if host:x0,y0=host[0][:2]
        print('chrome',v,(l,t,r,b),'viewport',x0,y0,host)
        def local(p):return round(x0+p[0]*scale),round(y0+p[1]*scale)
        for k in ['S1','W1','T1','T2','P1','N1','N2','N3']:
            spec=baseline['html']['samples'][k]
            select(h,local(spec.get('double_click') or spec['anchor']),local(spec['end']),'double_click' in spec)
            start=time.perf_counter()
            pop=wait(lambda:panel(pid),1.25 if spec['icon'] else .45)
            elapsed=round((time.perf_counter()-start)*1000)
            print(k,'selected',page.evaluate('getSelection().toString()')[:90] if k!='N3' else 'redacted','chip',bounds(pop) if pop else None,elapsed,'ms',flush=True)
            if pop:
                time.sleep(.25)
                if not panel(pid):print('disappeared');continue
                if k=='S1':
                    print('actual bounds',bounds(pop),'button',[(q.automation_id(),str(q.rectangle())) for q in ui.window(handle=pop).descendants()][:5])
                    x,y,w,bh=bounds(pop)
                    ImageGrab.grab(bbox=(x-16,y-16,x+w+16,y+bh+16),all_screens=True).save(out/'chip.png')
                    click(pop,(x+bh//2,y+bh//2))
                    time.sleep(.4)
                    print('after',panel(pid),gui.GetForegroundWindow()==h)
                    if panel(pid):
                        pane=ui.window(handle=pop)
                        ready=wait(lambda:panel(pid) and pane.child_window(auto_id='CopyButton',control_type='Button').is_enabled(),22)
                        print('complete?',ready,'focused',gui.GetForegroundWindow()==h,'selection',page.evaluate('getSelection().toString()'))
                        if panel(pid):
                            print('controls',[(x.automation_id(),x.window_text()) for x in pane.descendants()][:24])
                            x,y,w,bh=bounds(pop)
                            ImageGrab.grab(bbox=(x,y,x+w,y+bh),all_screens=True).save(out/'result.png')
                escape(h)
        browser.close()
if __name__=='__main__':
    with translation() as pid:test_browser(pid,'smoke')
