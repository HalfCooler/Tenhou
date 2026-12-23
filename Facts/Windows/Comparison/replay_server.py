"""Synchronized loopback TCP replay server for Tenhou.Client.Origin and Tenhou.Client."""

from __future__ import annotations

import logging
import socket
import threading
import time
from dataclasses import dataclass
from typing import Callable

from capture_loader import ANCHOR_TAGS, CaptureFrame, CaptureSession, ReplayStep, parse_tag

log = logging.getLogger("tenhou.comparison.server")

StepCallback = Callable[[ReplayStep, tuple[CaptureFrame, ...]], None]


@dataclass
class ReplayConfig:
    host: str = "127.0.0.1"
    port: int = 0  # 0 = bind an ephemeral free port
    expected_clients: int = 2
    speed: float = 1.0  # >1.0 speeds up inter-frame delays; 0 = no artificial delay
    max_gap_ms: int = 1200  # Clamp long human thinking pauses in captures
    lobby_delay_ms: int = 600  # Delay between LN and automatic GO push
    barrier_timeout_s: float = 120.0
    step_mode: bool = False  # Wait for Enter before each replay step


class _ClientSlot:
    def __init__(self, slot_id: int, sock: socket.socket, addr: tuple[str, int]) -> None:
        self.slot_id = slot_id
        self.sock = sock
        self.addr = addr
        self.name = f"client-{slot_id}"
        self.closed = False
        self.recv_lock = threading.Lock()
        self.received_tags: list[str] = []
        self.send_lock = threading.Lock()

    def send_raw(self, payload: bytes) -> None:
        with self.send_lock:
            self.sock.sendall(payload)

    def close(self) -> None:
        if not self.closed:
            self.closed = True
            try:
                self.sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            try:
                self.sock.close()
            except OSError:
                pass


