"""Read-only, fail-closed view of Antigravity App's local WSL transcripts."""

import json
import os
import re
import stat
import uuid
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
from pathlib import Path


_LIMIT = 2 * 1024 * 1024
_BRAIN = Path.home() / ".gemini/antigravity/brain"
_BASE = {"step_index", "source", "type", "status", "created_at"}
_TOKENS = {"input_tokens", "cache_read_tokens", "output_tokens"}
_CHILD = re.compile(
    r"<sub[_-]?agent|you are a sub[ -]?agent|subagent:|(?:parent|root)_?conversation_?id",
    re.I,
)
_PRIVATE = re.compile(
    r"</?(?:ADDITIONAL_METADATA|USER_SETTINGS_CHANGE|USER_REQUEST|environment_context|"
    r"system(?:[-_]reminder|_prompt|_message)?|developer_message|think(?:ing)?|"
    r"tool(?:_calls?|_results?)?|truncated)\b|\x00", re.I,
)
_BAD = (OSError, ValueError, TypeError, OverflowError, RecursionError)


def _uuid(name):
    if not isinstance(name, str) or len(name) != 36:
        return False
    try:
        key = uuid.UUID(name)
        return key.int != 0 and str(key) == name and key.variant == uuid.RFC_4122
    except ValueError:
        return False


@contextmanager
def _directory(path):
    # Walk from / using directory descriptors, never following a link in any component.
    if not path.is_absolute() or ".." in path.parts:
        raise ValueError
    flags = os.O_DIRECTORY | os.O_NOFOLLOW | os.O_RDONLY
    fd = os.open("/", flags)
    try:
        for part in path.parts[1:]:
            child = os.open(part, flags, dir_fd=fd)
            os.close(fd)
            fd = child
        yield fd
    finally:
        os.close(fd)


