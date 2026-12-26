"""Generates BarkBark Music Player desktop icons (assets/app.ico + docs/logo.png).

Uses the BarkBark desktop icon standard (set the BARKBARK_ASSETS environment variable):
  - magenta-purple (#C026D3) rounded tile
  - centred white beamed eighth-note glyph, clear of the top-left paw badge
  - BarkBark paw badge stamped top-left on every size

    python tools/make_icon.py
"""
import importlib.util
import math
import os
import sys

from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.environ.get("BARKBARK_ASSETS")
if not ASSETS:
    sys.exit("Set the BARKBARK_ASSETS environment variable to the BarkBark suite assets folder.")

spec = importlib.util.spec_from_file_location(
    "make_app_icon", os.path.join(ASSETS, "apps", "make_app_icon.py")
)
mai = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mai)

COLOR = (192, 38, 211)  # #C026D3 magenta-purple
WHITE = (255, 255, 255, 255)


def _draw_rotated_ellipse(layer, cx, cy, rx, ry, angle_deg):
    size = int(math.ceil(max(rx, ry) * 3)) * 2
    box = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(box)
    c = size / 2.0
    d.ellipse([c - rx, c - ry, c + rx, c + ry], fill=WHITE)
    rot = box.rotate(angle_deg, resample=Image.BICUBIC)
    layer.alpha_composite(rot, (int(round(cx - size / 2.0)), int(round(cy - size / 2.0))))


def glyph(n):
    """Centred white beamed eighth-notes on an n x n transparent RGBA layer."""
    layer = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)

    stem_w = max(2, int(round(n * 0.068)))
    beam_h = max(3, int(round(n * 0.115)))

    lx, ly = n * 0.355, n * 0.725
    rx, ry = n * 0.695, n * 0.645
    note_rx = n * 0.118
    note_ry = n * 0.088

    left_stem_x = lx + note_rx * 0.62
    right_stem_x = rx + note_rx * 0.62
    left_top_y = n * 0.305
    right_top_y = n * 0.215

    d.rectangle(
        [left_stem_x - stem_w / 2, left_top_y + beam_h * 0.4, left_stem_x + stem_w / 2, ly],
        fill=WHITE,
    )
    d.rectangle(
        [right_stem_x - stem_w / 2, right_top_y + beam_h * 0.4, right_stem_x + stem_w / 2, ry],
        fill=WHITE,
    )
    d.polygon(
        [
            (left_stem_x - stem_w / 2, left_top_y),
            (right_stem_x + stem_w / 2, right_top_y),
            (right_stem_x + stem_w / 2, right_top_y + beam_h),
            (left_stem_x - stem_w / 2, left_top_y + beam_h),
        ],
        fill=WHITE,
    )

    _draw_rotated_ellipse(layer, lx, ly, note_rx, note_ry, 22)
    _draw_rotated_ellipse(layer, rx, ry, note_rx, note_ry, 22)
    return layer


if __name__ == "__main__":
    ico_path = os.path.join(ROOT, "assets", "app.ico")
    logo_path = os.path.join(ROOT, "docs", "logo.png")
    os.makedirs(os.path.dirname(ico_path), exist_ok=True)
    os.makedirs(os.path.dirname(logo_path), exist_ok=True)
    mai.build(glyph, COLOR, ico_path, logo=logo_path)
    print(f"Wrote {ico_path} and {logo_path}")
