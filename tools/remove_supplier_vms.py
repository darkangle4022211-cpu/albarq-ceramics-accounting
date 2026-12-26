import re

path = r'D:\albarq ciramics accounting software\ALBARQ.Desktop\ViewModels\OtherViewModels.cs'
with open(path, 'r', encoding='utf-8') as f:
    lines = f.readlines()

# Find the line numbers of the two classes to remove
supplier_list_start = None
supplier_list_end = None
supplier_detail_start = None
supplier_detail_end = None

for i, line in enumerate(lines, start=1):
    if 'public partial class SupplierListViewModel' in line:
        supplier_list_start = i
    elif 'public partial class SupplierDetailViewModel' in line:
        supplier_detail_start = i
    elif 'public partial class StockListViewModel' in line and supplier_list_start and not supplier_list_end:
        # Walk back to find the closing } of SupplierListViewModel
        for j in range(i - 1, supplier_list_start - 1, -1):
            if lines[j - 1].rstrip() == '}':
                supplier_list_end = j
                break

# SupplierDetailViewModel ends at the file's last closing brace
if supplier_detail_start:
    for j in range(len(lines), supplier_detail_start, -1):
        if lines[j - 1].rstrip() == '}':
            supplier_detail_end = j
            break

print(f'SupplierListViewModel: lines {supplier_list_start}-{supplier_list_end}')
print(f'SupplierDetailViewModel: lines {supplier_detail_start}-{supplier_detail_end}')

assert supplier_list_start and supplier_list_end, "Could not find SupplierListViewModel"
assert supplier_detail_start and supplier_detail_end, "Could not find SupplierDetailViewModel"

# Remove SupplierDetailViewModel first (later in file, doesn't shift earlier indices)
new_lines = lines[:supplier_detail_start - 1] + lines[supplier_detail_end:]

# Then remove SupplierListViewModel (earlier in file, but we've already removed the later one)
# Need to recompute? No — SupplierListViewModel is at original lines 703-869, SupplierDetailViewModel at 1743-1886
# Removing 1743-1886 doesn't affect 703-869 since it's a tail-end removal
new_lines2 = new_lines[:supplier_list_start - 1] + new_lines[supplier_list_end:]

with open(path, 'w', encoding='utf-8') as f:
    f.writelines(new_lines2)

print(f'Removed: {supplier_list_end - supplier_list_start + 1} lines (SupplierListViewModel)')
print(f'Removed: {supplier_detail_end - supplier_detail_start + 1} lines (SupplierDetailViewModel)')
print(f'New file length: {len(new_lines2)} lines (was {len(lines)})')