class SynchronizedReplayServer:
    """Broadcasts S->C capture frames simultaneously to N clients with C->S barrier sync."""

    def __init__(
        self,
        session: CaptureSession,
        config: ReplayConfig | None = None,
        *,
        on_step_sent: StepCallback | None = None,
    ) -> None:
        self.session = session
        self.config = config or ReplayConfig()
        self.on_step_sent = on_step_sent

        self._server_sock: socket.socket | None = None
        self._bound_port: int = 0
        self._stop_event = threading.Event()
        self._state_cond = threading.Condition()
        self._clients: list[_ClientSlot] = []
        self._reader_threads: list[threading.Thread] = []
        self._accept_thread: threading.Thread | None = None
        self._replay_thread: threading.Thread | None = None
        self._completed = threading.Event()
        self._error: BaseException | None = None
        self.steps_sent: int = 0

    @property
    def port(self) -> int:
        return self._bound_port

    @property
    def error(self) -> BaseException | None:
        return self._error

    def start(self) -> int:
        sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        sock.bind((self.config.host, self.config.port))
        sock.listen(max(4, self.config.expected_clients))
        sock.settimeout(0.25)
        self._server_sock = sock
        self._bound_port = int(sock.getsockname()[1])

        self._accept_thread = threading.Thread(target=self._accept_loop, name="replay-accept", daemon=True)
        self._replay_thread = threading.Thread(target=self._replay_loop, name="replay-driver", daemon=True)
        self._accept_thread.start()
        self._replay_thread.start()
        log.info(
            "Replay server listening on %s:%d (expected_clients=%d, steps=%d)",
            self.config.host,
            self._bound_port,
            self.config.expected_clients,
            len(self.session.steps),
        )
        return self._bound_port

    def wait(self, timeout: float | None = None) -> bool:
        return self._completed.wait(timeout=timeout)

    def wait_for_connected_count(self, count: int, timeout: float | None = None) -> bool:
        """Wait until at least `count` clients have connected (or server stops)."""
        deadline = None if timeout is None else (time.monotonic() + timeout)
        with self._state_cond:
            while not self._stop_event.is_set() and not self._completed.is_set():
                if len(self._clients) >= count:
                    return True
                if deadline is not None:
                    remaining = deadline - time.monotonic()
                    if remaining <= 0:
                        return False
                    self._state_cond.wait(timeout=min(0.25, remaining))
                else:
                    self._state_cond.wait(timeout=0.25)
            return len(self._clients) >= count

    def stop(self) -> None:
        self._stop_event.set()
        with self._state_cond:
            self._state_cond.notify_all()
            clients = list(self._clients)
        for client in clients:
            client.close()
        if self._server_sock is not None:
            try:
                self._server_sock.close()
            except OSError:
                pass
            self._server_sock = None
        if self._accept_thread is not None:
            self._accept_thread.join(timeout=2.0)
        if self._replay_thread is not None:
            self._replay_thread.join(timeout=2.0)
        for thread in self._reader_threads:
            thread.join(timeout=1.0)

    def _accept_loop(self) -> None:
        assert self._server_sock is not None
        while not self._stop_event.is_set():
            try:
                conn, addr = self._server_sock.accept()
            except socket.timeout:
                continue
            except OSError:
                break

            with self._state_cond:
                if len(self._clients) >= self.config.expected_clients:
                    log.warning("Rejecting extra connection from %s:%d", addr[0], addr[1])
                    conn.close()
                    continue
                conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                conn.settimeout(0.25)
                slot = _ClientSlot(len(self._clients) + 1, conn, addr)
                self._clients.append(slot)
                log.info("Accepted %s from %s:%d (%d/%d)", slot.name, addr[0], addr[1], len(self._clients), self.config.expected_clients)
                reader = threading.Thread(target=self._read_client, args=(slot,), name=f"reader-{slot.name}", daemon=True)
                self._reader_threads.append(reader)
                reader.start()
                self._state_cond.notify_all()

    def _read_client(self, slot: _ClientSlot) -> None:
        buf = bytearray()
        while not self._stop_event.is_set() and not slot.closed:
            try:
                chunk = slot.sock.recv(4096)
            except socket.timeout:
                continue
            except OSError:
                break
            if not chunk:
                break
            buf.extend(chunk)
            while True:
                nul = buf.find(0)
                if nul < 0:
                    break
                raw_frame = bytes(buf[:nul])
                del buf[: nul + 1]
                if not raw_frame:
                    continue
                text = raw_frame.decode("utf-8", errors="backslashreplace")
                tag = parse_tag(text)
                log.debug("%s C->S: %s", slot.name, text)
                with self._state_cond:
                    slot.received_tags.append(tag)
                    self._state_cond.notify_all()
        with self._state_cond:
            slot.close()
            self._state_cond.notify_all()
        log.info("%s disconnected", slot.name)

    def _wait_all_connected(self) -> bool:
        deadline = time.monotonic() + self.config.barrier_timeout_s
        with self._state_cond:
            while not self._stop_event.is_set():
                if len(self._clients) >= self.config.expected_clients:
                    return True
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    return False
                self._state_cond.wait(timeout=min(0.5, remaining))
        return False

    def _wait_barrier(self, expected_tag: str) -> bool:
        """Wait until every connected client has sent at least one matching tag since last barrier."""
        deadline = time.monotonic() + self.config.barrier_timeout_s
        with self._state_cond:
            while not self._stop_event.is_set():
                if any(c.closed for c in self._clients):
                    raise ConnectionError(f"A client disconnected while waiting for barrier <{expected_tag}>")
                ready = all(expected_tag in c.received_tags for c in self._clients)
                if ready:
                    for c in self._clients:
                        pos = c.received_tags.index(expected_tag)
                        del c.received_tags[: pos + 1]
                    return True
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    pending = [c.name for c in self._clients if expected_tag not in c.received_tags]
                    raise TimeoutError(f"Timed out waiting for <{expected_tag}> from: {', '.join(pending)}")
                self._state_cond.wait(timeout=min(0.25, remaining))
        return False

    def _sleep_interruptible(self, seconds: float) -> bool:
        if seconds <= 0:
            return not self._stop_event.is_set()
        return not self._stop_event.wait(timeout=seconds)

    def _replay_loop(self) -> None:
        try:
            if not self._wait_all_connected():
                if not self._stop_event.is_set():
                    raise TimeoutError(
                        f"Timed out waiting for {self.config.expected_clients} client(s) to connect"
                    )
                return

            for step in self.session.steps:
                if self._stop_event.is_set():
                    break

                if step.wait_for_tag is not None:
                    log.info("[step %03d] Waiting for barrier <%s> (%s)...", step.index, step.wait_for_tag, step.label)
                    if not self._wait_barrier(step.wait_for_tag):
                        break
                else:
                    delay_ms = step.delay_ms
                    if step.label == "match:GO":
                        delay_ms = self.config.lobby_delay_ms
                    elif self.config.max_gap_ms >= 0:
                        delay_ms = min(delay_ms, self.config.max_gap_ms)
                    if self.config.speed <= 0:
                        delay_s = 0.0
                    else:
                        delay_s = (delay_ms / 1000.0) / self.config.speed
                    if not self._sleep_interruptible(delay_s):
                        break

                if self.config.step_mode:
                    tags = ", ".join(f.tag for f in step.frames)
                    input(f"[step {step.index:03d}] Press Enter to broadcast [{tags}] ({step.label})... ")

                payload = b"".join(f.raw_bytes for f in step.frames)
                with self._state_cond:
                    clients = list(self._clients)
                for client in clients:
                    client.send_raw(payload)

                self.steps_sent += 1
                tags_summary = ",".join(f.tag for f in step.frames)
                if any(f.tag in ANCHOR_TAGS for f in step.frames):
                    log.info("[step %03d] Broadcast ANCHOR [%s] (%d bytes) to %d client(s)", step.index, tags_summary, len(payload), len(clients))
                else:
                    log.debug("[step %03d] Broadcast [%s] (%d bytes)", step.index, tags_summary, len(payload))

                if self.on_step_sent is not None:
                    self.on_step_sent(step, step.frames)

            log.info("Replay finished (%d/%d steps sent).", self.steps_sent, len(self.session.steps))
        except BaseException as exc:  # noqa: BLE001
            self._error = exc
            log.error("Replay server aborted: %s", exc)
        finally:
            self._completed.set()
