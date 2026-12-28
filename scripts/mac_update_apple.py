#!/usr/bin/env python3
"""在 Mac 上编译并安装鹰锤互联到本机 Mac 及已连接的 iPad。"""

from __future__ import annotations

import argparse
import os
import pathlib
import plistlib
import re
import shutil
import stat
import subprocess
import sys
import time

ROOT = pathlib.Path(__file__).resolve().parents[1]
WORKSPACE = ROOT / "YingchuiInterconnect.xcworkspace"
DERIVED_DATA = ROOT / "build"
LAUNCH_LABEL_PREFIX = "com.yingchui.interconnect.build"


def log(message: str) -> None:
    print(f"[Mac构建] {message}", flush=True)


def run_checked(command: list[str], cwd: pathlib.Path | None = None) -> None:
    process = subprocess.run(command, cwd=cwd or ROOT)
    if process.returncode != 0:
        raise RuntimeError(f"命令执行失败（退出码 {process.returncode}）：{' '.join(command)}")


def build_in_desktop_session(tag: str, scheme: str, configuration: str, destination: str) -> None:
    work_dir = ROOT / "work"
    work_dir.mkdir(parents=True, exist_ok=True)
    log_path = work_dir / f"{tag}-desktop-build.log"
    err_path = work_dir / f"{tag}-desktop-build-errors.log"
    exit_path = work_dir / f"{tag}-update-exit.txt"
    runner_path = work_dir / f"{tag}-update-runner.sh"
    plist_path = work_dir / f"{tag}-desktop-build.plist"
    label = f"{LAUNCH_LABEL_PREFIX}.{tag}"

    for old in (log_path, err_path, exit_path):
        if old.exists():
            old.unlink()

    runner_script = (
        "#!/bin/sh\n"
        f"cd '{ROOT}' || exit 1\n"
        f"xcodebuild -workspace '{WORKSPACE}' -scheme '{scheme}' -configuration '{configuration}' "
        f"-destination '{destination}' -derivedDataPath '{DERIVED_DATA}' -allowProvisioningUpdates build\n"
        "CODE=$?\n"
        f"printf '%s\\n' \"$CODE\" > '{exit_path}'\n"
        "exit $CODE\n"
    )
    runner_path.write_text(runner_script, encoding="utf-8")
    runner_path.chmod(runner_path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)

    gui_domain = f"gui/{os.getuid()}"
    subprocess.run(
        ["launchctl", "bootout", f"{gui_domain}/{label}"],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )

    plist_data = {
        "Label": label,
        "ProgramArguments": ["/bin/sh", str(runner_path)],
        "WorkingDirectory": str(ROOT),
        "RunAtLoad": True,
        "LimitLoadToSessionType": "Aqua",
        "StandardOutPath": str(log_path),
        "StandardErrorPath": str(err_path),
    }
    plist_path.write_bytes(plistlib.dumps(plist_data))

    log(f"正在 Mac 桌面会话中启动 {scheme} 签名构建（{configuration}）")
    run_checked(["launchctl", "bootstrap", gui_domain, str(plist_path)])

    deadline = time.monotonic() + 900
    last_heartbeat = time.monotonic()
    try:
        while time.monotonic() < deadline:
            if exit_path.exists():
                raw = exit_path.read_text(encoding="utf-8", errors="replace").strip()
                if raw:
                    code = int(raw)
                    if code != 0:
                        if log_path.exists():
                            all_lines = log_path.read_text(encoding="utf-8", errors="replace").splitlines()
                            for line in [l for l in all_lines if "error:" in l][:40]:
                                print(line, flush=True)
                            for line in all_lines[-30:]:
                                print(line, flush=True)
                        if err_path.exists():
                            for line in err_path.read_text(encoding="utf-8", errors="replace").splitlines()[-30:]:
                                print(line, file=sys.stderr, flush=True)
                        raise RuntimeError(f"{scheme} 签名构建失败，退出码：{code}")
                    break
            if time.monotonic() - last_heartbeat >= 15:
                log(f"{scheme} 签名构建进行中，请稍候...")
                last_heartbeat = time.monotonic()
            time.sleep(1.5)
        else:
            raise RuntimeError(f"{scheme} 构建超时，请检查 Mac 桌面是否弹出钥匙串授权框")
    finally:
        subprocess.run(
            ["launchctl", "bootout", f"{gui_domain}/{label}"],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )


