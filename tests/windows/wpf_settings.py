"""Interactive WPF tray/Settings integration test. Use an unlocked Windows desktop."""

import argparse
import base64
import ctypes
import hashlib
import json
import os
import subprocess
import time
import tkinter as tk
from contextlib import contextmanager
from io import BytesIO
from pathlib import Path

from PIL import Image
from wpf_gallery import PREFIX, find_window, title
from wpf_parity import U, chord, drag, file_contains, focus_test_window, pixel_at, unicode_text, wait_for, window_state
from wpf_parity import capture_worker_pid, stop_tray

SETUP_ACTIONS = Path(__file__).with_name("settings_actions.ps1")


def settings_action(fixture, process, action, folder=None, stamp=None, capture_shortcut=None):
    command = [
        "powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
        "-File", str(SETUP_ACTIONS), "-AppId", str(process.pid), "-Action", action,
    ]
    if folder is not None:
        command += ["-Folder", str(folder)]
    if stamp is not None:
        command += ["-StampPath", str(stamp)]
    if capture_shortcut is not None:
        command += ["-CaptureShortcut", capture_shortcut]
    with subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                          creationflags=subprocess.CREATE_NO_WINDOW) as helper:
        try:
            def finished():
                fixture.update()
                return helper.poll() is not None
            wait_for(finished, f"Settings UI {action}", timeout=25)
            output, error = helper.communicate()
            if helper.returncode:
                raise AssertionError(f"Settings UI {action}: {(output + error).decode(errors='replace')}")
        finally:
            if helper.poll() is None:
                helper.kill()


@contextmanager
def running(executable, profile, trace, setup=False):
    command = [str(executable), "--trace", str(trace)]
    if setup:
        command.append("--settings")
    process = subprocess.Popen(command, env={**os.environ, "LOCALAPPDATA": str(profile)})
    try:
        wait_for(lambda: file_contains(trace, "ready"), "process started")
        yield process
    finally:
        stop_tray(process)


def note_bitmap(image):
    return image.convert("RGB").crop((40, 40, min(300, image.width), min(185, image.height)))


