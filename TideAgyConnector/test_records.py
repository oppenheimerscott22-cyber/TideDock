"""Synthetic Linux tests only; no user profile, App process or network required."""

import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import sys
sys.path.insert(0, str(Path(__file__).resolve().parent))
import records

ID = "01234567-89ab-4def-8123-456789abcdef"


def event(step, source, kind, **fields):
    data = dict(step_index=step, source=source, type=kind, status="DONE",
                created_at="2026-01-01T00:00:00.123999Z")
    data.update(fields)
    return data


def user(q, step=0, meta="PRIVATE"):
    return event(step, "USER_EXPLICIT", "USER_INPUT", content=(
        f"<USER_REQUEST>\n{q}\n</USER_REQUEST>\n"
        f"<ADDITIONAL_METADATA>{meta}</ADDITIONAL_METADATA>\n"
        "<USER_SETTINGS_CHANGE>PRIVATE</USER_SETTINGS_CHANGE>"))


def reply(step=1, **fields):
    return event(step, "MODEL", "PLANNER_RESPONSE", thinking="PRIVATE",
                 model="PRIVATE", input_tokens=2, output_tokens=1, cache_read_tokens=0,
                 **(fields or dict(content="ok")))


@unittest.skipUnless(hasattr(os, "O_NOFOLLOW"), "Linux dir_fd required")
class RecordChecks(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / "brain"
        redirect = patch.object(records, "_BRAIN", self.root)
        redirect.start()
        self.addCleanup(redirect.stop)
        self.path = self.root / ID / ".system_generated/logs/transcript.jsonl"
        self.path.parent.mkdir(parents=True)

    def write(self, *events):
        self.path.write_bytes("".join(json.dumps(r) + "\n" for r in events).encode())

    def test_public_only_and_last_answer(self):
        self.write(user("a" * 150), reply(content="intermediate"),
                   reply(2, tool_calls=[{"secret": "PRIVATE"}]),
                   event(3, "MODEL", "GENERIC", status="RUNNING", content="PRIVATE"),
                   event(4, "SYSTEM", "SYSTEM_MESSAGE", content="PRIVATE"),
                   reply(5), user("q2", 6), reply(7, content="final"))
        expected = dict(id=ID, stamp=1767225600123, title="a" * 100,
                        version=self.path.stat().st_mtime_ns)
        self.assertEqual(records.index(), [expected])
        self.assertEqual(records.read(ID), dict(expected, turns=[
            ["a" * 150, "ok", True], ["q2", "final", True]]))

    def test_failed_and_truncated_history_not_reassigned(self):
        self.write(user("q"), reply(), user("failed", 2),
                   event(3, "SYSTEM", "ERROR_MESSAGE", error="PRIVATE"),
                   dict(user("short", 4), truncated_fields=["content"]), reply(5),
                   user("retry", 4), reply(5))
        self.assertEqual(records.read(ID)["turns"],
                         [["q", "ok", True], ["retry", "ok", True]])

    def test_unfinished_or_private(self):
        for last in (user("q2", 2), reply(2, tool_calls=[]),
                     event(2, "MODEL", "GENERIC", status="RUNNING", content="PRIVATE"),
                     dict(reply(2), truncated_fields=["content"]),
                     dict(reply(2), source="OTHER"), reply(2, content="<think>PRIVATE"),
                     dict(reply(2), parentConversationId=ID)):
            self.write(user("q"), reply(), last)
            self.assertIsNone(records.read(ID))
        for first in (user("q", meta="parentConversationId"), user("q", meta="subagent"),
                      user("q", 1), user(""), dict(user("q"), source="SYSTEM")):
            self.write(first, reply())
            self.assertEqual(records.index(), [])

    def test_invalid_and_partial(self):
        self.write(user("q"), reply())
        for bad in (None, "../" + ID, ID.upper(), "00000000-0000-0000-0000-000000000000"):
            self.assertIsNone(records.read(bad))
        for bad in (self.path.read_bytes()[:-1], b"{\n", b"\xff\n",
                    b"x" * (2 * 1024 * 1024) + b"\n"):
            self.path.write_bytes(bad)
            self.assertIsNone(records.read(ID))

    def test_links_and_fifo(self):
        self.write(user("q"), reply())
        target = self.root / "other"
        os.link(self.path, target)
        self.assertEqual(records.index(), [])
        self.path.unlink()
        self.path.symlink_to(target)
        self.assertIsNone(records.read(ID))
        self.path.unlink()
        os.mkfifo(self.path)
        self.assertIsNone(records.read(ID))
        self.path.unlink()
        self.write(user("q"), reply())
        old = self.path.parent.rename(self.root / "elsewhere")
        self.path.parent.symlink_to(old, target_is_directory=True)
        self.assertEqual(records.index(), [])


if __name__ == "__main__":
    unittest.main()
