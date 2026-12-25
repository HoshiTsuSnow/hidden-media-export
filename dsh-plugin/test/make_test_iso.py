import os, struct, sys

SECTOR = 2048
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'test-hidden.iso')

def le32(v): return struct.pack('<I', v)
def be32(v): return struct.pack('>I', v)
def both32(v): return le32(v) + be32(v)
def le16(v): return struct.pack('<H', v)
def be16(v): return struct.pack('>H', v)
def both16(v): return le16(v) + be16(v)

DATE7 = bytes([124, 1, 2, 3, 4, 5, 0])  # 2024-01-02 03:04:05 GMT+0

def dirrec(extent, size, flags, name_bytes):
    n = len(name_bytes)
    length = 33 + n
    if length % 2:
        length += 1
    b = bytearray(length)
    b[0] = length
    b[1] = 0
    b[2:10] = both32(extent)
    b[10:18] = both32(size)
    b[18:25] = DATE7
    b[25] = flags
    b[26] = 0
    b[27] = 0
    b[28:32] = both16(1)
    b[32] = n
    b[33:33 + n] = name_bytes
    return bytes(b)

def build_dir(extent, parent_extent, children):
    b = bytearray()
    b += dirrec(extent, SECTOR, 0x02, b'\x00')
    b += dirrec(parent_extent, SECTOR, 0x02, b'\x01')
    for c in children:
        b += dirrec(c['extent'], c['size'], c['flags'], c['name'])
    if len(b) > SECTOR:
        raise SystemExit('directory too big')
    return bytes(b) + b'\x00' * (SECTOR - len(b))

def pvd(sector, svd=False, root_extent=20, volume_space=900):
    d = bytearray(SECTOR)
    d[0] = 2 if svd else 1
    d[1:6] = b'CD001'
    d[6] = 1
    d[7] = 0
    if svd:
        d[8:40] = 'Joliet'.encode('utf-16-be').ljust(32, b'\x00')[:32]
        d[40:72] = 'TEST HIDDEN DISC'.encode('utf-16-be').ljust(32, b'\x00')[:32]
        d[88:91] = b'%/E'
    else:
        d[8:40] = b' ' * 32
        d[40:72] = b'TEST HIDDEN DISC'.ljust(32)[:32]
    d[80:88] = both32(volume_space)
    d[120:124] = both16(1)
    d[124:128] = both16(1)
    d[128:132] = both16(SECTOR)
    d[132:140] = both32(0)
    d[140:144] = le32(0)
    d[144:148] = le32(0)
    d[148:152] = be32(0)
    d[152:156] = be32(0)
    root = dirrec(root_extent, SECTOR, 0x02, b'\x00' if not svd else b'\x00')
    d[156:156 + len(root)] = root
    # volume set / publisher / preparer / application ids
    for start, size in ((190, 128), (318, 128), (446, 128), (574, 128)):
        d[start:start + size] = b' ' * size
    for start, size in ((702, 37), (739, 37), (776, 37)):
        d[start:start + size] = b'\x00' * size
    for start in (813, 830, 847, 864):
        d[start:start + 17] = bytes([124, 1, 2, 3, 4, 5, 0, 0]) + b'\x00' * 9
    d[881] = 1
    return bytes(d)

def main():
    joliet_stub = b'\x00' * SECTOR
    media_a = open(os.path.join(os.path.dirname(OUT), '..', '..', 'cdscan', 'extracted', '突发事件急救自救互救宣教片-第一现场(上).mp4'), 'rb') if False else None
    # media A: patched head of the real video so the probe can validate plaintext
    src = r'C:\Users\Administrator\Documents\deepseek-harness\default-workspace\cdscan\extracted\突发事件急救自救互救宣教片-第一现场(上).mp4'
    with open(src, 'rb') as f:
        head = bytearray(f.read(950000))
    mdat_off = 912632
    new_size = len(head) - mdat_off
    head[mdat_off:mdat_off + 4] = b'\x00\x00\x00\x01'
    head[mdat_off + 4:mdat_off + 8] = b'mdat'
    head[mdat_off + 8:mdat_off + 16] = struct.pack('>Q', new_size)
    media_a = bytes(head)

    media_b = bytes((i * 37 + 11) % 256 for i in range(307200))
    media_c = bytes((i * 91 + 5) % 256 for i in range(50000))

    primary_root = build_dir(20, 20, [
        {'extent': 30, 'size': SECTOR, 'flags': 0x02, 'name': b'VAULT'},
        {'extent': 600, 'size': len(media_b), 'flags': 0x00, 'name': b'SAMPLE.MP4;1'},
        {'extent': 800, 'size': len(media_c), 'flags': 0x01, 'name': b'BONUS.MP4;1'},
    ])
    vault = build_dir(30, 20, [
        {'extent': 100, 'size': len(media_a), 'flags': 0x00, 'name': 'ZAUP015-秘密视频.MP4;1'.encode('gbk')},
    ])
    joliet_root = build_dir(21, 21, [
        {'extent': 40, 'size': SECTOR, 'flags': 0x00, 'name': 'VAULT'.encode('utf-16-be')},
        {'extent': 600, 'size': len(media_b), 'flags': 0x00, 'name': ('SAMPLE.MP4;1').encode('utf-16-be')},
        {'extent': 800, 'size': len(media_c), 'flags': 0x01, 'name': ('BONUS.MP4;1').encode('utf-16-be')},
    ])

    total = 900
    img = bytearray(total * SECTOR)
    def put(sector, data):
        img[sector * SECTOR: sector * SECTOR + len(data)] = data

    put(16, pvd(16, False, 20, total))
    put(17, pvd(17, True, 21, total))
    term = bytearray(SECTOR); term[0] = 255; term[1:6] = b'CD001'; term[6] = 1
    put(18, bytes(term))
    put(20, primary_root)
    put(21, joliet_root)
    put(30, vault)
    put(40, joliet_stub)
    put(100, media_a)
    put(600, media_b)
    put(800, media_c)

    with open(OUT, 'wb') as f:
        f.write(img)
    print('wrote', OUT, total * SECTOR, 'bytes')
    print('media A', len(media_a), 'media B', len(media_b), 'media C', len(media_c))

main()
