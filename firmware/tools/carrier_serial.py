#!/usr/bin/env python3
"""Fala o protocolo do Carrier (protocol/PROTOCOL.md §3) pela serial, para
testar as placas sem o app.

Uso rápido (dentro de firmware/):

    python tools/carrier_serial.py ports
    python tools/carrier_serial.py info COM5
    python tools/carrier_serial.py listen COM6 --addr B0000002
    python tools/carrier_serial.py send COM5 --src A0000001 --dst B0000002 "olá"
    python tools/carrier_serial.py test COM5 COM6        # teste ponta a ponta
    python tools/carrier_serial.py selftest              # sem hardware

Precisa só do pyserial (já vem com o PlatformIO): `pip install pyserial`.

ATENÇÃO: este script envia o corpo das mensagens EM CLARO (flag ENCRYPTED
desligada), só para teste de rádio. Os apps de verdade sempre cifram (§5).
"""

from __future__ import annotations

import argparse
import random
import struct
import sys
import time
from dataclasses import dataclass, field

PROTOCOL_VERSION = 0
BROADCAST = 0xFFFFFFFF
HEADER_SIZE = 15

# Comandos (app → dispositivo); a resposta é cmd | 0x80.
HELLO, SET_ADDRESSES, SET_RADIO, GET_RADIO, TX, GET_STATS, SET_RELAY, GET_NEIGHBORS = range(1, 9)
RESPONSE_BIT = 0x80
# Eventos espontâneos (seq = 0)
EVT_RX, EVT_LOG, EVT_ERROR = 0xA0, 0xA1, 0xBF

TYPE_DATA, TYPE_ACK, TYPE_BEACON = 1, 2, 3
TYPE_NAMES = {TYPE_DATA: "DATA", TYPE_ACK: "ACK", TYPE_BEACON: "BEACON"}
FLAG_ACK_REQ, FLAG_FRAG, FLAG_ENCRYPTED = 0x01, 0x02, 0x04

STATUS_NAMES = {
    0: "ok",
    1: "CRC inválido",
    2: "comando desconhecido",
    3: "parâmetro inválido",
    4: "fila cheia",
    5: "limite de tempo de ar atingido",
    6: "falha no rádio",
}
LOG_LEVELS = {0: "debug", 1: "info", 2: "aviso", 3: "erro"}
HW_NAMES = {1: "ESP32", 2: "ESP8266"}


# --------------------------------------------------------------- codecs

def cobs_encode(data: bytes) -> bytes:
    out = bytearray(b"\x00")
    code_pos, code = 0, 1
    for b in data:
        if b == 0:
            out[code_pos] = code
            code_pos, code = len(out), 1
            out.append(0)
        else:
            out.append(b)
            code += 1
            if code == 0xFF:
                out[code_pos] = code
                code_pos, code = len(out), 1
                out.append(0)
    out[code_pos] = code
    return bytes(out)


def cobs_decode(data: bytes) -> bytes:
    out = bytearray()
    i = 0
    while i < len(data):
        code = data[i]
        i += 1
        if code == 0:
            raise ValueError("byte 0x00 dentro do bloco COBS")
        for _ in range(code - 1):
            if i >= len(data) or data[i] == 0:
                raise ValueError("bloco COBS truncado")
            out.append(data[i])
            i += 1
        if code != 0xFF and i < len(data):
            out.append(0)
    return bytes(out)


def crc16(data: bytes, crc: int = 0xFFFF) -> int:
    """CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF)."""
    for b in data:
        crc ^= b << 8
        for _ in range(8):
            crc = ((crc << 1) ^ 0x1021) if crc & 0x8000 else (crc << 1)
            crc &= 0xFFFF
    return crc


def encode_frame(cmd: int, seq: int, payload: bytes = b"") -> bytes:
    body = bytes([cmd, seq]) + payload
    return cobs_encode(body + struct.pack("<H", crc16(body))) + b"\x00"


@dataclass
class Frame:
    cmd: int
    seq: int
    payload: bytes


def decode_frame(raw: bytes) -> Frame:
    data = cobs_decode(raw)
    if len(data) < 4:
        raise ValueError("quadro curto demais")
    body, (crc,) = data[:-2], struct.unpack("<H", data[-2:])
    if crc16(body) != crc:
        raise ValueError("CRC inválido")
    return Frame(body[0], body[1], body[2:])


