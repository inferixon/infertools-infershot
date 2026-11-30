"""Check region borders across two Windows monitors on an unlocked test desktop."""

import argparse
import ctypes
import json
import re
import subprocess
from ctypes import wintypes
from pathlib import Path

from wpf_parity import U, capture_window, drag, focus_test_window, wait_for


def monitor_pair():
    monitors = []
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HMONITOR, wintypes.HDC,
                                  ctypes.POINTER(wintypes.RECT), wintypes.LPARAM)

    @callback
    def collect(_, __, bounds, ___):
        rect = bounds.contents
        monitors.append((rect.left, rect.top, rect.right, rect.bottom))
        return True

    assert U.EnumDisplayMonitors(None, None, collect, 0)
    for a in monitors:
        for b in monitors:
            for axis in (0, 1):
                cross = 1 - axis
                shared_start = max(a[cross], b[cross])
                shared_end = min(a[cross + 2], b[cross + 2])
                if a[axis + 2] <= b[axis] and shared_end - shared_start >= 450:
                    return axis, a, b, shared_start + 120
    return None


def exercise(exe, work, layout):
    axis, a, b, cross_start = layout
    trace = work / "monitor-gestures.log"
    config = work / "config.json"
    config.write_text(json.dumps({"save_path": str(work), "copy_to_clipboard": False}), encoding="utf-8")
    x, y, width, height = (U.GetSystemMetrics(metric) for metric in (76, 77, 78, 79))
    desktop = x, y, x + width, y + height
    desktop_start = desktop[axis], desktop[1 - axis]
    a_edge, b_edge = a[axis + 2], b[axis]
    before = wintypes.POINT()
    assert U.GetCursorPos(ctypes.byref(before))

    def xy(along, across):
        return (along, across) if axis == 0 else (across, along)

    with subprocess.Popen([str(exe), "--capture-worker", "0", "--config", str(config), "--trace", str(trace)],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          creationflags=subprocess.CREATE_NO_WINDOW) as worker:
        try:
            def overlay_window():
                if not trace.exists():
                    return None
                matches = re.findall(r"capture worker (\d+)", trace.read_text(encoding="utf-8"))
                return capture_window(int(matches[-1]), desktop) if matches else None

            hwnd = wait_for(overlay_window, "capture worker visible", timeout=20)
            focus_test_window(hwnd)
            wait_for(lambda: U.GetForegroundWindow() == hwnd, "capture worker focused")

            def verify(start, finish, expected_along, expected_across, description):
                def gestures():
                    return re.findall(r"gesture .*?; selection (.*)", trace.read_text(encoding="utf-8"))

                count = len(gestures())
                drag(start, finish)
                def newest():
                    values = gestures()
                    return values[-1] if len(values) > count else None

                current = wait_for(newest, description)
                assert current != "Empty", description
                left, top, w, h = map(int, re.split(r"[,;]", current))
                pos = (left, top)[axis] + desktop_start[0], (left, top)[1 - axis] + desktop_start[1]
                extent = w, h
                observed = ((pos[0], pos[0] + extent[axis]), (pos[1], pos[1] + extent[1 - axis]))
                assert observed == (expected_along, expected_across), (description, observed)

            c = cross_start
            verify(xy(a_edge - 300, c), xy(b_edge + 140, c + 160),
                   (a_edge - 300, a_edge), (c, c + 160), "new drag stops at first monitor")
            verify(xy(a_edge - 360, c + 30), xy(a_edge - 180, c + 200),
                   (a_edge - 360, a_edge - 180), (c + 30, c + 200), "new frame starts inside first monitor")
            verify(xy(a_edge - 260, c + 115), xy(b_edge + 150, c + 115),
                   (a_edge - 180, a_edge), (c + 30, c + 200), "move preserves size at monitor edge")
            verify(xy(a_edge - 430, c + 60), xy(a_edge - 250, c + 240),
                   (a_edge - 430, a_edge - 250), (c + 60, c + 240), "new frame before resize")
            verify(xy(a_edge - 250, c + 150), xy(b_edge + 150, c + 150),
                   (a_edge - 430, a_edge), (c + 60, c + 240), "resize stops at monitor edge")
            verify(xy(b_edge + 250, c), xy(a_edge - 100, c + 150),
                   (b_edge, b_edge + 250), (c, c + 150), "a new drag uses the other monitor")
            verify((a[0], a[1]), (a[2] - 1, a[3] - 1),
                   (a[axis], a[axis + 2]), (a[1 - axis], a[3 - axis]), "last pixels are included")
            print(f"PASS capture gestures {a} and {b}", flush=True)
        finally:
            U.SetCursorPos(before.x, before.y)
            if worker.poll() is None:
                try:
                    worker.stdin.write(b"close\n")
                    worker.stdin.flush()
                    worker.wait(timeout=5)
                except (BrokenPipeError, subprocess.TimeoutExpired):
                    worker.terminate()
                    worker.wait(timeout=5)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("work_dir", type=Path)
    args = parser.parse_args()
    monitors = monitor_pair()
    if monitors is None:
        print("SKIP requires two monitors with at least 450 pixels of overlap along one axis", flush=True)
    else:
        args.work_dir.mkdir(parents=True, exist_ok=True)
        exercise(args.exe.resolve(), args.work_dir.resolve(), monitors)
