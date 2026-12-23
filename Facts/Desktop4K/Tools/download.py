"""Save public Desktop 4K files locally. Keep previous versioned scripts."""
import sys
from hashlib import sha256
from pathlib import Path
from urllib.request import Request, urlopen
from urllib.parse import urlsplit

root = Path(__file__).resolve().parent.parent / "Origin"
base = "https://tenhou.net/4/"
original = [base, base + "latest.js", "https://cdn.tenhou.net/4/inflate_min.js",
            "https://tenhou.net/ads/eventinfo.js",
            "https://cdn.tenhou.net/3/res/img/bglogow_0921x0651.png",
            *[f"https://cdn.tenhou.net/4/res/img/bg_lobby{i}.png" for i in range(3)]]
extra = ["https://cdn.tenhou.net/" + path for path in [
    *[f"4/res/lang/string20220614_{lang}.json" for lang in ("ja", "en", "zh")],
    "3/res/font/icons_20200502.ttf", "3/res/font/cwTeXQKaiT-Medium_20200430.ttf",
    "4/res/img/1/_bg9_1024x0768_080000.png",
    "4/res/img/3/_bg0_1024x0768_000100100.jpg",
]]
for url in (extra if "--extras" in sys.argv else original + extra):
    request = Request(url, headers={"Referer": base, "User-Agent": "Mozilla/5.0"})
    with urlopen(request, timeout=25) as response:
        data = response.read()
        name = Path(urlsplit(response.url).path).name if url != base else "index.html"
        if not data or (name.endswith(".png") and not data.startswith(b"\x89PNG")):
            raise ValueError(url)
        print(response.url, len(data), sha256(data).hexdigest())
        root.mkdir(exist_ok=True)
        (root / name).write_bytes(data)
