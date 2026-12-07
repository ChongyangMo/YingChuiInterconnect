import fcntl
import json
import shutil
import subprocess
import sys
import tarfile
import tempfile
from pathlib import Path


def apply_snapshot(destination, state):
    workspace = Path("YingchuiInterconnect.xcworkspace/contents.xcworkspacedata")
    if not (destination / workspace).is_file():
        raise ValueError(f"找不到原有 Xcode 工作区：{destination}")

    manifest = state / "files.json"
    previous = set(json.loads(manifest.read_text(encoding="utf-8"))) if manifest.exists() else set()
    with tempfile.TemporaryDirectory(dir=state) as temporary:
        staging = Path(temporary) / "source"
        staging.mkdir()
        archive = Path(temporary) / "source.tar.gz"
        with archive.open("wb") as output:
            shutil.copyfileobj(sys.stdin.buffer, output)
        with tarfile.open(archive, mode="r:gz") as snapshot:
            files = set(snapshot.getnames())
            if workspace.as_posix() not in files:
                raise ValueError("源码包缺少 Xcode 工作区")
            snapshot.extractall(staging)

        subprocess.run(
            ["/usr/bin/rsync", "-ac", f"{staging}/", f"{destination}/"],
            check=True,
        )
        for name in previous - files:
            path = destination / name
            if path.parent.resolve().is_relative_to(destination) and (path.is_symlink() or path.is_file()):
                path.unlink()

        pending = manifest.with_suffix(".new")
        pending.write_text(json.dumps(sorted(files), ensure_ascii=False), encoding="utf-8")
        pending.replace(manifest)
    print(f"已将 {len(files)} 个源码文件同步到 Mac：{destination}")


def main():
    destination = (Path.home() / sys.argv[1]).resolve()
    if not (destination / "YingchuiInterconnect.xcworkspace").is_dir():
        raise ValueError(f"找不到鹰锤互联编译目录：{destination}")

    state = destination / "work" / "windows-source-sync"
    state.mkdir(parents=True, exist_ok=True)
    with (state / "sync.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        apply_snapshot(destination, state)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError, tarfile.TarError) as error:
        print(f"Mac 接收源码失败：{error}", file=sys.stderr)
        raise SystemExit(1)
