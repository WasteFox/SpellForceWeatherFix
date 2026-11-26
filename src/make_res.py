# Erzeugt app.res (Win32-Ressource mit dem Manifest, Typ 24 / ID 1) aus app.manifest – nur für den Bau mit Mono-mcs nötig.
import struct
man = open('app.manifest', 'rb').read()
def entry(typ, name, data, lang):
    return (struct.pack('<IIHHHHIHHII', len(data), 32, 0xFFFF, typ, 0xFFFF, name, 0, 0x1030, lang, 0, 0)
            + data + b'\0' * ((-len(data)) % 4))
res = struct.pack('<IIHHHHIHHII', 0, 32, 0xFFFF, 0, 0xFFFF, 0, 0, 0, 0, 0, 0) + entry(24, 1, man, 0x409)
open('app.res', 'wb').write(res)
