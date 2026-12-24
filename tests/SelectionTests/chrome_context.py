"""Standalone smoke test for the private desktop. Run after a Release build using py -3.12."""
import os
import subprocess
import time
import uuid
from pathlib import Path
import win32con as con
import win32event
import win32gui as gui
import win32process as proc
import win32service as service
from playwright.sync_api import sync_playwright

here = Path(__file__).resolve().parent
os.environ['DOTNET_ROOT'] = str(here.parents[1] / '.tools/dotnet')
exe = here / 'bin/Release/net10.0-windows/SelectionTests.exe'
chrome = Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe'
name = 'QT_SYNTHETIC_CONTEXT_' + uuid.uuid4().hex
profile = here / 'bin' / name


def spawn(args):
    si = proc.STARTUPINFO()
    si.lpDesktop = name
    process, thread, pid, _ = proc.CreateProcess(str(args[0]), subprocess.list2cmdline(args),
                                                None, None, True, 0, None, str(here), si)
    thread.Close()
    return process, pid


def test(desktop, exercise=None):
    profile.mkdir()
    browser, pid = spawn([str(chrome), '--user-data-dir=' + str(profile), '--remote-debugging-port=0',
                          '--no-first-run', '--no-default-browser-check', '--disable-background-networking',
                          '--disable-sync', '--disable-extensions',
                          '--window-size=1100,650', 'about:blank'])
    def windows():
        return [w for w in desktop.EnumDesktopWindows() if proc.GetWindowThreadProcessId(w)[1] == pid]

    try:
        endpoint = profile / 'DevToolsActivePort'
        for _ in range(100):
            if endpoint.is_file():
                break
            time.sleep(.1)
        port = int(endpoint.read_text().splitlines()[0])
        with sync_playwright() as playwright:
            client = playwright.chromium.connect_over_cdp(f'http://127.0.0.1:{port}', timeout=5000)
            page = client.contexts[0].pages[0]
            assert page.url == 'about:blank'
            if exercise is not None:
                return exercise(page, pid, windows)
            inline = os.environ.get('QT_TEST_INLINE')=='1'
            word = '<span style="font-weight:bold;text-decoration:underline">window</span>' if inline else 'window'
            page.set_content(f'<title>{name}</title><p style="font:20px Arial">Previous sentence. '
                             f'The TCP {word} controls unacknowledged data. Another sentence.</p>')
            assert page.evaluate("""() => {
                const text = document.querySelector('span, p span')?.firstChild || document.querySelector('p').firstChild;
                const start = text.data.indexOf('window');
                const range = new Range();
                range.setStart(text, start); range.setEnd(text, start + 6);
                getSelection().removeAllRanges(); getSelection().addRange(range);
                return getSelection().toString();
            }""") == 'window'
            page.wait_for_timeout(400)
            hwnd = next(w for w in windows() if gui.GetWindowText(w).startswith(name))
            for _ in range(3):
                probe, _ = spawn([str(exe), '--chrome-probe', str(int(hwnd)), str(pid)])
                try:
                    assert win32event.WaitForSingleObject(probe, 12000) == 0
                    status = proc.GetExitCodeProcess(probe)
                finally:
                    probe.Close()
                if status != 14:
                    break
                page.wait_for_timeout(200)
            return status
    finally:
        for hwnd in windows():
            if gui.GetClassName(hwnd) == 'Chrome_WidgetWin_1':
                gui.PostMessage(hwnd, con.WM_CLOSE, 0, 0)
        win32event.WaitForSingleObject(browser, 5000)
        browser.Close()


if __name__ == '__main__':
    private = service.CreateDesktop(name, 0, con.GENERIC_ALL, None)
    try:
        status = test(private)
        print('Chrome Context probe exit:', status)
        raise SystemExit(status)
    finally:
        private.CloseDesktop()