def _snapshot(name):
    with _directory(_BRAIN / name / ".system_generated" / "logs") as parent:
        leaf = "transcript.jsonl"
        fd = os.open(leaf, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
        try:
            before = os.fstat(fd)
            if (not stat.S_ISREG(before.st_mode) or before.st_nlink != 1
                    or not 0 < before.st_size <= _LIMIT):
                raise ValueError
            with open(fd, "rb", closefd=False) as fp:
                raw = fp.read(before.st_size + 1)
            after = os.stat(leaf, dir_fd=parent, follow_symlinks=False)
            if (not os.path.samestat(before, after) or after.st_nlink != 1
                    or before.st_size != after.st_size or len(raw) != before.st_size
                    or after.st_ctime_ns != before.st_ctime_ns
                    or after.st_mtime_ns != before.st_mtime_ns or not raw.endswith(b"\n")):
                raise ValueError
            return raw.decode("utf-8"), before.st_mtime_ns
        finally:
            os.close(fd)


def _unique(pairs):
    item = dict(pairs)
    if len(item) != len(pairs):
        raise ValueError
    return item


def _public(text):
    if not isinstance(text, str) or not text.strip() or _PRIVATE.search(text):
        return None
    text.encode("utf-8")  # Reject unpaired surrogate escapes before serializing.
    return text


def _question(body):
    start = "<USER_REQUEST>\n"
    end = "\n</USER_REQUEST>\n<ADDITIONAL_METADATA>"
    if not isinstance(body, str) or not body.startswith(start):
        raise ValueError
    question, sep, rest = body[len(start):].partition(end)
    _, closed, tail = rest.partition("</ADDITIONAL_METADATA>")
    if not sep or not closed or _CHILD.search(rest) or "subagent" in rest.lower():
        raise ValueError
    if tail.strip() and not (tail.startswith("\n<USER_SETTINGS_CHANGE>")
                             and tail.rstrip().endswith("</USER_SETTINGS_CHANGE>")):
        raise ValueError
    return _public(question)


def _parse(raw):
    if raw.count("\n") > 4096:
        raise ValueError
    turns = []
    title = q = a = None
    for pos, line in enumerate(raw[:-1].split("\n")):
        row = json.loads(line, object_pairs_hook=_unique)
        if not isinstance(row, dict) or not _BASE <= row.keys():
            raise ValueError
        source, kind, state = row["source"], row["type"], row["status"]
        step = row["step_index"]
        if type(step) is not int or step < 0 or not isinstance(row["created_at"], str):
            raise ValueError
        date = datetime.fromisoformat(row["created_at"].replace("Z", "+00:00"))
        if date.tzinfo is None:
            raise ValueError
        # Retry and interrupted tools can produce repeated steps and out-of-order
        # clocks. File order, not timestamp order, establishes turn boundaries.
        body = row.get("content")
        keys = row.keys() - _BASE
        truncated = "truncated_fields" in keys
        keys.discard("truncated_fields")
        user = (source, kind) == ("USER_EXPLICIT", "USER_INPUT")
        if not pos and (not user or step != 0):
            raise ValueError
        if user and state == "DONE" and keys == {"content"}:
            if q and a:
                turns.append([q, a, True])
            q, a = _question(body), None
            if truncated:
                q = None
            if not pos:
                if not q:
                    raise ValueError
                title = " ".join(q.split())[:100].strip()
            continue

        # Only a terminal public response can complete a turn. Earlier responses
        # followed by tool/system traffic must never be mistaken for the answer.
        a = None
        if (source, kind) == ("MODEL", "PLANNER_RESPONSE") and state == "DONE":
            if not _TOKENS | {"model"} <= keys:
                raise ValueError
            payload = keys - _TOKENS - {"model", "thinking"}
            if payload == {"content"} and not truncated:
                a = _public(body)
            elif payload not in ({"tool_calls"}, {"content"}):
                raise ValueError
        elif (source, kind) == ("SYSTEM", "SYSTEM_MESSAGE") and state == "DONE":
            if keys != {"content"} or not isinstance(body, str) or _CHILD.search(body):
                raise ValueError
        elif (source, kind) == ("SYSTEM", "ERROR_MESSAGE") and state == "DONE":
            if keys != {"error"}:
                raise ValueError
        elif (source, kind) == ("MODEL", "GENERIC") and state in ("RUNNING", "ERROR", "DONE"):
            if keys not in ({"content"}, {"content", "exit_code"}, {"content", "error"}):
                raise ValueError
        else:
            raise ValueError
    if not title or not q or not a:
        raise ValueError
    turns.append([q, a, True])
    delta = date - datetime(1970, 1, 1, tzinfo=timezone.utc)
    stamp = delta // timedelta(milliseconds=1)
    if stamp <= 0:
        raise ValueError
    return title, stamp, turns


def read(uuid):
    if not _uuid(uuid):
        return None
    try:
        raw, version = _snapshot(uuid)
        title, stamp, turns = _parse(raw)
        return dict(id=uuid, title=title, stamp=stamp, version=version, turns=turns)
    except _BAD:
        return None


def index():
    result = []
    try:
        with _directory(_BRAIN) as fd:
            names = []
            for name in os.listdir(fd):
                if not _uuid(name):
                    continue
                try:
                    meta = os.stat(name, dir_fd=fd, follow_symlinks=False)
                    if stat.S_ISDIR(meta.st_mode):
                        names.append((meta.st_mtime_ns, name))
                except OSError:
                    continue
    except _BAD:
        return result
    budget = 24 * 1024 * 1024
    for _,name in sorted(names, reverse=True)[:512]:
        try:
            with _directory(_BRAIN / name / ".system_generated" / "logs") as fd:
                size = os.stat("transcript.jsonl", dir_fd=fd, follow_symlinks=False).st_size
            if not 0 < size <= min(_LIMIT,budget):
                continue
            budget -= size
        except _BAD:
            continue
        entry = read(name)
        if entry is not None:
            del entry["turns"]
            result.append(entry)
    return sorted(result, key=lambda x: (-x["stamp"], x["id"]))
