"""
Tests for the third readings carrier of the allergy tier: the readings read from a readings TSV, what
is sent to nom-api, the work list written in files of 200 and the export that another copy imports.
No network: nom-api is a recorded stand-in.
Run: python3 -m unittest discover -s ops/tests
"""

import importlib.util
import io
import json
import os
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout

OPS = os.path.join(os.path.dirname(__file__), "..")
spec = importlib.util.spec_from_file_location("diet_third_readings", os.path.join(OPS, "diet-third-readings.py"))
third = importlib.util.module_from_spec(spec)
sys.modules["diet_third_readings"] = third
spec.loader.exec_module(third)

HEADER = "recipe\ttype\ttext\tverdict\tfood\treader\treader_version\tread_at\tevidence\n"
TEXT = "0123456789abcdef"


class Recorder:
    def __init__(self, answers=None):
        self.calls = []
        self.answers = list(answers or [])

    def call(self, method, path, params, body=None):
        self.calls.append((method, path, params, body))
        return self.answers.pop(0) if self.answers else {"stamp": "2026-11-29T10:00:00.000Z", "taken": len(body or [])}


def write(folder, name, text):
    path = os.path.join(folder, name)
    with open(path, "w", encoding="utf-8") as handle:
        handle.write(text)
    return path


def quiet(fn, *args, **kwargs):
    with redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()) as err:
        return fn(*args, **kwargs), err.getvalue()


class ThirdReadingsTests(unittest.TestCase):
    def test_a_readings_tsv_sends_only_complete_rows_by_name_or_id_and_a_not_clear_reading_needs_its_food(self):
        with tempfile.TemporaryDirectory() as folder:
            path = write(folder, "r.tsv", HEADER
                         + f"101\tMilk Allergy\t{TEXT}\tclear\t\tclaude\tck26/1\t2026-11-29\tthird-001.jsonl\n"
                         + f"102\t#60700\t{TEXT}\tnot-clear\tbutter\tclaude\tck26/1\t2026-11-29\tthird-001.jsonl\n"
                         + f"103\tMilk Allergy\t{TEXT}\tnot-clear\t\tclaude\tck26/1\t2026-11-29\tthird-001.jsonl\n"
                         + f"104\tMilk Allergy\tshort\tclear\t\tclaude\tck26/1\t2026-11-29\tthird-001.jsonl\n"
                         + f"105\tMilk Allergy\t{TEXT}\tmaybe\t\tclaude\tck26/1\t2026-11-29\tthird-001.jsonl\n"
                         + f"101\tmilk allergy\t{TEXT}\tclear\t\tclaude\tck26/1\t2026-11-29\tthird-001.jsonl\n"
                         + f"106\tMilk Allergy\t{TEXT}\tclear\t\tclaude\tck26/1\t29-11-2026\tthird-001.jsonl\n")
            rows, problems = third.read_rows(path)
        self.assertEqual([r["recipeId"] for r in rows], [101, 102])
        self.assertEqual(len(problems), 5)
        self.assertEqual(rows[0]["type"], "Milk Allergy")
        self.assertIsNone(rows[0]["typeId"])
        self.assertIsNone(rows[0]["food"])
        self.assertEqual((rows[1]["typeId"], rows[1]["type"], rows[1]["clear"], rows[1]["food"]), (60700, None, False, "butter"))
        self.assertEqual(rows[1]["readAt"], "2026-11-29T00:00:00Z")

    def test_import_is_a_dry_run_unless_applied_and_prints_the_undo(self):
        with tempfile.TemporaryDirectory() as folder:
            path = write(folder, "r.tsv", HEADER + f"101\tMilk Allergy\t{TEXT}\tclear\t\tclaude\tck26/1\t2026-11-29\tthird-001.jsonl\n")
            api = Recorder()
            code, _ = quiet(third.main, ["import", path], call=api.call)
            self.assertEqual(code, 0)
            self.assertEqual(api.calls[0][:3], ("POST", third.IMPORT_PATH, {"apply": "false"}))
            code, err = quiet(third.main, ["import", path, "--apply"], call=api.call)
            self.assertEqual(api.calls[1][2], {"apply": "true"})
            self.assertIn("undo with: undo 2026-11-29T10:00:00.000Z", err)

    def test_the_work_list_is_written_in_files_of_its_pages_and_refused_while_the_tier_is_off(self):
        with tempfile.TemporaryDirectory() as folder:
            item = {"recipeId": 1, "approved": True, "types": ["Milk Allergy"], "typeIds": [60700], "title": "T", "lines": ["1 cup rice"], "method": [], "textSignature": TEXT}
            api = Recorder([
                {"tierOn": True, "page": 0, "pages": 2, "recipes": 3, "approved": 2, "notServed": 0, "items": [item, dict(item, recipeId=2)]},
                {"tierOn": True, "page": 1, "pages": 2, "recipes": 3, "approved": 2, "notServed": 0, "items": [dict(item, recipeId=3, approved=False)]},
            ])
            code, _ = quiet(third.main, ["work", "--out", folder], call=api.call)
            self.assertEqual(code, 0)
            self.assertEqual(sorted(os.listdir(folder)), ["work-0000.jsonl", "work-0001.jsonl"])
            with open(os.path.join(folder, "work-0001.jsonl"), encoding="utf-8") as handle:
                self.assertEqual(json.loads(handle.readline())["recipeId"], 3)
            self.assertEqual([c[2] for c in api.calls], [{"page": 0}, {"page": 1}])
            off = Recorder([{"tierOn": False, "items": []}])
            code, err = quiet(third.main, ["work", "--out", folder], call=off.call)
            self.assertEqual(code, 2)
            self.assertIn("diet-allergy-tier is off", err)

    def test_an_export_writes_a_readings_tsv_that_reads_back_as_the_same_readings(self):
        with tempfile.TemporaryDirectory() as folder:
            out = os.path.join(folder, "export.tsv")
            reading = {"recipeId": 7, "typeId": 60700, "type": "Milk Allergy", "textSignature": TEXT, "reader": "claude", "readerVersion": "ck26/1",
                       "readAt": "2026-11-29T00:00:00Z", "clear": False, "food": "butter", "evidence": "third-001.jsonl", "importedAt": "2026-11-29T10:00:00Z"}
            api = Recorder([{"recipes": 1, "items": [reading], "next": 7}, {"recipes": 0, "items": [], "next": None}])
            code, _ = quiet(third.main, ["export", "--out", out], call=api.call)
            self.assertEqual(code, 0)
            rows, problems = third.read_rows(out)
        self.assertEqual(problems, [])
        self.assertEqual(rows, [{"recipeId": 7, "typeId": 60700, "type": None, "textSignature": TEXT, "clear": False, "food": "butter", "reader": "claude",
                                 "readerVersion": "ck26/1", "readAt": "2026-11-29T00:00:00Z", "evidence": "third-001.jsonl"}])


if __name__ == "__main__":
    unittest.main()
