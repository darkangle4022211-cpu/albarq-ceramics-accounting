"""Crop + save the logo in different sections to inspect what's in it."""
from PIL import Image

img = Image.open(r"D:\albarq ciramics accounting software\ALBARQ.Desktop\Resources\albarq-logo.png")
print(f"Logo: {img.size}, mode={img.mode}")

# Save a downscaled preview so we can see what's inside
preview = img.copy()
preview.thumbnail((600, 600), Image.LANCZOS)
preview.save(r"D:\albarq ciramics accounting software\tools\logo-preview.png")

# Crop into 3 vertical sections
w, h = img.size
top = img.crop((0, 0, w, h // 3))
middle = img.crop((0, h // 3, w, 2 * h // 3))
bottom = img.crop((0, 2 * h // 3, w, h))

for name, section in [("top", top), ("middle", middle), ("bottom", bottom)]:
    s = section.copy()
    s.thumbnail((600, 600), Image.LANCZOS)
    s.save(rf"D:\albarq ciramics accounting software\tools\logo-{name}.png")

print("Saved logo-preview.png + logo-top/middle/bottom.png for inspection")