@dataclass
class RadioHeader:
    type: int
    flags: int
    ttl: int
    hops: int
    src: int
    dst: int
    msg_id: int
    frag_idx: int = 0
    frag_count: int = 1
    version: int = PROTOCOL_VERSION

    def pack(self) -> bytes:
        out = bytes([
            (self.version << 4) | (self.type & 0x0F),
            self.flags,
            ((self.ttl & 0x0F) << 4) | (self.hops & 0x0F),
        ]) + struct.pack("<III", self.src, self.dst, self.msg_id)
        if self.flags & FLAG_FRAG:
            out += bytes([self.frag_idx, self.frag_count])
        return out

    @classmethod
    def unpack(cls, pkt: bytes) -> tuple["RadioHeader", bytes]:
        if len(pkt) < HEADER_SIZE:
            raise ValueError("pacote menor que o cabeçalho")
        src, dst, msg_id = struct.unpack("<III", pkt[3:15])
        h = cls(type=pkt[0] & 0x0F, flags=pkt[1], ttl=pkt[2] >> 4, hops=pkt[2] & 0x0F,
                src=src, dst=dst, msg_id=msg_id, version=pkt[0] >> 4)
        body = pkt[HEADER_SIZE:]
        if h.flags & FLAG_FRAG:
            h.frag_idx, h.frag_count = body[0], body[1]
            body = body[2:]
        return h, body


@dataclass
class RadioConfig:
    freq_hz: int = 433_000_000
    bw_hz: int = 125_000
    sf: int = 9
    cr: int = 5
    tx_power_dbm: int = 14
    sync_word: int = 0x12
    preamble: int = 8

    FORMAT = "<IIBBbBH"

    def pack(self) -> bytes:
        return struct.pack(self.FORMAT, self.freq_hz, self.bw_hz, self.sf, self.cr,
                           self.tx_power_dbm, self.sync_word, self.preamble)

    @classmethod
    def unpack(cls, b: bytes) -> "RadioConfig":
        return cls(*struct.unpack(cls.FORMAT, b))

    def __str__(self) -> str:
        return (f"{self.freq_hz / 1e6:.3f} MHz, BW {self.bw_hz / 1e3:g} kHz, SF{self.sf}, "
                f"CR 4/{self.cr}, {self.tx_power_dbm} dBm, sync 0x{self.sync_word:02X}, "
                f"preâmbulo {self.preamble}")


def build_test_packet(src: int, dst: int, text: str, ttl: int = 3, msg_id: int | None = None,
                      ack_req: bool = False) -> bytes:
    """Pacote DATA com o texto EM CLARO (content_type 0x01 + UTF-8)."""
    h = RadioHeader(type=TYPE_DATA, flags=FLAG_ACK_REQ if ack_req else 0, ttl=ttl, hops=0,
                    src=src, dst=dst,
                    msg_id=msg_id if msg_id is not None else random.getrandbits(32))
    pkt = h.pack() + b"\x01" + text.encode("utf-8")
    if len(pkt) > 255:
        raise ValueError(f"pacote com {len(pkt)} bytes; o máximo é 255")
    return pkt


def addr(s: str) -> int:
    value = int(s, 16)
    if not 0 <= value <= 0xFFFFFFFF:
        raise argparse.ArgumentTypeError("endereço precisa ter até 8 dígitos hex")
    return value


def describe_packet(pkt: bytes) -> str:
    try:
        h, body = RadioHeader.unpack(pkt)
    except ValueError as e:
        return f"pacote inválido ({e}): {pkt.hex()}"
    kind = TYPE_NAMES.get(h.type, f"tipo {h.type}")
    parts = [f"{kind} {h.src:08X} → {h.dst:08X}", f"msg_id {h.msg_id}",
             f"TTL {h.ttl}, {h.hops} salto(s)"]
    if h.flags & FLAG_FRAG:
        parts.append(f"fragmento {h.frag_idx + 1}/{h.frag_count}")
    if h.type == TYPE_BEACON and len(body) >= 6:
        node_id, caps, count = struct.unpack("<IBB", body[:6])
        addrs = struct.unpack(f"<{count}I", body[6:6 + 4 * count]) if len(body) >= 6 + 4 * count else ()
        parts.append(f"nó {node_id:08X}, atende {', '.join(f'{a:08X}' for a in addrs) or 'ninguém'}")
    elif h.flags & FLAG_ENCRYPTED:
        parts.append(f"corpo cifrado, {len(body)} bytes")
    elif body[:1] == b"\x01":
        parts.append(f"texto em claro: {body[1:].decode('utf-8', 'replace')!r}")
    elif body:
        parts.append(f"corpo {body.hex()}")
    return " · ".join(parts)


