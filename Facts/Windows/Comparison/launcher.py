"""Unified CLI orchestrator for dual-client synchronized Tenhou comparison (Stage 2)."""

from __future__ import annotations

import argparse
import hashlib
import logging
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from queue import Empty, Queue
from typing import Any

from capture_loader import load_raw_capture
from replay_server import ReplayConfig, SynchronizedReplayServer

ROOT = Path(__file__).resolve().parents[3]
COMPARISON_DIR = Path(__file__).resolve().parent
HOOK_SCRIPT = COMPARISON_DIR / "origin_redirect_hook.js"
ORIGIN_LAUNCHER = ROOT / "Facts/Windows/Origin" / "launcher.exe"
ORIGIN_EXE = ROOT / "Facts/Windows/Origin" / "tenhou" / "tenhou.exe"
ORIGIN_SHA256 = "96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6"
REBUILD_EXE = ROOT / "build" / "Tenhou.Client.Windows" / "tenhou_rebuild.exe"
DEFAULT_CAPTURE = ROOT / "Facts/Windows/docs" / "origin-capture" / "一般 三食断赤速 东风战.jsonl"

log = logging.getLogger("tenhou.comparison.launcher")


def verify_origin_exe(path: Path) -> Path:
    if not path.is_file() or path.name.casefold() != "tenhou.exe":
        raise ValueError(f"Invalid tenhou.exe path: {path}")
    with path.open("rb") as handle:
        digest = hashlib.file_digest(handle, "sha256").hexdigest()
    if digest != ORIGIN_SHA256:
        raise ValueError(f"Origin SHA-256 mismatch: {digest} != {ORIGIN_SHA256}")
    return path.resolve()


class OriginFridaBridge:
    """Spawns Facts/Windows/Origin via launcher.exe and injects the loopback redirect hook."""

    def __init__(self, target_host: str, target_port: int, launcher_path: Path = ORIGIN_LAUNCHER) -> None:
        self.target_host = target_host
        self.target_port = target_port
        self.launcher_path = launcher_path
        self.device = None
        self.session = None
        self.script = None
        self.child_pid: int | None = None
        self.launcher_pid: int | None = None

    def start(self) -> int:
        import frida  # Lazy import so server-only / rebuild-only / unit tests work without Frida.

        if not self.launcher_path.is_file():
            raise FileNotFoundError(f"Origin launcher not found: {self.launcher_path}")
        if not HOOK_SCRIPT.is_file():
            raise FileNotFoundError(f"Hook script not found: {HOOK_SCRIPT}")

        self.device = frida.get_local_device()
        events: Queue[tuple[str, object]] = Queue()

        def on_child_added(child: object) -> None:
            events.put(("child", child))

        launcher_session = None
        self.device.on("child-added", on_child_added)
        try:
            self.launcher_pid = self.device.spawn([str(self.launcher_path)], cwd=str(self.launcher_path.parent))
            launcher_session = self.device.attach(self.launcher_pid)
            launcher_session.on("detached", lambda reason, _crash: events.put(("detached", reason)))
            launcher_session.enable_child_gating()
            self.device.resume(self.launcher_pid)
            log.info("Spawned Origin launcher PID %d, waiting for tenhou.exe...", self.launcher_pid)

            deadline = time.monotonic() + 30.0
            while time.monotonic() < deadline:
                try:
                    kind, payload = events.get(timeout=0.2)
                except Empty:
                    continue
                if kind == "detached":
                    raise RuntimeError(f"Origin launcher exited before spawning tenhou.exe ({payload})")
                if getattr(payload, "parent_pid", None) != self.launcher_pid:
                    continue
                child_pid = int(getattr(payload, "pid"))
                image_path = getattr(payload, "path", None)
                if not image_path or not Path(image_path).is_file():
                    procs = self.device.enumerate_processes(pids=[child_pid], scope="metadata")
                    image_path = procs[0].parameters.get("path") if procs else None
                if not image_path or Path(image_path).name.casefold() != "tenhou.exe":
                    self.device.resume(child_pid)
                    continue

                verify_origin_exe(Path(image_path))
                self.child_pid = child_pid
                self.session = self.device.attach(child_pid)
                self.script = self.session.create_script(HOOK_SCRIPT.read_text(encoding="utf-8"))
                self.script.on("message", self._on_message)
                self.script.load()
                self.script.exports_sync.configure(self.target_host, self.target_port)
                self.device.resume(child_pid)
                log.info(
                    "Attached Origin tenhou.exe PID %d (redirecting b.tenhou.net:10080 -> %s:%d)",
                    child_pid,
                    self.target_host,
                    self.target_port,
                )
                return child_pid

            raise TimeoutError("Timed out waiting for Origin launcher.exe to spawn tenhou.exe")
        except BaseException:
            self.close(kill_processes=True)
            raise
        finally:
            self.device.off("child-added", on_child_added)
            if launcher_session is not None and not launcher_session.is_detached:
                try:
                    launcher_session.disable_child_gating()
                except Exception:
                    pass
                try:
                    launcher_session.detach()
                except Exception:
                    pass

    def _on_message(self, message: Any, _data: Any) -> None:
        if message.get("type") == "send":
            log.info("[Origin Frida] %s", message.get("payload"))
        elif message.get("type") == "error":
            log.error("[Origin Frida error] %s", message.get("stack") or message.get("description"))

    def close(self, *, kill_processes: bool = False) -> None:
        if self.session is not None and not self.session.is_detached:
            try:
                self.session.detach()
            except Exception:
                pass
        self.session = None
        self.script = None
        if kill_processes and self.device is not None:
            for pid in (self.child_pid, self.launcher_pid):
                if pid is not None:
                    try:
                        self.device.kill(pid)
                    except Exception:
                        pass


