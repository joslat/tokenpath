"""Tests for the docs' screenshot tool's scrub: python -m unittest tools/docshots/test_make_shots.py (from the repo root)."""

import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import make_shots  # noqa: E402


class ScrubTests(unittest.TestCase):
    def scrub(self, files: dict[str, bytes], names: set[str]) -> dict[str, bytes]:
        with tempfile.TemporaryDirectory() as tmp:
            src, dst = Path(tmp) / "src", Path(tmp) / "dst"
            src.mkdir()
            for name, data in files.items():
                (src / name).write_bytes(data)
            make_shots.scrub_copy(src, dst, names)
            return {name: (dst / name).read_bytes() for name in files}

    def test_a_name_with_a_space_goes_in_one_piece(self):
        out = self.scrub({"a.json": b'{"dir": "C:\\\\Users\\\\John Smith\\\\AppData"}',
                          "b.log": b"saved to C:\\Users\\John Smith\\runs\\x.csv\n"}, {"John Smith"})
        self.assertEqual(out["a.json"], b'{"dir": "C:\\\\Users\\\\you\\\\AppData"}')
        self.assertEqual(out["b.log"], b"saved to C:\\Users\\you\\runs\\x.csv\n")

    def test_short_and_ordinary_names_are_scrubbed_in_paths_only(self):
        out = self.scrub({"p.json": b'{"max": 3, "path": "/home/max/.cache", "who": "/home/jo/x"}'}, {"max", "jo"})
        self.assertEqual(out["p.json"], b'{"max": 3, "path": "/home/you/.cache", "who": "/home/you/x"}')

    def test_unknown_names_in_any_home_or_profile_path(self):
        out = self.scrub({"x.txt": b"c:\\users\\someone\\x and \\/home\\/other\\/y and /mnt/c/Users/third/z\n"}, set())
        self.assertEqual(out["x.txt"], b"c:\\users\\you\\x and \\/home\\/you\\/y and /mnt/c/Users/you/z\n")

    def test_ordinary_text_about_users_is_left_alone(self):
        text = b"Throughput: 12 users/sec, Users/s column\n"
        self.assertEqual(self.scrub({"r.txt": text}, set())["r.txt"], text)

    def test_service_accounts_and_urls_are_left_alone(self):
        text = b'--home-dir /home/vllm and /root and https://huggingface.co/api/users/someone\n'
        self.assertEqual(self.scrub({"image.json": text}, set())["image.json"], text)

    def test_wsl_and_git_bash_forms_of_a_profile_folder(self):
        out = self.scrub({"x.txt": b"/mnt/c/users/a1 /c/users/a2 /mnt/c/USERS/a3 /home/vllm-a4/x\n"}, set())
        self.assertEqual(out["x.txt"], b"/mnt/c/users/you /c/users/you /mnt/c/USERS/you /home/you/x\n")

    def test_a_shell_prompt_after_a_home_path_survives(self):
        out = self.scrub({"t.log": b"/home/someone$ ls\n"}, set())
        self.assertEqual(out["t.log"], b"/home/you$ ls\n")

    def test_line_endings_and_odd_bytes_survive(self):
        data = b"line one\r\n/home/someone/x\r\n\xff\xfe raw\r\n"
        self.assertEqual(self.scrub({"r.out": data}, set())["r.out"], b"line one\r\n/home/you/x\r\n\xff\xfe raw\r\n")

    def test_a_key_left_in_a_file_stops_the_run(self):
        with self.assertRaises(SystemExit):
            self.scrub({"env.txt": b"NVIDIA_API_KEY=nvapi-" + b"A" * 40 + b"\n"}, set())

    def test_a_name_glued_to_other_letters_stops_the_run(self):
        with self.assertRaises(SystemExit):
            self.scrub({"log.txt": b"built by alicia_dev on her laptop\n"}, {"alicia"})
        # A short name inside an ordinary word is not a hit.
        self.assertEqual(self.scrub({"r.txt": b"maximum throughput\n"}, {"max"})["r.txt"], b"maximum throughput\n")

    def test_pictures_are_not_touched(self):
        png = b"\x89PNG\r\n/home/someone/x"
        self.assertEqual(self.scrub({"a.png": png}, set())["a.png"], png)


if __name__ == "__main__":
    unittest.main()
