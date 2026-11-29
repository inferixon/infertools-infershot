"""Test the window-scoped F1 shortcut on an unlocked Windows desktop."""

import argparse
import json
import os
import subprocess
import tempfile
import tkinter as tk
from pathlib import Path

from PIL import Image
from wpf_gallery import PREFIX, find_window
from wpf_parity import U, capture_worker_pid, chord, drag, file_contains, focus_test_window
from wpf_parity import stop_tray, wait_for, worker_exited
from wpf_settings import settings_action


def exercise(executable, work, fixture):
    config = work / "config.json"
    shots = work / "screenshots"
    shots.mkdir()
    shot = shots / "ScreenShot-001.png"
    Image.new("RGB", (80, 60), "#335566").save(shot)
    config.write_text(json.dumps({"save_path": str(shots), "copy_to_clipboard": False}), encoding="utf-8")
    original_shot, original_config = shot.read_bytes(), config.read_bytes()
    trace = work / "help.log"
    env = {**os.environ, "LOCALAPPDATA": str(work / "profile")}
    process = subprocess.Popen([str(executable), "--trace", str(trace), "--config", str(config)], env=env)

    def by_title(text):
        return find_window(process.pid, lambda title: title == text)

    def focus(window):
        focus_test_window(window)
        wait_for(lambda: U.GetForegroundWindow() == window, "window focus")

    def switch_to_help(window):
        focus(window)
        chord(0x70)
        help_window = wait_for(lambda: by_title("InferShot • Help"), "Help after F1")
        wait_for(lambda: not U.IsWindow(window), "previous window closed")
        wait_for(lambda: U.GetForegroundWindow() == help_window, "Help has focus")
        return help_window

    def close_help(window):
        chord(0x1B)
        wait_for(lambda: not U.IsWindow(window), "Help closed")

    def capture():
        chord(0x2C)
        hwnd = wait_for(lambda: find_window(capture_worker_pid(trace, process.pid),
                                          lambda title: title == "InferShot Capture"), "capture worker window")
        focus(hwnd)
        return hwnd, capture_worker_pid(trace, process.pid)

    try:
        wait_for(lambda: file_contains(trace, " ready"), "tray ready")
        external = wait_for(lambda: find_window(os.getpid(), lambda text: text == "External F1 fixture"),
                            "non-InferShot window")
        focus(external)
        entry = tk.Entry(fixture)
        entry.pack(padx=12, pady=20)
        fixture.update()
        drag((entry.winfo_rootx() + 5, entry.winfo_rooty() + 5))
        entry.focus_force()
        fixture.update()
        keys = []
        entry.bind("<F1>", lambda _: keys.append(True))

        def external_received_f1():
            fixture.update()
            return keys

        chord(0x70)
        wait_for(external_received_f1, "F1 reaches a non-InferShot window")
        assert not by_title("InferShot • Help")
        print("PASS F1 stays with other apps", flush=True)

        for action, title in ((None, "InferShot • Settings"), ("OpenStamp", "InferShot • Custom Stamp"),
                              ("OpenFolder", "Choose screenshot folder")):
            settings_action(fixture, process, "Tray")
            settings = wait_for(lambda: by_title("InferShot • Settings"), "Settings")
            if action:
                settings_action(fixture, process, action)
            window = wait_for(lambda: by_title(title), title)
            help_window = switch_to_help(window)
            assert not U.IsWindow(settings), f"{title} left Settings open"
            chord(0x70)
            wait_for(lambda: U.GetForegroundWindow() == help_window, "F1 leaves existing Help in focus")
            close_help(help_window)
            print(f"PASS F1 from {title}", flush=True)

        window, pid = capture()
        x, y = fixture.winfo_rootx(), fixture.winfo_rooty()
        drag((x + 40, y + 50), (x + 230, y + 155))
        help_window = switch_to_help(window)
        assert worker_exited(pid), "F1 left the capture worker running"
        close_help(help_window)
        print("PASS F1 closes an active capture", flush=True)

        window, pid = capture()
        chord(0x10, 0x2C)
        manager = wait_for(lambda: find_window(process.pid, lambda title: title.startswith(PREFIX)), "manager")
        wait_for(lambda: not U.IsWindowVisible(window), "manager suspended capture")
        help_window = switch_to_help(manager)
        assert worker_exited(pid), "F1 left a suspended capture worker running"
        close_help(help_window)
        print("PASS F1 closes the manager and its suspended capture", flush=True)
        assert config.read_bytes() == original_config
        assert list(shots.iterdir()) == [shot] and shot.read_bytes() == original_shot
        print("PASS capture and config fixtures stay unchanged", flush=True)
    finally:
        stop_tray(process)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("work_dir", type=Path)
    args = parser.parse_args()
    fixture = tk.Tk()
    fixture.title("External F1 fixture")
    fixture.geometry("320x220+90+90")
    fixture.update()
    try:
        args.work_dir.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="f1-", dir=args.work_dir) as work:
            exercise(args.exe.resolve(), Path(work).resolve(), fixture)
    finally:
        fixture.destroy()


if __name__ == "__main__":
    main()
