"""Exercise every annotation tool and the toolbar history in Python and WPF."""

import json
import time

from PIL import Image, ImageChops, ImageGrab
from wpf_parity import U, chord as keyboard_chord, drag, main, pixel_at, red_bounds, unicode_text, wait_for

TOOLS = ("freehand", "line", "arrow", "double", "rectangle", "cross", "question", "repair", "text",
         "red", "green", "violet", "thin", "normal", "thick", "wide", "undo", "redo", "erase")


def desktop_click(point, modifier=None, right=False):
    assert U.SetCursorPos(*point)
    time.sleep(.04)
    if modifier:
        U.keybd_event(modifier, 0, 0, 0)
        time.sleep(.04)
    try:
        U.mouse_event(8 if right else 2, 0, 0, 0, 0)
        time.sleep(.045)
        U.mouse_event(16 if right else 4, 0, 0, 0, 0)
        time.sleep(.04)
    finally:
        if modifier:
            U.keybd_event(modifier, 0, 2, 0)
    time.sleep(.12)


def color_bounds(image, color):
    r, g, b = image.convert("RGB").split()
    if color == "red":
        return red_bounds(image)
    if color == "green":
        channels = (r.point(lambda x: 255 if x < 100 else 0),
                    g.point(lambda x: 255 if x > 135 else 0),
                    b.point(lambda x: 255 if x < 119 else 0))
    else:
        channels = (r.point(lambda x: 255 if x > 145 else 0),
                    g.point(lambda x: 255 if x < 100 else 0),
                    b.point(lambda x: 255 if x > 153 else 0))
    return ImageChops.multiply(channels[0], ImageChops.multiply(channels[1], channels[2])).getbbox()


def same(first, second):
    return ImageChops.difference(first, second).getbbox() is None


