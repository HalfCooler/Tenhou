"""Load and structure raw Tenhou origin session captures for synchronized replay."""

from __future__ import annotations

import base64
import json
import re
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path

RAW_FORMAT = "tenhou-origin-session-raw/1"
TAG_RE = re.compile(r"^<([A-Za-z][A-Za-z0-9_]*)")
OWARI_RE = re.compile(r'\bowari="[^"]+"')
SELF_DISCARD_UPPER_RE = re.compile(rb"^<D(?=[0-9])")

# S->C tags that mark key visual/protocol anchors (used for logging and Stage 3 snapshotting).
ANCHOR_TAGS = frozenset({"HELO", "LN", "GO", "UN", "TAIKYOKU", "INIT", "REINIT", "N", "REACH", "DORA", "AGARI", "RYUUKYOKU"})


@dataclass(frozen=True)
class CaptureFrame:
    seq: int
    at_ms: int
    direction: str  # "in" (S->C) or "out" (C->S)
    tag: str
    raw_bytes: bytes  # Includes trailing NUL byte (0x00)
    text: str

    @property
    def is_owari(self) -> bool:
        return self.tag in ("AGARI", "RYUUKYOKU") and bool(OWARI_RE.search(self.text))


@dataclass(frozen=True)
class ReplayStep:
    """A single synchronized server action: optionally wait for a C->S barrier, then send S->C frames."""

    index: int
    wait_for_tag: str | None  # e.g., "HELO", "PXR", "GOK", "NEXTREADY", or None
    delay_ms: int  # Recorded inter-frame delay before sending (0 if barrier-driven)
    frames: tuple[CaptureFrame, ...]
    label: str = ""


@dataclass(frozen=True)
class CaptureSession:
    path: Path
    origin_version: str
    origin_sha256: str
    frames: tuple[CaptureFrame, ...]
    steps: tuple[ReplayStep, ...] = field(default_factory=tuple)


def parse_tag(text: str) -> str:
    match = TAG_RE.match(text.lstrip())
    return match.group(1) if match else "UNKNOWN"


def _parse_timestamp_ms(iso_str: str) -> int:
    dt = datetime.fromisoformat(iso_str)
    return int(dt.timestamp() * 1000)


def is_raw_capture(path: Path | str) -> bool:
    """Return True if the JSONL file header declares tenhou-origin-session-raw/1."""
    capture_path = Path(path)
    if not capture_path.is_file():
        return False
    with capture_path.open("r", encoding="utf-8") as handle:
        for raw_line in handle:
            line = raw_line.strip()
            if not line:
                continue
            row = json.loads(line)
            return row.get("format") == RAW_FORMAT
    return False


def load_raw_capture(path: Path | str) -> CaptureSession:
    """Parse a tenhou-origin-session-raw/1 JSONL file and build a barrier-synced ReplayStep list."""
    capture_path = Path(path)
    if not capture_path.is_file():
        raise FileNotFoundError(f"Capture file not found: {capture_path}")

    origin_version = ""
    origin_sha256 = ""
    frames: list[CaptureFrame] = []

    with capture_path.open("r", encoding="utf-8") as handle:
        for line_no, raw_line in enumerate(handle, start=1):
            line = raw_line.strip()
            if not line:
                continue
            row = json.loads(line)
            if line_no == 1 and "format" in row:
                if row["format"] != RAW_FORMAT:
                    raise ValueError(f"Unsupported capture format {row['format']!r}; expected {RAW_FORMAT!r}")
                origin_version = str(row.get("origin_version", ""))
                origin_sha256 = str(row.get("origin_sha256", ""))
                continue

            if row.get("kind") != "frame" or "data_b64" not in row:
                continue

            raw_bytes = base64.b64decode(row["data_b64"], validate=True)
            if not raw_bytes.endswith(b"\x00"):
                raw_bytes = raw_bytes + b"\x00"
            direction = str(row["direction"])
            # Origin (tenhou.exe.c:83172) intentionally drops uppercase S->C <D{tile}/> in live
            # mode because it assumes the player clicked locally. Rewriting to lowercase <d{tile}/>
            # triggers server-forced self-discard in both Origin and Rebuild without manual clicks.
            if direction == "in" and SELF_DISCARD_UPPER_RE.match(raw_bytes):
                raw_bytes = b"<d" + raw_bytes[2:]
            body = raw_bytes[:-1]
            text = body.decode("utf-8", errors="backslashreplace")
            frames.append(
                CaptureFrame(
                    seq=int(row["seq"]),
                    at_ms=_parse_timestamp_ms(row["at"]),
                    direction=direction,
                    tag=parse_tag(text),
                    raw_bytes=raw_bytes,
                    text=text,
                )
            )

    steps = build_replay_steps(frames)
    return CaptureSession(
        path=capture_path,
        origin_version=origin_version,
        origin_sha256=origin_sha256,
        frames=tuple(frames),
        steps=tuple(steps),
    )


