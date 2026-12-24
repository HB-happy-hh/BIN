"""Build DragTests in Release first, then run py -3.12 tests/DragTests/run.py."""
import os
from pathlib import Path
import subprocess
import uuid

import win32con
import win32event
import win32process
import win32service


def main():
    root = Path(__file__).resolve().parent
    os.environ["DOTNET_ROOT"] = str(root.parents[1] / ".tools/dotnet")
    exe = root / "bin/Release/net10.0-windows/win-x64/QuickTranslate.DragTests.exe"
    if not exe.is_file():
        raise FileNotFoundError(exe)
    name = "QT_DRAGTEST_" + uuid.uuid4().hex
    desktop = win32service.CreateDesktop(name, 0, win32con.GENERIC_ALL, None)
    try:
        start = win32process.STARTUPINFO()
        start.lpDesktop = name
        command = subprocess.list2cmdline([str(exe), name])
        proc, thread, _, _ = win32process.CreateProcess(
            str(exe), command, None, None, True, 0, None, str(root), start)
        thread.Close()
        try:
            if win32event.WaitForSingleObject(proc, 20000) != 0:
                raise TimeoutError("Private drag test timed out")
            return win32process.GetExitCodeProcess(proc)
        finally:
            proc.Close()
    finally:
        desktop.CloseDesktop()


if __name__ == "__main__":
    raise SystemExit(main())