def exercise(executable, work, fixture):
    first = work / "profile A"
    second = work / "profile B"
    config_a = first / "Infershot" / "config.json"
    config_b = second / "Infershot" / "config.json"
    config_a.parent.mkdir(parents=True)
    dest = first / "New captures"
    other_dest = second / "Other captures"
    old = first / "Old captures"
    base = {
        "save_path": str(old), "format": "png", "copy_to_clipboard": True,
        "preserve": ["kept"], "colors": ["#ee5588", "#24e088", "#123456"], "gallery": {"show_sheets": False, "limit": 9},
        "text": {"font_family": "Palatino Linotype", "unrelated": 7},
        "hotkeys": {"fullscreen": "Ctrl+PrintScreen", "redo_alternative": "Ctrl+Y"},
        "toolbar": {"tools": ["freehand", "line", "arrow", "double_arrow", "rectangle",
            "cross", "question", "repair", "text", "future_tool"]},
    }
    config_a.write_text(json.dumps(base), encoding="utf-8")
    stamp = work / "fixture badge.png"
    image_stamp = Image.new("RGBA", (64, 32))
    image_stamp.paste((255, 180, 25, 255), (16, 7, 48, 25))
    image_stamp.save(stamp)
    trace = work / "live.log"
    x, y = fixture.winfo_rootx(), fixture.winfo_rooty()

    def settings(process, action, folder=None):
        settings_action(fixture, process, action, folder, stamp if action == "Edit" else None)

    def at(dx, dy):
        return x + dx, y + dy

    def capture(process, number, *, with_text=False, active_trace=trace):
        fixture.focus_force()
        fixture.update()
        chord(0x11, 0x12, 0x2C)
        window = wait_for(lambda: find_window(capture_worker_pid(active_trace, process.pid),
                                              lambda t: t == "InferShot Capture"), "new capture shortcut")
        focus_test_window(window)
        wait_for(lambda: U.GetForegroundWindow() == window and
                 12 <= (pixel_at(*at(10, 10)) & 255) <= 23, "capture visible")
        time.sleep(.15)
        drag(at(50, 90), at(900, 335))
        wait_for(lambda: pixel_at(*at(50, 90)) == 0xffd400, "capture frame")
        if with_text:
            # Eight shape/tool buttons remain after freehand is hidden.
            drag(at(50 + 7 * 42 + 17, 90 - 25))
            drag(at(125, 164))
            unicode_text("QA")
            chord(0x11, 0x0D)
            wait_for(lambda: file_contains(active_trace, "px, Arial"), "configured text renderer")
            drag(at(50 + 8 * 42 + 17, 90 - 25))
            wait_for(lambda: file_contains(trace, "toolbar tool=CustomStamp"), "custom stamp tool")
            drag(at(260, 210))
            drag(at(370, 210), at(415, 255))
            drag(at(50 + 9 * 42 + 17, 90 - 25))
            drag(at(300, 135))
        chord(0x77)  # F8, changed in Settings.
        output = dest / f"ScreenShot-{number:03}.jpg"
        wait_for(output.exists, "capture saved with configured shortcut and format")
        wait_for(lambda: not U.IsWindowVisible(window), "capture window closed")
        with Image.open(output) as image:
            assert image.format == "JPEG" and image.size == (850, 245)
            if with_text:
                note = note_bitmap(image)
                pixels = note.get_flattened_data() if hasattr(note, "get_flattened_data") else note.getdata()
                assert any(g > 120 and g > 1.4 * r and g > 1.25 * b for r, g, b in pixels)
                def stamp_height(left, right):
                    area = image.convert("RGB").crop((left, 60, right, 180))
                    rows = [y for y in range(area.height) if any(
                        g > 135 and g > 1.55 * r and g > 1.25 * b
                        for r, g, b in (area.getpixel((x, y)) for x in range(area.width)))]
                    return max(rows) - min(rows) + 1
                assert stamp_height(265, 370) > stamp_height(155, 260), "dragged stamp must be larger"
                rgb = image.convert("RGB")
                r, g, b = rgb.getpixel((250, 45))
                assert r > 160 and g > 120 and b < 100, "PNG stamp did not export"
                assert max(rgb.getpixel((230, 45))) < 110, "PNG alpha did not stay transparent"
            return sum(image.quantization[0])

    with running(executable, first, trace) as process:
        settings(process, "Tray")
        settings(process, "SymbolLimit")
        settings(process, "Edit", dest)
        data = json.loads(config_a.read_text(encoding="utf-8"))
        assert data["preserve"] == ["kept"] and data["gallery"] == base["gallery"]
        assert data["text"]["unrelated"] == 7 and data["hotkeys"]["fullscreen"] == "Ctrl+PrintScreen"
        assert "redo_alternative" not in data["hotkeys"]
        assert "future_tool" in data["toolbar"]["tools"] and "freehand" not in data["toolbar"]["tools"]
        assert data["colors"] == ["#24E088", "#EE5588"]
        assert data["toolbar"]["order"].index("arrow") < data["toolbar"]["order"].index("line")
        stamps = data["toolbar"]["custom_stamps"]
        assert len(stamps) == 2 and all(key in data["toolbar"]["tools"] for key in stamps)
        assert "◆" in stamps.values() and data["hotkeys"]["line_finish"] == "Shift+LeftMouse"
        assert data["hotkeys"]["rectangle"] == "Ctrl+Alt+PrintScreen", data["hotkeys"]["rectangle"]
        assert data["hotkeys"]["screenshot_manager"] == "Ctrl+Shift+PrintScreen", data["hotkeys"]["screenshot_manager"]
        settings_action(fixture, process, "Help", capture_shortcut="Ctrl + Alt + PrintScreen")
        print("PASS tray Help, four sections, live shortcut, scrolling and close", flush=True)
        image_entry = next(value for value in stamps.values() if isinstance(value, dict))
        assert set(image_entry) == {"name", "path"} and image_entry["path"].startswith("stamps/")
        with Image.open(config_a.parent / image_entry["path"]) as saved:
            assert saved.convert("RGBA").tobytes() == image_stamp.tobytes()
        stamp.unlink()
        assert data["save_path"] == str(dest) and data["format"] == "jpg" and data["quality"] == 24
        saved = config_a.read_bytes()
        settings(process, "Invalid")
        assert config_a.read_bytes() == saved, "Invalid bindings changed the config"
        low = capture(process, 1, with_text=True)
        assert not old.exists(), "First save still used the previous folder"
        chord(0x11, 0x10, 0x2C)
        manager = wait_for(lambda: find_window(process.pid, lambda t: t.startswith(PREFIX)), "new manager shortcut")
        wait_for(lambda: "1 captures" in title(manager), "manager uses the new screenshot folder")
        focus_test_window(manager)
        chord(0x1B)
        wait_for(lambda: not U.IsWindowVisible(manager), "manager closes")
        settings(process, "Tray")
        settings(process, "HighQuality")
        high = capture(process, 2)
        assert low > high, f"JPEG quality did not change the encoded table ({low}, {high})"
        assert file_contains(trace, "settings applied") and process.poll() is None
        print("PASS tray menu, live folder/format/quality/shortcuts, font/palette/toolbar, invalid save", flush=True)

    restart_trace = work / "restart.log"
    with running(executable, first, restart_trace, setup=True) as process:
        settings(process, "Read", dest)
        capture(process, 3, active_trace=restart_trace)
        print("PASS persisted UI and hotkeys after process restart", flush=True)

    first_bytes = config_a.read_bytes()
    with running(executable, second, work / "second.log", setup=True) as process:
        settings(process, "Other", other_dest)
        assert json.loads(config_b.read_text(encoding="utf-8"))["save_path"] == str(other_dest)
    assert config_a.read_bytes() == first_bytes
    print("PASS independent LOCALAPPDATA roots and preservation of unknown values", flush=True)


