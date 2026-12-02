"""
Build OngekiDX Android APK (~25 MB) + OBB (main.1.com.OngekiDX.obb)
from Unity 5.6.7f1 AndroidPlayer shell + converted Ongeki GLES3 assets +
patched Managed DLLs + NDK-compiled ARMv7 .so libraries.
"""
import argparse
import hashlib
import os
import zipfile

PORT_TOOLS = os.path.dirname(os.path.abspath(__file__))
UNITY_DATA = os.environ.get('UNITY_EDITOR_DATA', r'C:\Program Files\Unity\Editor\Data')
BASE_APK = os.environ.get('ONGEKI_BASE_APK', os.path.join(PORT_TOOLS, 'build', 'base_unity567_android.apk'))
SRC_DATA = os.path.join(os.environ.get('ONGEKI_PC_DIR', '.'), 'mu3_Data')
CONV_DATA = os.path.join(PORT_TOOLS, 'build', 'converted_data')
MANAGED_DIR = os.path.join(PORT_TOOLS, 'build', 'Managed')
LIBS_DIR = os.path.join(PORT_TOOLS, 'build', 'libs', 'armeabi-v7a')
SHELL_DIR = os.path.join(PORT_TOOLS, 'build', 'shell')
MONO_20_DIR = os.path.join(UNITY_DATA, 'Mono', 'lib', 'mono', '2.0')
UNITY_ANDROID_MANAGED = os.path.join(UNITY_DATA, 'PlaybackEngines', 'AndroidPlayer', 'Variations', 'mono', 'Managed')
OUT_DIR = os.path.join(PORT_TOOLS, 'build', 'out')

SETTINGS_XML = '''<?xml version="1.0" encoding="UTF-8"?>
<settings>
  <integer name="splash_mode">0</integer>
  <bool name="useObb">True</bool>
  <bool name="showSplash">False</bool>
</settings>
'''


def compute_unity_obb_md5(obb_path: str) -> str:
    """Matches Unity 5.6 UnityPlayer.a(String): lowercase MD5 of the last min(size, 65558) bytes."""
    sz = os.path.getsize(obb_path)
    skip = sz - min(sz, 65558)
    with open(obb_path, 'rb') as f:
        f.seek(skip)
        data = f.read()
    return hashlib.md5(data).hexdigest().lower()


