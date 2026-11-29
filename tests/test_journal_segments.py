from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from CityBikes import journal_segments
from CityBikes.journal_segments import read_capture, read_rows


class JournalSegmentsTests(unittest.TestCase):
    def test_retained_records_are_replayed_in_order_before_filtering(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            for suffix, event in ((".3", "loaded"), (".1", "delivery_ready"), ("", "bike_delivered")):
                journal.with_name(journal.name + suffix).write_text(
                    '{"event":"' + event + '","session":"run"}\n\n', encoding="utf-8-sig"
                )
            self.assertEqual([r["event"] for r in read_rows(journal) if r["session"] == "run"],
                             ["loaded", "delivery_ready", "bike_delivered"])

    def test_truncated_old_capture_does_not_block_a_new_session(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            archive = journal.with_name(journal.name + ".1")
            archive.write_bytes(b'{"session":"old","event":"load"}\n{"session":"old",')
            journal.write_bytes(b'{"session":"new","event":"complete"}\n')
            self.assertEqual(("new", [{"session": "new", "event": "complete"}]),
                             read_capture(journal, "session", "new"))
            with self.assertRaisesRegex(ValueError, r"\.1 line 2"):
                read_capture(journal, "session", "old")

    def test_corrupt_record_inside_selected_session_fails(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            journal.write_bytes(b'{"run":"current"}\n{"run":"current",\n{"run":"current"}\n')
            with self.assertRaisesRegex(ValueError, "line 2"):
                read_capture(journal, "run")

    def test_rotation_before_opening_active_file_retries_the_entire_read(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            archive = journal.with_name(journal.name + ".1")
            archive.write_bytes(b'{"session":"same","event":"first"}\n')
            journal.write_bytes(b'{"session":"same","event":"journal_interrupted"}\n')
            original_open = journal_segments._open_segment
            rotated = False

            def rotate_once(file):
                nonlocal rotated
                if file == journal and not rotated:
                    rotated = True
                    archive.replace(journal.with_name(journal.name + ".2"))
                    journal.replace(archive)
                    journal.write_bytes(b'{"session":"same","event":"later"}\n')
                return original_open(file)

            with patch.object(journal_segments, "_open_segment", rotate_once):
                _, rows = read_capture(journal, "session", "same")
            self.assertEqual(["first", "journal_interrupted", "later"], [row["event"] for row in rows])

    def test_open_reader_does_not_block_journal_rename(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            journal.write_bytes(b'{"event":"first"}\n{"event":"second"}\n')
            records = journal_segments._entries(journal_segments._snapshot(journal))
            try:
                self.assertEqual("first", next(records)[1]["event"])
                journal.replace(journal.with_name(journal.name + ".1"))
                self.assertEqual("second", next(records)[1]["event"])
            finally:
                records.close()

    def test_archive_only_capture_survives_missing_active_file(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            with self.assertRaises(FileNotFoundError):
                read_capture(journal, "session", "retained")
            archive = journal.with_name(journal.name + ".1")
            archive.write_bytes(b'{"session":"retained","event":"complete"}\n')
            self.assertEqual(("retained", [{"session": "retained", "event": "complete"}]),
                             read_capture(journal, "session", "retained"))

    def test_malformed_opening_row_belongs_to_the_session_in_its_prefix(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            archive = journal.with_name(journal.name + ".1")
            archive.write_bytes(b'{"session":"old","event":"complete"}\n')
            journal.write_bytes(b'{"session":"new","eventName":"capture_started",\n{"session":"new","event":"complete"}\n')
            self.assertEqual("old", read_capture(journal, "session", "old")[0])
            with self.assertRaisesRegex(ValueError, "line 1"):
                read_capture(journal, "session", "new")

    def test_ambiguous_malformed_opening_row_cannot_be_ignored(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            journal.with_name(journal.name + ".1").write_bytes(b'{"session":"older"}\n')
            journal.write_bytes(b'{"ses\n{"session":"current"}\n')
            with self.assertRaisesRegex(ValueError, "line 1"):
                read_capture(journal, "session")

    def test_new_capture_boundary_preserves_the_prior_crashed_capture_error(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            journal.write_bytes(
                b'{"run":"old","eventName":"last_good"}\n{"r\n'
                b'{"run":"new","eventName":"capture_started"}\n{"run":"new","eventName":"recorded"}\n'
            )
            with self.assertRaisesRegex(ValueError, "line 2"):
                read_capture(journal, "run", "old")
            self.assertEqual("new", read_capture(journal, "run")[0])

    def test_clean_legacy_city_capture_does_not_inherit_errors_from_same_run(self):
        with TemporaryDirectory() as root:
            journal = Path(root) / "events.jsonl"
            journal.write_bytes(
                b'{"run":"shared","eventName":"provider_started"}\n'
                b'{"run":"shared",\n'
                b'{"run":"shared","eventName":"provider_session_ended"}\n'
                b'{"run":"shared","eventName":"provider_started","city":"next"}\n'
            )

            expected = [{"run": "shared", "eventName": "provider_started", "city": "next"}]
            self.assertEqual(("shared", expected),
                             read_capture(journal, "run", "shared", legacy_close="provider_session_ended"))
            with journal.open("ab") as stream:
                stream.write(b'{"run":"shared",\n')
            with self.assertRaisesRegex(ValueError, "line 5"):
                read_capture(journal, "run", "shared", legacy_close="provider_session_ended")