def stamp_migration(executable, work):
    profile = work / "legacy profile"
    config = profile / "Infershot" / "config.json"
    config.parent.mkdir(parents=True)
    image_id = "stamp_" + "1" * 32
    symbol_id = "stamp_" + "2" * 32
    buffer = BytesIO()
    Image.new("RGBA", (64, 32), (131, 45, 219, 80)).save(buffer, format="PNG")
    png = buffer.getvalue()
    legacy = {"keep": [42], "toolbar": {
        "tools": [symbol_id, image_id], "order": [image_id, symbol_id],
        "custom_stamps": {image_id: {"name": "Legacy stamp", "png": base64.b64encode(png).decode()},
                          symbol_id: "◆"}}}
    original = json.dumps(legacy).encode()
    config.write_bytes(original)
    blocked = config.parent / "stamps"
    blocked.write_bytes(b"Simulate an unavailable destination")
    with running(executable, profile, work / "migration-blocked.log"):
        assert config.read_bytes() == original
    blocked.unlink()

    with running(executable, profile, work / "migration.log"):
        migrated = config.read_bytes()
        data = json.loads(migrated)
        entry = data["toolbar"]["custom_stamps"][image_id]
        assert set(entry) == {"name", "path"} and entry["name"] == "Legacy stamp"
        assert entry["path"].startswith("stamps/")
        assert (config.parent / entry["path"]).read_bytes() == png
        legacy["toolbar"]["custom_stamps"][image_id] = entry
        assert data == legacy

    with running(executable, profile, work / "migration-restart.log"):
        assert config.read_bytes() == migrated
        assert list(blocked.glob("*.png")) == [config.parent / entry["path"]]
    print("PASS embedded PNG migration, retry, preserved IDs and settings, repeat startup", flush=True)


