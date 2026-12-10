"""Flat PitStop logo (wheel-nut gauge with a wrench needle), drawn from one set of numbers
into: an SVG (for the app screen), PNGs, and a Windows .ico. Matches pitstop-logo.sculta.
Run: python make_flat_logo.py   (needs Pillow)"""
import math
from PIL import Image, ImageDraw

ORANGE, RED = "#FF7A2F", "#E8322B"
FACE, WASHER = "#0D0F13", "#5E626B"
STEEL_LIGHT, STEEL_DARK, STEEL_EDGE = "#D3D5DA", "#8C9098", "#5A5E66"
TICK = "#9CA2AD"
C = 128            # centre of the 256x256 design
HEX_R = 124        # hex nut (pointy top)
FACE_R, WASHER_W = 90, 7
ARC_R, ARC_W = 72, 15
ARC_START, ARC_END, RED_FROM = 135, 405, 338   # screen degrees, clockwise from 3 o'clock
NEEDLE_DEG = 302   # wrench needle points up-right, just short of the red zone


def hex_points(r, cx=C, cy=C):
    return [(cx + r * math.cos(math.radians(a)), cy + r * math.sin(math.radians(a))) for a in range(-90, 270, 60)]


def wrench_shape():
    """Wrench needle in local units along +x: returns (handle polygon, head centre, head r, notch polygon)."""
    hw, head_x, head_r = 5.8, 45, 14
    handle = [(0, -hw), (head_x, -hw), (head_x, hw), (0, hw)]
    notch = [(head_x + 2, -5.4), (head_x + head_r + 2, -5.4), (head_x + head_r + 2, 5.4), (head_x + 2, 5.4)]
    return handle, head_x, head_r, notch


def rot(pts, deg, cx=C, cy=C):
    a = math.radians(deg)
    return [(cx + x * math.cos(a) - y * math.sin(a), cy + x * math.sin(a) + y * math.cos(a)) for x, y in pts]


# ---------------- PNG / ICO ----------------
def render(size, ticks=True):
    S = 8 if size <= 64 else 4
    W = 256 * S
    im = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    s = lambda pts: [(x * S, y * S) for x, y in pts]
    box = lambda r: [(C - r) * S, (C - r) * S, (C + r) * S, (C + r) * S]

    # nut: light top-left, darker bottom-right, thin dark rim
    d.polygon(s(hex_points(HEX_R)), fill=STEEL_EDGE)
    d.polygon(s(hex_points(HEX_R - 4)), fill=STEEL_DARK)
    top = hex_points(HEX_R - 4)
    d.polygon(s([top[4], top[5], top[0], top[1], (C, C)]), fill=STEEL_LIGHT)   # upper faces catch the light
    d.polygon(s(hex_points(HEX_R - 14)), fill="#B4B7BE")
    # washer + face
    d.ellipse(box(FACE_R + WASHER_W), fill=WASHER)
    d.ellipse(box(FACE_R), fill=FACE)
    # arc: orange then red line
    d.arc(box(ARC_R + ARC_W / 2), ARC_START, RED_FROM, fill=ORANGE, width=ARC_W * S)
    d.arc(box(ARC_R + ARC_W / 2), RED_FROM, ARC_END, fill=RED, width=ARC_W * S)
    if ticks:
        for i in range(10):
            a = math.radians(ARC_START + 270 * i / 9)
            r0, r1 = ARC_R - 22, ARC_R - 12
            d.line([((C + r0 * math.cos(a)) * S, (C + r0 * math.sin(a)) * S), ((C + r1 * math.cos(a)) * S, (C + r1 * math.sin(a)) * S)], fill=TICK, width=int(3.2 * S))
    # wrench needle on its own layer, so the open jaw shows the dial behind it
    layer = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    w = ImageDraw.Draw(layer)
    handle, head_x, head_r, notch = wrench_shape()
    w.polygon(s(rot(handle, NEEDLE_DEG)), fill=ORANGE)
    hx, hy = rot([(head_x, 0)], NEEDLE_DEG)[0]
    w.ellipse([(hx - head_r) * S, (hy - head_r) * S, (hx + head_r) * S, (hy + head_r) * S], fill=ORANGE, outline=FACE, width=int(2.2 * S))
    w.polygon(s(rot(notch, NEEDLE_DEG)), fill=(0, 0, 0, 0))
    w.ellipse(box(12), fill=ORANGE)
    w.ellipse(box(5.5), fill=STEEL_LIGHT)
    im = Image.alpha_composite(im, layer)
    return im.resize((size, size), Image.LANCZOS)


