"""Run with python -B -m unittest discover -s tests from the generator directory."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
TOOL = ROOT / "scripts/scripted_skill_tool.py"
GUARD = ROOT / "scripts/guard_check.py"


class Tests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.cwd = Path(folder.name)
        blocks = (ROOT / "references/guard-modes.md").read_text("utf-8").split("~~~json\n")
        self.rules, self.facts = [json.loads(part.split("~~~")[0]) for part in blocks[1:]]

    def invoke(self, *args, code=0):
        proc = subprocess.run(list(map(str, args)), cwd=self.cwd, capture_output=True,
                              encoding="utf-8", errors="replace", timeout=15)
        self.assertEqual(proc.returncode, code, proc.stdout + proc.stderr)
        return proc.stdout

    def evaluate(self, code):
        for name, data in (("rules", self.rules), ("facts", self.facts)):
            (self.cwd/name).write_text(json.dumps(data), encoding="utf-8")
        return self.invoke(sys.executable, GUARD, "--rules", "rules", "--facts", "facts", code=code)

    def test_boundary_and_judgment(self):
        out = json.loads(self.evaluate(0))
        self.assertEqual(out["needs_review"], ["brightness", "mood"])
        self.facts["values"]["rise"]["value"] = 1.01
        self.assertEqual(json.loads(self.evaluate(1))["failed"], ["rise"])
        self.facts["values"]["rise"]["value"] = 0
        self.facts["values"]["brightness"]["value"] = 999
        self.evaluate(0)

    def test_missing_units_versions_and_invalid_numbers(self):
        self.facts["revision"] = 2
        self.evaluate(2)
        self.facts["revision"] = 1
        item = self.facts["values"]["rise"]
        item["unit"] = "m"
        self.evaluate(2)
        item["unit"] = "mm"
        for value in (True, None, "1", float("nan"), float("inf")):
            item["value"] = value
            self.evaluate(2)
        del self.facts["values"]["rise"]
        self.evaluate(2)

    def test_no_implicit_threshold_or_empty_pass(self):
        for r in self.rules["rules"][1:]:
            r["max"] = 1
            self.evaluate(2)
            del r["max"]
        self.rules["rules"].append(self.rules["rules"][0])
        self.evaluate(2)
        self.rules["rules"] = []
        self.evaluate(2)

    def exercise(self, runtime, executable, extension):
        create = [sys.executable, TOOL, "scaffold", "--output", ".", "--name", "test-probe",
                  "--purpose", "sample", "--interface", "inspect", "--runtime", runtime, "--guards"]
        target = self.cwd/"test-probe"
        self.invoke(*create)
        self.assertFalse(target.exists())
        self.invoke(*create, "--apply")
        self.invoke(*create, "--apply", code=1)
        script = target/"scripts"/("test_probe."+extension)
        for doc in ("SKILL.md", "references/script-contract.md"):
            for flag in ("--output", "--force", "--format"):
                self.assertNotIn(flag, (target/doc).read_text("utf8"))
        self.invoke(executable, script, "--help")
        self.invoke(executable, script, "--input", "test-probe", "--dry-run")
        self.invoke(executable, script, "--input", "test-probe", code=1)
        check = [sys.executable, TOOL, "validate", "--skill", target, "--json"]
        self.invoke(*check)
        self.invoke(*check, "--strict", code=1)
        (target/"references/guards.json").write_text(json.dumps(self.rules), encoding="utf8")
        self.invoke(*check, "--strict", code=1)
        source = script.read_text("utf8").replace('raise NotImplementedError("replace-this-template")',
                                                  'return {"bytes": path.stat().st_size}')
        source = source.replace("throw new Error('replace-this-template');", "return {bytes: (await stat(path)).size};")
        script.write_text(source, encoding="utf8")
        sample = target/"SKILL.md"
        measured = json.loads(self.invoke(executable, script, "--input", sample))
        self.assertEqual(measured["bytes"], sample.stat().st_size)
        self.assertEqual(json.loads(self.invoke(*check, "--strict"))["validation"], "static")
        self.assertFalse((target/"scripts/__pycache__").exists())

    def test_python(self):
        self.exercise("python", sys.executable, "py")

    @unittest.skipUnless(shutil.which("node"), "Node unavailable")
    def test_node(self):
        self.exercise("node", shutil.which("node"), "mjs")

    def test_missing_and_duplicate(self):
        self.invoke(sys.executable, GUARD, "--help")
        self.invoke(sys.executable, GUARD, "--rules", "missing", "--dry-run", code=2)
        (self.cwd/"rules").write_text('{"revision":1,"revision":2}', encoding="utf8")
        self.invoke(sys.executable, GUARD, "--rules", "rules", "--dry-run", code=2)
        (self.cwd/"rules").write_text(json.dumps(self.rules), encoding="utf8")
        out = self.invoke(sys.executable, GUARD, "--rules", "rules", "--dry-run")
        self.assertFalse(json.loads(out)["tests_run"])
        self.assertEqual(list(self.cwd.iterdir()), [self.cwd/"rules"])

    def test_default_export(self):
        self.invoke(sys.executable, TOOL, "scaffold", "--output", ".", "--name", "sample",
                    "--purpose", "sample", "--apply")
        self.assertFalse((self.cwd/"sample/references/guards.json").exists())
        script = self.cwd/"sample/scripts/sample.py"
        out = self.cwd/"existing.json"
        out.write_text("original", encoding="utf8")
        self.invoke(sys.executable, script, "--output", out, "--dry-run")
        self.invoke(sys.executable, script, "--output", out, code=1)
        self.assertEqual(out.read_text("utf8"), "original")

