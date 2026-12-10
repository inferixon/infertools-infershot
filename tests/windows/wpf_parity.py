"""Interactive WPF capture and export check. Use an unlocked test desktop."""

import argparse
import ctypes
import json
import os
import re
import subprocess
import time
import tkinter as tk
from ctypes import wintypes
from pathlib import Path

from PIL import Image, ImageChops, ImageGrab

U = ctypes.windll.user32
G = ctypes.windll.gdi32
U.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
U.GetForegroundWindow.restype = wintypes.HWND
U.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
U.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
U.IsWindowVisible.argtypes = [wintypes.HWND]
U.FindWindowW.argtypes = [wintypes.LPCWSTR, wintypes.LPCWSTR]
U.FindWindowW.restype = wintypes.HWND
U.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
U.SetForegroundWindow.argtypes = [wintypes.HWND]
U.GetDC.restype = wintypes.HDC
U.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
G.GetPixel.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int]
U.GetClipboardData.argtypes = [wintypes.UINT]
U.GetClipboardData.restype = wintypes.HANDLE
K = ctypes.windll.kernel32
K.GlobalLock.argtypes = [wintypes.HGLOBAL]
K.GlobalLock.restype = ctypes.c_void_p
K.GlobalUnlock.argtypes = [wintypes.HGLOBAL]
K.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
K.OpenProcess.restype = wintypes.HANDLE
K.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
K.CloseHandle.argtypes = [wintypes.HANDLE]

SHORTCUT = (0x2C,)
BACK = (32, 48, 64)
BLOCK = (43, 113, 159)
ROOT = Path(__file__).resolve().parents[2]

class KeyboardInput(ctypes.Structure):
    _fields_ = [("vk", wintypes.WORD), ("scan", wintypes.WORD), ("flags", wintypes.DWORD),
                ("time", wintypes.DWORD), ("extra", ctypes.c_size_t)]

class InputData(ctypes.Union):
    _fields_ = [("keyboard", KeyboardInput), ("padding", ctypes.c_size_t * 4)]

class Input(ctypes.Structure):
    _fields_ = [("kind", wintypes.DWORD), ("data", InputData)]

class ProcessMemory(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("faults", wintypes.DWORD),
                ("peak", ctypes.c_size_t), ("working_set", ctypes.c_size_t),
                ("other", ctypes.c_size_t * 6)]

def working_set_mib(process):
    memory = ProcessMemory()
    memory.size = ctypes.sizeof(memory)
    if not ctypes.windll.psapi.GetProcessMemoryInfo(
            wintypes.HANDLE(int(process._handle)), ctypes.byref(memory), memory.size):
        raise ctypes.WinError()
    return round(memory.working_set / 1024**2, 1)

def clipboard_text():
    if not U.OpenClipboard(None):
        return None
    try:
        handle = U.GetClipboardData(13)
        if not handle:
            return None
        pointer = K.GlobalLock(handle)
        if not pointer:
            return None
        try:
            return ctypes.wstring_at(pointer)
        finally:
            K.GlobalUnlock(handle)
    finally:
        U.CloseClipboard()

def wait_for(check, description, timeout=8):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        result = check()
        if result:
            return result
        time.sleep(.02)
    raise AssertionError(f"Timed out: {description}")

def chord(*keys):
    for key in keys:
        U.keybd_event(key, 0, 0, 0)
        if len(keys) > 1:
            time.sleep(.025)
    for key in reversed(keys):
        U.keybd_event(key, 0, 2, 0)
        if len(keys) > 1:
            time.sleep(.025)

def unicode_text(text):
    buffer = (Input * (len(text) * 2))()
    for i, letter in enumerate(text):
        for offset, flags in enumerate((4, 6)):
            event = buffer[i * 2 + offset]
            event.kind = 1
            event.data.keyboard = KeyboardInput(0, ord(letter), flags, 0, 0)
    assert U.SendInput(len(buffer), buffer, ctypes.sizeof(Input)) == len(buffer)

