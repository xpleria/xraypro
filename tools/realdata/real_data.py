"""The demo with the real data of the test place, on one system; and two systems held against each other.

    real_data.py choose                           names the newest map extract and its MD5, for a GitHub step
    real_data.py load <extract> <md5> <folder>    loads map and terrain from their publishers and checks them
    real_data.py ask <data> <cache> <answers>     asks the built demo for every product
    real_data.py compare <answers> <answers>      what differs, target by target and pixel by pixel

The figures go to the console; in a GitHub run also into its summary and its notices, which need no login.
"""
import hashlib
import http.client
import itertools
import json
import math
import os
import platform
import re
import socket
import statistics
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.request
import zlib
from pathlib import Path

MAPS = "https://download.geofabrik.de/europe/germany/baden-wuerttemberg/tuebingen-regbez/"
GROUND = "https://opengeodata.lgl-bw.de/data/dgm/"
SURFACE = "https://copernicus-dem-30m.s3.amazonaws.com/"

# SHA-256 of the terrain files as loaded in December 2026. A publisher who replaces one makes the check fail.
TERRAIN = {
    GROUND + "dgm1_32_533_5276_2_bw.zip": "4c6c6fec32c0f49afa60e74fc7c6f64b79f21251538cd29b6c569d5c0a89a5be",
    GROUND + "dgm1_32_533_5278_2_bw.zip": "93780fdc3a90d6e514bff4c481ce2aeea68f08c1e99a8801d5c71c6d9c5e054a",
    GROUND + "dgm1_32_535_5276_2_bw.zip": "cf905d6d400ef8a59fabad55bf77ede737490c15448188f749b9a9c5b2ee1235",
    GROUND + "dgm1_32_535_5278_2_bw.zip": "eefbd4aed6762886cf46619d1dc84c25e71d1b6f8a67712173a12c737e5a73d9",
    GROUND + "dgm1_32_537_5276_2_bw.zip": "d1ad23cae1fa16cccaa95bacc051d27ba884d9bd715293acc2d566dd105b0f25",
    GROUND + "dgm1_32_537_5278_2_bw.zip": "9bec1542bbdbff2599bbdf552b6291c7ed92ef2babc293fc8766837e4efc3132",
}
for _tile, _sum in {
    "Copernicus_DSM_COG_10_N47_00_E008_00_DEM": "4e2917429d65e049a4f1ddee2093f7fc50f11d22d0fd7cee85f5c8334186d7fe",
    "Copernicus_DSM_COG_10_N47_00_E009_00_DEM": "ca0b7567f5e12b8c814500bcf434855fb2a1084248bb80d3c80a91169887817c",
    "Copernicus_DSM_COG_10_N47_00_E010_00_DEM": "81da8ebbaa01e294ebf5dac218c66db6ba9c6b6ebe6a45c19f112e339dddaa16",
}.items():
    TERRAIN[f"{SURFACE}{_tile}/{_tile}.tif"] = _sum

PRODUCTS = {
    "air": "/api/mti?type=air",
    "ground": "/api/mti?type=ground",
    "ships": "/api/mti?type=sea",
    "weather": "/api/weather",
    "ppi": "/api/ppi",
}
WITHOUT_MAP = ("air", "weather")
ATTEMPTS = 3
LOWEST_DECIBELS, HIGHEST_DECIBELS = -30, 0
DEMO = "http://127.0.0.1:5080"
LICENCE = """The answers for ground targets and ships and the ground picture (ppi) are derived from OpenStreetMap data,
(c) OpenStreetMap contributors. This folder is offered under the Open Database License 1.0,
https://opendatacommons.org/licenses/odbl/1-0/. The credits of the terrain data stand in each answer.
"""


def say(text):
    """One line for the console and, in a GitHub run, for the summary and the notices."""
    print(text, flush=True)
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(summary, "a", encoding="utf-8") as file:
            file.write(f"- {text}\n")


def notice(title, lines):
    """GitHub shows ten notices for each step, so many lines share one."""
    for line in lines:
        say(line)
    if os.environ.get("GITHUB_ACTIONS"):
        print(f"::notice title={title}::" + "%0A".join(line.replace("%", "%25") for line in lines), flush=True)


# Loading


