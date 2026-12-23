import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import real_data


def png(path, rows, width):
    """An image as PngWriter writes it: each byte is the step from the same byte of the pixel before."""
    raw = b""
    for row in rows:
        plain = b"".join(value.to_bytes(width, "big") for value in row)
        raw += b"\1" + bytes((byte - (plain[i - width] if i >= width else 0)) & 255 for i, byte in enumerate(plain))
    chunks = [(b"IHDR", struct.pack(">IIBBBBB", len(rows[0]), len(rows), 8 * width, 0, 0, 0, 0)), (b"IDAT", zlib.compress(raw)), (b"IEND", b"")]
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + b"".join(
        struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body)) for kind, body in chunks))
    return path


def track(number, latitude):
    return {"number": number, "position": {"latitudeDegrees": latitude, "longitudeDegrees": 9.0, "heightMetres": 0.0},
            "groundSpeedMetresPerSecond": 5.0}


class CompareTests(unittest.TestCase):
    def test_grey_values_come_back(self):
        with tempfile.TemporaryDirectory() as temp:
            for width, rows in ((1, [[0, 255, 3], [7, 7, 200]]), (2, [[0, 65535, 256], [255, 40000, 1]])):
                with self.subTest(width=width):
                    self.assertEqual(real_data.grey(png(Path(temp) / "a.png", rows, width)), (3, 2, rows[0] + rows[1]))

    def test_images_count_what_differs(self):
        with tempfile.TemporaryDirectory() as temp:
            a = png(Path(temp) / "a.png", [[10, 20, 30, 40]], 1)
            b = png(Path(temp) / "b.png", [[10, 21, 30, 45]], 1)
            line, = real_data.images("x", a, b, "steps", 1, [1])
        self.assertIn("2 (50 %) differ, 1 (25 %) by more than 1 steps", line)
        self.assertIn("greatest 5 steps", line)

    def test_tracks_are_matched_by_number(self):
        first = {"tracks": [track("1", 47.0), track("2", 47.0)], "plots": []}
        second = {"tracks": [track("3", 47.0), track("1", 47.001)], "plots": []}
        line = real_data.targets("ground", first, second)[0]
        self.assertIn("tracks 2 and 2, the same number in both 1", line)
        self.assertIn("greatest 111", line)

    def test_spokes_name_values_and_states(self):
        first = {"spokes": [{"blocks": [1, 2, 3], "states": None}]}
        second = {"spokes": [{"blocks": [1, 2, 9], "states": None}]}
        line, = real_data.spokes("ppi", first, second)
        self.assertIn("1 (33.3 %) of 3 blocks differ", line)
        self.assertIn("greatest 6", line)

    def test_an_empty_answer_stops_the_run(self):
        with self.assertRaises(SystemExit):
            real_data.describe("ground", {"product": {"plots": [], "tracks": []}, "credits": "OpenStreetMap"})
        with self.assertRaises(SystemExit):
            real_data.describe("ground", {"product": {"plots": [], "tracks": [1]}, "credits": ""})


@mock.patch("real_data.time.sleep")
class LoadTests(unittest.TestCase):
    def test_a_publisher_may_refuse_for_a_moment(self, _):
        action = mock.Mock(side_effect=[OSError("busy"), ValueError("cut off"), "here"])
        self.assertEqual(real_data.patiently("x", action), "here")

    def test_every_reason_is_named(self, _):
        with self.assertRaisesRegex(SystemExit, "(?s)x could not be loaded.*1. OSError: busy.*3. ValueError: cut off"):
            real_data.patiently("x", mock.Mock(side_effect=[OSError("busy"), OSError("busy"), ValueError("cut off")]))

    @mock.patch("real_data.socket.create_connection", side_effect=ConnectionRefusedError("refused"))
    @mock.patch("real_data.socket.getaddrinfo", return_value=[(2, 1, 6, "", ("192.0.2.1", 443))])
    def test_nothing_is_loaded_from_a_host_that_refuses(self, *_):
        with tempfile.TemporaryDirectory() as temp, mock.patch("real_data.fetch") as fetch:
            with self.assertRaisesRegex(SystemExit, "192.0.2.1 refused"):
                real_data.load("x.osm.pbf", "0" * 32, Path(temp))
            fetch.assert_not_called()

    def test_a_file_with_another_checksum_is_refused(self, _):
        with tempfile.TemporaryDirectory() as temp:
            source = Path(temp) / "source"
            source.write_bytes(b"abc")
            good = "900150983cd24fb0d6963f7d28e17f72"
            self.assertEqual(real_data.fetch(source.as_uri(), Path(temp) / "target", "md5", good), 3)
            with self.assertRaisesRegex(SystemExit, "3 bytes with the checksum"):
                real_data.fetch(source.as_uri(), Path(temp) / "target", "md5", "0" * 32)


if __name__ == "__main__":
    unittest.main()