def format_event(f: Frame) -> str:
    if f.cmd == EVT_RX and len(f.payload) >= 3:
        rssi, snr_q = struct.unpack("<hb", f.payload[:3])
        return f"[RX] RSSI {rssi} dBm, SNR {snr_q / 4:.2f} dB · {describe_packet(f.payload[3:])}"
    if f.cmd == EVT_LOG and f.payload:
        level = LOG_LEVELS.get(f.payload[0], str(f.payload[0]))
        return f"[LOG {level}] {f.payload[1:].decode('utf-8', 'replace')}"
    if f.cmd == EVT_ERROR and len(f.payload) >= 2:
        return f"[ERRO] {STATUS_NAMES.get(f.payload[0], f.payload[0])} (seq {f.payload[1]})"
    return f"[evento 0x{f.cmd:02X}] {f.payload.hex()}"


# --------------------------------------------------------------- link serial

class DeviceError(RuntimeError):
    pass


@dataclass
class Device:
    port: str
    reset: bool = True
    verbose: bool = False
    events: list[Frame] = field(default_factory=list)

    def __post_init__(self) -> None:
        try:
            import serial  # pyserial
        except ImportError:
            sys.exit("Falta o pyserial: python -m pip install pyserial")
        self._seq = random.randint(1, 255)
        self._buf = bytearray()
        ser = serial.Serial()
        ser.port = self.port
        ser.baudrate = 115200
        ser.timeout = 0.05
        if not self.reset:
            # Abre sem mexer em DTR/RTS, para não reiniciar a placa.
            ser.dtr = False
            ser.rts = False
        # Alguns programas abrem portas COM de tempos em tempos e as deixam
        # ocupadas por instantes; tenta por até 15 s antes de desistir.
        deadline = time.monotonic() + 15
        while True:
            try:
                ser.open()
                break
            except serial.SerialException:
                if time.monotonic() >= deadline:
                    raise
                time.sleep(0.1)
        self.ser = ser
        if self.reset:
            # Abrir a porta costuma reiniciar o ESP. Espera o boot e joga fora o lixo.
            ser.dtr = False
            ser.rts = True
            time.sleep(0.1)
            ser.rts = False
            time.sleep(2.0)
        ser.reset_input_buffer()

    def close(self) -> None:
        self.ser.close()

    def _next_seq(self) -> int:
        self._seq = self._seq % 255 + 1  # 1..255; o 0 é dos eventos
        return self._seq

    def read_frame(self, timeout: float) -> Frame | None:
        deadline = time.monotonic() + timeout
        while True:
            idx = self._buf.find(b"\x00")
            while idx >= 0:
                raw = bytes(self._buf[:idx])
                del self._buf[:idx + 1]
                if raw:
                    try:
                        frame = decode_frame(raw)
                    except ValueError as e:
                        if self.verbose:
                            print(f"  ({self.port}: quadro descartado: {e})")
                    else:
                        if self.verbose:
                            print(f"  {self.port} ← {frame.cmd:02X} seq {frame.seq} {frame.payload.hex()}")
                        return frame
                idx = self._buf.find(b"\x00")
            if time.monotonic() >= deadline:
                return None
            chunk = self.ser.read(256)
            if chunk:
                self._buf += chunk

    def request(self, cmd: int, payload: bytes = b"", timeout: float = 3.0) -> bytes:
        seq = self._next_seq()
        if self.verbose:
            print(f"  {self.port} → {cmd:02X} seq {seq} {payload.hex()}")
        self.ser.write(encode_frame(cmd, seq, payload))
        deadline = time.monotonic() + timeout
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise DeviceError(f"{self.port}: sem resposta ao comando 0x{cmd:02X}")
            f = self.read_frame(remaining)
            if f is None:
                continue
            if f.seq == 0:
                if f.cmd == EVT_ERROR and len(f.payload) >= 2 and f.payload[1] == seq:
                    raise DeviceError(f"{self.port}: {STATUS_NAMES.get(f.payload[0], f.payload[0])}")
                self.events.append(f)
                continue
            if f.cmd == (cmd | RESPONSE_BIT) and f.seq == seq:
                return f.payload

    def pop_events(self) -> list[Frame]:
        ev, self.events = self.events, []
        return ev

    # ---- comandos

    def hello(self) -> dict:
        p = self.request(HELLO, bytes([PROTOCOL_VERSION]))
        proto, hw, node_id, caps, max_packet, fw_len = struct.unpack("<BBIBBB", p[:9])
        return {
            "proto_version": proto,
            "hw": HW_NAMES.get(hw, f"desconhecido ({hw})"),
            "node_id": f"{node_id:08X}",
            "ble": bool(caps & 0x01),
            "repetidor": bool(caps & 0x02),
            "max_packet": max_packet,
            "fw_version": p[9:9 + fw_len].decode("utf-8", "replace"),
        }

    def _status(self, cmd: int, payload: bytes) -> None:
        status = self.request(cmd, payload)[0]
        if status != 0:
            raise DeviceError(f"{self.port}: {STATUS_NAMES.get(status, status)}")

    def set_addresses(self, addrs: list[int]) -> None:
        self._status(SET_ADDRESSES, bytes([len(addrs)]) + b"".join(struct.pack("<I", a) for a in addrs))

    def get_radio(self) -> RadioConfig:
        return RadioConfig.unpack(self.request(GET_RADIO))

    def set_radio(self, cfg: RadioConfig) -> None:
        self._status(SET_RADIO, cfg.pack())

    def set_relay(self, enabled: bool) -> None:
        self._status(SET_RELAY, bytes([1 if enabled else 0]))

    def tx(self, packet: bytes, timeout: float = 20.0) -> int:
        """Transmite e devolve o tempo de ar em ms."""
        p = self.request(TX, packet, timeout=timeout)
        status, airtime = struct.unpack("<BH", p[:3])
        if status != 0:
            raise DeviceError(f"{self.port}: TX falhou: {STATUS_NAMES.get(status, status)}")
        return airtime

    def stats(self) -> dict:
        names = ("uptime_s", "rx", "tx", "relayed", "dup_dropped", "airtime_ms_1h")
        return dict(zip(names, struct.unpack("<6I", self.request(GET_STATS)[:24])))

    def neighbors(self) -> list[dict]:
        p = self.request(GET_NEIGHBORS)
        out = []
        for i in range(p[0]):
            node_id, rssi, snr_q, age = struct.unpack("<IhbH", p[1 + 9 * i:10 + 9 * i])
            out.append({"node_id": f"{node_id:08X}", "rssi": rssi, "snr": snr_q / 4, "last_seen_s": age})
        return out