def shared_stamp_retention(executable, work, fixture):
    profile = work / "shared stamp profile"
    config = profile / "Infershot" / "config.json"
    folder = config.parent / "stamps"
    folder.mkdir(parents=True)
    buffer = BytesIO()
    Image.new("RGBA", (64, 32), (131, 45, 219, 80)).save(buffer, format="PNG")
    png = buffer.getvalue()
    shared = folder / (hashlib.sha256(png).hexdigest() + ".png")
    shared.write_bytes(png)
    unrelated = folder / ("3" * 64 + ".png")
    unrelated.write_bytes(png)
    first_id = "stamp_" + "1" * 32
    second_id = "stamp_" + "2" * 32
    relative = shared.relative_to(config.parent).as_posix()
    config.write_text(json.dumps({"toolbar": {
        "tools": [first_id], "order": [first_id, second_id],
        "custom_stamps": {first_id: {"name": "Stamp first", "path": relative},
                          second_id: {"name": "Stamp second", "path": relative}}}}), encoding="utf-8")
    other_config = config.with_name("another-profile.preset")
    other_contents = config.read_bytes()
    other_config.write_bytes(other_contents)

    with running(executable, profile, work / "stamp-cleanup.log", setup=True) as process:
        settings_action(fixture, process, "RemoveFirstStamp", stamp=shared)
        stamps = json.loads(config.read_text(encoding="utf-8"))["toolbar"]["custom_stamps"]
        assert set(stamps) == {second_id} and shared.read_bytes() == png
        settings_action(fixture, process, "RemoveLastStamp", stamp=shared)
        stamps = json.loads(config.read_text(encoding="utf-8"))["toolbar"]["custom_stamps"]
        assert not stamps
        assert shared.is_file() and shared.read_bytes() == png, "Apply deleted the other profile's shared PNG"
        assert other_config.read_bytes() == other_contents
        assert unrelated.read_bytes() == png
    print("PASS removed stamp references, preserved artwork shared across profiles and unrelated files", flush=True)


