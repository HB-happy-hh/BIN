"""Exercise Chrome's document provider on a new desktop. Uses browser-local CDP input only."""
import ctypes
import hashlib
import sys
import time
import win32file
import win32pipe
import win32process
import win32event
import win32con
import win32gui as gui
import win32service
import pywintypes

if not ctypes.windll.user32.SetThreadDpiAwarenessContext(ctypes.c_void_p(-4)):
    raise RuntimeError("Unable to use physical screen coordinates")
import chrome_context as fixture


def exercise(page, pid, windows):
    fixture_html = f"""<!doctype html><title>{fixture.name}</title>
    <style>body{{font:18px/1.5 Arial;margin:36px}}p{{margin:15px 0;width:720px}}
    #multi{{width:450px}}#field{{position:fixed;top:4px;right:10px}}
    #article{{font:16px/30px Arial;width:692.67px}}</style>
    <p id="sentence">The compiler stores the current value in a register.</p>
    <p id="multi">The selection may begin on the first line and continue onto another line.
    An accurate translation should retain all of the English words in their original order.</p>
    <p id="tags">When a <b>Java thread</b> calls <code>wait()</code>, it releases the monitor.</p>
    <p id="end">Short final sentence.</p>
    <p id="article">The monitoring service reports the time between a request and the first response from the server. A longer delay may indicate that the server has to wait for additional data before processing the request.</p>
    <div id="field"></div>"""
    # Respond inside Playwright. The test URL never makes a network request.
    page.route("https://selection.invalid/**", lambda route: route.fulfill(
        status=200, content_type="text/html; charset=utf-8", body=fixture_html))
    page.goto("https://selection.invalid/article")
    for _ in range(50):
        hwnd = next((w for w in windows() if gui.GetWindowText(w).startswith(fixture.name)), None)
        if hwnd is not None:
            break
        page.wait_for_timeout(60)
    if hwnd is None:
        raise RuntimeError("Unable to identify the newly created private Chrome window")
    hosts = []
    def child(h, _):
        if gui.IsWindowVisible(h) and gui.GetClassName(h) == 'Chrome_RenderWidgetHostHWND':
            hosts.append(h)
    gui.EnumChildWindows(hwnd, child, None)
    if len(hosts) != 1:
        raise RuntimeError(f"Unexpected renderer count: {len(hosts)}")
    dpr = page.evaluate("devicePixelRatio")
    print("Chrome", page.context.browser.version, "device scale", dpr, flush=True)
    print("Renderer bounds", gui.GetWindowRect(hosts[0]), "viewport",
          page.evaluate("[screenX,screenY,outerWidth,outerHeight,innerWidth,innerHeight]"), flush=True)
    assert abs(gui.GetClientRect(hosts[0])[2] - page.evaluate("innerWidth") * dpr) <= 2
    article = page.locator("#article").evaluate("""el => {
        const range = new Range(); range.selectNodeContents(el);
        const rects = [...range.getClientRects()];
        return [el.getBoundingClientRect().width, rects.length, rects.at(-1).width];
    }""")
    print("Article width / lines / last width", article, flush=True)
    assert article[1] == 3 and article[2] < article[0] - 350
    process, _ = fixture.spawn([str(fixture.exe), '--chrome-drag', str(int(hwnd)), str(pid), fixture.name])
    pipe_name = r'\\.\pipe' + '\\' + fixture.name
    connection = None
    try:
        for _ in range(100):
            try:
                win32pipe.WaitNamedPipe(pipe_name, 1000)
                connection = win32file.CreateFile(pipe_name, win32con.GENERIC_READ | win32con.GENERIC_WRITE,
                                                  0, None, win32con.OPEN_EXISTING, 0, None)
                break
            except pywintypes.error:
                time.sleep(.03)
        if connection is None:
            raise RuntimeError(f"Test helper unavailable ({win32process.GetExitCodeProcess(process)})")
        outcomes = []

        def drag(label, element, extra=0, reverse=False):
            positions = page.locator('#' + element).evaluate("""el => {
                const range = new Range();
                range.selectNodeContents(el);
                const rects = [...range.getClientRects()].filter(r => r.width > 0 && r.height > 0);
                const a = rects[0], b = rects[rects.length - 1];
                return [[a.x + 1, a.y + a.height/2], [b.right - 1, b.y + b.height/2]];
            }""")
            start, end = positions if not reverse else positions[::-1]
            end[0] += extra
            page.evaluate("getSelection().removeAllRanges()")
            page.mouse.move(*start)
            page.mouse.down()
            page.mouse.move(*end, steps=8)
            page.mouse.up()
            page.wait_for_timeout(45)
            selected = page.evaluate("getSelection().toString()")
            if not selected.strip():
                print(label, "DOM=empty", flush=True)
                outcomes.append((label, False))
                return
            digest = hashlib.sha256(" ".join(selected.split()).encode()).hexdigest().upper()
            base_x, base_y = gui.ClientToScreen(hosts[0], (0, 0))
            def physical(pos):
                return round(base_x + pos[0] * dpr), round(base_y + pos[1] * dpr)
            x, y = physical(end)
            sx, sy = physical(start)
            for delay in ([0, 120, 450] if label == "cold" else [0]):
                if delay:
                    page.wait_for_timeout(delay)
                win32file.WriteFile(connection, f"{x} {y} {digest} {sx} {sy}\n".encode())
                response = win32file.ReadFile(connection, 4096)[1].decode().strip()
                print(label + (f"/recheck+{delay}ms" if delay else ""), f"DOM={len(selected)}", response, flush=True)
                row = dict(field.split("=", 1) for field in response.split() if "=" in field)
                valid = row.get('resolved') == 'ok' and row.get('uiaMatch') == 'True'
                if element == 'article':
                    valid &= row.get('anchor') == ('0' if reverse else '2')
                if element == 'end' and extra > 32:
                    valid &= row.get('wrongStart') == '-1'
                if extra > 32:
                    valid &= row.get('wrongStart') == row.get('noStart')
                outcomes.append((label, valid))

        drag("cold", "article")
        page.wait_for_timeout(250)
        for i in range(2):
            for extra in (0, 50, 220, 350):
                drag(f"article{i}+{extra}", "article", extra)
            drag(f"article{i}reverse", "article", reverse=True)
            drag(f"sentence{i}", "sentence")
            drag(f"multiline{i}", "multi")
            drag(f"inline{i}", "tags")
            drag(f"reverse{i}", "multi", reverse=True)
            for extra in (0, 20, 40, 110):
                drag(f"end{i}+{extra}", "end", extra)
            page.evaluate("""() => {document.querySelector('#field').innerHTML =
                '<input type="text" placeholder="Synthetic search"><input type="password">';
                document.querySelector('input').focus({preventScroll:true});}""")
            drag(f"input{i}", "sentence")
        if len(sys.argv) > 1:
            seconds = int(sys.argv[1])
            print(f"Idle for {seconds}s", flush=True)
            page.wait_for_timeout(1000 * seconds)
            drag("after-idle", "multi")
            drag("after-idle-inline", "tags")
            drag("after-idle-end", "end", 110)
            drag("after-idle-article", "article", 350)
        failures = [label for label, passed in outcomes if not passed]
        print(f"Passed {len(outcomes)-len(failures)}/{len(outcomes)} probes. Failures: {failures}", flush=True)
        return int(bool(failures))
    finally:
        if connection is not None:
            try:
                win32file.WriteFile(connection, b"quit\n")
            finally:
                connection.Close()
        win32event.WaitForSingleObject(process, 2000)
        process.Close()


if __name__ == '__main__':
    private = win32service.CreateDesktop(fixture.name, 0, win32con.GENERIC_ALL, None)
    try:
        raise SystemExit(fixture.test(private, exercise))
    finally:
        private.CloseDesktop()
