"""
OngekiDX Unity 5.6 PC -> Android Asset & Shader Converter.
Strictly READ-ONLY on the source PC mu3_Data directory. Writes converted Android assets to output directory.

Key conversions:
1. Shader objects: converts Unity 5.6 platform 15 (OpenGL Core GLSL 150/420)
   subprograms to platform 9 (OpenGL ES 3.0 GLSL 300 es / 310 es).
2. globalgamemanagers: switches GraphicsAPIs -> [11] (GLES3), sets Portrait
   orientation, sets productName, registers OngekiAndroidShim.dll in MonoManager.
3. Optional Texture2D transcoding (BC7/DXT1/DXT5 -> RGBA32) if needed.
"""
import argparse
import os
import re
import struct
import sys
import time
import lz4.block
import UnityPy
from UnityPy.enums import BuildTarget

RE_VERSION_150 = re.compile(r'#version\s+(?:150|330|400|410)[^\r\n]*')
RE_VERSION_420 = re.compile(r'#version\s+(?:420|430|440|450)[^\r\n]*')
RE_STRIP_EXT = re.compile(
    r'#extension\s+GL_ARB_(?:explicit_attrib_location|shader_bit_encoding|shading_language_420pack|shader_storage_buffer_object|gpu_shader5|texture_gather|derivative_control)[^\r\n]*\r?\n?'
)
# In GLSL ES 3.00, integer/float precision defaults must be declared in fragment shaders
# and vertex shaders accept precision statements too.


def translate_glcore_to_gles3(code: str) -> tuple[str, int]:
    """Translate HLSLcc GLCore GLSL to GLES 3.00/3.10. Returns (new_code, new_ptype)."""
    is_es31 = bool(RE_VERSION_420.search(code))
    if is_es31:
        code = RE_VERSION_420.sub('#version 310 es\nprecision highp float;\nprecision highp int;', code)
        new_ptype = 4  # kShaderGpuProgramGLES31AEP / GLES3
    else:
        code = RE_VERSION_150.sub('#version 300 es\nprecision highp float;\nprecision highp int;', code)
        new_ptype = 4  # kShaderGpuProgramGLES3

    code = RE_STRIP_EXT.sub('', code)

    # Fix any GLCore-specific layout(binding = ...) on samplers if present in ES 3.00
    if not is_es31:
        code = re.sub(r'layout\s*\(\s*binding\s*=\s*\d+\s*\)\s*', '', code)

    # Ensure shadow/depth samplers have precision in ES 3.00
    code = code.replace('uniform sampler2DShadow ', 'uniform highp sampler2DShadow ')
    code = code.replace('uniform sampler3D ', 'uniform highp sampler3D ')
    code = code.replace('uniform sampler2DArray ', 'uniform highp sampler2DArray ')
    code = code.replace('uniform samplerCube ', 'uniform highp samplerCube ')
    # Fix hardcoded Direct3D GrabPass Y-flip in MU3/UI/Blur (OpenGL ES _GrabTex0 is already right-side-up!)
    if '_GrabTex0' in code and 'u_xlat0.z = (-u_xlat0.y) + 1.0;' in code:
        code = code.replace('u_xlat0.z = (-u_xlat0.y) + 1.0;', 'u_xlat0.z = u_xlat0.y;         ')
    # Fix hardcoded UV Y-flip in Sprites/YUVDither (UserPlate top/bottom nameplate banner)
    if 'vec4(1.0, -1.0, 0.5, -0.5) + vec4(0.0, 1.0, 0.0, 0.5)' in code:
        code = code.replace(
            'vec4(1.0, -1.0, 0.5, -0.5) + vec4(0.0, 1.0, 0.0, 0.5)',
            'vec4(1.0,  1.0, 0.5,  0.5) + vec4(0.0, 0.0, 0.0, 0.0)')

    return code, new_ptype


