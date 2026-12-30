"""仅从固件接口清单导入配置标识，不访问固件镜像。"""
import argparse
import csv
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parent.parent


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", type=Path, nargs="?", default=ROOT.parent / "project/docs/pattern-index.csv")
    args = parser.parse_args()
    versions, identifiers = set(), {}
    with args.csv.open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            ident = int(row["id"])
            path = row["path"]
            if ident in identifiers or not 0 <= ident < 65535 or not path or not path.endswith(".json"):
                raise ValueError(f"无效配置编号或名称 {ident}")
            versions.add(row["index_crc32"].upper())
            identifiers[ident] = path
    if len(versions) != 1 or set(identifiers) != set(range(len(identifiers))):
        raise ValueError("同一索引必须使用相同版本和从零开始的连续编号")
    version = versions.pop()
    if not re.fullmatch("[0-9A-F]{8}", version):
        raise ValueError("版本必须为八位十六进制")
    names = [identifiers[i] for i in range(len(identifiers))]
    if len({s.casefold() for s in names}) != len(names):
        raise ValueError("出现重复名称")
    dest = ROOT / "Assets/board-index.json"
    dest.write_text(json.dumps({"Version": version, "Names": names}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"已导入 {len(names)} 个配置编号，版本 {version}")


if __name__ == "__main__":
    main()
