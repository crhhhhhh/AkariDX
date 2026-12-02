"""
Prune dead shader variants from the 4 giant Unity 5.6 Uber/Standard shaders
in OngekiDX Android converted_data to eliminate 32-bit Shader::Transfer OOM crashes.
Operates ONLY on PortTools/build/converted_data (NEVER touches the source PC game directory).
"""
import os
import struct
import lz4.block
import UnityPy

DEAD_KEYWORDS = {
    'LIGHTMAP_ON', 'LIGHTMAP_SHADOW_MIXING', 'DIRLIGHTMAP_COMBINED', 'DYNAMICLIGHTMAP_ON',
    'SHADOWS_SHADOWMASK', 'SHADOWS_SCREEN', 'VERTEXLIGHT_ON',
    'FOG_EXP', 'FOG_EXP2',
    'SPOT', 'POINT_COOKIE', 'DIRECTIONAL_COOKIE',
    'UNITY_HDR_ON', 'INSTANCING_ON',
    'DEPTH_OF_FIELD', 'DEPTH_OF_FIELD_COC_VIEW', 'BLOOM_LENS_DIRT', 'GRAIN',
    'CHROMATIC_ABERRATION', 'USER_LUT', 'COLOR_GRADING_LOG_VIEW', 'VIGNETTE_MASKED',
    'AUTO_EXPOSURE', 'STEREO_INSTANCING_ON', 'STEREO_MULTIVIEW_ON',
}

TARGET_FILES = ['sharedassets10.assets', 'sharedassets19.assets', 'resources.assets']


def prune_shader_tree(tree: dict) -> tuple[bool, int, int, int, int]:
    platforms = tree.get('platforms', [])
    dlens = tree.get('decompressedLengths', [])
    if platforms != [9] or not dlens or dlens[0] < 5_000_000:
        return False, 0, 0, 0, 0

    pf = tree.get('m_ParsedForm')
    if not isinstance(pf, dict):
        return False, 0, 0, 0, 0

    old_total = 0
    new_total = 0
    used_blob_indices = set()

    # Pass 1: filter m_SubPrograms and collect referenced blob indices
    for ss in pf.get('m_SubShaders', []):
        for pa in ss.get('m_Passes', []):
            nt = pa.get('m_NameIndices', {})
            id2n = {v: k for k, v in nt.items()} if isinstance(nt, dict) else {x[1]: x[0] for x in nt}
            for pk in ('progVertex', 'progFragment', 'progGeometry', 'progHull', 'progDomain'):
                prog = pa.get(pk)
                if not prog or 'm_SubPrograms' not in prog:
                    continue
                old_subs = prog['m_SubPrograms']
                old_total += len(old_subs)
                if not old_subs:
                    continue
                kept = []
                for s in old_subs:
                    kws = {id2n.get(ki, '') for ki in s.get('m_KeywordIndices', [])}
                    if not (kws & DEAD_KEYWORDS):
                        kept.append(s)
                # Safety fallback: never wipe a program to 0 subprograms
                if not kept:
                    kept = old_subs[:3]
                prog['m_SubPrograms'] = kept
                new_total += len(kept)
                for s in kept:
                    used_blob_indices.add(s.get('m_BlobIndex', 0))

    if new_total >= old_total:
        return False, old_total, new_total, dlens[0], dlens[0]

    # Pass 2: rebuild subprogram blob keeping ONLY referenced blob indices
    old_decomp_len = dlens[0]
    old_blob = bytes(tree['compressedBlob'])
    dec = lz4.block.decompress(old_blob, uncompressed_size=old_decomp_len)
    num_old_sub = struct.unpack_from('<I', dec, 0)[0]

    sorted_used = sorted(i for i in used_blob_indices if 0 <= i < num_old_sub)
    remap = {old_i: new_i for new_i, old_i in enumerate(sorted_used)}

    new_subs = []
    for old_i in sorted_used:
        soff, slen = struct.unpack_from('<II', dec, 4 + old_i * 8)
        sb = dec[soff:soff + slen]
        if len(sb) & 3:
            sb += b'\x00' * (4 - (len(sb) & 3))
        new_subs.append(sb)

    header_size = 4 + len(new_subs) * 8
    table = bytearray(struct.pack('<I', len(new_subs)))
    body = bytearray()
    cur_off = header_size
    for sb in new_subs:
        table += struct.pack('<II', cur_off, len(sb))
        body += sb
        cur_off += len(sb)
    new_dec = bytes(table + body)
    new_comp = lz4.block.compress(new_dec, mode='default', store_size=False)

    # Remap every kept m_BlobIndex
    for ss in pf.get('m_SubShaders', []):
        for pa in ss.get('m_Passes', []):
            for pk in ('progVertex', 'progFragment', 'progGeometry', 'progHull', 'progDomain'):
                prog = pa.get(pk)
                if not prog or 'm_SubPrograms' not in prog:
                    continue
                for s in prog['m_SubPrograms']:
                    s['m_BlobIndex'] = remap[s['m_BlobIndex']]

    tree['platforms'] = [9]
    tree['offsets'] = [0]
    tree['compressedLengths'] = [len(new_comp)]
    tree['decompressedLengths'] = [len(new_dec)]
    tree['compressedBlob'] = list(new_comp)

    # Verify round-trip
    check_dec = lz4.block.decompress(new_comp, uncompressed_size=len(new_dec))
    assert struct.unpack_from('<I', check_dec, 0)[0] == len(new_subs)
    return True, old_total, new_total, old_decomp_len, len(new_dec)


def main():
    root = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'build', 'converted_data')
    for fn in TARGET_FILES:
        path = os.path.join(root, fn)
        before_sz = os.path.getsize(path)
        with open(path, 'rb') as rf:
            raw_bytes = rf.read()
        env = UnityPy.load(raw_bytes)
        changed = False
        for obj in env.objects:
            if obj.type.name == 'Shader':
                tree = obj.read_typetree()
                ok, ot, nt, od, nd = prune_shader_tree(tree)
                if ok:
                    name = tree.get('m_ParsedForm', {}).get('m_Name', '?')
                    print(f'  Pruned {fn} id={obj.path_id} {name!r}: subprogs {ot} -> {nt}, decomp {od/1e6:.2f}MB -> {nd/1e6:.2f}MB')
                    obj.save_typetree(tree)
                    changed = True
        if changed:
            tmp = path + '.pruned_tmp'
            with open(tmp, 'wb') as f:
                f.write(env.file.save())
            del env
            import gc
            gc.collect()
            os.replace(tmp, path)
            after_sz = os.path.getsize(path)
            print(f'Saved {fn}: {before_sz/1e6:.2f}MB -> {after_sz/1e6:.2f}MB')


if __name__ == '__main__':
    main()