def convert_glcore_blob_to_gles3(dec: bytes) -> bytes:
    """Convert decompressed Unity 5.6 plat=15 subprogram blob into plat=9 (GLES3) blob."""
    num_sub = struct.unpack_from('<I', dec, 0)[0]
    new_subs = []

    for si in range(num_sub):
        soff, slen = struct.unpack_from('<II', dec, 4 + si * 8)
        sub = dec[soff:soff + slen]
        pos = 0
        ver, ptype, s1, s2, s3, s4 = struct.unpack_from('<6I', sub, pos)
        pos += 24

        kw_start = pos
        kw_cnt = struct.unpack_from('<I', sub, pos)[0]
        pos += 4
        for _ in range(kw_cnt):
            l = struct.unpack_from('<I', sub, pos)[0]
            pos += 4 + ((l + 3) & ~3)
        kw_bytes = sub[kw_start:pos]

        code_len = struct.unpack_from('<I', sub, pos)[0]
        pos += 4
        code_raw = sub[pos:pos + code_len]
        pos += (code_len + 3) & ~3
        tail = sub[pos:]

        code_str = code_raw.decode('utf-8', errors='ignore')
        new_code_str, new_ptype = translate_glcore_to_gles3(code_str)
        new_code_bytes = new_code_str.encode('utf-8')
        pad_len = (-len(new_code_bytes)) & 3

        out = bytearray()
        out += struct.pack('<6I', ver, new_ptype, s1, s2, s3, s4)
        out += kw_bytes
        out += struct.pack('<I', len(new_code_bytes))
        out += new_code_bytes
        if pad_len:
            out += b'\x00' * pad_len
        out += tail
        # Ensure 4-byte aligned subprogram
        if len(out) & 3:
            out += b'\x00' * (4 - (len(out) & 3))
        new_subs.append(bytes(out))

    # Build table + body
    header_size = 4 + num_sub * 8
    table = bytearray(struct.pack('<I', num_sub))
    body = bytearray()
    cur_off = header_size
    for sb in new_subs:
        table += struct.pack('<II', cur_off, len(sb))
        body += sb
        cur_off += len(sb)
    return bytes(table + body)


def patch_parsed_form_for_gles3(pf: dict):
    """Rewrite m_ParsedForm subprogram entries from GLCore (6/7/8) to GLES3 (4) across tiers 0/1/2."""
    import copy
    for subshader in pf.get('m_SubShaders', []):
        for p in subshader.get('m_Passes', []):
            for prog_key in ('progVertex', 'progFragment', 'progGeometry', 'progHull', 'progDomain'):
                prog = p.get(prog_key)
                if not prog or 'm_SubPrograms' not in prog:
                    continue
                old_subs = prog['m_SubPrograms']
                glcore_subs = [s for s in old_subs if s.get('m_GpuProgramType') in (6, 7, 8)]
                if not glcore_subs:
                    continue
                # Deduplicate by (m_BlobIndex, tuple(m_KeywordIndices)) and emit tiers 0, 1, 2 for Android GLES3 (4)
                seen = set()
                new_subs = []
                for s in glcore_subs:
                    sig = (s.get('m_BlobIndex', 0), tuple(s.get('m_KeywordIndices', [])))
                    if sig in seen:
                        continue
                    seen.add(sig)
                    for tier in (0, 1, 2):
                        ns = copy.deepcopy(s)
                        ns['m_GpuProgramType'] = 4
                        ns['m_ShaderHardwareTier'] = tier
                        new_subs.append(ns)
                prog['m_SubPrograms'] = new_subs


def convert_shader_object(obj) -> bool:
    tree = obj.read_typetree()
    platforms = tree.get('platforms', [])
    if 9 in platforms:
        return False
    if 15 not in platforms:
        return False

    idx = platforms.index(15)
    offsets = tree['offsets']
    clens = tree['compressedLengths']
    dlens = tree['decompressedLengths']
    blob = bytes(tree['compressedBlob'])

    off, clen, dlen = offsets[idx], clens[idx], dlens[idx]
    dec = lz4.block.decompress(blob[off:off + clen], uncompressed_size=dlen)
    new_dec = convert_glcore_blob_to_gles3(dec)
    new_comp = lz4.block.compress(new_dec, mode='default', store_size=False)

    # Replace platform list with ONLY [9] (GLES3) AND update m_ParsedForm subprograms -> GpuProgramType 4!
    tree['platforms'] = [9]
    tree['offsets'] = [0]
    tree['compressedLengths'] = [len(new_comp)]
    tree['decompressedLengths'] = [len(new_dec)]
    tree['compressedBlob'] = list(new_comp)
    if 'm_ParsedForm' in tree and isinstance(tree['m_ParsedForm'], dict):
        patch_parsed_form_for_gles3(tree['m_ParsedForm'])

    obj.save_typetree(tree)
    return True


