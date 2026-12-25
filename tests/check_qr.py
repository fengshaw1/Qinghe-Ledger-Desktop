"""Read only the synthetic WPF test captures. Never print an invitation."""
import base64
import io
import json
import re
import sys
import time
from pathlib import Path

try:
    from PIL import Image
    import zxingcpp
except ImportError:
    raise SystemExit(77)

folder = Path(__file__).resolve().parents[1] / "artifacts"

def decode(name):
    source = io.BytesIO(sys.stdin.buffer.read()) if name == "live" else folder / (name + ".png")
    with Image.open(source) as picture:
        return [r.text for r in zxingcpp.read_barcodes(picture.convert("RGB"))]

def read_offer(name, label="青禾的电脑"):
    links = decode(name)
    assert len(links) == 1, name
    link = links[0]
    match = re.fullmatch(r"qinghe://pair\?code=([A-Za-z0-9_-]+)", link)
    assert match and len(link) <= 2048, name
    code = match[1]
    raw = base64.urlsafe_b64decode(code + "=" * (-len(code) % 4))
    assert base64.urlsafe_b64encode(raw).decode().rstrip("=") == code
    offer = json.loads(raw)
    assert raw == json.dumps(offer, ensure_ascii=False, separators=(",", ":")).encode()
    assert list(offer) == ["v", "aud", "inviteId", "expiresAt", "label", "hostPin", "direct", "relay"]
    assert offer["v"] == 1 and offer["aud"] == "qinghe.mobile" and offer["relay"] is False
    assert offer["direct"] == "wss://192.168.1.108:48631" and offer["label"] == label
    assert re.fullmatch(r"[A-F0-9]{64}", offer["hostPin"])
    assert re.fullmatch(r"[A-Za-z0-9_-]{22}", offer["inviteId"])
    assert len(base64.urlsafe_b64decode(offer["inviteId"] + "==")) == 16
    assert isinstance(offer["expiresAt"], int) and len(str(offer["expiresAt"])) == 13
    return offer

if sys.argv[1:] == ["--scan-test-window"]:
    # Exchange this single, short-lived synthetic test result over anonymous
    # pipes with the WPF test only. Never write an invitation to a terminal.
    if sys.stdin.isatty() or sys.stdout.isatty():
        raise SystemExit(1)
    scanned = read_offer("live")
    now = time.time_ns() // 1_000_000
    assert now < scanned["expiresAt"] <= now + 120_000
    fields = {key: scanned[key] for key in ("direct", "hostPin", "inviteId")}
    sys.stdout.buffer.write(json.dumps(fields).encode("ascii"))
    raise SystemExit(0)

expected = read_offer("qr")
assert read_offer("qr-small") == expected and read_offer("qr-large") == expected
assert read_offer("qr-long", "禾" * 48)["inviteId"] != expected["inviteId"]
for name in ("expired", "connect", "port-busy", "waiting-query", "approval"):
    assert not decode(name), name
print("PASS independent QR decoding at three sizes / 48-character Chinese label / exact UTF-8 v1 payload / no expired QR")
