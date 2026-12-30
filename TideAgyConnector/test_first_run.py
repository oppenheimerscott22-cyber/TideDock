"""Offline WSL regression suite. Run: python3 -I -B test_first_run.py"""
import base64
import io
import json
import os
import runpy
import subprocess
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch


SOURCE = Path(__file__).absolute().parent
SESSION = "12ab3456-1234-4abc-8def-123456789abc"
PROMPT = base64.b64encode(b"synthetic fixture").decode("ascii")


def tree(root):
    return {p.relative_to(root): (p.stat().st_mtime_ns, p.read_bytes() if p.is_file() else None)
            for p in root.rglob("*")}


@unittest.skipUnless(os.name == "posix" and hasattr(os, "O_NOFOLLOW"), "WSL/Linux only")
class FirstRun(unittest.TestCase):
    def setUp(self):
        self.assertNotEqual(os.getuid(), 0, "Run as an ordinary WSL user.")
        tmp = tempfile.TemporaryDirectory(prefix="tide-first-run-")
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name).resolve(strict=True)
        self.addCleanup(os.umask, os.umask(0o077))
        self.enterContext(patch.dict(os.environ, {"WSL_INTEROP": "fake", "PATH": ""}, clear=True))
        # Two independent barriers: a non-executable-format fixture and no child creation.
        self.spawn = self.enterContext(patch.object(
            subprocess, "Popen", side_effect=AssertionError("offline test cannot spawn")))
        self.run = self.enterContext(patch.object(
            subprocess, "run", side_effect=AssertionError("unexpected dispatch")))
        self.profile("user one")

    def tearDown(self):
        self.spawn.assert_not_called()
        self.run.assert_not_called()

    def profile(self, name):
        self.home = self.base / name
        os.environ["HOME"] = str(self.home)
        self.root = self.home / ".gemini/config"
        self.root.mkdir(parents=True)
        self.conf = self.root / "config.json"
        self.target = self.root / "sidecars/tide-link"
        self.server = self.home / ".antigravity-server/bin/fake-1.0/language_server"
        self.server.parent.mkdir(parents=True)
        self.server.write_bytes(b"\x00fixture only")
        self.server.chmod(0o700)
        self.api = self.home / ".gemini/antigravity/bin/agentapi"
        self.api.parent.mkdir(parents=True)
        self.api.write_text(f'#!/bin/sh\nexec "{self.server}" agentapi "$@"\n')
        self.api.chmod(0o700)
        self.relay = self.home / "TideWake/Connectors/Antigravity/TideWslRelay.exe"
        self.relay.parent.mkdir(parents=True)
        self.relay.write_bytes(b"\x00fixture relay")
        mod = runpy.run_path(str(SOURCE / "install_wsl.py"))
        self.assertEqual(mod["TARGET"], self.target)
        self.install = mod["install"]

    def call(self, **options):
        with redirect_stdout(io.StringIO()) as output:
            self.install(self.relay, **options)
        return json.loads(output.getvalue())

    def linked(self):
        binding = json.loads((self.target / "binding.json").read_bytes())
        bridge = runpy.run_path(str(self.target / "bridge.py"))
        self.assertEqual(bridge["runtime"](), self.server)
        source = SimpleNamespace(**runpy.run_path(str(self.target / "records.py")))
        self.assertEqual(source._BRAIN, self.home / ".gemini/antigravity/brain")
        return bridge["serve"], source, binding["scope"]

    def transcript(self, question="test"):
        path = self.home / ".gemini/antigravity/brain" / SESSION / ".system_generated/logs/transcript.jsonl"
        path.parent.mkdir(parents=True, exist_ok=True)
        base = dict(status="DONE", created_at="2026-01-01T00:00:00Z")
        q = dict(base, step_index=0, source="USER_EXPLICIT", type="USER_INPUT",
                 content=f"<USER_REQUEST>\n{question}\n</USER_REQUEST>\n<ADDITIONAL_METADATA>private</ADDITIONAL_METADATA>")
        a = dict(base, step_index=1, source="MODEL", type="PLANNER_RESPONSE",
                 content="reply", thinking="private", model="fixture",
                 input_tokens=1, output_tokens=2, cache_read_tokens=0)
        path.write_bytes((json.dumps(q) + "\n" + json.dumps(a) + "\n").encode())
        return path

    def test_missing_config_directory(self):
        self.root.rmdir()
        self.assertTrue(self.call(check=True)["prerequisites"])
        self.assertFalse(self.root.exists())
        self.assertTrue(self.call(enable=True)["enabled"])
        self.assertEqual(self.root.stat().st_mode & 0o777, 0o700)
        self.assertTrue(json.loads(self.conf.read_bytes())["sidecars"]["tide-link"]["enabled"])

    def test_empty_profile_check_stage_enable_and_repeat(self):
        self.relay.unlink()  # The Windows installer probes before it builds the relay.
        before = tree(self.home)
        self.assertEqual(self.call(check=True), {"prerequisites": True, "writes": 0})
        self.assertEqual(before, tree(self.home))
        self.relay.write_bytes(b"\x00fixture relay")
        stage = self.call()
        self.assertFalse(stage["enabled"])
        self.assertFalse(stage["existing"])
        self.assertFalse(self.conf.exists())
        serve, source, scope = self.linked()
        self.assertEqual(serve("stats", source, scope), b"ready:0")
        self.assertEqual(serve(f"read|{scope}|{SESSION}", source, scope), b"stale")
        self.assertTrue(self.call(enable=True)["enabled"])
        self.assertEqual(json.loads(self.conf.read_bytes()), {"sidecars": {"tide-link": {"enabled": True}}})
        self.assertEqual(list(self.root.glob("*.bak")), [])
        installed = tree(self.home)
        self.assertTrue(self.call(enable=True)["existing"])
        self.assertEqual(installed, tree(self.home))
        self.assertEqual(self.linked()[2], scope)

    def test_existing_preferences_backed_up_first(self):
        original = b'{ "sidecars": {"other": {"enabled": true}}, "option": [1, 2] }\n'
        self.conf.write_bytes(original)
        replace = os.replace

        def before_replace(src, dst):
            self.assertEqual(dst, self.conf)
            self.assertEqual(self.conf.read_bytes(), original)
            self.assertEqual([p.read_bytes() for p in self.root.glob("config.before-tide-*.bak")], [original])
            replace(src, dst)

        with patch.object(os, "replace", side_effect=before_replace) as swap:
            self.call(enable=True)
            swap.assert_called_once()
        prefs = json.loads(self.conf.read_bytes())
        self.assertEqual(prefs["sidecars"].pop("tide-link"), {"enabled": True})
        self.assertEqual(prefs, json.loads(original))
        before = tree(self.home)
        self.call(enable=True)
        self.assertEqual(before, tree(self.home))

    def test_wrong_user_same_native_id(self):
        self.call(enable=True)
        self.transcript("one")
        scope_one = self.linked()[2]
        self.profile("user two")
        self.call(enable=True)
        self.transcript("two")
        serve, source, scope_two = self.linked()
        self.assertNotEqual(scope_one, scope_two)
        listing = json.loads(base64.b64decode(serve("index", source, scope_two)))
        self.assertEqual(listing["scope"], scope_two)
        self.assertEqual([item["title"] for item in listing["items"]], ["two"])
        version = listing["items"][0]["version"]
        for message in (f"read|{scope_one}|{SESSION}", f"version|{scope_one}|{SESSION}",
                        f"v1|{scope_one}|{SESSION}|{version}|{PROMPT}"):
            self.assertEqual(serve(message, source, scope_two), b"stale")
        value = json.loads(base64.b64decode(serve(f"read|{scope_two}|{SESSION}", source, scope_two)))
        self.assertEqual(value["turns"], [["two", "reply", True]])

    def test_stale_snapshot_and_last_moment_change(self):
        self.call(enable=True)
        path = self.transcript()
        serve, source, scope = self.linked()
        old = int(serve(f"version|{scope}|{SESSION}", source, scope))
        os.utime(path, ns=(old, old + 1000000000))
        current = path.stat().st_mtime_ns
        self.assertNotEqual(old, current)
        self.assertEqual(serve(f"v1|{scope}|{SESSION}|{old}|{PROMPT}", source, scope), b"stale")
        real_read = source.read

        def read_then_edit(ident):
            snap = real_read(ident)
            self.transcript("changed")
            return snap

        with patch.object(source, "read", side_effect=read_then_edit) as reads:
            result = serve(f"v1|{scope}|{SESSION}|{current}|{PROMPT}", source, scope)
            self.assertEqual(result, b"stale")
            self.assertEqual(reads.call_count, 2)

    def test_valid_request_only_reaches_the_mock(self):
        self.call(enable=True)
        version = self.transcript().stat().st_mtime_ns
        serve, source, scope = self.linked()
        with patch.object(subprocess, "run", return_value=SimpleNamespace(returncode=0)) as fake:
            result = serve(f"v1|{scope}|{SESSION}|{version}|{PROMPT}", source, scope)
            self.assertEqual(result, b"accepted")
            fake.assert_called_once()
            self.assertEqual(fake.call_args.args[0], [
                str(self.server), "agentapi", "send-message", "--as-user", SESSION, "synthetic fixture"])

    def test_same_app_explicit_model(self):
        self.call(enable=True)
        version = self.transcript().stat().st_mtime_ns
        serve, source, scope = self.linked()
        msg = f"v2|{scope}|{SESSION}|{version}|{PROMPT}|"
        with patch.object(subprocess,"run",return_value=SimpleNamespace(returncode=0)) as fake:
            for bad in ["", "a | b", "--model=bad", "a\nb", "https://x", "a..b"]:
                self.assertEqual(serve(msg+bad,source,scope),b"unsupported")
            fake.assert_not_called()
            self.assertEqual(serve(msg+"test-model-low",source,scope),b"accepted")
            fake.assert_called_once()
            self.assertEqual(fake.call_args.args[0], [
                str(self.server),"agentapi","send-message","--as-user","--model=test-model-low",SESSION,"synthetic fixture"])

    def test_modified_component_and_foreign_configuration_are_left_alone(self):
        self.conf.write_bytes(b'{"sidecars":{"tide-link":{"enabled":true}}}')
        before = tree(self.home)
        with self.assertRaisesRegex(ValueError, "foreign-config"):
            self.call(enable=True)
        self.assertEqual(before, tree(self.home))
        self.conf.unlink()
        self.call()
        (self.target / "bridge.py").write_bytes(b"# different version\n")
        before = tree(self.home)
        with self.assertRaisesRegex(ValueError, "different-installation"):
            self.call(enable=True)
        self.assertEqual(before, tree(self.home))

    def test_runtime_rejects_other_home(self):
        outside = self.server
        self.profile("another")
        self.api.write_text(f'#!/bin/sh\nexec "{outside}" agentapi "$@"\n')
        before = tree(self.home)
        with self.assertRaisesRegex(ValueError, "no-supported-agentapi"):
            self.call(enable=True)
        self.assertEqual(before, tree(self.home))


if __name__ == "__main__":
    unittest.main()
