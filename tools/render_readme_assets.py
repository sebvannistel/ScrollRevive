"""Regenerate the illustrative README GIF and diagnostics preview.

Requires Pillow. This script is documentation tooling only; ScrollRevive itself
has no Python or third-party runtime dependency.
"""

from pathlib import Path
from PIL import Image, ImageDraw, ImageFont


ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "assets"
FONT_UI = Path(r"C:\Windows\Fonts\segoeui.ttf")
FONT_UI_BOLD = Path(r"C:\Windows\Fonts\segoeuib.ttf")
FONT_MONO = Path(r"C:\Windows\Fonts\consola.ttf")


def font(path: Path, size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(str(path), size)


def rounded(draw: ImageDraw.ImageDraw, box, radius, fill, outline=None, width=1):
    draw.rounded_rectangle(box, radius=radius, fill=fill, outline=outline, width=width)


def render_diagnostics() -> None:
    image = Image.new("RGB", (1200, 760), "#0d1117")
    draw = ImageDraw.Draw(image)
    rounded(draw, (18, 18, 1182, 742), 14, "#161b22", "#30363d", 2)
    draw.rectangle((18, 18, 1182, 70), fill="#21262d")
    draw.ellipse((38, 36, 50, 48), fill="#ff5f57")
    draw.ellipse((58, 36, 70, 48), fill="#febc2e")
    draw.ellipse((78, 36, 90, 48), fill="#28c840")
    draw.text((112, 31), "ScrollRevive Diagnostics", font=font(FONT_UI_BOLD, 22), fill="#f0f6fc")

    lines = [
        "SCROLLREVIVE - LIVE DIAGNOSTICS",
        "=====================================",
        "Mode:                 Adaptive",
        "Current lock time:    60 ms",
        "Adaptive range:       60-300 ms",
        "Bounce samples:       30 (5 needed before adaptation)",
        "Median bounce timing: 8 ms",
        "Worst bounce timing:  248 ms",
        "Current raw rate:     0 events/second",
        "Events since reset:   411",
        "Blocked since reset:  36",
        "Confirmed bounces:    30",
        "Sustained reversals:  4",
        "Recent jank estimate: 2.0% (confirmed bounces / last 100)",
        "Recent blocked:       4 / 100",
        "",
        "The newest event is shown first. History exists only in memory.",
        "SEQ     AGE      DIR   DELTA  GAP    LOCK   RESULT",
        "---------------------------------------------------------------",
        "  411    14.5s  DOWN   -120    56ms    60ms  accepted: continuing",
        "  410    14.5s  DOWN   -240   832ms    60ms  accepted: continuing",
        "  409    15.4s  DOWN   -120   376ms    60ms  accepted: continuing",
        "  408    15.7s  DOWN   -120    40ms    60ms  accepted: continuing",
        "  407    15.8s  DOWN   -120    24ms    60ms  accepted: continuing",
        "  406    15.8s  DOWN   -120    32ms    60ms  accepted: continuing",
        "  405    15.8s  DOWN   -120   520ms    60ms  accepted: continuing",
        "  404    16.3s  DOWN   -120    24ms    60ms  accepted: sustained reversal",
        "  403    16.4s  DOWN   -120    32ms    60ms  BLOCKED: reversal lead-in",
        "  402    16.4s  UP      120   680ms    60ms  accepted: reversal after pause",
    ]
    mono = font(FONT_MONO, 18)
    y = 88
    for index, line in enumerate(lines):
        color = "#f0f6fc"
        if "BLOCKED" in line:
            color = "#ff7b72"
        elif "accepted:" in line:
            color = "#7ee787"
        elif index == 0:
            color = "#58a6ff"
        draw.text((45, y), line, font=mono, fill=color)
        y += 21
    image.save(ASSETS / "diagnostics.png", optimize=True)


def page_panel(draw, box, title, offset, accent, blocked=False):
    x1, y1, x2, y2 = box
    rounded(draw, box, 14, "#ffffff", "#30363d", 2)
    draw.rectangle((x1, y1, x2, y1 + 54), fill="#161b22")
    draw.text((x1 + 22, y1 + 13), title, font=font(FONT_UI_BOLD, 22), fill="#f0f6fc")
    clip_top, clip_bottom = y1 + 70, y2 - 22
    for i in range(16):
        line_y = clip_top + i * 36 - offset
        if clip_top - 18 <= line_y <= clip_bottom:
            width = 250 if i % 3 else 310
            draw.rounded_rectangle((x1 + 28, line_y, x1 + 28 + width, line_y + 12), 6, fill="#d0d7de")
    draw.rounded_rectangle((x2 - 16, clip_top, x2 - 8, clip_bottom), 4, fill="#eaeef2")
    thumb_y = clip_top + min(210, offset * 1.2)
    draw.rounded_rectangle((x2 - 16, thumb_y, x2 - 8, thumb_y + 62), 4, fill=accent)
    if blocked:
        rounded(draw, (x1 + 24, y2 - 68, x2 - 24, y2 - 28), 10, "#dafbe1")
        draw.text((x1 + 45, y2 - 60), "False UP tick blocked", font=font(FONT_UI_BOLD, 18), fill="#116329")


def render_demo() -> None:
    frames = []
    event_frames = [0, 10, 20, 30, 40]
    raw_positions = [0, 38, 76, 54, 112]
    fixed_positions = [0, 38, 76, 76, 112]
    labels = ["DOWN", "DOWN", "DOWN", "false UP", "DOWN"]
    directions = [-1, -1, -1, 1, -1]

    for frame_index in range(50):
        image = Image.new("RGB", (1000, 560), "#0d1117")
        draw = ImageDraw.Draw(image)
        draw.text((32, 22), "A worn encoder can report a false reverse tick", font=font(FONT_UI_BOLD, 28), fill="#f0f6fc")
        draw.text((32, 62), "Replay of a recorded DOWN · DOWN · DOWN · false UP · DOWN sequence", font=font(FONT_UI, 18), fill="#8b949e")

        event_index = max(i for i, start in enumerate(event_frames) if start <= frame_index)
        progress = min(1.0, (frame_index - event_frames[event_index]) / 5.0)
        previous = max(0, event_index - 1)
        raw = int(raw_positions[previous] + (raw_positions[event_index] - raw_positions[previous]) * progress)
        fixed = int(fixed_positions[previous] + (fixed_positions[event_index] - fixed_positions[previous]) * progress)
        blocked = event_index == 3 and frame_index < 40

        page_panel(draw, (32, 112, 484, 466), "Without filter", raw, "#cf222e")
        page_panel(draw, (516, 112, 968, 466), "With ScrollRevive", fixed, "#1f6feb", blocked)

        for i, label in enumerate(labels):
            cx = 280 + i * 110
            active = i == event_index
            color = "#ff7b72" if directions[i] > 0 else "#58a6ff"
            draw.ellipse((cx - 8, 502 - 8, cx + 8, 502 + 8), fill=color if active else "#484f58")
            draw.text((cx - 28, 520), label, font=font(FONT_UI, 14), fill=color if active else "#8b949e")
        draw.line((280, 502, 720, 502), fill="#484f58", width=2)
        frames.append(image)

    frames[0].save(
        ASSETS / "before-after.gif",
        save_all=True,
        append_images=frames[1:],
        duration=100,
        loop=0,
        optimize=True,
        disposal=2,
    )


if __name__ == "__main__":
    ASSETS.mkdir(parents=True, exist_ok=True)
    render_diagnostics()
    render_demo()
    print("Rendered assets/diagnostics.png and assets/before-after.gif")
