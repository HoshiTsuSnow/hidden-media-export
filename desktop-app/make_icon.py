from PIL import Image, ImageDraw

S = 1024  # supersampled canvas


def draw(size):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    u = S / 36.0  # design units match the 36x36 plugin icon

    def circle(cx, cy, r, color, w):
        d.ellipse([(cx - r) * u, (cy - r) * u, (cx + r) * u, (cy + r) * u], outline=color, width=int(w * u))

    blue = (37, 99, 235, 255)
    light = (147, 180, 246, 255)
    green = (22, 163, 74, 255)

    circle(13, 18, 9, blue, 2.6)
    circle(13, 18, 3, blue, 2.6)
    # dashed arc top-right of the disc
    d.arc([(13 - 9) * u, (18 - 9) * u, (13 + 9) * u, (18 + 9) * u], start=-72, end=-20, fill=light, width=int(2.6 * u))
    # export arrow
    d.line([(22.5) * u, 18 * u, 33 * u, 18 * u], fill=green, width=int(2.6 * u))
    d.line([29 * u, 14 * u, 33 * u, 18 * u], fill=green, width=int(2.6 * u))
    d.line([33 * u, 18 * u, 29 * u, 22 * u], fill=green, width=int(2.6 * u))
    return img.resize((size, size), Image.LANCZOS)


sizes = [16, 24, 32, 48, 64, 128, 256]
frames = [draw(s) for s in sizes]
frames[-1].save(r"C:\Users\Administrator\Documents\deepseek-harness\default-workspace\desktop-app\icon.ico",
                format="ICO", sizes=[(s, s) for s in sizes])
print("icon written", sizes)