# --------------------------------------------------------------- subcomandos

def open_device(args) -> Device:
    return Device(args.port, reset=not args.no_reset, verbose=args.verbose)


def print_dict(d: dict) -> None:
    for k, v in d.items():
        print(f"  {k:14} {v}")


def cmd_ports(args) -> int:
    try:
        from serial.tools import list_ports
    except ImportError:
        sys.exit("Falta o pyserial: python -m pip install pyserial")
    ports = list(list_ports.comports())
    if not ports:
        print("Nenhuma porta serial encontrada.")
    for p in ports:
        print(f"{p.device:8} {p.description}")
    return 0


def cmd_info(args) -> int:
    dev = open_device(args)
    print(f"{args.port}:")
    print_dict(dev.hello())
    print(f"  {'rádio':14} {dev.get_radio()}")
    return 0


def cmd_radio(args) -> int:
    dev = open_device(args)
    dev.hello()
    cfg = dev.get_radio()
    changes = {k: getattr(args, k) for k in ("freq_hz", "bw_hz", "sf", "cr", "tx_power_dbm",
                                             "sync_word", "preamble") if getattr(args, k) is not None}
    if changes:
        for k, v in changes.items():
            setattr(cfg, k, v)
        dev.set_radio(cfg)
        print("Configuração aplicada (volta ao padrão quando a placa reinicia).")
        cfg = dev.get_radio()
    print(f"{args.port}: {cfg}")
    return 0


