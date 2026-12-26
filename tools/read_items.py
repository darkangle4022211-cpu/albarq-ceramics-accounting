import sqlite3, hashlib, os, sys

salt = open(r'C:\Users\9.CO\AppData\Local\ALBARQ\.db-salt','rb').read()
machine = os.environ.get('COMPUTERNAME', '')
user = os.environ.get('USERNAME', '')
material = f'ALBARQ-DB-v1|{machine}|{user}'.encode('utf-8')
key = hashlib.pbkdf2_hmac('sha256', material, salt, 100000, dklen=32)
passphrase = "x'" + key.hex() + "'"

conn = sqlite3.connect(r'C:\Users\9.CO\AppData\Local\ALBARQ\albarq.db')
conn.row_factory = sqlite3.Row
cur = conn.cursor()
cur.execute("PRAGMA key = " + repr(passphrase) + ";")
cur.execute("PRAGMA cipher_compatibility = 4;")

print("=== business_units ===")
cur.execute("SELECT id, name, is_active FROM business_units")
for r in cur.fetchall():
    print(dict(r))

print("\n=== items (all, regardless of business) ===")
cur.execute("SELECT id, name, business_unit_id, is_active, stock_qty_a, stock_qty_b, sku, color FROM items ORDER BY id")
for r in cur.fetchall():
    print(dict(r))

print("\n=== purchases (last 10) ===")
cur.execute("SELECT id, bill_number, business_unit_id, supplier_name, grand_total, status_id FROM purchases ORDER BY id DESC LIMIT 10")
for r in cur.fetchall():
    print(dict(r))

print("\n=== purchase_items (last 20) ===")
cur.execute("SELECT id, purchase_id, item_id, item_name, grade_id, quantity, damaged_qty, unit, purchase_rate FROM purchase_items ORDER BY id DESC LIMIT 20")
for r in cur.fetchall():
    print(dict(r))