# ---------------- SVG ----------------
def svg():
    def pts(p): return " ".join(f"{x:.1f},{y:.1f}" for x, y in p)
    def arc(r, a0, a1, col):
        x0, y0 = C + r * math.cos(math.radians(a0)), C + r * math.sin(math.radians(a0))
        x1, y1 = C + r * math.cos(math.radians(a1)), C + r * math.sin(math.radians(a1))
        big = 1 if (a1 - a0) % 360 > 180 else 0
        return f'<path d="M{x0:.1f} {y0:.1f}A{r} {r} 0 {big} 1 {x1:.1f} {y1:.1f}" fill="none" stroke="{col}" stroke-width="{ARC_W}"/>'
    top = hex_points(HEX_R - 4)
    handle, head_x, head_r, notch = wrench_shape()
    hx, hy = rot([(head_x, 0)], NEEDLE_DEG)[0]
    ticks = ""
    for i in range(10):
        a = math.radians(ARC_START + 270 * i / 9)
        r0, r1 = ARC_R - 22, ARC_R - 12
        ticks += f'<line x1="{C + r0 * math.cos(a):.1f}" y1="{C + r0 * math.sin(a):.1f}" x2="{C + r1 * math.cos(a):.1f}" y2="{C + r1 * math.sin(a):.1f}"/>'
    r = ARC_R + ARC_W / 2
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256">
<polygon points="{pts(hex_points(HEX_R))}" fill="{STEEL_EDGE}"/>
<polygon points="{pts(hex_points(HEX_R - 4))}" fill="{STEEL_DARK}"/>
<polygon points="{pts([top[4], top[5], top[0], top[1], (C, C)])}" fill="{STEEL_LIGHT}"/>
<polygon points="{pts(hex_points(HEX_R - 14))}" fill="#B4B7BE"/>
<circle cx="{C}" cy="{C}" r="{FACE_R + WASHER_W}" fill="{WASHER}"/>
<circle cx="{C}" cy="{C}" r="{FACE_R}" fill="{FACE}"/>
{arc(r - ARC_W / 2, ARC_START, RED_FROM, ORANGE)}
{arc(r - ARC_W / 2, RED_FROM, ARC_END, RED)}
<g stroke="{TICK}" stroke-width="3.2" stroke-linecap="butt">{ticks}</g>
<mask id="jaw"><rect width="256" height="256" fill="#fff"/><polygon points="{pts(rot(notch, NEEDLE_DEG))}" fill="#000"/></mask>
<g mask="url(#jaw)"><polygon points="{pts(rot(handle, NEEDLE_DEG))}" fill="{ORANGE}"/>
<circle cx="{hx:.1f}" cy="{hy:.1f}" r="{head_r}" fill="{ORANGE}" stroke="{FACE}" stroke-width="2.2"/></g>
<circle cx="{C}" cy="{C}" r="12" fill="{ORANGE}"/>
<circle cx="{C}" cy="{C}" r="5.5" fill="{STEEL_LIGHT}"/>
</svg>
'''


if __name__ == "__main__":
    open("pitstop-logo.svg", "w", encoding="utf-8").write(svg())
    big = render(1024)
    big.save("pitstop-logo-flat-1024.png")
    sizes = [16, 24, 32, 48, 64, 128, 256]
    imgs = {n: render(n, ticks=n >= 48) for n in sizes}
    imgs[256].save("pitstop.ico", sizes=[(n, n) for n in sizes], append_images=[imgs[n] for n in sizes if n != 256])
    for n in (16, 32, 48): imgs[n].save(f"pitstop-{n}.png")
    print("made svg, png, ico")
