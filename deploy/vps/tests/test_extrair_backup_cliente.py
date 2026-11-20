"""Regression tests for deploy/vps/extrair-backup-cliente.py."""

import io
import os
import subprocess
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parent.parent / "extrair-backup-cliente.py"


def build_archive(entries, trailing=b""):
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w:gz") as archive:
        for entry in entries:
            kind = entry[0]
            name = entry[1]
            info = tarfile.TarInfo(name=name)
            if kind == "file":
                payload = entry[2]
                info.type = tarfile.REGTYPE
                info.size = len(payload)
                archive.addfile(info, io.BytesIO(payload))
            elif kind == "dir":
                info.type = tarfile.DIRTYPE
                archive.addfile(info)
            elif kind == "symlink":
                info.type = tarfile.SYMTYPE
                info.linkname = entry[2]
                archive.addfile(info)
            elif kind == "hardlink":
                info.type = tarfile.LNKTYPE
                info.linkname = entry[2]
                archive.addfile(info)
            elif kind == "fifo":
                info.type = tarfile.FIFOTYPE
                archive.addfile(info)
            else:
                raise AssertionError(f"unsupported kind: {kind}")
    return buffer.getvalue() + trailing


def valid_entries():
    return [
        ("file", "instance", b"inst-1\n"),
        ("file", "cliente.env", b"CLIENT_SLUG=alfa\n"),
        ("file", "data-protection.pfx", b"synthetic-pfx"),
        ("file", "database.dump", b"synthetic-dump"),
        ("dir", "keys"),
        ("dir", "keys/integrations"),
        ("file", "keys/key-1.xml", b"<key/>"),
        ("file", "keys/integrations/sms.bin", b"cipher"),
    ]


class ExtractBackupClienteTests(unittest.TestCase):
    def run_extractor(self, payload):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        destination = Path(temp.name) / "incoming"
        destination.mkdir(mode=0o700)
        result = subprocess.run(
            [sys.executable, "-B", str(SCRIPT), str(destination)],
            input=payload,
            capture_output=True,
            check=False,
        )
        return result, destination

    def test_valid_archive_extracts_all_files_and_consumes_eof(self):
        payload = build_archive(valid_entries(), trailing=b"\x00" * 4096)
        result, dest = self.run_extractor(payload)
        self.assertEqual(result.returncode, 0, result.stderr.decode("utf-8", "replace"))
        self.assertEqual((dest / "instance").read_bytes(), b"inst-1\n")
        self.assertEqual((dest / "keys" / "key-1.xml").read_bytes(), b"<key/>")
        self.assertEqual((dest / "keys" / "integrations" / "sms.bin").read_bytes(), b"cipher")
        if os.name == "posix":
            self.assertEqual((dest / "keys").stat().st_mode & 0o777, 0o700)

    def test_rejects_parent_traversal(self):
        for bad_name in ("../escape", "keys/../../escape", "keys/../instance"):
            with self.subTest(bad_name=bad_name):
                entries = valid_entries() + [("file", bad_name, b"x")]
                result, dest = self.run_extractor(build_archive(entries))
                self.assertNotEqual(result.returncode, 0)
                self.assertFalse((dest.parent / "escape").exists())

    def test_rejects_absolute_and_windows_paths(self):
        for bad_name in ("/etc/passwd", "keys\\evil.xml", "C:instance", "keys/a:b"):
            with self.subTest(bad_name=bad_name):
                entries = valid_entries() + [("file", bad_name, b"x")]
                result, _ = self.run_extractor(build_archive(entries))
                self.assertNotEqual(result.returncode, 0)

    def test_rejects_symlinks_hardlinks_and_fifos(self):
        cases = [
            ("symlink", "keys/link", "/etc/passwd"),
            ("hardlink", "keys/hard", "instance"),
            ("fifo", "keys/pipe"),
        ]
        for entry in cases:
            with self.subTest(entry=entry):
                entries = valid_entries() + [entry]
                result, _ = self.run_extractor(build_archive(entries))
                self.assertNotEqual(result.returncode, 0)

    def test_rejects_duplicate_entries(self):
        for dup in (("file", "instance", b"other"), ("file", "keys/key-1.xml", b"other")):
            with self.subTest(dup=dup[1]):
                entries = valid_entries() + [dup]
                result, _ = self.run_extractor(build_archive(entries))
                self.assertNotEqual(result.returncode, 0)

    def test_rejects_unexpected_top_level_and_wrong_types(self):
        cases = [
            valid_entries() + [("file", "extra.txt", b"x")],
            [e for e in valid_entries() if e[1] != "instance"] + [("dir", "instance")],
            valid_entries() + [("file", "instance/nested", b"x")],
            [e for e in valid_entries() if not e[1].startswith("keys")] + [("file", "keys", b"not-a-dir")],
        ]
        for idx, entries in enumerate(cases):
            with self.subTest(case=idx):
                result, _ = self.run_extractor(build_archive(entries))
                self.assertNotEqual(result.returncode, 0)

    def test_rejects_incomplete_archives(self):
        for missing in ("instance", "cliente.env", "data-protection.pfx", "database.dump", "keys"):
            with self.subTest(missing=missing):
                entries = [e for e in valid_entries() if e[1] != missing and not e[1].startswith(f"{missing}/")]
                result, _ = self.run_extractor(build_archive(entries))
                self.assertNotEqual(result.returncode, 0)


if __name__ == "__main__":
    unittest.main()