class _Stay(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def refusals(host):
    """What each IPv4 address of a host says. Python names only the last error, on GitHub always that of IPv6."""
    found = []
    try:
        for *_, address in socket.getaddrinfo(host, 443, socket.AF_INET, socket.SOCK_STREAM):
            try:
                socket.create_connection(address, 15).close()
                found.append(f"{address[0]} answers")
            except OSError as error:
                found.append(f"{address[0]} {error}")
    except OSError as error:
        found.append(str(error))
    return "; ".join(found)


def patiently(what, action):
    """A publisher may refuse for a moment. The reasons are part of the failure."""
    reasons = []
    for attempt in range(ATTEMPTS):
        if attempt:
            time.sleep(60 * attempt)
        try:
            return action()
        except (OSError, http.client.HTTPException, ValueError) as error:
            reasons.append(f"{attempt + 1}. {type(error).__name__}: {error}")
            print(f"{what}, attempt {reasons[-1]}", flush=True)
    sys.exit("\n".join([f"{what} could not be loaded.", *reasons]))


def newest():
    try:
        urllib.request.build_opener(_Stay).open(urllib.request.Request(MAPS + "tuebingen-regbez-latest.osm.pbf", method="HEAD"), timeout=60)
    except urllib.error.HTTPError as answer:
        name = (answer.headers.get("Location") or "").rsplit("/", 1)[-1]
        if name.startswith("tuebingen-regbez-") and name.endswith(".osm.pbf"):
            return name
        raise
    raise ValueError("the publisher names no dated extract")


def published(extract):
    with urllib.request.urlopen(f"{MAPS}{extract}.md5", timeout=60) as answer:
        value = answer.read(200).decode("ascii", "replace").split()[0:1]
    if not value or not re.fullmatch("[0-9a-f]{32}", value[0]):
        raise ValueError(f"no MD5 but {value}")
    return value[0]


def choose():
    """The newest extract by its dated name and its checksum, so that both systems load and check the same file."""
    extract = patiently("The name of the map extract", newest)
    print(f"extract={extract}")
    print(f"md5={patiently(extract + '.md5', lambda: published(extract))}")


def fetch(url, target, method, expected):
    def once():
        digest = hashlib.new(method)
        with urllib.request.urlopen(url, timeout=120) as answer, open(target, "wb") as file:
            while part := answer.read(1 << 20):
                digest.update(part)
                file.write(part)
        if digest.hexdigest() != expected:
            raise ValueError(f"{target.stat().st_size} bytes with the checksum {digest.hexdigest()}, expected {expected}")
        return target.stat().st_size

    return patiently(target.name, once)


def load(extract, md5, folder):
    folder.mkdir(parents=True, exist_ok=True)
    start = time.time()
    host = MAPS.split("/")[2]
    reached = refusals(host)
    print(f"{host}: {reached}", flush=True)
    if "answers" not in reached:
        sys.exit(f"{host} does not answer: {reached}")
    size = fetch(MAPS + extract, folder / extract, "md5", md5)
    for url, expected in TERRAIN.items():
        size += fetch(url, folder / url.rsplit("/", 1)[-1], "sha256", expected)
    notice("Data", [f"{extract} (MD5 {md5}) and {len(TERRAIN)} terrain files, {size / 1e6:.0f} MB, complete after {time.time() - start:.0f} s"])


# Asking the demo


def request(path, method="GET"):
    try:
        with urllib.request.urlopen(urllib.request.Request(DEMO + path, method=method, data=b"" if method == "POST" else None), timeout=300) as answer:
            return answer.status, answer.read()
    except urllib.error.HTTPError as answer:
        return answer.code, answer.read()
    except OSError as error:
        return 0, str(error).encode()


def until(question, good, minutes, what):
    end = time.time() + 60 * minutes
    while True:
        answer = question()
        if good(answer):
            return answer
        if time.time() > end:
            sys.exit(f"{what}: not ready after {minutes} minutes, last answer {str(answer)[:300]}")
        time.sleep(2)


def output(project):
    return str(Path("samples") / project / "bin/Release/net10.0" / f"{project}.dll")


def ask(data, cache, answers):
    answers.mkdir(parents=True, exist_ok=True)
    (answers / "LICENCE.txt").write_text(LICENCE, encoding="utf-8")
    lines = []
    began = time.time()
    demo = subprocess.Popen(["dotnet", output("Xpleria.Xraypro.Demo"), "--data", str(data), "--cache", str(cache)])

    def status():
        if demo.poll() is not None:
            sys.exit(f"The demo ended with {demo.returncode}.")
        code, body = request("/api/status")
        return json.loads(body)["data"] if code == 200 else {"state": f"{code}"}

    try:
        state = until(status, lambda s: s["state"] in ("Ready", "Failed"), 30, "map data")
        if state["state"] != "Ready":
            sys.exit(f"map data: {state['message']}")
        lines.append(f"map ready after {time.time() - began:.0f} s")
        for name, path in PRODUCTS.items():
            start = time.time()
            code, body = until(lambda: request(path), lambda a: a[0] != 503, 10, name)
            if code != 200:
                sys.exit(f"{name}: {code} {body[:300]}")
            (answers / f"{name}.json").write_bytes(body)
            lines.append(f"{describe(name, json.loads(body))}, {time.time() - start:.1f} s")
        start = time.time()
        code, body = request("/api/sar?size=1000", "POST")
        if code != 200:
            sys.exit(f"SAR: {code} {body[:300]}")
        job = f"/api/sar/{json.loads(body)['id']}"
        state = until(lambda: json.loads(request(job)[1]), lambda s: s["state"] in ("done", "failed", "cancelled"), 10, "SAR")
        code, image = request(job + "/image")
        if state["state"] != "done" or code != 200 or not state["credits"]:
            sys.exit(f"SAR: {state}, image {code}")
        (answers / "sar-demo.png").write_bytes(image)
        lines.append(f"SAR: {len(image)} bytes, {time.time() - start:.1f} s")
    finally:
        demo.terminate()
        demo.wait()

    # The demo's image has 256 grey values and marks. This one shows small differences: 65,536 values, no marks.
    subprocess.run(
        ["dotnet", output("Xpleria.Xraypro.Sar.Demo"), "--data", str(data), "--cache", str(cache), "--place", "47.651,9.481",
         "--out", str(answers / "sar-fine.png"), "--bits", "16", "--marks", "off"], check=True)
    notice(f"The demo on {platform.system()}", [f"{platform.platform()}, {os.cpu_count()} processors", *lines])


def describe(name, answer):
    """One line on an answer; stops where it is empty or has lost its credits."""
    product = answer["product"]
    if "spokes" in product:
        echoes = sum(1 for spoke in product["spokes"] for value in spoke["blocks"] if value > 0)
        blocks = sum(len(spoke["blocks"]) for spoke in product["spokes"])
        text, empty = f"{len(product['spokes'])} spokes, {echoes} of {blocks} blocks above 0", echoes == 0
    else:
        text = f"{len(product['plots'])} plots, {len(product['tracks'])} tracks"
        empty = not product["tracks"]
    if empty:
        sys.exit(f"{name}: the answer is empty ({text}).")
    if name not in WITHOUT_MAP and "OpenStreetMap" not in answer["credits"]:
        sys.exit(f"{name}: the credits are missing.")
    return f"{name}: {text}"


# Comparing


def metres(a, b):
    """The distance of two near positions."""
    north = math.radians(a["latitudeDegrees"] - b["latitudeDegrees"]) * 6_371_000
    east = math.radians(a["longitudeDegrees"] - b["longitudeDegrees"]) * 6_371_000 * math.cos(math.radians(a["latitudeDegrees"]))
    return math.hypot(north, east, a["heightMetres"] - b["heightMetres"])


def spread(values):
    values = sorted(values)
    return f"median {statistics.median(values):.3g}, greatest {values[-1]:.3g}"


def targets(name, first, second):
    a, b = ({track["number"]: track for track in answer["tracks"]} for answer in (first, second))
    both = sorted(a.keys() & b.keys())
    lines = [f"{name}: tracks {len(a)} and {len(b)}, the same number in both {len(both)}"]
    if both:
        lines[0] += "; position in m: " + spread([metres(a[n]["position"], b[n]["position"]) for n in both])
        lines[0] += "; speed in m/s: " + spread([abs(a[n]["groundSpeedMetresPerSecond"] - b[n]["groundSpeedMetresPerSecond"]) for n in both])
    p, q = first["plots"], second["plots"]
    lines.append(f"{name}: plots {len(p)} and {len(q)}")
    if p and len(p) == len(q):
        lines[1] += "; position in m, in their order: " + spread([metres(x["position"], y["position"]) for x, y in zip(p, q)])
    return lines


def spokes(name, first, second):
    def flat(product, key):
        return [value for spoke in product["spokes"] for value in spoke.get(key) or []]

    a, b = flat(first, "blocks"), flat(second, "blocks")
    if len(a) != len(b):
        sys.exit(f"{name}: {len(a)} and {len(b)} blocks.")
    apart = [abs(x - y) for x, y in zip(a, b)]
    s, t = flat(first, "states"), flat(second, "states")
    states = sum(x != y for x, y in zip(s, t)) + abs(len(s) - len(t))
    return [f"{name}: {share(apart, 0)} of {len(a)} blocks differ, values from 0 to 1023: {spread(apart)}; {states} blocks with another state"]


def share(apart, limit):
    count = sum(value > limit for value in apart)
    return f"{count} ({100 * count / len(apart):.3g} %)"


def grey(path):
    """The grey values of an image as PngWriter writes it: one channel, each byte as the step from the pixel before."""
    data = path.read_bytes()
    at, packed, size = 8, [], None
    while at < len(data):
        length, kind = struct.unpack(">I4s", data[at:at + 8])
        body = data[at + 8:at + 8 + length]
        if kind == b"IHDR":
            size = struct.unpack(">IIBB", body[:10])
        elif kind == b"IDAT":
            packed.append(body)
        at += 12 + length
    if size is None:
        raise ValueError(f"{path.name}: no image")
    columns, rows, bits, colour = size
    raw = zlib.decompress(b"".join(packed))
    width = bits // 8
    line = 1 + columns * width
    if colour != 0 or width not in (1, 2) or len(raw) != rows * line:
        raise ValueError(f"{path.name}: not an image of PngWriter")
    values = []
    for start in range(0, len(raw), line):
        if raw[start] != 1:
            raise ValueError(f"{path.name}: another filter than PngWriter uses")
        channels = [list(itertools.accumulate(raw[start + 1 + i:start + line:width], lambda x, y: (x + y) & 255)) for i in range(width)]
        values += channels[0] if width == 1 else [256 * high + low for high, low in zip(*channels)]
    return columns, rows, values


def images(name, first, second, unit, scale, limits):
    a, b = grey(first), grey(second)
    if a[:2] != b[:2]:
        sys.exit(f"{name}: {a[:2]} and {b[:2]} pixels.")
    apart = [abs(x - y) * scale for x, y in zip(a[2], b[2])]
    ordered = sorted(apart)
    above = ", ".join(f"{share(apart, limit)} by more than {limit} {unit}" for limit in limits)
    return [f"{name}, {a[0]} x {a[1]} pixels: {share(apart, 0)} differ, {above}; "
            f"median {statistics.median(ordered):.3g}, 99 of 100 up to {ordered[len(ordered) * 99 // 100]:.3g}, greatest {ordered[-1]:.3g} {unit}"]


def compare(first, second):
    lines = []
    for name in PRODUCTS:
        a, b = (json.loads((folder / f"{name}.json").read_text(encoding="utf-8"))["product"] for folder in (first, second))
        lines += (spokes if "spokes" in a else targets)(name, a, b)
    lines += images("SAR of the demo", first / "sar-demo.png", second / "sar-demo.png", "grey values of 256", 1, [1])
    lines += images("SAR, fine", first / "sar-fine.png", second / "sar-fine.png", "dB",
                    (HIGHEST_DECIBELS - LOWEST_DECIBELS) / 65535, [0.01, 0.1, 1])
    notice("The two systems compared", lines)


def main(command="", *given):
    if command == "choose":
        choose()
    elif command == "load":
        load(given[0], given[1], Path(given[2]))
    elif command in ("ask", "compare"):
        {"ask": ask, "compare": compare}[command](*map(Path, given))
    else:
        sys.exit(__doc__)


if __name__ == "__main__":
    try:
        main(*sys.argv[1:])
    except (Exception, SystemExit) as end:
        # The log of a run needs a login, its annotations do not. On the error output, because "choose" is read by a step.
        if os.environ.get("GITHUB_ACTIONS"):
            text = f"{type(end).__name__}: {end}".replace("%", "%25").replace("\r", "").replace("\n", "%0A")
            print(f"::error title=Real data::{text}", file=sys.stderr, flush=True)
        raise