def update_mac(configuration: str, install_app: pathlib.Path, launch_mac: bool) -> None:
    build_in_desktop_session("mac", "YingchuiMac", configuration, "generic/platform=macOS")

    built_app = DERIVED_DATA / "Build" / "Products" / configuration / "YingchuiMac.app"
    if not built_app.exists():
        raise FileNotFoundError(f"未找到 macOS 编译产物：{built_app}")

    log("正在关闭运行中的旧版 Mac 鹰锤互联")
    subprocess.run(["pkill", "-x", "YingchuiMac"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(0.5)

    install_app.parent.mkdir(parents=True, exist_ok=True)
    staging_app = install_app.parent / f".{install_app.name}.staging"
    if staging_app.exists():
        shutil.rmtree(staging_app)

    log(f"正在安装新版 Mac 客户端到：{install_app}")
    run_checked(["ditto", str(built_app), str(staging_app)])
    if install_app.exists():
        shutil.rmtree(install_app)
    staging_app.rename(install_app)

    if launch_mac:
        log("正在启动新版 Mac 鹰锤互联")
        subprocess.run(["open", "-a", str(install_app)], check=False)
    log("macOS 客户端更新完成")


def detect_connected_ios_devices(preferred_udids: list[str], *, allow_fallback: bool = True) -> list[tuple[str, str]]:
    result = subprocess.run(
        ["xcrun", "devicectl", "list", "devices"],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    if result.returncode != 0:
        raise RuntimeError(f"检测真机设备失败：{result.stderr.strip() or result.stdout.strip()}")

    connected: list[tuple[str, str]] = []
    for line in result.stdout.splitlines():
        if "physical" not in line or "(UDID)" not in line:
            continue
        if "connected" not in line and "available" not in line:
            continue
        if "unavailable" in line:
            continue
        match = re.search(r"([0-9A-Fa-f-]{16,})\s+\(UDID\)", line)
        if not match:
            continue
        udid = match.group(1)
        name = line.split(udid)[0].strip()
        connected.append((udid, name))

    if not preferred_udids:
        return connected

    lower_pref = [u.lower() for u in preferred_udids]
    matched = [item for item in connected if item[0].lower() in lower_pref]
    return matched if matched or not allow_fallback else connected


def update_ios(
    configuration: str, preferred_devices: list[str], bundle_id: str, launch_ios: bool, *, require_device: bool = False
) -> None:
    connected = detect_connected_ios_devices(preferred_devices, allow_fallback=not require_device)
    if require_device and (not preferred_devices or not connected):
        raise RuntimeError("指定的 iPad 当前不可用，已停止安装。")
    destination = f"id={connected[0][0]}" if connected else "generic/platform=iOS"
    build_in_desktop_session("ios", "YingchuiPad", configuration, destination)

    built_app = DERIVED_DATA / "Build" / "Products" / f"{configuration}-iphoneos" / "YingchuiPad.app"
    if not built_app.exists():
        raise FileNotFoundError(f"未找到 iPadOS 编译产物：{built_app}")
    log(f"iPadOS 编译产物已就绪：{built_app}")

    if not connected:
        log("当前未检测到在线的真机 iPad，已完成签名编译；接入设备后再次运行 update_apple.bat ios 即可直接安装")
        return

    for udid, name in connected:
        log(f"正在安装新版鹰锤互联到设备：{name}（{udid}）")
        run_checked(["xcrun", "devicectl", "device", "install", "app", "--device", udid, str(built_app)])
        log(f"设备安装成功：{name}")
        if launch_ios:
            result = subprocess.run(
                [
                    "xcrun",
                    "devicectl",
                    "device",
                    "process",
                    "launch",
                    "--device",
                    udid,
                    "--terminate-existing",
                    bundle_id,
                ],
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
            )
            if result.returncode == 0:
                log(f"已在设备上启动鹰锤互联：{name}")
            else:
                log(f"安装已完成，设备当前可能处于锁屏状态未能自动拉起，请在 {name} 上手动打开鹰锤互联")


def main() -> int:
    parser = argparse.ArgumentParser(description="在 Mac 上构建并安装鹰锤互联")
    parser.add_argument("--target", choices=["all", "mac", "ios"], default="all")
    parser.add_argument("--configuration", choices=["Debug", "Release"], default="Debug")
    parser.add_argument("--mac-app", default="/Users/chongyang/Applications/鹰锤互联.app")
    parser.add_argument("--ios-device", action="append", default=[])
    parser.add_argument("--require-ios-device", action="store_true")
    parser.add_argument("--ios-bundle-id", default="com.yingchui.interconnect.pad")
    parser.add_argument("--no-launch-mac", action="store_true")
    parser.add_argument("--no-launch-ios", action="store_true")
    args = parser.parse_args()

    try:
        if args.target in ("all", "mac"):
            update_mac(args.configuration, pathlib.Path(args.mac_app), not args.no_launch_mac)
        if args.target in ("all", "ios"):
            update_ios(
                args.configuration,
                args.ios_device,
                args.ios_bundle_id,
                not args.no_launch_ios,
                require_device=args.require_ios_device,
            )
        return 0
    except Exception as error:
        log(f"执行失败：{error}")
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