def stamp_formats(executable, work, fixture):
    profile = work / "image formats profile"
    images = work / "image input"
    images.mkdir()
    raster = Image.new("RGBA", (512, 256), (0, 0, 0, 0))
    raster.paste((240, 40, 80, 128), (128, 64, 384, 192))
    raster.save(images / "tiff.tif")
    raster.save(images / "gif.gif")
    raster.save(images / "webp.webp", lossless=True)
    icon = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    icon.paste((240, 40, 80, 128), (16, 16, 48, 48))
    icon.save(images / "ico.ico", sizes=[(16, 16), (32, 32), (64, 64)])
    (images / "vector.svg").write_text(
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 32">'
        '<rect x="16" y="8" width="32" height="16" fill="#f02850" fill-opacity=".5"/></svg>', encoding="utf-8")
    with running(executable, profile, work / "stamp-formats.log", setup=True) as process:
        settings_action(fixture, process, "ImportFormats", folder=images)
        config = profile / "Infershot" / "config.json"
        stamps = json.loads(config.read_text(encoding="utf-8"))["toolbar"]["custom_stamps"]
        by_name = {stamp["name"]: stamp["path"] for stamp in stamps.values()}
        assert set(by_name) == {"Stamp tiff", "Stamp gif", "Stamp ico", "Stamp webp"}
        for name, path in by_name.items():
            with Image.open(config.parent / path) as exported:
                assert exported.format == "PNG", name
                rgba = exported.convert("RGBA")
                assert rgba.size == ((64, 64) if name == "Stamp ico" else (256, 128)), (name, rgba.size)
                assert rgba.getpixel((0, 0))[3] == 0, name
                alpha = rgba.getpixel((rgba.width // 2, rgba.height // 2))[3]
                assert alpha == 255 if name == "Stamp gif" else 124 <= alpha <= 132, (name, alpha)
    print("PASS visible SVG rejection and transparent TIFF, GIF, ICO and WebP import", flush=True)


def clipboard_stamp(executable, work, fixture):
    profile = work / "clipboard stamp profile"
    fixture_png = work / "clipboard source.png"
    raster = Image.new("RGBA", (512, 256), (0, 0, 0, 0))
    raster.paste((240, 40, 80, 128), (128, 64, 384, 192))
    raster.save(fixture_png)
    with running(executable, profile, work / "clipboard-stamp.log", setup=True) as process:
        settings_action(fixture, process, "PasteImageStamp", stamp=fixture_png)
        config = profile / "Infershot" / "config.json"
        stamps = json.loads(config.read_text(encoding="utf-8"))["toolbar"]["custom_stamps"]
        paths_by_name = {stamp["name"]: stamp["path"] for stamp in stamps.values()}
        heart = "Emoji \u2764\ufe0f"
        technologist = "Emoji \U0001f469\U0001f3fd\u200d\U0001f4bb"
        flag = "Emoji \U0001f1fa\U0001f1e6"
        lightning = "Emoji \u26a1"
        assert set(paths_by_name) == {"Pasted image", heart, technologist, flag, lightning, lightning + "\ufe0f"}
        assert paths_by_name[lightning] == paths_by_name[lightning + "\ufe0f"]
        assert len(set(paths_by_name.values())) == 5
        with Image.open(config.parent / paths_by_name["Pasted image"]) as exported:
            rgba = exported.convert("RGBA")
            assert rgba.size == (256, 128)
            assert rgba.getpixel((0, 0))[3] == 0
            assert rgba.getpixel((128, 64))[3] == 128
        palettes = {}
        for name in (heart, technologist, flag, lightning):
            with Image.open(config.parent / paths_by_name[name]) as exported:
                rgba = exported.convert("RGBA")
                assert 32 <= max(rgba.size) <= 256
                assert rgba.getchannel("A").getextrema() == (0, 255)
                palettes[name] = [(r, g, b) for _, (r, g, b, a) in
                                  rgba.getcolors(rgba.width * rgba.height) if a == 255]
        assert any(r > 180 and r > g + 70 and r > b + 70 for r, g, b in palettes[heart])
        assert any(r > g > b and r - b > 60 for r, g, b in palettes[technologist])
        assert any(b > 150 and b > r + 70 for r, g, b in palettes[flag])
        assert any(r > 180 and g > 165 and b < 100 for r, g, b in palettes[flag])
        assert any(r > 180 and g > 130 and b < 130 for r, g, b in palettes[lightning])
    print("PASS Ctrl+V image, both lightning forms, heart, skin-tone ZWJ emoji and flag, with alpha and PNG persistence",
          flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("work_dir", type=Path)
    args = parser.parse_args()
    fixture = tk.Tk()
    fixture.geometry("615x425+65+70")
    fixture.overrideredirect(True)
    fixture.attributes("-topmost", True)
    canvas = tk.Canvas(fixture, bg="#203040", highlightthickness=0)
    canvas.pack(fill="both", expand=True)
    canvas.create_rectangle(330, 95, 420, 260, fill="#246078", width=0)
    fixture.update()
    try:
        stamp_migration(args.exe.resolve(), args.work_dir.resolve())
        shared_stamp_retention(args.exe.resolve(), args.work_dir.resolve(), fixture)
        stamp_formats(args.exe.resolve(), args.work_dir.resolve(), fixture)
        clipboard_stamp(args.exe.resolve(), args.work_dir.resolve(), fixture)
        exercise(args.exe.resolve(), args.work_dir.resolve(), fixture)
    finally:
        fixture.destroy()


if __name__ == "__main__":
    main()
