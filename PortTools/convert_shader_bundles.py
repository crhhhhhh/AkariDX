"""
Batch-converts ONLY external PC AssetBundles that contain Shader (or Font) objects
from <PC_GAME>/mu3_Data/StreamingAssets/assets (READ-ONLY) into Android 5.6.7f1
GLES3 bundles under PortTools\\build\\ab_override\\.

All other ~16,900 AssetBundles (pure textures/prefabs/sprites/animations) are converted
on-the-fly in RAM (< 0.5 ms) by AssetBundleShim.cs with zero extra SD card space.
"""
import os
import sys
import time
import UnityPy
from UnityPy.enums import BuildTarget

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import convert_assets

SKIP_PREFIXES = (
    'ui_card_', 'ui_jacket_', 'ui_chara_', 'ui_trophy_', 'ui_plate_',
    'ui_icon_', 'ui_chapter_', 'ui_music_', 'ui_event_', 'ui_banner_',
    'ui_story_', 'ui_memory_', 'ui_gacha_', 'ui_item_', 'ui_costume_',
    'ui_attachment_', 'ui_scenario_', 'ui_navi_', 'ui_shop_', 'ui_bg_',
    'ui_stage_', 'ui_reward_'
)

def main():
    pt_dir = os.path.dirname(os.path.abspath(__file__))
    src_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.environ.get('ONGEKI_PC_DIR', '.'), 'mu3_Data', 'StreamingAssets', 'assets')
    dst_dir = sys.argv[2] if len(sys.argv) > 2 else os.path.join(pt_dir, 'build', 'ab_override')
    os.makedirs(dst_dir, exist_ok=True)

    t0 = time.time()
    checked = 0
    converted = 0
    total_shaders = 0
    total_bytes = 0

    files = sorted(os.listdir(src_dir))
    for fn in files:
        if fn == 'assets.bytes' or fn.startswith(SKIP_PREFIXES):
            continue
        sp = os.path.join(src_dir, fn)
        if not os.path.isfile(sp):
            continue
        checked += 1
        dp = os.path.join(dst_dir, fn)
        try:
            env = UnityPy.load(sp)
            sh_cnt = 0
            fn_cnt = 0
            for o in env.objects:
                if o.type.name == 'Shader':
                    if convert_assets.convert_shader_object(o):
                        sh_cnt += 1
                elif o.type.name == 'Font':
                    raw = o.get_raw_data()
                    if len(raw) % 4 == 0:
                        o.set_raw_data(raw + b'\x01')
                        fn_cnt += 1
            if sh_cnt > 0 or fn_cnt > 0:
                env.file.version_engine = '5.6.7f1'
                for k, sf in env.file.files.items():
                    if hasattr(sf, 'header'):
                        sf._m_target_platform = 13
                        sf.target_platform = BuildTarget.Android
                        sf.unity_version = '5.6.7f1'
                out = env.file.save(packer='lz4')
                with open(dp, 'wb') as f:
                    f.write(out)
                converted += 1
                total_shaders += sh_cnt
                total_bytes += len(out)
                if converted % 50 == 0:
                    print(f'  [{converted}] {fn}: {total_shaders} shaders so far ({total_bytes/1048576:.1f} MB) [{time.time()-t0:.1f}s]', flush=True)
        except Exception as e:
            print(f'  WARN {fn}: {e}', flush=True)

    print(f'DONE in {time.time()-t0:.1f}s! Checked {checked}, converted {converted} shader/font bundles ({total_shaders} shaders, {total_bytes/1048576:.1f} MB).')

if __name__ == '__main__':
    main()
