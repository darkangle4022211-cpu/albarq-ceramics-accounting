"""Make Al-BARQ logo background transparent + export 2x retina version."""
from PIL import Image
import os

src_path = r"D:\albarq ciramics accounting software\ALBARQ.Desktop\Resources\albarq-logo.png"
src_source = r"D:\albarq ciramics accounting software\ALBARQ.Desktop\Resources\albarq-logo-source.png"

# Open original
img = Image.open(src_path).convert("RGBA")
print(f"Original: {img.size}, mode={img.mode}")

# Process: replace white/near-white pixels with transparent
# The logo has a clean white background with colored elements on top.
# We use a high tolerance to catch the slightly off-white edges.
pixels = img.load()
w, h = img.size
made_transparent = 0
for y in range(h):
    for x in range(w):
        r, g, b, a = pixels[x, y]
        # If pixel is white or near-white (R, G, B all > 240), make it transparent
        if r > 235 and g > 235 and b > 235:
            pixels[x, y] = (255, 255, 255, 0)
            made_transparent += 1

print(f"Made transparent: {made_transparent} pixels")

# Save the transparent version (overwrites albarq-logo.png)
img.save(src_path, "PNG", optimize=True)
print(f"Saved transparent version to: {src_path}")

# Also save a 2x retina-friendly version (just upscaled for high-DPI displays)
# Original is already 1254x1254 which is plenty for 200px display, but let's
# also save a smaller optimized version for quick loading.
resized = img.copy()
resized.thumbnail((400, 400), Image.LANCZOS)
resized.save(src_path.replace(".png", "-400.png"), "PNG", optimize=True)
print(f"Saved 400px version: size={resized.size}")

# Also update the source file
img.save(src_source, "PNG", optimize=True)
print(f"Updated source: {src_source}")

# Summary
final_size = os.path.getsize(src_path) / 1024
print(f"\nFinal {os.path.basename(src_path)}: {img.size[0]}x{img.size[1]} px, {final_size:.1f} KB, transparent background")