def build_replay_steps(frames: list[CaptureFrame]) -> list[ReplayStep]:
    """Convert raw bidirectional capture frames into barrier-synchronized S->C replay steps.

    Strategy:
    - Handshake & stage transitions use explicit C->S barriers so both Origin and Rebuild
      always advance together regardless of startup/animation jitter:
        * HELO (C->S) -> send S->C HELO
        * PXR  (C->S) -> send initial S->C LN (and optional RANKING)
        * GO   (S->C) -> sent automatically after lobby pause (no manual JOIN click required)
        * GOK  (C->S) -> send S->C UN + TAIKYOKU
        * NEXTREADY (C->S) -> send S->C INIT (or next round INIT after AGARI/RYUUKYOKU)
    - Extra lobby polling frames (subsequent LN / RANKING before GO) are skipped to keep
      the dual-client run deterministic and fast.
    - In-round S->C frames (T/U/V/W, D/E/F/G, N, REACH, DORA, AGARI, RYUUKYOKU, PROF, etc.)
      are paced by their recorded timestamp deltas.
    """
    inbound = [f for f in frames if f.direction == "in"]
    if not inbound:
        return []

    steps: list[ReplayStep] = []
    idx = 0
    n = len(inbound)

    # 1. HELO response (wait for C->S HELO)
    if idx < n and inbound[idx].tag == "HELO":
        steps.append(ReplayStep(len(steps), "HELO", 0, (inbound[idx],), "login:HELO"))
        idx += 1

    # 2. Initial lobby snapshot (wait for C->S PXR)
    lobby_burst: list[CaptureFrame] = []
    if idx < n and inbound[idx].tag == "LN":
        lobby_burst.append(inbound[idx])
        idx += 1
        if idx < n and inbound[idx].tag in ("RANKING", "RANK"):
            lobby_burst.append(inbound[idx])
            idx += 1
        steps.append(ReplayStep(len(steps), "PXR", 0, tuple(lobby_burst), "lobby:LN"))

    # Skip extra lobby polling frames until GO (or REINIT/SAIKAI for reconnect captures)
    while idx < n and inbound[idx].tag in ("LN", "RANKING", "RANK", "CHAT"):
        idx += 1

    prev_at_ms: int | None = None
    in_match = False

    while idx < n:
        frame = inbound[idx]

        # Match assignment: GO (trigger automatically after brief lobby settle)
        if frame.tag == "GO":
            steps.append(ReplayStep(len(steps), None, 0, (frame,), "match:GO"))
            in_match = True
            prev_at_ms = frame.at_ms
            idx += 1

            # Group UN + TAIKYOKU behind GOK barrier (or SAIKAI + REINIT behind GOK/SAIKAI)
            after_go: list[CaptureFrame] = []
            while idx < n and inbound[idx].tag in ("UN", "TAIKYOKU", "SAIKAI", "CHAT"):
                after_go.append(inbound[idx])
                idx += 1
                if after_go[-1].tag == "TAIKYOKU":
                    break
            if after_go:
                steps.append(ReplayStep(len(steps), "GOK", 0, tuple(after_go), "match:UN+TAIKYOKU"))
                prev_at_ms = after_go[-1].at_ms
            continue

        # Round start: INIT waits for both clients to finish intro / previous settlement and send NEXTREADY
        if frame.tag == "INIT":
            steps.append(ReplayStep(len(steps), "NEXTREADY", 0, (frame,), f"round:INIT#{frame.seq}"))
            prev_at_ms = frame.at_ms
            idx += 1
            continue

        # Reconnect snapshot: REINIT
        if frame.tag == "REINIT":
            steps.append(ReplayStep(len(steps), None, 100, (frame,), f"round:REINIT#{frame.seq}"))
            prev_at_ms = frame.at_ms
            idx += 1
            continue

        # Normal in-round or post-match frame
        delta_ms = 0 if prev_at_ms is None else max(0, frame.at_ms - prev_at_ms)
        label = f"frame:{frame.tag}#{frame.seq}" if in_match else f"post:{frame.tag}#{frame.seq}"
        steps.append(ReplayStep(len(steps), None, delta_ms, (frame,), label))
        prev_at_ms = frame.at_ms
        idx += 1

    return steps
