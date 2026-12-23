"""Unit tests for Tenhou.Client.Comparison capture loader and synchronized loopback replay server."""

from __future__ import annotations

import socket
import sys
import threading
import unittest
from pathlib import Path

COMPARISON_DIR = Path(__file__).resolve().parents[1]
ROOT = COMPARISON_DIR.parent
CAPTURES_DIR = ROOT / "docs" / "Tenhou.Client.Origin" / "origin-capture"

if str(COMPARISON_DIR) not in sys.path:
    sys.path.insert(0, str(COMPARISON_DIR))

from capture_loader import CaptureFrame, CaptureSession, build_replay_steps, is_raw_capture, load_raw_capture
from replay_server import ReplayConfig, SynchronizedReplayServer


def _make_frame(seq: int, at_ms: int, direction: str, text: str) -> CaptureFrame:
    raw = text.encode("utf-8") + b"\x00"
    tag = text.lstrip("<").split()[0].rstrip("/>")
    return CaptureFrame(seq=seq, at_ms=at_ms, direction=direction, tag=tag, raw_bytes=raw, text=text)


def _recv_nul_frame(sock: socket.socket, buf: bytearray) -> bytes:
    while True:
        pos = buf.find(0)
        if pos >= 0:
            frame = bytes(buf[: pos + 1])
            del buf[: pos + 1]
            return frame
        chunk = sock.recv(4096)
        if not chunk:
            raise EOFError("Socket closed before NUL delimiter")
        buf.extend(chunk)


class CaptureLoaderTests(unittest.TestCase):
    def test_load_all_archived_origin_captures(self) -> None:
        jsonl_files = sorted(CAPTURES_DIR.glob("*.jsonl"))
        raw_files = [p for p in jsonl_files if is_raw_capture(p)]
        redacted_files = [p for p in jsonl_files if not is_raw_capture(p)]
        self.assertGreaterEqual(len(raw_files), 6, "Expected at least 6 raw origin captures")
        for path in raw_files:
            with self.subTest(raw_capture=path.name):
                session = load_raw_capture(path)
                self.assertEqual(
                    session.origin_sha256,
                    "96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6",
                )
                self.assertGreater(len(session.frames), 0)
                self.assertGreater(len(session.steps), 0)
        for path in redacted_files:
            with self.subTest(redacted_capture=path.name):
                with self.assertRaises(ValueError):
                    load_raw_capture(path)

    def test_barrier_structure_for_standard_match(self) -> None:
        sample = CAPTURES_DIR / "一般 三食断赤速 东风战.jsonl"
        session = load_raw_capture(sample)
        barriers = [(s.wait_for_tag, s.label) for s in session.steps if s.wait_for_tag is not None]
        self.assertGreaterEqual(len(barriers), 4)
        self.assertEqual(barriers[0], ("HELO", "login:HELO"))
        self.assertEqual(barriers[1], ("PXR", "lobby:LN"))
        self.assertEqual(barriers[2], ("GOK", "match:UN+TAIKYOKU"))
        self.assertEqual(barriers[3][0], "NEXTREADY")
        # Verify uppercase self-discards (<D33/>) are rewritten to lowercase (<d33/>) for passive Origin replay
        # while <DORA .../> and opponent discards remain unchanged.
        inbound_texts = [f.text for step in session.steps for f in step.frames]
        self.assertIn("<d33/>", inbound_texts)
        self.assertNotIn("<D33/>", inbound_texts)
        self.assertTrue(any(t.startswith("<F") for t in inbound_texts))


class SynchronizedReplayServerTests(unittest.TestCase):
    def _synthetic_session(self) -> CaptureSession:
        frames = [
            _make_frame(1, 1000, "out", '<HELO name="NoName" sx="M" tid="w0" />'),
            _make_frame(2, 1100, "in", '<HELO uname="NoName" opt="3"/>'),
            _make_frame(3, 1200, "out", '<PXR V="1" />'),
            _make_frame(4, 1300, "in", '<LN n="A" j="A" g="A"/>'),
            _make_frame(5, 1400, "in", '<RANKING v2="0,0,0,0,0,,0,0,0,0,0,0,0,0,0"/>'),
            _make_frame(6, 1500, "in", '<GO type="81" lobby="0"/>'),
            _make_frame(7, 1600, "out", "<GOK />"),
            _make_frame(8, 1700, "in", '<UN n0="A" n1="B" n2="C" n3="D"/>'),
            _make_frame(9, 1701, "in", '<TAIKYOKU oya="0"/>'),
            _make_frame(10, 1800, "out", "<NEXTREADY />"),
            _make_frame(11, 1900, "in", '<INIT seed="0,0,0,1,1,0" ten="250,250,250,250" oya="0" hai="0,1,2,3,4,5,6,7,8,9,10,11,12"/>'),
            _make_frame(12, 2000, "in", "<T13/>"),
            _make_frame(13, 2100, "in", "<D13/>"),
        ]
        steps = build_replay_steps(frames)
        return CaptureSession(Path("synthetic.jsonl"), "130/0005", "test", tuple(frames), tuple(steps))

    def test_dual_client_barrier_sync_and_byte_parity(self) -> None:
        session = self._synthetic_session()
        sent_labels: list[str] = []
        server = SynchronizedReplayServer(
            session,
            ReplayConfig(port=0, expected_clients=2, speed=0.0, lobby_delay_ms=0, barrier_timeout_s=5.0),
            on_step_sent=lambda step, _frames: sent_labels.append(step.label),
        )
        port = server.start()
        received: dict[str, list[bytes]] = {"origin": [], "rebuild": []}
        errors: list[BaseException] = []

        def run_client(name: str, extra_delay_s: float) -> None:
            try:
                with socket.create_connection(("127.0.0.1", port), timeout=5.0) as sock:
                    buf = bytearray()
                    sock.sendall(b'<Z />\x00<HELO name="NoName" sx="M" tid="w0" />\x00')
                    received[name].append(_recv_nul_frame(sock, buf))  # HELO

                    if extra_delay_s:
                        threading.Event().wait(extra_delay_s)
                    sock.sendall(b'<PXR V="1" />\x00')
                    received[name].append(_recv_nul_frame(sock, buf))  # LN
                    received[name].append(_recv_nul_frame(sock, buf))  # RANKING
                    received[name].append(_recv_nul_frame(sock, buf))  # GO

                    sock.sendall(b"<GOK />\x00")
                    received[name].append(_recv_nul_frame(sock, buf))  # UN
                    received[name].append(_recv_nul_frame(sock, buf))  # TAIKYOKU

                    sock.sendall(b"<NEXTREADY />\x00")
                    received[name].append(_recv_nul_frame(sock, buf))  # INIT
                    received[name].append(_recv_nul_frame(sock, buf))  # T13
                    received[name].append(_recv_nul_frame(sock, buf))  # D13
            except BaseException as exc:  # noqa: BLE001
                errors.append(exc)

        try:
            t1 = threading.Thread(target=run_client, args=("origin", 0.0))
            t2 = threading.Thread(target=run_client, args=("rebuild", 0.05))
            t1.start()
            t2.start()
            t1.join(timeout=5.0)
            t2.join(timeout=5.0)
            self.assertTrue(server.wait(timeout=5.0), "Server did not complete replay in time")
        finally:
            server.stop()

        self.assertEqual(errors, [])
        self.assertIsNone(server.error)
        self.assertEqual(received["origin"], received["rebuild"])
        self.assertEqual(len(received["origin"]), 9)
        self.assertEqual(len(sent_labels), len(session.steps))


if __name__ == "__main__":
    unittest.main()
