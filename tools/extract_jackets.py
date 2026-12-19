#!/usr/bin/env python3
"""
MaiDeck — 从玩家本机游戏数据提取曲目封面。

把舞萌 DX 日服的 AssetBundleImages 封面（.ab）转成 320px JPEG，按游戏实际使用的
musicId %% 10000 别名命名（ui_jacket_001365.ab -> 001365.jpg）。仅供对自己合法拥有的
游戏数据使用；产出图片版权归 SEGA / 曲目版权方，不得上传到本仓库。

依赖：UnityPy（pip install UnityPy）。Pillow 由 UnityPy 一并安装。
用法：
    python extract_jackets.py <StreamingAssets 目录> <输出目录>
"""
import os
import re
import sys
from glob import glob

try:
    import UnityPy
    from PIL import Image
except ImportError as e:
    print(f"[extract-jackets] 缺少依赖：{e}", file=sys.stderr)
    print("请先运行：pip install UnityPy", file=sys.stderr)
    sys.exit(2)

TARGET_NAME = re.compile(r"ui_jacket_(\d{6})\.ab$", re.IGNORECASE)
MAX_SIZE = 320  # 原封面为 512px，这里按应用只用 320px 缩图统一


def extract_ab(ab_path: str, out_dir: str, alias: str) -> bool:
    try:
        env = UnityPy.load(ab_path)
    except Exception as e:
        print(f"  [跳过] 无法打开 {os.path.basename(ab_path)}: {e}", file=sys.stderr)
        return False
    for obj in env.objects:
        if obj.type.name != "Texture2D":
            continue
        try:
            tex = obj.read()
            img = tex.image
        except Exception as e:
            print(f"  [跳过] 纹理解码失败 {os.path.basename(ab_path)}: {e}", file=sys.stderr)
            continue
        if img is None:
            continue
        try:
            img = img.convert("RGB")
            img.thumbnail((MAX_SIZE, MAX_SIZE), Image.LANCZOS)
            out = os.path.join(out_dir, f"{alias}.jpg")
            img.save(out, "JPEG", quality=92)
            return True
        except Exception as e:
            print(f"  [跳过] 保存失败 {alias}: {e}", file=sys.stderr)
            return False
    return False


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__, file=sys.stderr)
        return 2
    sa = sys.argv[1].rstrip("\\/")
    out_dir = sys.argv[2]
    os.makedirs(out_dir, exist_ok=True)

    # 封面只取大图（jacket/），忽略小图（jacket_s/）；游戏可能放在多个 A??? 数据目录里。
    jacket_dirs = []
    for a_dir in glob(os.path.join(sa, "A???", "AssetBundleImages", "jacket")):
        if os.path.isdir(a_dir):
            jacket_dirs.append(a_dir)

    if not jacket_dirs:
        print(f"[extract-jackets] 未在 {sa} 下找到 A???/AssetBundleImages/jacket 目录。", file=sys.stderr)
        return 1

    total = ok = 0
    for jd in sorted(jacket_dirs):
        for ab in sorted(glob(os.path.join(jd, "ui_jacket_*.ab"))):
            m = TARGET_NAME.search(os.path.basename(ab))
            if not m:
                continue  # 跳过 _s 小图等其它文件
            total += 1
            if extract_ab(ab, out_dir, m.group(1)):
                ok += 1

    print(f"[extract-jackets] 完成：{ok}/{total} 张封面已写入 {out_dir}")
    return 0 if ok > 0 else 1


if __name__ == "__main__":
    sys.exit(main())