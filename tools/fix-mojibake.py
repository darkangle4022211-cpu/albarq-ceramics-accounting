# -*- coding: utf-8 -*-
"""Replace mojibake characters in XAML files with plain text labels."""
import os

# Files to fix
files = [
    r"D:\albarq ciramics accounting software\ALBARQ.Desktop\Views\QuickReceiveStockView.xaml",
    r"D:\albarq ciramics accounting software\ALBARQ.Desktop\Views\ItemFormView.xaml",
]

# The mojibake chars are UTF-8 emoji bytes interpreted as Windows-1252:
# F0 9F 93 A6 (UTF-8 for [PACKAGE]) becomes U+00F0 U+0178 U+201C U+00A6 in Windows-1252
# Use Unicode escapes to be safe
MOJIBAKE_MAP = {
    '\u00F0\u0178\u201C\u00A6': '[PACKAGE]',    # 📦
    '\u00F0\u0178\u201D': '[BOOKMARK]',         # 🔖 (close-quote variant)
    '\u00F0\u0178\u201C\u2753': '[MEMO]',       # 📝 (variants)
    '\u00F0\u0178\u201C\u201D': '[REFRESH]',    # 🔄
    '\u00F0\u0178\u201C\u2020': '[NEW]',        # 🆕 (alt)
    '\u00F0\u0178\u201C\u2021': '[NEW]',        # 🆕
    '\u00F0\u0178\u201C\u02BC_': '[SAVE]',      # 💾
    '\u00F0\u0178\u201C\u2019\u005F': '[SAVE]', # 💾 (alt)
    '\u00F0\u0178\u201C\u02BC': '[SAVE]',       # 💾 (alt)
    '\u00F0\u0178\u201C\u201D\u2014': '[TRASH]', # 🗑
    '\u00F0\u0178\u201C\u201D\u2013': '[TRASH]', # 🗑
    '\u00F0\u017B': '[TRASH]',                  # 🗑 (alt)
    '\u00F0\u0178\u201C': '[EMOJI]',            # generic
    '\u00F0\u0178\u201C?': '[MEMO]',            # 📝
    '\u00F0\u0178\u201C+': '[NEW]',             # 🆕
}

# Read & replace
for path in files:
    with open(path, 'r', encoding='utf-8-sig') as f:
        text = f.read()

    original = text
    replacements = []
    for mojibake, replacement in MOJIBAKE_MAP.items():
        if mojibake in text:
            count = text.count(mojibake)
            text = text.replace(mojibake, replacement)
            replacements.append((mojibake, replacement, count))

    if text != original:
        with open(path, 'w', encoding='utf-8-sig') as f:
            f.write(text)
        print(f"\n{path}:")
        for m, r, c in replacements:
            print(f"  U+{ord(m[0]):04X}... -> '{r}' ({c}x)")
    else:
        print(f"\n{path}: no mojibake found")

print("\nDone.")