def cmd_stats(args) -> int:
    dev = open_device(args)
    dev.hello()
    print(f"{args.port}:")
    print_dict(dev.stats())
    return 0


def cmd_neighbors(args) -> int:
    dev = open_device(args)
    dev.hello()
    nbs = dev.neighbors()
    if not nbs:
        print("Nenhum vizinho ainda (o 1º BEACON sai de 5 a 30 s depois do boot).")
    for n in nbs:
        print(f"  {n['node_id']}  RSSI {n['rssi']} dBm  SNR {n['snr']:.2f} dB  visto há {n['last_seen_s']} s")
    return 0


def cmd_relay(args) -> int:
    dev = open_device(args)
    dev.hello()
    dev.set_relay(args.state == "on")
    print(f"Repetidor {'ligado' if args.state == 'on' else 'desligado'}.")
    return 0


def cmd_send(args) -> int:
    dev = open_device(args)
    dev.hello()
    dev.set_addresses([args.src])
    pkt = build_test_packet(args.src, args.dst, args.text, ttl=args.ttl, ack_req=args.ack_req)
    airtime = dev.tx(pkt)
    print(f"Enviado ({len(pkt)} bytes, {airtime} ms no ar): {describe_packet(pkt)}")
    return 0


def cmd_listen(args) -> int:
    dev = open_device(args)
    info = dev.hello()
    if args.addr:
        dev.set_addresses(args.addr)
    shown = ", ".join(f"{a:08X}" for a in args.addr) or "nenhum (só broadcast e BEACON)"
    print(f"Escutando {args.port} (nó {info['node_id']}); endereços: {shown}. Ctrl+C para sair.")
    try:
        while True:
            for ev in dev.pop_events():
                print(format_event(ev))
            f = dev.read_frame(0.5)
            if f is not None:
                print(format_event(f))
    except KeyboardInterrupt:
        print()
    return 0


def wait_rx(dev: Device, msg_id: int, timeout: float) -> Frame | None:
    deadline = time.monotonic() + timeout
    pending = dev.pop_events()
    while True:
        for ev in pending:
            if ev.cmd == EVT_RX and len(ev.payload) >= 3 + HEADER_SIZE:
                h, _ = RadioHeader.unpack(ev.payload[3:])
                if h.msg_id == msg_id:
                    return ev
            if ev.cmd != EVT_RX:
                print(f"    {dev.port}: {format_event(ev)}")
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return None
        f = dev.read_frame(min(remaining, 0.5))
        pending = [f] if f is not None else []


