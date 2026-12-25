"""Generates BarkBark Music Player's suite and Android adaptive icons.

Uses the BarkBark Android icon standard (set the BARKBARK_ASSETS environment variable):
  - magenta-purple (#C026D3) tile
  - centred white beamed eighth-note glyph, clear of the top-left paw badge
  - BarkBark paw badge stamped top-left (55/108 adaptive safe zone)

    python tools/make_icon.py [--preview DIR]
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
    "make_android_icon", os.path.join(ASSETS, "android", "make_android_icon.py")
)
mai = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mai)

COLOR = (192, 38, 211)  # #C026D3 magenta-purple
WHITE = (255, 255, 255, 255)


def _draw_rotated_ellipse(layer, cx, cy, rx, ry, angle_deg):
    """Draws an anti-aliased rotated solid white oval onto layer."""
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

    # Positioned so the beamed notes read clearly while keeping the top-left paw badge clean.
    lx, ly = n * 0.355, n * 0.725
    rx, ry = n * 0.695, n * 0.645
    note_rx = n * 0.118
    note_ry = n * 0.088

    # Stems rise from right side of each notehead up to the slanted beam.
    left_stem_x = lx + note_rx * 0.62
    right_stem_x = rx + note_rx * 0.62
    left_top_y = n * 0.305
    right_top_y = n * 0.215

    # Left & right stems (start inside beam so tops never poke above slanted beam)
    d.rectangle(
        [left_stem_x - stem_w / 2, left_top_y + beam_h * 0.4, left_stem_x + stem_w / 2, ly],
        fill=WHITE,
    )
    d.rectangle(
        [right_stem_x - stem_w / 2, right_top_y + beam_h * 0.4, right_stem_x + stem_w / 2, ry],
        fill=WHITE,
    )

    # Slanted top beam connecting both stems
    d.polygon(
        [
            (left_stem_x - stem_w / 2, left_top_y),
            (right_stem_x + stem_w / 2, right_top_y),
            (right_stem_x + stem_w / 2, right_top_y + beam_h),
            (left_stem_x - stem_w / 2, left_top_y + beam_h),
        ],
        fill=WHITE,
    )

    # Tilted oval noteheads
    _draw_rotated_ellipse(layer, lx, ly, note_rx, note_ry, 22)
    _draw_rotated_ellipse(layer, rx, ry, note_rx, note_ry, 22)
    return layer


if __name__ == "__main__":
    mai.cli(glyph, COLOR, ROOT)
