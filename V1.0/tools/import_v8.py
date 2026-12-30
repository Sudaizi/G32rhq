"""仅导入界面所需的目录、坐标与单行识别模型。不会加载 V8 程序或执行目录内的脚本。"""
import argparse
import configparser
import json
import re
import shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
REGIONS = ("ocr", "main", "sub", "wep_main", "wep_sub")


def catalog(root: Path) -> dict:
    db = json.loads((root / "_inspect/db___main__.json").read_bytes())
    source = json.loads((root / "_inspect/db2.json").read_bytes())["OPERATOR_WEAPONS_SOURCE"]
    ini = configparser.ConfigParser(interpolation=None)
    ini.read_string(source)
    table = ini["OperatorAvailableWeapons"]
    weapons = db["ATTACHMENT_DB"]
    # 只取单点开关。其余数值不进入上位机资源。
    single_shot = {name.casefold() for name, values in db["WEAPON_DEFAULTS"].items() if values[0] is True}
    names = {weapon.casefold(): weapon for weapon in weapons}
    names["sixsd"] = "SIX12 SD"

    def choices(operator, suffix):
        raw = table[operator + "_" + suffix].split(",")
        return list(dict.fromkeys(names[value.strip().casefold()] for value in raw))

    operators = []
    for key, label in sorted(db["OPERATOR_CN_NAMES"].items()):
        operators.append({
            "Id": key, "Alias": label[len(key):].strip(" ()"),
            "Primary": choices(key, "primaries"), "Secondary": choices(key, "secondaries"),
        })
    options = {
        weapon: {field.title(): entry[field] for field in ("scopes", "barrels", "grips")}
        for weapon, entry in sorted(weapons.items())
    }
    for weapon, info in options.items():
        if weapon.casefold() in single_shot:
            info["SingleShot"] = True
    screens = []
    for raw, regions in json.loads((root / "ratio.json").read_bytes()).items():
        name = raw.strip()
        width, height, horizontal, vertical = map(int, re.fullmatch(
            r"(\d+)\*(\d+)\s+(\d+):(\d+)", name
        ).groups())
        areas = []
        for key in REGIONS:
            x, y, w, h = (regions[key][field] for field in ("left", "top", "width", "height"))
            # 最后一套源数据的 width/height 实际符合右下角坐标。整套均按同一规则转换。
            if name == "7680*2160 28:9" and regions["main"]["width"] > width / 2:
                w, h = w - x, h - y
            if not (0 <= x < x + w <= width and 0 <= y < y + h <= height):
                raise ValueError(f"超出画面范围 {name} {key}")
            areas.append({"X": x, "Y": y, "Width": w, "Height": h})
        screens.append({"Id": name, "Width": width, "Height": height,
                        "Aspect": f"{horizontal}:{vertical}", "Regions": areas})
    if not screens or len({p["Id"] for p in screens}) != len(screens) or not operators:
        raise ValueError("配置为空或有重复区域名称")
    return {"Operators": operators, "Weapons": options, "Layouts": screens}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path, nargs="?", default=ROOT.parent / "V8.0")
    args = parser.parse_args()
    root = args.folder.resolve(strict=True)
    library = catalog(root)
    model = root / "rapidocr_onnxruntime/models/ch_PP-OCRv4_rec_infer.onnx"
    if not model.is_file():
        raise FileNotFoundError(model)
    destination = ROOT / "Assets"
    destination.mkdir(exist_ok=True)
    (destination / "catalog.json").write_text(
        json.dumps(library, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
    )
    shutil.copyfile(model, destination / "recognizer.onnx")
    print("已导入", {key: len(value) for key, value in library.items()})


if __name__ == "__main__":
    main()
