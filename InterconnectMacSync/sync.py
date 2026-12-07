import posixpath
import shlex
import subprocess
import sys
import tarfile
import tempfile
from pathlib import Path, PurePosixPath


ROOT = Path(__file__).resolve().parents[1] / "YingChuiInterconnect"
MAC_PROJECT = "iPhone_Project/Yingchui/yingchuihulian"


def write_snapshot(archive):
    entries = subprocess.check_output(
        ["git", "ls-files", "--stage", "-z"], cwd=ROOT
    ).decode("utf-8").split("\0")
    with tarfile.open(fileobj=archive, mode="w:gz") as snapshot:
        for entry in filter(None, entries):
            metadata, name = entry.split("\t", 1)
            mode, _, stage = metadata.split()
            if stage != "0" or mode not in {"100644", "100755", "120000"}:
                raise ValueError(f"请先处理 Git 索引中的文件：{name}")
            path = ROOT / name
            if not path.exists() and not path.is_symlink():
                continue
            if mode == "120000":
                target = path.readlink().as_posix() if path.is_symlink() else path.read_text("utf-8").strip("\r\n")
                resolved = posixpath.normpath(posixpath.join(posixpath.dirname(name), target))
                if PurePosixPath(target).is_absolute() or resolved in {"", ".", ".."} or resolved.startswith("../"):
                    raise ValueError(f"符号链接指向了源码目录之外：{name}")
                link = tarfile.TarInfo(name)
                link.type = tarfile.SYMTYPE
                link.linkname = target
                link.mode = 0o777
                snapshot.addfile(link)
            else:
                if path.is_symlink() or not path.is_file():
                    raise ValueError(f"请先更新 Git 索引中的文件类型：{name}")
                info = snapshot.gettarinfo(str(path), arcname=name)
                info.mode = 0o755 if mode == "100755" else 0o644
                with path.open("rb") as source:
                    snapshot.addfile(info, source)


def main():
    receiver = Path(__file__).with_name("receive.py").read_text(encoding="utf-8")
    command = shlex.join(["/usr/bin/python3", "-c", receiver, MAC_PROJECT])
    with tempfile.TemporaryFile() as archive:
        write_snapshot(archive)
        archive.seek(0)
        subprocess.run(
            ["ssh", "-o", "BatchMode=yes", "-o", "ConnectTimeout=8", "macmini", command],
            stdin=archive,
            check=True,
        )


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        message = "请检查 Mac 上方的报错和 SSH 连接" if isinstance(error, subprocess.CalledProcessError) and error.cmd[0] == "ssh" else str(error)
        print(f"同步到 Mac 失败：{message}", file=sys.stderr)
        raise SystemExit(1)
