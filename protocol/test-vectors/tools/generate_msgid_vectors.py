"""Generates msg-id.json: the per-device msg_id ranges of PROTOCOL.md §5.4.

Plain integer arithmetic, so it needs only the standard library:

    python protocol/test-vectors/tools/generate_msgid_vectors.py

Values are JSON numbers (u32), not hex, because they are counters rather than bytes.
"""

import json
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent

COUNTER_BITS = 29
COUNTER_LIMIT = (1 << COUNTER_BITS) - 1  # marks the range as exhausted; never used as a counter
RESTORE_JUMP = 1 << 24
BLOCK = 64  # reservation block used by the apps; not part of the protocol


def compose(device_index: int, counter: int) -> int:
    assert 0 <= device_index < 8 and 0 <= counter <= COUNTER_LIMIT
    return device_index << COUNTER_BITS | counter


def split(msg_id: int) -> tuple[int, int]:
    return msg_id >> COUNTER_BITS, msg_id & ((1 << COUNTER_BITS) - 1)


def range_end(msg_id: int) -> int:
    """The first id a device may not use: its range's exhausted mark."""
    return compose(split(msg_id)[0], COUNTER_LIMIT)


def restore(next_id: int):
    jumped = next_id + RESTORE_JUMP
    if split(next_id)[1] + RESTORE_JUMP >= COUNTER_LIMIT:
        return None
    return jumped


def compose_case(name, device_index, counter):
    msg_id = compose(device_index, counter)
    assert split(msg_id) == (device_index, counter)
    return {"name": name, "kind": "compose",
            "input": {"device_index": device_index, "counter": counter},
            "expected": {"msg_id": msg_id}}


def restore_case(name, next_id):
    jumped = restore(next_id)
    expected = {"exhausted": True} if jumped is None else {"exhausted": False, "next": jumped}
    return {"name": name, "kind": "restore", "input": {"next": next_id}, "expected": expected}


def allocate_case(name, stored, count):
    """Starts an allocator from a stored value and allocates `count` ids, as the apps do."""
    nxt = stored + 1 if split(stored)[1] == 0 else stored
    ids = []
    for _ in range(count):
        if nxt >= range_end(nxt):
            break
        ids.append(nxt)
        nxt += 1
    exhausted = nxt >= range_end(nxt)
    return {"name": name, "kind": "allocate", "input": {"stored": stored, "count": count},
            "expected": {"ids": ids, "exhausted": exhausted,
                         "device_index": split(ids[0] if ids else nxt)[0]}}


def main():
    cases = [
        compose_case("first id of device 0", 0, 1),
        compose_case("first id of device 3", 3, 1),
        compose_case("last usable id of device 0", 0, COUNTER_LIMIT - 1),
        compose_case("last usable id of device 7", 7, COUNTER_LIMIT - 1),
        allocate_case("new identity", 0, 3),
        allocate_case("resume after a stored reservation", 1234, 2),
        allocate_case("start of a linked device's range", compose(5, 0), 2),
        allocate_case("legacy counter after the old 2^30 restore jump is device 2", 0x40000123, 2),
        allocate_case("range ends without crossing into the next device", compose(0, COUNTER_LIMIT - 2), 3),
        allocate_case("exhausted mark allocates nothing", compose(6, COUNTER_LIMIT), 1),
        restore_case("restore jumps 2^24 inside the range", compose(1, 0x10)),
        restore_case("restore near the end of the range is exhausted", compose(1, COUNTER_LIMIT - RESTORE_JUMP)),
        restore_case("restore just before the limit still fits", compose(4, COUNTER_LIMIT - RESTORE_JUMP - 1)),
    ]
    doc = {
        "spec": "PROTOCOL.md §5.4",
        "protocol_version": 0,
        "generator": "tools/generate_msgid_vectors.py (standard library)",
        "constants": {"counter_bits": COUNTER_BITS, "counter_limit": COUNTER_LIMIT,
                      "restore_jump": RESTORE_JUMP, "max_devices": 8},
        "cases": cases,
    }
    (OUT / "msg-id.json").write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