def cmd_test(args) -> int:
    """Teste ponta a ponta entre duas placas ligadas no mesmo PC."""
    addr_a, addr_b, group_b = 0xA0000001, 0xB0000002, 0x6B000003
    print(f"Abrindo {args.port_a} e {args.port_b}...")
    a = Device(args.port_a, reset=not args.no_reset, verbose=args.verbose)
    b = Device(args.port_b, reset=not args.no_reset, verbose=args.verbose)
    failures = 0

    def check(name: str, ok: bool, detail: str = "") -> None:
        nonlocal failures
        failures += 0 if ok else 1
        print(f"  [{'OK' if ok else 'FALHOU'}] {name}{' · ' + detail if detail else ''}")

    try:
        ia, ib = a.hello(), b.hello()
        check("HELLO nas duas placas", True,
              f"A = {ia['hw']} nó {ia['node_id']}, B = {ib['hw']} nó {ib['node_id']}")
        check("mesma versão de protocolo", ia["proto_version"] == ib["proto_version"] == PROTOCOL_VERSION)

        ra, rb = a.get_radio(), b.get_radio()
        check("mesma configuração de rádio", ra == rb, str(ra) if ra == rb else f"A: {ra} / B: {rb}")

        a.set_addresses([addr_a])
        b.set_addresses([addr_b, group_b])
        check("SET_ADDRESSES", True, f"A = {addr_a:08X}, B = {addr_b:08X} + grupo {group_b:08X}")

        for n in range(1, args.count + 1):
            for src_dev, dst_dev, src, dst, label in ((a, b, addr_a, addr_b, "A → B"),
                                                       (b, a, addr_b, addr_a, "B → A")):
                text = f"teste {n} {label}"
                pkt = build_test_packet(src, dst, text)
                msg_id = RadioHeader.unpack(pkt)[0].msg_id
                airtime = src_dev.tx(pkt)
                ev = wait_rx(dst_dev, msg_id, args.timeout)
                if ev is None:
                    check(f"{label} #{n}", False, f"não chegou em {args.timeout:g} s ({airtime} ms no ar)")
                else:
                    rssi, snr_q = struct.unpack("<hb", ev.payload[:3])
                    _, body = RadioHeader.unpack(ev.payload[3:])
                    got = body[1:].decode("utf-8", "replace")
                    check(f"{label} #{n}", got == text,
                          f"{airtime} ms no ar, RSSI {rssi} dBm, SNR {snr_q / 4:.2f} dB")

        # PROTOCOL.md §4.3, regra 2: a cópia repetida para um grupo é descartada; a cópia
        # repetida para o usuário conectado é entregue de novo (para o app reconfirmar).
        for dst, label, want_again in ((group_b, "deduplicação (grupo)", False),
                                       (addr_b, "cópia repetida para o usuário", True)):
            pkt = build_test_packet(addr_a, dst, "duplicada")
            msg_id = RadioHeader.unpack(pkt)[0].msg_id
            a.tx(pkt)
            first = wait_rx(b, msg_id, args.timeout)
            a.tx(pkt)
            second = wait_rx(b, msg_id, args.timeout if want_again else min(args.timeout, 5.0))
            again = second is not None
            check(label, first is not None and again == want_again,
                  "a 2ª cópia foi entregue de novo" if again else "a 2ª cópia foi descartada")

        sa, sb = a.stats(), b.stats()
        print(f"  Estatísticas A: {sa}")
        print(f"  Estatísticas B: {sb}")
    except DeviceError as e:
        check("comunicação com a placa", False, str(e))
    finally:
        a.close()
        b.close()

    print("RESULTADO:", "tudo certo" if failures == 0 else f"{failures} falha(s)")
    return 0 if failures == 0 else 1


def cmd_selftest(args) -> int:
    """Confere os codecs deste script com valores conhecidos (sem hardware)."""
    checks = [
        ("CRC-16 de '123456789' = 0x29B1", crc16(b"123456789") == 0x29B1),
        ("COBS 00 → 01 01", cobs_encode(b"\x00") == b"\x01\x01"),
        ("COBS 11 22 00 33 → 03 11 22 02 33", cobs_encode(bytes.fromhex("11220033")) == bytes.fromhex("0311220233")),
        ("COBS 254 bytes sem zero → FF … 01",
         cobs_encode(bytes(range(1, 255))) == b"\xff" + bytes(range(1, 255)) + b"\x01"),
        ("COBS ida e volta", all(cobs_decode(cobs_encode(d)) == d for d in
                                 (b"", b"\x00\x00", bytes(range(256)) * 2, bytes(300)))),
        ("RadioConfig padrão = 400ecf1948e80100 09050e120800",
         RadioConfig().pack().hex() == "400ecf1948e8010009050e120800"),
        ("cabeçalho DATA igual ao do teste do firmware",
         RadioHeader(TYPE_DATA, FLAG_ACK_REQ | FLAG_ENCRYPTED, 3, 0, 0xA3F2091C, 0x01020304, 42).pack().hex()
         == "0105301c09f2a3040302012a000000"),
    ]
    frame = encode_frame(HELLO, 7, b"\x00")
    f = decode_frame(frame[:-1])
    checks.append(("quadro HELLO ida e volta", (f.cmd, f.seq, f.payload) == (HELLO, 7, b"\x00")))
    pkt = build_test_packet(1, 2, "olá", msg_id=5)
    h, body = RadioHeader.unpack(pkt)
    checks.append(("pacote de teste ida e volta", (h.src, h.dst, h.msg_id, body) == (1, 2, 5, b"\x01" + "olá".encode())))

    failures = 0
    for name, ok in checks:
        failures += 0 if ok else 1
        print(f"  [{'OK' if ok else 'FALHOU'}] {name}")
    print("RESULTADO:", "tudo certo" if failures == 0 else f"{failures} falha(s)")
    return 0 if failures == 0 else 1