def exercise(name, at, open_capture, is_open, focus_overlay, folder, config, *, pid):
    settings = json.loads(config.read_text(encoding="utf-8"))
    settings.update(colors=["#ff2020", "#22c55e", "#e246ec"], stroke={"width": 5, "choices": [3, 5, 9, 13]},
                    cross={"size": 42}, question={"size": 54}, repair={"size": 60})
    config.write_text(json.dumps(settings), encoding="utf-8")

    def chord(*keys):
        focus_overlay()
        keyboard_chord(*keys)

    def select_region():
        def handle_at(x, y):
            return pixel_at(*at(x, y)) == 0xffd400

        for attempt in range(3):
            open_capture()
            # Wait for the capture window's input bindings as well as its first frame.
            time.sleep(.35)
            focus_overlay()
            drag(at(50, 86), at(910, 610))
            try:
                wait_for(lambda: handle_at(50, 86) and handle_at(910, 610), f"{name} corner handles", timeout=2)
                return
            except AssertionError:
                if attempt == 2:
                    raise
                chord(0x1B)
                wait_for(lambda: not is_open(), f"{name} retry closes")

    select_region()

    def click(item):
        focus_overlay()
        index = TOOLS.index(item)
        desktop_click(at(67 + index * 42 + (16 if index >= TOOLS.index("undo") else 0), 61))

    def history_gesture(*keys):
        if name == "wpf":
            chord(*keys)
        else:
            # Compare Python's toolbar behavior. Tk did not dispatch the
            # injected modified letter keys consistently on this desktop.
            click("undo" if keys == (0x11, 0x5A) else "redo")
        time.sleep(.18)

    def snap(rect=(55, 91, 905, 605)):
        return ImageGrab.grab(bbox=(*at(*rect[:2]), *at(*rect[2:])), all_screens=True).convert("RGB")

    def mark(color, rect, description):
        bounds = color_bounds(snap(rect), color)
        assert bounds, f"{name}: missing {description}"
        return bounds

    def shape(tool, start, end):
        click(tool)
        desktop_click(at(*start))
        desktop_click(at(*end))

    base = snap()
    click("undo")
    assert same(snap(), base), f"{name}: empty undo affected selection"

    click("freehand")
    route = [(80, 151), (104, 102), (121, 134), (147, 113)]
    assert U.SetCursorPos(*at(*route[0]))
    time.sleep(.05)
    U.mouse_event(2, 0, 0, 0, 0)
    for point in route[1:]:
        assert U.SetCursorPos(*at(*point))
        time.sleep(.12)
    U.mouse_event(4, 0, 0, 0, 0)
    time.sleep(.15)

    click("thin")
    shape("line", (179, 137), (312, 137))
    click("green")
    click("thick")
    shape("arrow", (347, 135), (505, 135))
    shape("double", (553, 137), (699, 137))
    click("violet")
    click("wide")
    shape("rectangle", (741, 109), (855, 168))
    click("red")
    click("normal")
    click("cross")
    desktop_click(at(117, 239))
    click("question")
    drag(at(305, 243), at(367, 244))
    click("repair")
    desktop_click(at(505, 234))
    click("text")
    desktop_click(at(702, 212))
    unicode_text("QA")
    chord(0x11, 0x0D)
    time.sleep(.2)

    regions = [
        ("red", (69, 94, 158, 163), "freehand"),
        ("red", (168, 124, 324, 151), "line"),
        ("green", (334, 102, 520, 168), "arrow"),
        ("green", (537, 102, 712, 174), "double arrow"),
        ("violet", (720, 99, 874, 181), "rectangle"),
        ("red", (81, 198, 155, 279), "cross"),
        ("red", (252, 179, 361, 317), "question mark"),
        ("red", (464, 193, 547, 280), "repair"),
        ("red", (686, 190, 822, 280), "text"),
    ]
    for color, region, title in regions:
        mark(color, region, title)

    thin = mark("red", (237, 124, 245, 150), "3 px line")
    thick = mark("green", (405, 121, 414, 147), "9 px shaft")
    wide = mark("violet", (784, 100, 795, 132), "13 px border")
    assert 2 <= thin[3] - thin[1] <= 4, (name, thin)
    assert 8 <= thick[3] - thick[1] <= 10, (name, thick)
    assert 11 <= wide[3] - wide[1] <= 14, (name, wide)
    cross = mark("red", regions[5][1], "default size")
    question = mark("red", regions[6][1], "dragged size")
    assert 41 <= cross[2] - cross[0] <= 50 and question[3] - question[1] >= 53, (name, cross, question)
    for rect in [(455, 111, 497, 127), (557, 112, 610, 128), (645, 112, 696, 128)]:
        mark("green", rect, "arrowhead")

    all_tools = snap()
    click("undo")
    assert not color_bounds(snap(regions[-1][1]), "red"), f"{name}: text undo"
    click("redo")
    restored = snap()
    difference = ImageChops.difference(restored, all_tools)
    if name == "python":
        # Tk uses flat caps for a restored cross and round caps for a new one.
        difference.paste((0, 0, 0), (26, 107, 100, 188))
        assert color_bounds(restored.crop((26, 107, 100, 188)), "red"), "Python cross redo"
    assert difference.getbbox() is None, (name, "toolbar redo", difference.getbbox())
    all_tools = restored
    history_gesture(0x11, 0x5A)
    assert not color_bounds(snap(regions[-1][1]), "red"), f"{name}: Ctrl+Z"
    history_gesture(0x11, 0x59)
    assert same(snap(), all_tools), f"{name}: Ctrl+Y"

    # Exactly one undo restores the entire cleared image.
    click("erase")
    assert is_open() and same(snap(), base), f"{name}: eraser"
    history_gesture(0x11, 0x5A)
    assert same(snap(), all_tools), f"{name}: undo eraser"
    history_gesture(0x11, 0x10, 0x5A)
    assert same(snap(), base), f"{name}: Ctrl+Shift+Z"
    click("undo")
    assert same(snap(), all_tools), f"{name}: restore after redo"

    # Two-point mouse shortcuts, with an unmodified matching click to finish.
    desktop_click(at(89, 349), modifier=0x11)
    desktop_click(at(292, 349))
    mark("red", (110, 335, 278, 361), "Ctrl+LMB → LMB")
    desktop_click(at(350, 350), modifier=0x11, right=True)
    desktop_click(at(524, 350), right=True)
    mark("red", (402, 335, 516, 363), "Ctrl+RMB → RMB")
    preserved = snap()
    desktop_click(at(85, 445), modifier=0x11)
    assert U.SetCursorPos(*at(275, 450))
    time.sleep(.15)
    mark("red", (112, 437, 269, 457), "pending preview")
    chord(0x1B)
    time.sleep(.18)
    assert is_open() and same(snap(), preserved), f"{name}: Escape cancelled more than the draft"

    if name == "wpf":
        desktop_click(at(85, 445), modifier=0x11)
        assert U.SetCursorPos(*at(275, 450))
        time.sleep(.15)
        click("undo")
        assert same(snap(), preserved), "WPF undo pending draw"

    history_gesture(0x11, 0x5A)
    assert not red_bounds(snap((402, 335, 516, 363))), f"{name}: undo last shortcut"
    desktop_click(at(350, 385), modifier=0x11)
    desktop_click(at(524, 385))
    divergent = snap()
    click("redo")
    assert same(snap(), divergent), f"{name}: redo survived a new annotation"

    chord(0x0D)
    output = folder / "ScreenShot-001.png"
    wait_for(output.exists, f"{name} marked PNG")
    wait_for(lambda: not is_open(), f"{name} saved overlay closed")
    with Image.open(output) as image:
        saved = image.convert("RGB")
    assert saved.size == (860, 524), (name, saved.size)
    for color, (left, top, right, bottom), title in regions:
        assert color_bounds(saved.crop((left - 50, top - 86, right - 50, bottom - 86)), color), (
            name, "export", title)
    def clipboard():
        image = ImageGrab.grabclipboard()
        return image.convert("RGB") if isinstance(image, Image.Image) and image.size == saved.size else None
    assert same(saved, wait_for(clipboard, f"{name} marked clipboard")), f"{name}: PNG/clipboard pixels"

    settings["undo_limit"] = 3
    config.write_text(json.dumps(settings), encoding="utf-8")
    select_region()
    click("cross")
    for x in (110, 210, 310, 410, 510):
        desktop_click(at(x, 220))
    for _ in range(4):
        history_gesture(0x11, 0x5A)
    remaining = [bool(red_bounds(snap((x - 27, 190, x + 27, 250)))) for x in (110, 210, 310, 410, 510)]
    assert remaining == [True, True, False, False, False], (name, remaining)
    chord(0x1B)
    time.sleep(.12)
    chord(0x1B)
    wait_for(lambda: not is_open(), f"{name} closes after markup tests")
    history_input = "toolbar and keyboard" if name == "wpf" else "toolbar"
    print(name, f"nine markup tools + palette/widths + mouse shortcuts + clear + bounded undo/redo "
          f"({history_input}) + PNG/clipboard PASS", flush=True)


if __name__ == "__main__":
    main(exercise)
