#!/usr/bin/env python3
"""
Carry the third reader's readings of the allergy tier into nom-api, and take out its work list.

The allergy tier (docs/architecture/diet-gate.md, "The allergy tier") shows a recipe to a household
with a severe allergy only after a third, stronger reader has read it once and calls it clearly
free of that allergy. The readings are made outside the product, a recipe at a time, and imported
as a curator's verdicts are (plan."RecipeDietThirdReading"); nom-api calls no model for them.

RULES
-----
1. `work --out DIR` writes the work list in files of 200 recipes (work-0000.jsonl, ...), Approved
   first: the recipes that pass the tier's first conditions (every line a checked food, the recipe
   complete, and where they exist both second readings clear) for at least one allergy type and have
   no current third reading for it, each with its reader text and the text's fingerprint. The list
   exists only while the setting diet-allergy-tier is on. The files hold recipe text: keep them out
   of the public repo.
2. A readings TSV has the columns recipe, type, text, verdict, food, reader, reader_version,
   read_at, evidence: the recipe id, the allergy type's name (every allergy type of that name) or
   "#<id>", the fingerprint of the text read (from the work file), clear or not-clear, a short word
   for the food when not clear (never recipe text; empty when clear), who read it, the version of
   the reader's instructions, the date (YYYY-MM-DD) and the evidence file's name.
3. A row with a missing column, a recipe that is not an id, a fingerprint that is not 16 hex
   characters, a verdict other than clear or not-clear, a not-clear row without a food word or a
   food longer than 60 characters, or a date that is not YYYY-MM-DD is not sent. A (recipe, type)
   given twice is sent once.
4. `import FILE...` is a dry run unless --apply. nom-api takes a reading only for a live recipe of
   the reader's scope and an allergy type, and only where the fingerprint is the recipe's text now
   (a recipe changed since it was read is left, to be read again); every reading taken is journaled
   (DietThirdReadingImport) under the stamp it returns. `undo STAMP` takes that import back (a dry
   run unless --apply).
5. `export --out FILE` writes the stored readings as a readings TSV, to import into another copy of
   the same recipes. `report` prints the tier's figures.
6. Nothing is fetched. The one network peer is nom-api, authenticated as a curation admin
   (X-Api-Key or Bearer). Without NOM_API, import only prints what it would send.

USAGE
-----
    export NOM_API=https://nom.example.com NOM_API_KEY=...
    ./ops/diet-third-readings.py work --out ~/third-reader/work
    ./ops/diet-third-readings.py import readings.tsv            # dry run
    ./ops/diet-third-readings.py import readings.tsv --apply
    ./ops/diet-third-readings.py undo 2026-11-29T10:00:00.000Z [--apply]
    ./ops/diet-third-readings.py export --out readings.tsv
    ./ops/diet-third-readings.py report
"""

from __future__ import annotations

import argparse
import csv
import datetime
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request

WORK_PATH = "/api/DietAdmin/third-reader/work"
READINGS_PATH = "/api/DietAdmin/third-reader/readings"
IMPORT_PATH = "/api/DietAdmin/third-reader/readings/import"
UNDO_PATH = "/api/DietAdmin/third-reader/readings/import/undo"
REPORT_PATH = "/api/DietAdmin/allergy-tier"
USER_AGENT = "nom-ops-diet-third-readings/1"
COLUMNS = ("recipe", "type", "text", "verdict", "food", "reader", "reader_version", "read_at", "evidence")
REQUIRED = ("recipe", "type", "text", "verdict", "reader", "reader_version", "read_at", "evidence")
VERDICTS = ("clear", "not-clear")
MAX_FOOD = 60
BATCH = 5000
DATE = re.compile(r"^\d{4}-\d{2}-\d{2}$")
TEXT = re.compile(r"^[0-9a-f]{16}$")
TYPE_ID = re.compile(r"^#(\d+)$")


