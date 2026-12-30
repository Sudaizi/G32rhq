"""不依赖 DFP，用 Arm Compiler 6 直接构建 Fusion.uvprojx 的固件目标。"""

import argparse
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parent
OUT = Path("build/ac6")
TOOLS = ("armclang", "armasm", "armlink", "fromelf")


def toolchain(path):
    if path is None:
        uv4 = shutil.which("UV4.exe")
        if uv4:
            path = Path(uv4).resolve().parents[1]
        elif shutil.which("armclang.exe"):
            path = Path(shutil.which("armclang.exe")).parent
        else:
            raise FileNotFoundError("找不到 UV4.exe，请用 --toolchain 指定 ARMCLANG/bin 目录")
    path = path.resolve()
    for folder in (path, path / "bin", path / "ARM/ARMCLANG/bin"):
        if all((folder / (name + ".exe")).is_file() for name in TOOLS):
            return folder
    raise FileNotFoundError(f"{path} 下缺少 Arm Compiler 6 工具，请核对 --toolchain")


def build(bin_dir):
    def run(tool, *args):
        subprocess.run([bin_dir / (tool + ".exe"), *args], cwd=ROOT, check=True)

    target = ET.parse(ROOT / "Fusion.uvprojx").find("Targets/Target[TargetName='Fusion']")
    if target is None:
        raise ValueError("Fusion.uvprojx 中不存在 Fusion 目标")
    arm = target.find("TargetOption/TargetArmAds")
    controls = arm.find("Cads/VariousControls")
    defines = ["-D" + x.strip() for x in controls.findtext("Define").split(",") if x.strip()]
    includes = ["-I" + x.strip() for x in controls.findtext("IncludePath").split(";") if x.strip()]
    microlib = arm.findtext("ArmAdsMisc/useUlib") == "1"
    memories = arm.find("ArmAdsMisc/OnChipMemories")

    def region(name):
        entry = memories.find(name)
        return int(entry.findtext("StartAddress"), 0), int(entry.findtext("Size"), 0)

    flash, flash_size = region("IROM")
    ram, ram_size = region("IRAM")
    if not (ROOT / "firmware/patterns/patterns.bin").is_file():
        raise ValueError(r"缺少轨迹库，请先运行 tools\pack_patterns.cmd <轨迹源目录>")
    (ROOT / OUT).mkdir(parents=True, exist_ok=True)
    print("Arm Compiler 6:", bin_dir, flush=True)
    objects = []
    failed = []
    for item in target.findall("Groups/Group/Files/File"):
        if item.findtext("FileType") not in ("1", "2"):
            continue
        src = Path(item.findtext("FilePath"))
        obj = OUT / src.with_suffix(".o").name
        if obj in objects:
            raise ValueError(f"对象文件重名 {obj}")
        print("  ", src, flush=True)
        if not (ROOT / src).is_file():
            failed.append(str(src))
            continue
        objects.append(obj)
        try:
            if src.suffix.lower() == ".s":
                # 供应商启动文件采用 armasm 语法。与 µVision 一样仅隐藏其弃用提示。
                run("armasm", "--cpu=Cortex-M7", "--fpu=FPv5_D16", "--thumb", "-g", "--diag_suppress=A1950W",
                    "-I", "firmware/patterns",
                    *(["--pd", "__MICROLIB SETA 1"] if microlib else []), "-o", obj, src)
            else:
                run("armclang", "--target=arm-arm-none-eabi", "-mcpu=cortex-m7", "-mthumb",
                    "-mfpu=fpv5-d16", "-mfloat-abi=hard", "-O2", "-g", "-gdwarf-4", "-std=c99",
                    "-ffunction-sections", "-funsigned-char", "-fshort-enums", "-fshort-wchar", "-ffp-contract=off",
                    *(["-D__MICROLIB"] if microlib else []),
                    *defines, *includes, "-c", src, "-o", obj)
        except subprocess.CalledProcessError:
            failed.append(str(src))
    if failed:
        raise ValueError("缺少源文件或编译失败，未执行链接\n  " + "\n  ".join(failed))

    scatter = Path(arm.findtext("LDads/ScatterFile"))
    if arm.findtext("LDads/umfTarg") != "0" or not (ROOT / scatter).is_file():
        raise ValueError("需要使用 Keil 的分区链接文件 firmware/Fusion.sct")
    axf = OUT / "Fusion.axf"
    run("armlink", "--cpu=Cortex-M7", "--fpu=FPv5_D16", "--scatter", scatter, "--strict",
        *(["--library_type=microlib"] if microlib else []),
        "--map", "--symbols", "--info=sizes,totals", "--list", OUT / "Fusion.map", "-o", axf, *objects)
    run("fromelf", "--i32combined", "--output", OUT / "Fusion.hex", axf)
    run("fromelf", "--bincombined", "--bincombined_padding=1,0xFF", "--output", OUT / "Fusion.bin", axf)
    image = (ROOT / OUT / "Fusion.bin").read_bytes()
    stack, reset = struct.unpack_from("<II", image)
    if not (ram < stack <= ram + ram_size and reset & 1 and flash <= reset < flash + 0x80000
            and len(image) <= flash_size - 0x10000):
        raise ValueError("固件向量表或映像范围错误")
    if image[0x80000:] != (ROOT / "firmware/patterns/patterns.bin").read_bytes():
        raise ValueError("固件轨迹区缺失或不匹配")
    for suffix in ("axf", "hex", "bin"):
        shutil.copy2(ROOT / OUT / f"Fusion.{suffix}", ROOT / "build" / f"Fusion.{suffix}")
    print(f"Fusion: {len(image)} bytes, SP={stack:#010x}, Reset={reset:#010x}")
    print(ROOT / OUT)


if __name__ == "__main__":
    for stream in (sys.stdout, sys.stderr):
        if not stream.isatty():
            stream.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--toolchain", type=Path, help="ARMCLANG/bin、ARMCLANG 或 Keil 安装目录")
    try:
        build(toolchain(parser.parse_args().toolchain))
    except (OSError, ValueError, subprocess.CalledProcessError, ET.ParseError) as error:
        sys.exit(str(error))