def patch_globalgamemanagers(env, use_obb: bool = True):
    import zipfile
    base_apk = os.environ.get('ONGEKI_BASE_APK', os.path.join(os.path.dirname(os.path.abspath(__file__)), 'build', 'base_unity567_android.apk'))
    android_ps_raw = None
    with zipfile.ZipFile(base_apk, 'r') as zin:
        ea = UnityPy.load(zin.read('assets/bin/Data/globalgamemanagers'))
        for ao in ea.objects:
            if ao.type.name == 'PlayerSettings':
                at = ao.read_typetree()
                at['m_MobileMTRendering'] = True
                at['gpuSkinning'] = True
                ao.save_typetree(at)
                ea2 = UnityPy.load(ea.file.save())
                for ao2 in ea2.objects:
                    if ao2.type.name == 'PlayerSettings':
                        android_ps_raw = ao2.get_raw_data()
                        break
                break

    for obj in env.objects:
        tname = obj.type.name
        if tname == 'BuildSettings':
            t = obj.read_typetree()
            t['m_GraphicsAPIs'] = [11]  # OpenGLES3 only
            t['m_Version'] = '5.6.7f1'
            t['isDebugBuild'] = False
            obj.save_typetree(t)
            print('  Patched BuildSettings: m_GraphicsAPIs=[11], m_Version=5.6.7f1')
        elif tname == 'PlayerSettings':
            if android_ps_raw is not None:
                obj.set_raw_data(android_ps_raw)
                print(f'  Copied patched Android 5.6.7f1 PlayerSettings (MT=True, gpuSkinning=True, {len(android_ps_raw)} bytes)')
        elif tname == 'AudioManager':
            t = obj.read_typetree()
            t['m_DisableAudio'] = False
            t['m_SampleRate'] = 48000
            t['m_DSPBufferSize'] = 512
            t['m_RealVoiceCount'] = 32
            obj.save_typetree(t)
            print('  Patched AudioManager: m_DisableAudio=False, 48000Hz, DSP=512 (Low Latency + Glitch-Free)')
        elif tname == 'QualitySettings':
            t = obj.read_typetree()
            for q in t.get('m_QualitySettings', []):
                q['antiAliasing'] = 0
                q['shadows'] = 0
                q['shadowCascades'] = 0
                q['vSyncCount'] = 0
            obj.save_typetree(t)
            print('  Patched QualitySettings: aa=0, shadows=0, cascades=0, vsync=0')
        elif tname == 'MonoManager':
            t = obj.read_typetree()
            asms = list(t.get('m_AssemblyNames', []))
            if 'OngekiAndroidShim.dll' not in asms:
                asms.append('OngekiAndroidShim.dll')
            t['m_AssemblyNames'] = asms
            obj.save_typetree(t)
            print('  Patched MonoManager:', asms)


