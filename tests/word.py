from desktop import *
import win32com.client
from win32com.client import VARIANT
import pythoncom
def pt(view,rng):
    left,top,width,height=[VARIANT(pythoncom.VT_BYREF|pythoncom.VT_I4,0) for _ in range(4)]
    result=view.GetPoint(0,0,0,0,rng)
    return tuple(result)
@contextmanager
def sample_word():
    word=win32com.client.DispatchEx('Word.Application')
    assert word.Documents.Count==0
    doc=None
    try:
        doc=word.Documents.Open(str(root/'tests/Fixtures/selection.docx'),ReadOnly=True,AddToRecentFiles=False)
        word.Visible=True
        w=doc.ActiveWindow
        w.View.Zoom.Percentage=100
        word.WindowState=1
        time.sleep(.8)
        h=w.Hwnd
        if gui.GetForegroundWindow()!=h:bring(h)
        assert gui.GetForegroundWindow()==h
        print('Word',word.Version,bounds(h),'DPI',u.GetDpiForWindow(h))
        def points(k):
            s=baseline['docx']['samples'][k]
            source=doc.Content.Text
            first=s['text'].splitlines()[0]
            last=s['text'].splitlines()[-1]
            start=source.index(first)
            end=source.index(last,start)+len(last)
            x,y,dx,dy=pt(w,doc.Range(start,start+1))
            x1,y1,dx1,dy1=pt(w,doc.Range(end-1,end))
            begin=(x+2,y+dy//2)
            finish=(x1+dx1-2,y1+dy1//2)
            if 'double_click' in s:begin=(x+dx*2,y+dy//2)
            if s['anchor'][0]>s['end'][0]:begin,finish=finish,begin
            return begin,finish,'double_click' in s
        yield h,points,lambda:word.Selection.Text
    finally:
        if doc:doc.Close(SaveChanges=0)
        if word.Documents.Count==0:word.Quit(SaveChanges=0)
def smoke():
    with translation() as pid,sample_word() as (h,points,selected):
        for k in ['S1','W1','T1','T2','P1']:
            pts=points(k)
            if gui.GetForegroundWindow()!=h or owner(pts[0])!=h:
                print('Focus lost',gui.GetClassName(gui.GetForegroundWindow()),'hit',gui.GetClassName(owner(pts[0])))
                break
            select(h,*pts)
            t=time.perf_counter()
            pop=wait(lambda:panel(pid),1.1)
            print(k,pts,round(1000*(time.perf_counter()-t)),selected()[:65],'panel',bounds(pop) if pop else '-', 'fg',gui.GetClassName(gui.GetForegroundWindow()),'hit',gui.GetClassName(owner(pts[1])),flush=True)
            print('other controls',[(gui.GetClassName(win),bounds(win)) for win in windows() if gui.GetClassName(win).startswith(('sg_', 'NetUI'))][:6])
            if pop:
                time.sleep(.3)
                if panel(pid) and k=='S1':
                    x,y,_,bh=bounds(pop)
                    print('word popup',bounds(pop),owner((x+bh//2,y+bh//2))==pop,gui.GetClassName(owner((x+bh//2,y+bh//2))))
                    ImageGrab.grab(bbox=(x-220,y-190,x+400,y+165),all_screens=True).save(out/'word.png')
                    if owner((x+bh//2,y+bh//2))!=pop:
                        escape(h)
                        continue
                    click(pop,(x+bh//2,y+bh//2))
                    time.sleep(.3)
                    pane=ui.window(handle=pop)
                    print('clicked',panel(pid),gui.GetForegroundWindow()==h,selected()[:55])
                    if panel(pid):
                        ready=wait(lambda:panel(pid) and pane.child_window(auto_id='CopyButton',control_type='Button').is_enabled(),18)
                        print('complete',ready,gui.GetForegroundWindow()==h,selected()[:55])
                escape(h)
if __name__=='__main__':smoke()