def build_apk(out_unsigned_apk: str, obb_md5: str = None):
    os.makedirs(os.path.dirname(out_unsigned_apk), exist_ok=True)
    has_shell = os.path.isdir(SHELL_DIR) and os.path.exists(os.path.join(SHELL_DIR, 'AndroidManifest.xml')) and os.path.exists(os.path.join(SHELL_DIR, 'classes.dex'))
    with zipfile.ZipFile(BASE_APK, 'r') as zin, zipfile.ZipFile(out_unsigned_apk, 'w') as zout:
        # 1. Copy base AndroidPlayer shell (lib/armeabi-v7a/lib{main,mono,unity}.so, builtin resources, etc.)
        for item in zin.infolist():
            name = item.filename
            if name.startswith('META-INF/'):
                continue
            if name.startswith('lib/x86/'):
                continue
            if has_shell and (name in ('AndroidManifest.xml', 'classes.dex', 'resources.arsc') or name.startswith('res/')):
                continue
            if name.startswith('assets/bin/Data/Managed/'):
                # Keep only UnityEngine.UI.dll and UnityEngine.Networking.dll from AndroidPlayer
                if name.endswith(('UnityEngine.UI.dll', 'UnityEngine.Networking.dll')):
                    zout.writestr(name, zin.read(name), compress_type=zipfile.ZIP_STORED)
                continue
            if name in (
                'assets/ASSETS_ARE_EXTERNAL.txt',
                'assets/bin/Data/settings.xml',
                'assets/bin/Data/globalgamemanagers',
                'assets/bin/Data/globalgamemanagers.assets',
                'assets/bin/Data/level0',
                'assets/bin/Data/sharedassets0.assets',
            ):
                continue
            # Keep Unity's android resources & .so uncompressed or original
            ctype = zipfile.ZIP_STORED if name.endswith(('.so', '.assets', '.resS', 'resources', 'unity_builtin_extra', '.arsc')) else zipfile.ZIP_DEFLATED
            zout.writestr(name, zin.read(name), compress_type=ctype)

        # 1b. Overlay custom Android shell (SetupActivity + updated AndroidManifest + resources.arsc + res/)
        if has_shell:
            for root, _, files in os.walk(SHELL_DIR):
                for fn in sorted(files):
                    full = os.path.join(root, fn)
                    rel = os.path.relpath(full, SHELL_DIR).replace('\\', '/')
                    ctype = zipfile.ZIP_STORED if rel.endswith(('.arsc', '.png')) else zipfile.ZIP_DEFLATED
                    zout.write(full, rel, compress_type=ctype)
                    print(f'  + shell/{rel}')

        # 2. Write settings.xml with useObb=True and exact OBB tail MD5
        md5_line = f'  <bool name="{obb_md5}">True</bool>\n' if obb_md5 else ''
        settings_xml = (
            '<?xml version="1.0" encoding="UTF-8"?>\n'
            '<settings>\n'
            '  <integer name="splash_mode">0</integer>\n'
            '  <bool name="useObb">True</bool>\n'
            '  <bool name="showSplash">False</bool>\n'
            + md5_line +
            '</settings>\n'
        )
        zout.writestr('assets/bin/Data/settings.xml', settings_xml.encode('utf-8'), compress_type=zipfile.ZIP_DEFLATED)
        if obb_md5:
            print(f'  + settings.xml (useObb=True, obb_md5={obb_md5})')

        # 3. Add optional ARMv7 native .so libraries (if built; all shims are now pure C#)
        if os.path.isdir(LIBS_DIR):
            for fn in sorted(os.listdir(LIBS_DIR)):
                if fn.endswith('.so'):
                    p = os.path.join(LIBS_DIR, fn)
                    zout.write(p, f'lib/armeabi-v7a/{fn}', compress_type=zipfile.ZIP_STORED)
                    print(f'  + lib/armeabi-v7a/{fn}')

        # 4. Add Unity 5.6.7f1 Android UnityEngine.dll + Mono 2.0 Full framework DLLs
        zout.write(os.path.join(UNITY_ANDROID_MANAGED, 'UnityEngine.dll'),
                   'assets/bin/Data/Managed/UnityEngine.dll', compress_type=zipfile.ZIP_STORED)
        for fw in ['mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Xml.dll',
                   'System.Configuration.dll', 'System.Security.dll', 'Mono.Security.dll', 'Mono.Posix.dll']:
            fp = os.path.join(MONO_20_DIR, fw)
            if os.path.exists(fp):
                zout.write(fp, f'assets/bin/Data/Managed/{fw}', compress_type=zipfile.ZIP_STORED)

        # 5. Add our patched game DLLs + OngekiAndroidShim.dll
        for fn in sorted(os.listdir(MANAGED_DIR)):
            if fn.endswith('.dll'):
                zout.write(os.path.join(MANAGED_DIR, fn),
                           f'assets/bin/Data/Managed/{fn}', compress_type=zipfile.ZIP_STORED)
                print(f'  + Managed/{fn}')

        # 6. Add globalgamemanagers + level0 (00_Launcher) into APK (all .resS textures inlined!)
        apk_data_files = [
            ('globalgamemanagers', CONV_DATA),
            ('globalgamemanagers.assets', CONV_DATA),
            ('level0', CONV_DATA),
            ('sharedassets0.assets', CONV_DATA),
        ]
        for fn, folder in apk_data_files:
            fp = os.path.join(folder, fn)
            if os.path.exists(fp):
                zout.write(fp, f'assets/bin/Data/{fn}', compress_type=zipfile.ZIP_STORED)
                print(f'  + Data/{fn}')

    print(f'Built unsigned APK: {out_unsigned_apk} ({os.path.getsize(out_unsigned_apk)/(1024*1024):.1f} MB)')


def build_obb(out_obb: str, max_level: int):
    os.makedirs(os.path.dirname(out_obb), exist_ok=True)
    # Unity Android OBB MUST be ZIP_STORED (uncompressed) so libunity can mmap/seek directly!
    with zipfile.ZipFile(out_obb, 'w', compression=zipfile.ZIP_STORED) as zobb:
        items = [
            ('resources.assets', CONV_DATA),
        ]
        for i in range(1, max_level + 1):
            for fn, folder in [
                (f'level{i}', CONV_DATA),
                (f'sharedassets{i}.assets', CONV_DATA),
            ]:
                if os.path.exists(os.path.join(folder, fn)):
                    items.append((fn, folder))

        for fn, folder in items:
            fp = os.path.join(folder, fn)
            if os.path.exists(fp):
                zobb.write(fp, f'assets/bin/Data/{fn}')
        print(f'Built OBB ({len(items)} files): {out_obb} ({os.path.getsize(out_obb)/(1024*1024):.1f} MB)')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--apk-only', action='store_true')
    ap.add_argument('--max-level', type=int, default=18)
    args = ap.parse_args()

    os.makedirs(OUT_DIR, exist_ok=True)
    obb_path = os.path.join(OUT_DIR, 'main.1.com.OngekiDX.obb')
    if not args.apk_only:
        build_obb(obb_path, args.max_level)
    obb_md5 = compute_unity_obb_md5(obb_path) if os.path.exists(obb_path) else None
    build_apk(os.path.join(OUT_DIR, 'OngekiDX_unsigned.apk'), obb_md5=obb_md5)


if __name__ == '__main__':
    main()
