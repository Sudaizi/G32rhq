"""生成 Windows x64 单文件版本，并在独立目录中验证内置模型和界面资源。"""
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent
OUTPUT = ROOT / "release"
STAGE = ROOT / "artifacts/package"
TARGET = OUTPUT / "FusionDesk-1.4.6.exe"


def main():
    subprocess.run(["dotnet", "publish", "FusionDesk.csproj", "-c", "Release", "-r", "win-x64",
                    "--self-contained", "true", "-p:PublishProfile=Windows", "--nologo", "-o", str(STAGE)],
                   cwd=ROOT, check=True)
    exe = STAGE / "FusionDesk.exe"
    with tempfile.TemporaryDirectory(prefix="FusionDesk-check-", dir=ROOT / "artifacts") as tmp:
        package = Path(tmp).resolve()
        assert package.parent == (ROOT / "artifacts").resolve()
        isolated = package / TARGET.name
        shutil.copyfile(exe, isolated)
        subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                        str(ROOT / "tools/sign-file.ps1"), str(isolated)], check=True, cwd=ROOT)
        subprocess.run([str(isolated), "--self-test"], check=True, cwd=package, timeout=90,
                       creationflags=subprocess.CREATE_NO_WINDOW)
        OUTPUT.mkdir(exist_ok=True)
        isolated.replace(TARGET)
    notices = [
        "Fusion Desk V1.4.6",
        "本地识别模型取自工作区 V8.0 中的 RapidOCR / ch_PP-OCRv4_rec_infer.onnx。",
        "干员、配件和区域来自本地提供的 JSON，编号来自配套固件的配置清单。",
        "以下为随构建依赖提供的许可及声明。"
    ]
    assets = json.loads((ROOT / "obj/project.assets.json").read_bytes())
    packages = [Path(p) for p in assets["packageFolders"]]
    targets = ("microsoft.ml.onnxruntime", "microsoft.ml.onnxruntime.managed", "system.numerics.tensors",
               "microsoft.netcore.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x64")
    for name in targets:
        matches = [d for folder in packages for d in (folder / name).glob("*") if d.is_dir()]
        paths = [p for p in matches if p.name in [k.split("/")[-1] for k in assets["libraries"]
                 if k.split("/")[0].lower() == name]]
        if not paths:
            paths = [p for p in matches if p.name.startswith("8.0.")]
        if not paths:
            raise RuntimeError(f"找不到构建依赖 {name}")
        module = max(paths, key=lambda p: tuple(int(x) for x in p.name.split("-")[0].split(".")))
        notices.append(f"{name} {module.name}")
        for path in sorted(module.iterdir()):
            if path.name.lower() in {"license", "license.txt", "third-party-notices.txt", "thirdpartynotices.txt"}:
                notices.append(path.read_text(encoding="utf-8-sig", errors="replace"))
    (OUTPUT / "THIRD-PARTY-NOTICES.txt").write_text("\n\n".join(notices), encoding="utf-8-sig")
    print("单文件自检通过", TARGET)
    print("SHA256", hashlib.sha256(TARGET.read_bytes()).hexdigest())


if __name__ == "__main__":
    main()