def process_file(src_path: str, dst_path: str, is_ggm: bool = False, convert_textures: bool = False) -> tuple[int, int]:
    env = UnityPy.load(src_path)
    sh_count = 0
    tex_count = 0
    src_dir = os.path.dirname(src_path)
    ress_cache = {}

    if is_ggm:
        patch_globalgamemanagers(env)

    for obj in env.objects:
        if obj.type.name == 'Shader':
            if convert_shader_object(obj):
                sh_count += 1
        elif obj.type.name == 'Font':
            # Unity 5.6.7f1 expects 1 extra trailing byte (m_UseLegacyBoundsCalculation) vs 5.6.4f1.
            # MUST be 0x00 (False) to match Unity 5.6.4f1 modern bounds; 0x01 shifts all text downward!
            raw = obj.get_raw_data()
            if len(raw) % 4 == 0:
                obj.set_raw_data(raw + b'\x00')
        elif obj.type.name == 'PreloadData':
            # Keep PreloadData clean so LoadLevelOperation never stalls on cross-file preloads
            t = obj.read_typetree()
            if t.get('m_Assets'):
                t['m_Assets'] = []
                obj.save_typetree(t)
        elif obj.type.name in ('Texture2D', 'Cubemap'):
            # Inline external .resS bytes verbatim into 'image data' (zero re-encoding, lossless)
            # to completely eliminate Unity 5.6 Android OBB AsyncUploadManager 0.900 deadlocks!
            t = obj.read_typetree()
            sd = t.get('m_StreamData')
            if isinstance(sd, dict) and sd.get('size', 0) > 0 and sd.get('path'):
                rp = os.path.basename(sd['path'])
                if rp not in ress_cache:
                    full_rp = os.path.join(src_dir, rp)
                    ress_cache[rp] = open(full_rp, 'rb').read() if os.path.exists(full_rp) else None
                buf = ress_cache[rp]
                if buf is not None:
                    off = sd['offset']
                    sz = sd['size']
                    t['image data'] = buf[off:off + sz]
                    t['m_StreamData'] = {'offset': 0, 'size': 0, 'path': ''}
                    obj.save_typetree(t)
                    tex_count += 1
            elif convert_textures and obj.type.name == 'Texture2D':
                fmt = t.get('m_TextureFormat', 0)
                if fmt in (10, 12, 25):
                    try:
                        data = obj.read()
                        img = data.image
                        from UnityPy.enums import TextureFormat
                        data.set_image(img, target_format=TextureFormat.RGBA32)
                        data.save()
                        tex_count += 1
                    except Exception as e:
                        print(f'    WARN tex {obj.path_id}: {e}')

    # Patch target platform & Unity version in serialized file header -> Android (13), 5.6.7f1
    for sf in env.files.values():
        if hasattr(sf, 'header'):
            sf._m_target_platform = 13
            sf.target_platform = BuildTarget.Android
            sf.unity_version = '5.6.7f1'
            os.makedirs(os.path.dirname(dst_path), exist_ok=True)
            with open(dst_path, 'wb') as f:
                f.write(sf.save())
            break

    return sh_count, tex_count


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--src', default=os.path.join(os.environ.get('ONGEKI_PC_DIR', '.'), 'mu3_Data'))
    ap.add_argument('--dst', default=os.path.join(os.path.dirname(os.path.abspath(__file__)), 'build', 'converted_data'))
    ap.add_argument('--max-level', type=int, default=18, help='Max scene index to convert (18=all core scenes, 104=all scenes+stages)')
    ap.add_argument('--convert-textures', action='store_true', help='Convert DXT/BC7 textures to RGBA32')
    args = ap.parse_args()

    t0 = time.time()
    os.makedirs(args.dst, exist_ok=True)

    targets = [
        ('globalgamemanagers', True),
        ('globalgamemanagers.assets', False),
        ('resources.assets', False),
    ]
    for i in range(args.max_level + 1):
        for name in (f'level{i}', f'sharedassets{i}.assets'):
            if os.path.exists(os.path.join(args.src, name)):
                targets.append((name, False))

    total_sh = 0
    total_tex = 0
    for idx, (fname, is_ggm) in enumerate(targets, 1):
        src_p = os.path.join(args.src, fname)
        dst_p = os.path.join(args.dst, fname)
        if not os.path.exists(src_p):
            continue
        sh, tx = process_file(src_p, dst_p, is_ggm=is_ggm, convert_textures=args.convert_textures)
        total_sh += sh
        total_tex += tx
        if sh > 0 or tx > 0 or is_ggm or idx % 10 == 0:
            print(f'[{idx}/{len(targets)}] {fname}: shaders={sh}, textures={tx}')

    print(f'Done in {time.time()-t0:.1f}s! Total shaders converted: {total_sh}, textures converted: {total_tex}')
    try:
        import prune_giant_shaders
        prune_giant_shaders.main()
    except Exception as ex:
        print('Optional giant shader prune skipped:', ex)


if __name__ == '__main__':
    main()