def read_rows(path: str) -> tuple[list[dict], list[str]]:
    """The readings to send and the reasons rows were left out, from a readings TSV."""
    rows: list[dict] = []
    problems: list[str] = []
    seen: set[tuple[int, str]] = set()
    with open(path, encoding="utf-8", newline="") as handle:
        reader = csv.DictReader((line for line in handle if not line.startswith("#")), delimiter="\t", quoting=csv.QUOTE_NONE)
        missing = [c for c in COLUMNS if c not in (reader.fieldnames or [])]
        if missing:
            raise ValueError(f"{path}: missing columns {', '.join(missing)}")
        for number, raw in enumerate(reader, start=2):
            row = {c: (raw.get(c) or "").strip() for c in COLUMNS}
            label = f"{path}:{number}"
            if any(not row[c] for c in REQUIRED):
                problems.append(f"{label}: every column but food is needed")
                continue
            if not row["recipe"].isdigit():
                problems.append(f"{label}: recipe {row['recipe']!r} is not an id")
                continue
            if not TEXT.match(row["text"]):
                problems.append(f"{label}: text {row['text']!r} is not a fingerprint of 16 hex characters")
                continue
            if row["verdict"] not in VERDICTS:
                problems.append(f"{label}: verdict {row['verdict']!r} is not clear or not-clear")
                continue
            clear = row["verdict"] == "clear"
            if not clear and not row["food"]:
                problems.append(f"{label}: a not-clear reading needs the food in a short word")
                continue
            if len(row["food"]) > MAX_FOOD or "\n" in row["food"]:
                problems.append(f"{label}: the food is not a short word")
                continue
            if not DATE.match(row["read_at"]):
                problems.append(f"{label}: read_at {row['read_at']!r} is not YYYY-MM-DD")
                continue
            key = (int(row["recipe"]), row["type"].lower())
            if key in seen:
                problems.append(f"{label}: recipe {row['recipe']} and {row['type']} given twice")
                continue
            seen.add(key)
            typed = TYPE_ID.match(row["type"])
            rows.append({
                "recipeId": int(row["recipe"]),
                "typeId": int(typed.group(1)) if typed else None,
                "type": None if typed else row["type"],
                "textSignature": row["text"],
                "clear": clear,
                "food": None if clear else row["food"],
                "reader": row["reader"],
                "readerVersion": row["reader_version"],
                "readAt": datetime.date.fromisoformat(row["read_at"]).isoformat() + "T00:00:00Z",
                "evidence": row["evidence"],
            })
    return rows, problems


def tsv_line(reading: dict) -> str:
    """One stored reading of the export as a line of a readings TSV."""
    return "\t".join([
        str(reading["recipeId"]), "#" + str(reading["typeId"]), reading["textSignature"], "clear" if reading["clear"] else "not-clear",
        reading.get("food") or "", reading["reader"], reading["readerVersion"], str(reading["readAt"])[:10], reading["evidence"],
    ])


class NomApi:
    def __init__(self, base: str, api_key: str | None, token: str | None, timeout: int = 600):
        self.base = base.rstrip("/")
        self.headers = {"Content-Type": "application/json", "Accept": "application/json", "User-Agent": USER_AGENT}
        if api_key:
            self.headers["X-Api-Key"] = api_key
        elif token:
            self.headers["Authorization"] = f"Bearer {token}"
        self.timeout = timeout

    def call(self, method: str, path: str, params: dict, body=None):
        url = self.base + path + "?" + urllib.parse.urlencode(params)
        data = json.dumps(body).encode() if body is not None else (b"" if method == "POST" else None)
        req = urllib.request.Request(url, method=method, headers=self.headers, data=data)
        with urllib.request.urlopen(req, timeout=self.timeout) as resp:
            raw = resp.read().decode()
            return json.loads(raw) if raw else None


def work(call, out: str) -> int:
    os.makedirs(out, exist_ok=True)
    page, pages, written = 0, 1, 0
    while page < pages:
        answer = call("GET", WORK_PATH, {"page": page})
        if not answer.get("tierOn"):
            print("the setting diet-allergy-tier is off: the work list is read from its holds", file=sys.stderr)
            return 2
        pages = answer.get("pages") or 0
        items = answer.get("items") or []
        if not items:
            break
        with open(os.path.join(out, f"work-{page:04d}.jsonl"), "w", encoding="utf-8") as handle:
            for item in items:
                handle.write(json.dumps(item, ensure_ascii=False) + "\n")
        written += len(items)
        if page == 0:
            print(json.dumps({"recipes": answer.get("recipes"), "approved": answer.get("approved"), "notServed": answer.get("notServed"), "pages": pages}), file=sys.stderr)
        page += 1
    print(json.dumps({"written": written, "files": page, "out": out}), file=sys.stderr)
    return 0