def prepare_rebuild_config(config_dir: Path, *, width: int, height: int) -> Path:
    """Create an isolated config.ini for Tenhou.Client.Windows locked to the comparison resolution."""
    config_dir.mkdir(parents=True, exist_ok=True)
    ini_path = config_dir / "config.ini"
    ini_path.write_text(
        "\n".join(
            [
                "[STATUS]",
                f"SCREENSIZE={width}",
                "FULLSCREENSIZE=default",
                "[REBUILD]",
                "OfficialServer=1",
                "OfficialId=NoName",
                f"Width={width}",
                f"Height={height}",
                "Maximized=0",
                "Fullscreen=0",
                "",
            ]
        ),
        encoding="utf-8",
    )
    return config_dir


def launch_rebuild(
    *,
    host: str,
    port: int,
    config_dir: Path,
    width: int,
    height: int,
    auto_login: bool,
    exe_path: Path = REBUILD_EXE,
) -> subprocess.Popen:
    if not exe_path.is_file():
        raise FileNotFoundError(
            f"Rebuild executable not found: {exe_path}. Run `.\\Build-Tenhou.ps1 -Target Windows` first."
        )
    cmd = [
        str(exe_path),
        "--config-dir",
        str(config_dir),
        "--width",
        str(width),
        "--height",
        str(height),
        "--official-endpoint",
        f"{host}:{port}",
    ]
    if auto_login:
        cmd.append("--official-auto-login")
    log.info("Launching Rebuild: %s", " ".join(cmd))
    return subprocess.Popen(cmd, cwd=str(exe_path.parent))


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Synchronized loopback replay orchestrator for Facts/Windows/Origin and Tenhou.Client.Windows."
    )
    parser.add_argument(
        "capture",
        nargs="?",
        default=str(DEFAULT_CAPTURE),
        help="Path to a tenhou-origin-session-raw/1 JSONL capture file.",
    )
    parser.add_argument("--host", default="127.0.0.1", help="Loopback bind host (default: 127.0.0.1).")
    parser.add_argument("--port", type=int, default=0, help="Loopback bind port (default: 0 = ephemeral).")
    parser.add_argument("--width", type=int, default=1440, help="Comparison client width (default: 1440).")
    parser.add_argument("--height", type=int, default=1080, help="Comparison client height (default: 1080).")
    parser.add_argument("--speed", type=float, default=1.0, help="Replay speed multiplier (default: 1.0).")
    parser.add_argument("--max-gap-ms", type=int, default=1200, help="Clamp long inter-frame pauses in ms (default: 1200).")
    parser.add_argument("--lobby-delay-ms", type=int, default=600, help="Delay between LN and automatic GO push in ms.")
    parser.add_argument("--step", action="store_true", help="Pause for Enter before broadcasting each replay step.")
    parser.add_argument("--no-auto-login", action="store_true", help="Do not pass --official-auto-login to Rebuild.")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--server-only", action="store_true", help="Only run the loopback replay server (do not spawn clients).")
    mode.add_argument("--rebuild-only", action="store_true", help="Only spawn Tenhou.Client.Windows (expected_clients=1).")
    mode.add_argument("--origin-only", action="store_true", help="Only spawn Facts/Windows/Origin (expected_clients=1).")
    parser.add_argument("--expected-clients", type=int, default=None, help="Override expected client count for barrier sync.")
    parser.add_argument("-v", "--verbose", action="store_true", help="Enable debug protocol frame logging.")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    logging.basicConfig(
        level=logging.DEBUG if args.verbose else logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        datefmt="%H:%M:%S",
    )

    session = load_raw_capture(args.capture)
    log.info("Loaded capture %s (%d frames -> %d replay steps)", session.path.name, len(session.frames), len(session.steps))

    if args.expected_clients is not None:
        expected_clients = args.expected_clients
    elif args.rebuild_only or args.origin_only:
        expected_clients = 1
    else:
        expected_clients = 2

    config = ReplayConfig(
        host=args.host,
        port=args.port,
        expected_clients=expected_clients,
        speed=args.speed,
        max_gap_ms=args.max_gap_ms,
        lobby_delay_ms=args.lobby_delay_ms,
        step_mode=args.step,
    )
    server = SynchronizedReplayServer(session, config)
    bound_port = server.start()

    origin_bridge: OriginFridaBridge | None = None
    rebuild_proc: subprocess.Popen | None = None
    temp_dir: tempfile.TemporaryDirectory[str] | None = None

    try:
        dual_mode = not args.server_only and not args.rebuild_only and not args.origin_only
        if not args.server_only and not args.rebuild_only:
            origin_bridge = OriginFridaBridge(args.host, bound_port)
            origin_bridge.start()
            log.info("Origin is running. Click Login (ロビー) on the Origin window to enter the synced replay.")

        if dual_mode:
            log.info("Waiting for Origin to connect before launching Rebuild (avoids 10s handshake timeout)...")
            while not server.wait_for_connected_count(1, timeout=0.5):
                if server.wait(timeout=0):
                    break

        if not args.server_only and not args.origin_only and not server.wait(timeout=0):
            temp_dir = tempfile.TemporaryDirectory(
                prefix="tenhou-comparison-rebuild-",
                ignore_cleanup_errors=True,
            )
            config_dir = prepare_rebuild_config(Path(temp_dir.name), width=args.width, height=args.height)
            rebuild_proc = launch_rebuild(
                host=args.host,
                port=bound_port,
                config_dir=config_dir,
                width=args.width,
                height=args.height,
                auto_login=not args.no_auto_login,
            )

        while not server.wait(timeout=0.5):
            pass

        if server.error is not None:
            log.error("Replay ended with error: %s", server.error)
            return 1
        log.info("All replay steps delivered. Press Ctrl+C to close windows and exit.")
        while True:
            time.sleep(0.5)
    except KeyboardInterrupt:
        log.info("Interrupted by user, shutting down...")
        return 0
    finally:
        server.stop()
        if origin_bridge is not None:
            origin_bridge.close(kill_processes=False)
        if rebuild_proc is not None and rebuild_proc.poll() is None:
            rebuild_proc.terminate()
            try:
                rebuild_proc.wait(timeout=5.0)
            except subprocess.TimeoutExpired:
                rebuild_proc.kill()
                rebuild_proc.wait(timeout=2.0)
        if temp_dir is not None:
            try:
                temp_dir.cleanup()
            except OSError as exc:
                log.warning("Could not remove temporary config directory %s: %s", temp_dir.name, exc)


if __name__ == "__main__":
    raise SystemExit(main())
