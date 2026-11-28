"""Drive the Python and WPF screenshot managers using their real Windows controls."""

import ctypes
import json
import os
import sys
import time
from ctypes import wintypes
from io import BytesIO
from pathlib import Path
from zipfile import ZipFile

from PIL import Image, ImageChops, ImageGrab
from wpf_parity import ROOT, U, chord, drag, focus_test_window, main, pixel_at, wait_for, window_state

sys.path.insert(0, str(ROOT))
from qa_core import sheet_layout

PREFIX = "InferShot • Screenshot Manager – "
U.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]


def title(handle):
    text = ctypes.create_unicode_buffer(256)
    U.GetWindowTextW(handle, text, len(text))
    return text.value


def find_window(pid, matches):
    handle = None

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def find(hwnd, _):
        nonlocal handle
        if U.IsWindowVisible(hwnd) and window_state(hwnd)[0] == pid and matches(title(hwnd)):
            handle = hwnd
            return False
        return True

    U.EnumWindows(find, 0)
    return handle


def rgb_at(point):
    color = pixel_at(*point)
    return color & 255, (color >> 8) & 255, (color >> 16) & 255


def exercise(name, at, open_capture, capture_visible, focus_capture, folder, config, *, pid):
    wpf = name == "wpf"
    prefix = PREFIX if wpf else "Infershot – screenshot manager – "
    screens = folder / "screens"
    screens.mkdir()
    raw = json.loads(config.read_text(encoding="utf-8"))
    raw.update(save_path=str(screens), gallery={"limit": 3, "keep_unknown": ["зберегти"]},
               keep_unknown={"other": 17})

    def write():
        config.write_text(json.dumps(raw, ensure_ascii=False), encoding="utf-8")

    def fixture(path, index, size, color):
        Image.new("RGB", size, color).save(path)
        os.utime(path, (index, index))
        return path

    first_color, second_color, sheet_color = (221, 30, 45), (43, 186, 54), (41, 52, 234)
    photo_color = (118, 39, 92)
    first = fixture(screens / "ScreenShot-010.png", 500, (160, 90), first_color)
    second = fixture(screens / "ScreenShot-010.jpg", 400, (136, 120), second_color)
    original_sheet = fixture(screens / "ScreenSheet-001.png", 300, (122, 90), sheet_color)
    photo = fixture(screens / "holiday.png", 200, (140, 88), photo_color)
    older = fixture(screens / "ScreenShot-old.png", 100, (140, 88), (29, 110, 91))
    old_sheet = fixture(screens / "ScreenSheet-003.png", 240, (140, 88), (29, 135, 180))
    raw_capture = screens / "ScreenShot-old.raw"
    raw_capture.write_text("capture with an unlisted extension", encoding="utf-8")
    nested = screens / "nested"
    nested.mkdir()
    nested_file = fixture(nested / first.name, 600, (5, 5), (10, 10, 10))
    sidecar = screens / "notes.txt"
    sidecar.write_text("keep", encoding="utf-8")

    recovery = folder / "profile" / "Infershot" / "Trash"
    write()

    def manager_window():
        return find_window(pid, lambda text: text.startswith(prefix))

    def open_manager():
        assert U.SetCursorPos(*at(420, 280))
        chord(0x10, 0x2C)
        handle = wait_for(manager_window, f"{name} Shift+PrintScreen manager")
        focus_test_window(handle)
        wait_for(lambda: U.GetForegroundWindow() == handle, f"{name} manager focus")
        return handle

    def stats(value):
        wait_for(lambda: title(window) == prefix + value, f"{name} {value} (current: {title(window)})")
        time.sleep(.08)

    def rect():
        return window_state(window)[1]

    def action(index):
        focus_test_window(window)
        _, _, right, bottom = rect()
        if wpf:
            index -= int(index >= 2)
        stride = 40 if wpf else 34
        bar_width = 212 if wpf else 216
        gap = 12 if index >= (2 if wpf else 3) else 0
        point = (right - 8 - bar_width + stride // 2 + index * stride + gap, bottom - (23 if wpf else 20))
        drag(point)
        return point

    def header_delta():
        return round(34 * U.GetDpiForWindow(window) / 96) - 26 if wpf else 0

    def tile(index):
        left, top, _, _ = rect()
        return left + 180 + index * 344, top + 198 + header_delta()

    def close_manager(hover=False):
        if hover:
            _, top, right, _ = rect()
            scale = U.GetDpiForWindow(window) / 96 if wpf else 1
            button = (right - round(16 * scale), top + round(17 * scale)) if wpf else (right - 14, top + 12)
            assert U.SetCursorPos(*button)
            drag(button)
        else:
            focus_test_window(window)
            chord(0x1B)
        wait_for(lambda: not U.IsWindowVisible(window), f"{name} closed manager")

    def rgb_near(point, expected):
        return max(abs(a-b) for a,b in zip(rgb_at(point), expected)) <= 4

    def clipboard(size):
        def read():
            try:
                image = ImageGrab.grabclipboard()
                return image.convert("RGB") if isinstance(image, Image.Image) and image.size == size else None
            except OSError:
                return None
        return wait_for(read, f"{name} clipboard bitmap {size}")

    window = open_manager()
    stats("0 selected / 3 captures")
    wait_for(lambda: rgb_near(tile(0), first_color) and rgb_near(tile(1), second_color)
             and rgb_near(tile(2), photo_color if wpf else sheet_color), f"{name} newest-first thumbnail grid")
    if name == "wpf":
        x, y = action(0)
        stats("3 selected / 3 captures")
        assert min(rgb_at((x, y - 14))) < 225, "Pointer click drew a white focus border on the action icon"
        action(0)
        stats("0 selected / 3 captures")
        chord(0x09)  # Tab to the view switcher.
        chord(0x20)
        stats("0 selected / 2 captures")
        wait_for(lambda: rgb_near(tile(0), sheet_color), "sheets-only view")
        chord(0x20)
        stats("0 selected / 3 captures")
    left, top, _, _ = rect()
    drag((left + 60, top + 10), (left + 115, top + 45))
    moved = rect()
    assert 30 <= moved[0] - left <= 58 and 20 <= moved[1] - top <= 38, (name, "header drag", (left, top), moved)

    # A thumbnail hover exposes individual copy without changing selection.
    left, top, _, _ = rect()
    drag((left + 313, top + 41 + header_delta()))
    copied_one = clipboard((160, 90))
    assert copied_one.getpixel((10, 10)) == first_color, name
    drag(tile(0))
    if name == "wpf":
        stats("1 selected / 3 captures")
        edge = lambda: (tile(0)[0], rect()[1] + 30 + header_delta())
        wait_for(lambda: rgb_near(edge(), (156, 186, 212)), "selected tile shows the blue border after a click")
        drag(tile(0))
        stats("0 selected / 3 captures")
        wait_for(lambda: rgb_near(edge(), (80, 89, 103)), "deselected tile shows its normal border while focused")
        drag(tile(0))
    drag(tile(1))
    stats("2 selected / 3 captures")

    action(3)
    new_sheet = screens / "ScreenSheet-004.png"
    wait_for(new_sheet.exists, f"{name} numbered sheet")
    size, cells = sheet_layout([(160, 90), (136, 120)])
    with Image.open(new_sheet) as image:
        saved_sheet = image.convert("RGB")
    assert saved_sheet.size == size and saved_sheet.getpixel((0, 0)) == (23, 26, 33), name
    for (x, y, _, _), color in zip(cells, (first_color, second_color)):
        assert max(abs(a-b) for a,b in zip(saved_sheet.getpixel((x+2, y+2)), color)) <= 4, name
    assert ImageChops.difference(saved_sheet, clipboard(size)).getbbox() is None, name

    jpeg_bytes = second.read_bytes()
    Image.new("RGB", (20, 20), (60, 64, 66)).save(second)
    action(4)
    dialog = wait_for(lambda: find_window(pid, lambda text: text == "Save screenshot archive"), f"{name} ZIP dialog")
    focus_test_window(dialog)
    chord(0x0D)
    archive = screens / "infershot-captures.zip"
    stats("Saved archive – 2 screenshots")

    def archive_bytes():
        try:
            return archive.read_bytes()
        except FileNotFoundError:
            return None

    with ZipFile(BytesIO(wait_for(archive_bytes, f"{name} archive readable"))) as zipped:
        names = zipped.namelist()
        assert names == ["ScreenShot-010.png", "ScreenShot-010-2.png"], (name, names)
        for filename, expected in zip(names, [(160, 90), (136, 120)]):
            with Image.open(BytesIO(zipped.read(filename))) as image:
                assert image.size == expected and image.format == "PNG", (name, filename)
    second.write_bytes(jpeg_bytes)
    os.utime(second, (400, 400))

    drag(tile(1))
    stats("1 selected / 3 captures")
    action(5)
    wait_for(lambda: not first.exists(), f"{name} partial delete")
    assert second.exists() and original_sheet.exists() and photo.exists() and nested_file.exists(), name
    stats("0 selected / 3 captures")

    new_sheet_in_sheets_view = None
    if wpf:
        action(2)
        stats("0 selected / 3 captures")
        persisted = json.loads(config.read_text(encoding="utf-8"))
        assert persisted["gallery"]["show_sheets"] is True
        assert persisted["gallery"]["show_screenshots"] is False
        assert persisted["gallery"]["keep_unknown"] == ["зберегти"]
        assert persisted["keep_unknown"] == {"other": 17}
        close_manager(hover=True)
        window = open_manager()
        stats("0 selected / 3 captures")
        drag(tile(0))
        stats("1 selected / 3 captures")
        action(3)
        new_sheet_in_sheets_view = screens / "ScreenSheet-005.png"
        wait_for(lambda: title(window).startswith(prefix + "Saved ScreenSheet-005.png. Copied sheet"),
                 "new sheet saved from the sheets view")
        assert new_sheet_in_sheets_view.exists()
        left, top, _, _ = rect()
        drag((left + 332, top + 46 + header_delta()))
        wait_for(lambda: not new_sheet_in_sheets_view.exists(), "new sheet immediately appears at the front")
        stats("1 selected / 3 captures")
        drag(tile(0))
        stats("0 selected / 3 captures")
        action(1)
        stats("0 selected / 3 captures")
        action(5)
        wait_for(lambda: not second.exists() and not older.exists() and not raw_capture.exists(), "generated sweep")
        stats("0 selected / 1 captures")
        action(2)
        stats("0 selected / 3 captures")
    else:
        action(2)  # Hide sheets. Only the JPG fits within the newest three.
        stats("0 selected / 1 captures")
        persisted = json.loads(config.read_text(encoding="utf-8"))
        assert persisted["gallery"]["show_sheets"] is False and persisted["gallery"]["keep_unknown"] == ["зберегти"], name
        assert persisted["keep_unknown"] == {"other": 17}, name
        close_manager(hover=True)
        window = open_manager()
        stats("0 selected / 1 captures")

        action(1)
        stats("0 selected / 0 captures")
        action(5)  # Disabled with both filters off.
        assert second.exists() and new_sheet.exists(), name
        action(1)
        stats("0 selected / 1 captures")
        action(5)  # None selected: delete generated screenshots beyond the gallery limit too.
        wait_for(lambda: not second.exists() and not older.exists() and not raw_capture.exists(), f"{name} generated sweep")
        assert original_sheet.exists() and old_sheet.exists() and new_sheet.exists() and photo.exists(), name

        stats("0 selected / 0 captures")
        action(1)
        wait_for(lambda: not json.loads(config.read_text(encoding="utf-8"))["gallery"]["show_screenshots"],
                 f"{name} screenshots filter persisted")
        action(2)
        stats("0 selected / 3 captures")
    left, top, _, _ = rect()
    drag((left + 336, top + 41 + header_delta()))  # Newest sheet, per-tile delete.
    wait_for(lambda: not new_sheet.exists(), f"{name} single-thumbnail delete")
    stats("0 selected / 2 captures")
    action(0)
    stats("2 selected / 2 captures")
    action(5)
    wait_for(lambda: not original_sheet.exists() and not old_sheet.exists(), f"{name} all selected sheets delete")
    stats("0 selected / 0 captures")
    if wpf:
        for index in (3, 4, 5):  # No sheets: copy, archive and delete are disabled.
            action(index)
            stats("0 selected / 0 captures")
            assert find_window(pid, lambda text: text == "Save screenshot archive") is None
        action(1)
        stats("0 selected / 1 captures")
        action(2)  # No sheets left, so the view switch is now disabled.
        stats("0 selected / 1 captures")
    assert photo.exists() and nested_file.exists() and sidecar.exists() and archive.exists(), name
    restored = {}
    for manifest in recovery.glob("*/restore.json"):
        batch = json.loads(manifest.read_text(encoding="utf-8-sig"))
        assert Path(batch["source"]) == screens
        for filename in batch["files"]:
            file = manifest.parent / filename
            assert file.exists(), (name, file)
            restored[filename] = file
    expected = {first.name, second.name, older.name, raw_capture.name, new_sheet.name,
                original_sheet.name, old_sheet.name}
    if new_sheet_in_sheets_view is not None:
        expected.add(new_sheet_in_sheets_view.name)
    assert expected == set(restored), (name, restored.keys())
    close_manager()

    # Interaction with a live capture must keep its selection and restore its focus.
    pages = folder / "pages"
    pages.mkdir()
    raw.update(save_path=str(pages), gallery={"limit": 50})
    for index in range(34):
        fixture(pages / f"ScreenShot-{index:03}.png", index + 10, (32, 32), (index, 71, 103))
    write()
    open_capture()
    focus_capture()
    drag(at(60, 80), at(290, 260))
    wait_for(lambda: pixel_at(*at(60, 80)) == 0xffd400, f"{name} capture selection")
    window = open_manager()
    stats("0 selected / 34 captures")
    assert not capture_visible(), name
    wait_for(lambda: rect()[3] < U.GetSystemMetrics(79), f"{name} paged manager fits on screen")
    wait_for(lambda: rgb_near(tile(0), (33, 71, 103)), f"{name} first page newest image")
    action(0)
    stats("34 selected / 34 captures")
    left, _, _, bottom = rect()
    drag((left + 59, bottom - 54))
    wait_for(lambda: not rgb_near(tile(0), (33, 71, 103)), f"{name} next page")
    action(0)
    stats("0 selected / 34 captures")
    close_manager()
    wait_for(capture_visible, f"{name} resumes capture")
    focus_capture()
    wait_for(lambda: pixel_at(*at(60, 80)) == 0xffd400, f"{name} restores selection paint")
    chord(0x0D)
    new_capture = pages / "ScreenShot-034.png"
    wait_for(new_capture.exists, f"{name} saved resumed capture")
    wait_for(lambda: not capture_visible(), f"{name} resumed capture closes")
    assert manager_window() is None, f"{name} manager popped up after capture"
    with Image.open(new_capture) as image:
        assert image.size == (230, 180), name

    formats = folder / "formats"
    formats.mkdir()
    raw.update(save_path=str(formats), gallery={"limit": 20})
    write()
    fixture(formats / "legacy.webp", 500, (66, 66), (180, 116, 110))
    fixture(formats / "legacy.bmp", 300, (66, 66), (37, 99, 160))
    window = open_manager()
    stats("0 selected / 2 captures")
    wait_for(lambda: rgb_near(tile(0), (180, 116, 110)) and rgb_near(tile(1), (37, 99, 160)),
             f"{name} WebP and BMP thumbnails")
    open_capture()
    assert manager_window() is None, f"{name} manager stayed visible during capture"
    focus_capture()
    chord(0x1B)
    wait_for(lambda: not capture_visible(), f"{name} cancelled capture")
    raw["save_path"] = str(folder / "missing")
    write()
    chord(0x10, 0x2C)
    time.sleep(.8)
    assert manager_window() is None and not Path(raw["save_path"]).exists(), f"{name} empty folder"
    print(name, "manager hotkey + drag/close + paging + filters + selection + sheet + ZIP + recovery "
          "+ BMP/WebP + capture handoff PASS", flush=True)


if __name__ == "__main__":
    main(exercise)