def main(argv: list[str] | None = None) -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")

    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--no-reset", action="store_true",
                        help="não reinicia a placa ao abrir a porta (DTR/RTS)")
    common.add_argument("-v", "--verbose", action="store_true", help="mostra os quadros trocados")

    p = argparse.ArgumentParser(description="Testa o firmware do Carrier pela serial (PROTOCOL.md §3).")
    sub = p.add_subparsers(dest="command", required=True)

    sub.add_parser("ports", help="lista as portas seriais").set_defaults(func=cmd_ports)
    sub.add_parser("selftest", help="confere os codecs deste script, sem hardware").set_defaults(func=cmd_selftest)

    s = sub.add_parser("info", parents=[common], help="HELLO + configuração do rádio")
    s.add_argument("port")
    s.set_defaults(func=cmd_info)

    s = sub.add_parser("radio", parents=[common], help="lê ou altera a configuração do rádio")
    s.add_argument("port")
    s.add_argument("--freq", dest="freq_hz", type=int, help="frequência em Hz (410000000–525000000)")
    s.add_argument("--bw", dest="bw_hz", type=int, help="largura de banda em Hz (ex.: 125000)")
    s.add_argument("--sf", type=int, help="spreading factor (7–12)")
    s.add_argument("--cr", type=int, help="coding rate 4/x (5–8)")
    s.add_argument("--power", dest="tx_power_dbm", type=int, help="potência em dBm (2–17)")
    s.add_argument("--sync", dest="sync_word", type=lambda v: int(v, 0), help="sync word (ex.: 0x12)")
    s.add_argument("--preamble", type=int, help="tamanho do preâmbulo (≥ 6)")
    s.set_defaults(func=cmd_radio)

    s = sub.add_parser("stats", parents=[common], help="estatísticas do nó")
    s.add_argument("port")
    s.set_defaults(func=cmd_stats)

    s = sub.add_parser("neighbors", parents=[common], help="vizinhos ouvidos por BEACON")
    s.add_argument("port")
    s.set_defaults(func=cmd_neighbors)

    s = sub.add_parser("relay", parents=[common], help="liga ou desliga o repetidor")
    s.add_argument("port")
    s.add_argument("state", choices=["on", "off"])
    s.set_defaults(func=cmd_relay)

    s = sub.add_parser("send", parents=[common], help="envia um texto de teste (em claro)")
    s.add_argument("port")
    s.add_argument("text")
    s.add_argument("--src", type=addr, default=0xA0000001, help="endereço de origem em hex (padrão A0000001)")
    s.add_argument("--dst", type=addr, default=BROADCAST, help="endereço de destino em hex (padrão broadcast)")
    s.add_argument("--ttl", type=int, default=3, choices=range(0, 16), metavar="0-15")
    s.add_argument("--ack-req", action="store_true", help="liga a flag ACK_REQ")
    s.set_defaults(func=cmd_send)

    s = sub.add_parser("listen", parents=[common], help="mostra RX, LOG e ERROR em tempo real")
    s.add_argument("port")
    s.add_argument("--addr", type=addr, nargs="*", default=[],
                   help="endereços deste app (o 1º é o do usuário), em hex")
    s.set_defaults(func=cmd_listen)

    s = sub.add_parser("test", parents=[common], help="teste ponta a ponta entre duas placas")
    s.add_argument("port_a")
    s.add_argument("port_b")
    s.add_argument("--count", type=int, default=3, help="mensagens em cada sentido (padrão 3)")
    s.add_argument("--timeout", type=float, default=10.0, help="espera por mensagem, em s (padrão 10)")
    s.set_defaults(func=cmd_test)

    args = p.parse_args(argv)
    try:
        return args.func(args)
    except DeviceError as e:
        print(f"Erro: {e}", file=sys.stderr)
        return 1
    except Exception as e:  # porta ocupada, placa desconectada etc.
        if type(e).__name__ == "SerialException":
            print(f"Erro na serial: {e}", file=sys.stderr)
            return 1
        raise


if __name__ == "__main__":
    sys.exit(main())