def drag(start, end=None):
    assert U.SetCursorPos(*start)
    time.sleep(.05)
    U.mouse_event(2, 0, 0, 0, 0)
    if end is not None:
        for i in range(1, 6):
            assert U.SetCursorPos(*(a + (b - a) * i // 5 for a, b in zip(start, end)))
            time.sleep(.025)
    U.mouse_event(4, 0, 0, 0, 0)
    time.sleep(.15)

def window_state(hwnd):
    owner = wintypes.DWORD()
    rect = wintypes.RECT()
    U.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
    U.GetWindowRect(hwnd, ctypes.byref(rect))
    return owner.value, (rect.left, rect.top, rect.right, rect.bottom)

def foreground_state():
    return window_state(U.GetForegroundWindow())

def stop_tray(process):
    if process.poll() is not None:
        return
    tray = U.FindWindowW(None, "InferShot Tray")
    if tray and window_state(tray)[0] == process.pid:
        U.PostMessageW(tray, 0x0010, 0, 0)
    try:
        process.wait(timeout=8)
    except subprocess.TimeoutExpired:
        process.terminate()
        process.wait(timeout=15)

def foreground(pid, desktop):
    return foreground_state() == (pid, desktop)

def capture_worker_pid(trace, tray_pid):
    workers = re.findall(r" capture worker (\d+)$", trace.read_text(encoding="utf-8"), re.MULTILINE)
    return int(workers[-1]) if workers else tray_pid

def worker_exited(pid):
    handle = K.OpenProcess(0x00100000, False, pid)  # SYNCHRONIZE
    if not handle:
        return True
    try:
        return K.WaitForSingleObject(handle, 0) == 0
    finally:
        K.CloseHandle(handle)

def capture_window(pid, desktop):
    result = None

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def find(hwnd, _):
        nonlocal result
        if U.IsWindowVisible(hwnd) and window_state(hwnd) == (pid, desktop):
            result = hwnd
            return False
        return True

    U.EnumWindows(find, 0)
    return result

def focus_test_window(hwnd):
    if hwnd == U.GetForegroundWindow() or U.SetForegroundWindow(hwnd):
        return
    thread = K.GetCurrentThreadId()
    foreground_thread = U.GetWindowThreadProcessId(U.GetForegroundWindow(), None)
    if foreground_thread and thread != foreground_thread and U.AttachThreadInput(thread, foreground_thread, True):
        try:
            U.SetForegroundWindow(hwnd)
        finally:
            U.AttachThreadInput(thread, foreground_thread, False)

def pixel_at(x, y):
    dc = U.GetDC(None)
    try:
        return G.GetPixel(dc, x, y) & 0xffffff
    finally:
        U.ReleaseDC(None, dc)

def file_contains(path, string):
    return path.exists() and string in path.read_text(encoding="utf-8", errors="replace")

def red_bounds(image):
    rgb = image.convert("RGB")
    r, g, b = rgb.split()
    red = ImageChops.multiply(r.point(lambda value: 255 if value >= 105 else 0),
        ImageChops.multiply(g.point(lambda value: 255 if value < 85 else 0),
                            b.point(lambda value: 255 if value < 92 else 0)))
    return red.getbbox()

def run_case(name, executable, work, fixture, exercise=None):
    folder = work / name
    folder.mkdir()
    config = folder / "config.json"
    config.write_text(json.dumps({
        "save_path": str(folder), "format": "png", "copy_to_clipboard": True,
        "filename_mask": "ScreenShot-{nnn}", "hotkeys": {"rectangle": "PrintScreen"},
        "text": {"font_family": "Palatino Linotype", "font_size": 24},
    }), encoding="utf-8")
    trace = folder / "trace.log"
    command = [str(executable), "--config", str(config), "--trace", str(trace)]
    ready = "ready"
    child = subprocess.Popen(command, cwd=ROOT,
                             env={**os.environ, "LOCALAPPDATA": str(folder / "profile")})
    try:
        wait_for(lambda: file_contains(trace, ready), f"{name} ready")
        time.sleep(.25)
        idle_mib = working_set_mib(child)
        dpi = U.GetDpiForWindow(fixture.winfo_id())
        menu_x, menu_y = fixture.winfo_rootx(), fixture.winfo_rooty()
        desktop = tuple(U.GetSystemMetrics(index) for index in (76, 77, 78, 79))
        desktop = (desktop[0], desktop[1], desktop[0] + desktop[2], desktop[1] + desktop[3])

        def at(x, y):
            return menu_x + x, menu_y + y

        overlay = None
        capture_pid = child.pid

        def capture_closed():
            if capture_pid != child.pid:
                return worker_exited(capture_pid)
            return not foreground(child.pid, desktop)

        def open_capture():
            nonlocal overlay, capture_pid
            if capture_pid != child.pid:
                wait_for(lambda: worker_exited(capture_pid), f"{name} previous capture worker exits")
            overlay = None
            fixture.focus_force()
            fixture.update()
            started = time.perf_counter()
            chord(*SHORTCUT)
            try:
                def visible():
                    nonlocal overlay, capture_pid
                    capture_pid = capture_worker_pid(trace, child.pid)
                    if exercise is not None:
                        overlay = capture_window(capture_pid, desktop)
                        if overlay:
                            focus_test_window(overlay)
                    pixel = pixel_at(*at(12, 12))
                    return foreground(capture_pid, desktop) and 10 <= (pixel & 255) <= 24
                wait_for(visible, f"{name} overlay ({desktop})")
            except AssertionError as error:
                raise AssertionError(f"{error}; expected PID {capture_pid}, foreground {foreground_state()}") from error
            return (time.perf_counter() - started) * 1000

        if exercise is not None:
            def focus_overlay():
                assert overlay and U.IsWindowVisible(overlay), f"{name}: capture window disappeared"
                def active():
                    focus_test_window(overlay)
                    return U.GetForegroundWindow() == overlay
                wait_for(active, f"{name} capture desktop focus")

            exercise(name, at, open_capture, lambda: overlay and U.IsWindowVisible(overlay),
                     focus_overlay, folder, config, pid=child.pid)
            return

        class MonitorInfo(ctypes.Structure):
            _fields_ = [("size", wintypes.DWORD), ("monitor", wintypes.RECT),
                        ("work", wintypes.RECT), ("flags", wintypes.DWORD)]

        U.MonitorFromPoint.argtypes = [wintypes.POINT, wintypes.DWORD]
        U.MonitorFromPoint.restype = wintypes.HANDLE
        U.GetMonitorInfoW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MonitorInfo)]
        point = at(120, 125)
        assert U.SetCursorPos(*point)
        info = MonitorInfo(ctypes.sizeof(MonitorInfo))
        assert U.GetMonitorInfoW(U.MonitorFromPoint(wintypes.POINT(*point), 2), ctypes.byref(info))
        bounds = info.monitor
        chord(0x11, 0x2C)
        monitor_capture = folder / "ScreenShot-001.png"
        wait_for(monitor_capture.exists, f"{name} silent monitor capture")
        with Image.open(monitor_capture) as image:
            assert image.size == (bounds.right - bounds.left, bounds.bottom - bounds.top)
        wait_for(lambda: file_contains(trace, "monitor saved"), f"{name} monitor capture trace")
        assert not file_contains(trace, "capture worker"), "Silent capture opened a selection worker"
        def monitor_on_clipboard():
            try:
                image = ImageGrab.grabclipboard()
                return isinstance(image, Image.Image) and image.size == (bounds.right - bounds.left, bounds.bottom - bounds.top)
            except OSError:
                return False

        wait_for(monitor_on_clipboard, f"{name} monitor clipboard")
        monitor_capture.unlink()
        print(name, "silent current-monitor capture PASS", flush=True)

        overlay_times = []
        for i in range(3):
            overlay_times.append(open_capture())
            chord(0x1B)
            wait_for(capture_closed, f"{name} Esc closes and releases the capture process")

        overlay_times.append(open_capture())
        drag(at(755, 535), at(42, 87))  # Reverse drag.
        drag(at(755, 311), at(805, 311))  # Middle-right handle.
        drag(at(610, 465), at(630, 485))  # Move the whole selection.
        final_box = (*at(62, 107), *at(825, 555))
        note_origin = at(110, 154)
        button = at(62 + 8 * 42 + 17, 107 - 25)
        drag(button)
        drag(note_origin)
        unicode_text("QA 24")
        chord(0x0D)
        unicode_text("Привіт!")
        time.sleep(.22)
        preview = ImageGrab.grab(bbox=final_box, all_screens=True)
        if not red_bounds(preview):
            preview.save(folder / "failed-editor.png")
        assert red_bounds(preview), f"{name}: typing did not paint text"
        chord(0x11, 0x41)
        chord(0x11, 0x43)
        copied_text = wait_for(clipboard_text, "native editor selection")
        assert copied_text.splitlines() == ["QA 24", "Привіт!"], copied_text
        chord(0x27)
        chord(0x11, 0x0D)
        time.sleep(.2)
        committed = ImageGrab.grab(bbox=final_box, all_screens=True)
        assert red_bounds(committed), f"{name}: commit did not paint text"

        drag(at(350, 260), at(485, 370))  # Drag sizes a second annotation.
        unicode_text("BIG")
        chord(0x11, 0x0D)
        time.sleep(.2)
        with_second = ImageGrab.grab(bbox=final_box, all_screens=True)
        chord(0x0D)
        output = folder / "ScreenShot-001.png"
        wait_for(output.exists, f"{name} PNG")
        wait_for(capture_closed, f"{name} closes after save")
        saved = Image.open(output).convert("RGB")
        assert saved.size == (763, 448), (name, saved.size)
        assert saved.getpixel((20, 100)) == BACK, (name, saved.getpixel((20, 100)))
        assert saved.getpixel((600, 100)) == BLOCK, (name, saved.getpixel((600, 100)))
        first = saved.crop((35, 30, 265, 210))
        second = saved.crop((270, 145, 530, 260))
        assert red_bounds(first) and red_bounds(second), f"{name}: both notes not exported"
        assert red_bounds(second)[3] - red_bounds(second)[1] > 40, f"{name}: drag size"
        vb = red_bounds(committed)
        fb = red_bounds(first)
        first_bounds = (fb[0]+35, fb[1]+30, fb[2]+35, fb[3]+30)
        print(name, "DPI", dpi, "idle MiB", idle_mib, "foreground ms", [round(x) for x in overlay_times],
              "editor bounds", red_bounds(preview), "committed bounds", vb,
              "first export", first_bounds, "second export", red_bounds(second), flush=True)
        assert max(abs(a-b) for a,b in zip(vb, first_bounds)) <= 1, (vb, first_bounds)
        # Skip the red textbox border and keep only the live glyph interior.
        live = red_bounds(preview.crop((47, 52, 225, 178)))
        live_bounds = (live[0]+47, live[1]+52, live[2]+47, live[3]+52)
        assert max(abs(a-b) for a,b in zip(live_bounds, first_bounds)) <= 6, (live_bounds, first_bounds)
        # Leave the resize handles out of the screen-vs-export comparison.
        actual = with_second.crop((5, 5, 758, 443)).convert("RGB")
        expected = saved.crop((5, 5, 758, 443))
        difference = ImageChops.difference(actual, expected)
        assert max(channel[1] for channel in difference.getextrema()) <= 3, (
            "WPF screen/export pixels", difference.getbbox(), difference.getextrema())

        def clipboard_image():
            image = ImageGrab.grabclipboard()
            return image.convert("RGB") if isinstance(image, Image.Image) and image.size == saved.size else None

        copied = wait_for(clipboard_image, f"{name} clipboard bitmap")
        assert ImageChops.difference(saved, copied).getbbox() is None, f"{name}: clipboard pixels"

        # Reload capture settings on the next PrintScreen and cancel pending text.
        data = json.loads(config.read_text(encoding="utf-8"))
        data.update(format="jpg", copy_to_clipboard=False)
        data["text"]["font_size"] = 36
        config.write_text(json.dumps(data), encoding="utf-8")
        overlay_times.append(open_capture())
        drag(at(42, 87), at(805, 535))
        drag(at(42 + 8 * 42 + 17, 87 - 25))
        drag(at(110, 154))
        unicode_text("CANCEL")
        time.sleep(.2)
        font_sizes = re.findall(r"editor .*; focused True; ([\d.]+) px", trace.read_text(encoding="utf-8"))
        assert len(font_sizes) == 3 and float(font_sizes[-1]) == 1.5 * float(font_sizes[0]), font_sizes
        chord(0x1B)
        time.sleep(.15)
        chord(0x0D)
        jpg = folder / "ScreenShot-001.jpg"
        wait_for(jpg.exists, f"{name} JPEG")
        wait_for(capture_closed, f"{name} JPEG closes")
        with Image.open(jpg) as image:
            assert image.size == (713, 448) and red_bounds(image) is None, f"{name}: cancel pending text"
        assert ImageChops.difference(saved, wait_for(clipboard_image, "clipboard retained")).getbbox() is None
        print(name, "PNG + clipboard + JPEG + cancel + config reload PASS", flush=True)
    finally:
        stop_tray(child)

def main(exercise=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("work_dir", type=Path)
    parser.add_argument("--fixture-offset", type=int, nargs=2, default=(50, 60),
                        metavar=("X", "Y"), help="Tk window offset from the primary screen origin")
    args = parser.parse_args()
    fixture = tk.Tk()
    x, y = args.fixture_offset
    fixture.geometry(f"1000x665{x:+d}{y:+d}")
    fixture.overrideredirect(True)
    fixture.attributes("-topmost", True)
    canvas = tk.Canvas(fixture, bg="#203040", highlightthickness=0)
    canvas.pack(fill="both", expand=True)
    canvas.create_rectangle(600, 120, 770, 400, fill="#2b719f", width=0)
    fixture.update()
    fixture.focus_force()
    try:
        run_case("wpf", args.exe.resolve(), args.work_dir.resolve(), fixture, exercise)
    finally:
        fixture.destroy()

if __name__ == "__main__":
    main()
