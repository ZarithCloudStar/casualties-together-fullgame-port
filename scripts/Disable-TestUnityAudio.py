"""Disable Unity audio in an isolated player copy before the process starts."""
import argparse
import re
from pathlib import Path

import UnityPy

parser = argparse.ArgumentParser()
parser.add_argument("data", type=Path)
args = parser.parse_args()
data = args.data.resolve()
build = (Path(__file__).resolve().parent.parent / "build").resolve()
if build not in data.parents or not re.fullmatch(r"CT_[a-zA-Z0-9_]+_[AB]_Data", data.name):
    parser.error("Audio changes require an isolated test runtime under build.")

asset = data / "globalgamemanagers"
environment = UnityPy.load(asset.read_bytes())
manager, = (obj for obj in environment.objects if obj.type.name == "AudioManager")
settings = manager.read_typetree()
if not settings["m_DisableAudio"] or settings["m_Volume"] != 0:
    settings["m_DisableAudio"] = True
    settings["m_Volume"] = 0.0
    manager.save_typetree(settings)
    output = asset.with_suffix(".silent")
    output.write_bytes(manager.assets_file.save())
    check_environment = UnityPy.load(output.read_bytes())
    check, = (obj for obj in check_environment.objects if obj.type.name == "AudioManager")
    settings = check.read_typetree()
    if not settings["m_DisableAudio"] or settings["m_Volume"] != 0:
        raise RuntimeError("Could not verify isolated audio settings")
    output.replace(asset)
print(f"{asset} m_DisableAudio={settings['m_DisableAudio']} m_Volume={settings['m_Volume']}")