def export(call, out: str) -> int:
    after, count = 0, 0
    with open(out, "w", encoding="utf-8") as handle:
        handle.write("\t".join(COLUMNS) + "\n")
        while True:
            page = call("GET", READINGS_PATH, {"after": after, "recipes": 1000})
            for reading in page.get("items") or []:
                handle.write(tsv_line(reading) + "\n")
                count += 1
            if page.get("next") is None:
                break
            after = page["next"]
    print(json.dumps({"exported": count, "out": out}), file=sys.stderr)
    return 0


def main(argv: list[str] | None = None, call=None) -> int:
    parser = argparse.ArgumentParser(description="Carry the allergy tier's third readings into nom-api and take out its work list (no fetching).")
    parser.add_argument("--api", default=os.environ.get("NOM_API", ""))
    sub = parser.add_subparsers(dest="command", required=True)
    w = sub.add_parser("work", help="write the work list in files of 200")
    w.add_argument("--out", required=True)
    i = sub.add_parser("import", help="send readings TSVs (a dry run unless --apply)")
    i.add_argument("files", nargs="+")
    i.add_argument("--apply", action="store_true")
    u = sub.add_parser("undo", help="take back the import with this stamp (a dry run unless --apply)")
    u.add_argument("stamp")
    u.add_argument("--apply", action="store_true")
    e = sub.add_parser("export", help="write the stored readings as a readings TSV")
    e.add_argument("--out", required=True)
    sub.add_parser("report", help="print the tier's figures")
    args = parser.parse_args(argv)
    if call is None and args.api:
        call = NomApi(args.api, os.environ.get("NOM_API_KEY"), os.environ.get("NOM_API_TOKEN")).call

    try:
        if args.command == "import":
            rows: list[dict] = []
            problems: list[str] = []
            keys: set[tuple[int, str]] = set()
            for path in args.files:
                file_rows, file_problems = read_rows(path)
                problems.extend(file_problems)
                for row in file_rows:
                    key = (row["recipeId"], str(row["typeId"] or row["type"]).lower())
                    if key in keys:
                        problems.append(f"{path}: recipe {row['recipeId']} and {row['typeId'] or row['type']} given in an earlier file")
                        continue
                    keys.add(key)
                    rows.append(row)
            for problem in problems:
                print(problem, file=sys.stderr)
            print(json.dumps({"send": len(rows), "notSent": len(problems), "clear": sum(1 for r in rows if r["clear"])}), file=sys.stderr)
            if call is None or not rows:
                for row in rows:
                    print("\t".join([str(row["recipeId"]), str(row["typeId"] or row["type"]), row["textSignature"], "clear" if row["clear"] else "not-clear", row["food"] or ""]))
                return 0 if not problems else 2
            answers = [call("POST", IMPORT_PATH, {"apply": str(args.apply).lower()}, rows[start:start + BATCH]) for start in range(0, len(rows), BATCH)]
            print(json.dumps(answers if len(answers) > 1 else answers[0], indent=2))
            if args.apply:
                for answer in answers:
                    if answer and answer.get("stamp"):
                        print(f"undo with: undo {answer['stamp']}", file=sys.stderr)
            return 0 if not problems else 2
        if call is None:
            parser.error("set NOM_API or --api")
        if args.command == "work":
            return work(call, args.out)
        if args.command == "export":
            return export(call, args.out)
        if args.command == "undo":
            print(json.dumps(call("POST", UNDO_PATH, {"stamp": args.stamp, "apply": str(args.apply).lower()}), indent=2))
            return 0
        print(json.dumps(call("GET", REPORT_PATH, {}), indent=2))
        return 0
    except urllib.error.HTTPError as exc:
        print(f"nom-api answered HTTP {exc.code}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
