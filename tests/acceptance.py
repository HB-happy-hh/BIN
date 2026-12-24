"""Controlled foreground test for this project's own HTML and DOCX fixtures.
Run from the project root. Do not interact with the desktop during this test.
No clipboard reads or writes. All text inputs are from tests/Fixtures.
"""
from desktop import *
from word import sample_word
import re
@contextmanager
def sample_browser():
    with sync_playwright() as pl:
        browser=pl.chromium.launch(channel='chrome',headless=False,args=['--window-size=1140,930','--window-position=60,24','--no-first-run'])
        page=browser.new_page(no_viewport=True)
        page.goto((root/'tests/Fixtures/selection.html').as_uri())
        page.bring_to_front();time.sleep(.65)
        browser_pid=next(p['id'] for p in browser.new_browser_cdp_session().send('SystemInfo.getProcessInfo')['processInfo'] if p['type']=='browser')
        h=wait(lambda:next((w for w in windows(browser_pid) if gui.GetClassName(w)=='Chrome_WidgetWin_1'),None))
        assert h
        bring(h)
        host=[]
        def collect(k,x):
            if gui.GetClassName(k)=='Chrome_RenderWidgetHostHWND':host.append(gui.GetWindowRect(k))
        gui.EnumChildWindows(h,collect,None)
        x0,y0=host[0][:2]
        scale=page.evaluate('devicePixelRatio')
        print('Chrome',browser.version,'DPI factor',scale)
        def local(p):return round(x0+p[0]*scale),round(y0+p[1]*scale)
        def points(k):
            s=baseline['html']['samples'][k]
            return local(s.get('double_click') or s['anchor']),local(s['end']),'double_click' in s
        yield h,points,lambda:page.evaluate('getSelection().toString()')
        browser.close()
def norm(s):return re.sub(r'\s+',' ',s).strip()
def test_one(pid,h,points,selected,spec,k):
    report={'case':k}
    seq=u.GetClipboardSequenceNumber()
    select(h,*points(k))
    start=time.perf_counter()
    pop=wait(lambda:panel(pid),.95 if spec['icon'] else .44)
    report['popup']=bool(pop)
    if not pop:return report
    report['appeared_ms']=round(1000*(time.perf_counter()-start))
    time.sleep(.13)
    if not spec['icon'] or not panel(pid):
        return report
    report['source_matches']=norm(selected())==norm(spec['text'])
    x,y,width,height=bounds(pop)
    where=x+height//2,y+height//2
    if owner(where)!=pop:
        report['obscured']=True
        return report
    click(pop,where)
    start=time.perf_counter()
    changed=wait(lambda:panel(pid) and bounds(pop)[2]>320,.7)
    if not changed:return report
    report['card_ms']=round(1000*(time.perf_counter()-start))
    pane=ui.window(handle=pop)
    controls={el.automation_id():el for el in pane.descendants() if el.automation_id()}
    if 'CopyButton' not in controls: return report
    def first_han():
        if not panel(pid):return True
        return re.search('[一-鿿]',controls['Output'].window_text())
    if 'Output' in controls and wait(first_han,15) and panel(pid):
        report['first_seen_ms']=round(1000*(time.perf_counter()-start))
    done=wait(lambda:not panel(pid) or controls['CopyButton'].is_enabled(),9)
    report['done']=bool(done and panel(pid))
    if not report['done']:return report
    report['complete_ms']=round(1000*(time.perf_counter()-start))
    report['focus']=gui.GetForegroundWindow()==h and norm(selected())==norm(spec['text'])
    report['unchanged_clipboard']=seq==u.GetClipboardSequenceNumber()
    controls['OriginalButton'].invoke()
    time.sleep(.1)
    original=next((q.window_text() for q in pane.descendants() if q.automation_id()=='Original'),None)
    report['original_matches']=bool(original and norm(original)==norm(spec['text']))
    return report

def run(target,count):
    records=[]
    capture=out/(target+'-'+time.strftime('%Y%m%d-%H%M%S')+'.json')
    conf=baseline[target]['samples']
    with translation() as pid, (sample_browser() if target=='html' else sample_word()) as (h,points,selected):
        for k in ['S1','W1','T1','P1']*count+(['T2','N1','N2','N3','N4','N5','N6','N7'] if target=='html' else ['T2']):
            if gui.GetForegroundWindow()!=h:break
            if owner(points(k)[0])!=h:
                print('point obscured, recheck fixture',k)
                if target=='docx':
                    time.sleep(.6)
                    if owner(points(k)[0])!=h:break
                else:break
            try:
                item=test_one(pid,h,points,selected,conf[k],k)
                records.append(item)
                print(item,flush=True)
                capture.write_text(json.dumps({'target':target,'application':app.name,'planned_sets':count,
                                                'records':records},indent=2),encoding='utf-8')
            finally:
                if panel(pid) and gui.GetForegroundWindow()==h and owner(gui.GetCursorPos()) in (h,panel(pid)):escape(h)
    print('total',len(records),flush=True)
if __name__=='__main__':run(sys.argv[1],int(sys.argv[2]))
