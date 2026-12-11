# Declarative database workflow (DACPAC-style)

This directory replaces EF Core's migration history with a **state-based**
schema workflow, analogous to SQL Server DACPAC: the repository holds the
*desired end state*, and deployment computes and applies the delta.

## Files

| File | Role |
|---|---|
| `schema.sql` | **Source of truth** for the database schema (all 12 domain schemas, 89 tables, views, indexes, FKs). Generated artifact — do not hand-edit. |
| `verified-wordings.tsv` | The template of the reviewed wording table: the header line only (`wording verdict food_id food_fdc_id food_name lines_at_review batch_row reason`); one verdict per ingredient wording (`food`, `none` or `unclear`) goes in each reviewed batch's own file. Not applied by any script: each batch file is loaded by name through `POST api/FoodCatalog/wordings/load` (dry run first), which refuses a batch with no row, see `docs/architecture/food-catalog-ingestion.md`. |
| `seed.sql` | Idempotent reference + demo data (`ON CONFLICT DO NOTHING`), including the System person and default groups. Applied once on fresh databases. |
| `fix-seeded-recipe-images.sql` | One-off data fix for databases seeded before the demo-recipe photos were corrected: repoints each demo recipe still carrying its old seeded `Image` to the photo now in `seed.sql`. Rows whose image was changed since seeding are left alone. Run once with `psql -f`. |
| `fix-seeded-recipe-data.sql` | One-off data fix for databases seeded before the demo-recipe data was corrected: on recipes 200–319 it swaps the fat and protein values that were seeded into each other's rows and drops saturated-fat values that were a copy of total fat; it adds the ingredients a few demo recipes were missing (orzo, Brussels sprouts, zucchini, raisins, cottage cheese, rice cakes, popcorn) and points those recipes, their steps and their descriptions at them; and it stores ounce quantities as ounces instead of pieces. Rows changed since seeding are left alone. Run once with `psql -f`. |
| `fix-restriction-picker-data.sql` | One-off data fix for databases seeded before the restriction picker data was corrected: adds the Gluten-Free and Dairy-Free diets to Diets & Eating Patterns (their default exclusion criteria are created by name at API startup) and adds the coeliac spelling to Celiac Disease's description so either spelling finds it. A description changed since seeding is left alone. Run once with `psql -f`. |
| `fix-common-recipe-units.sql` | One-off data fix for databases seeded before the common recipe units were added: adds Clove, Stalk, Slice and Can (count units, like Piece) and Pinch (1/16 teaspoon) to `measurement."Measurement"`, skipping any unit that already exists by name. Run once with `psql -f`. |
| `fix-trans-fat-nutrient.sql` | One-off data fix for databases seeded before trans fat was added: adds the Trans Fat nutrient (grams, under Fat) so the FDC importers and `--backfill-nutrients` can store FDC nutrient 1257. Skipped when a nutrient named Trans Fat already exists. Run once with `psql -f`. |
| `fix-alcohol-nutrient.sql` | One-off data fix for databases seeded before alcohol was added: adds the Alcohol nutrient (grams, no parent) so the FDC importers and `--backfill-nutrients` can store FDC nutrient 1018 and the catalog audit can count alcohol energy. Skipped when a nutrient named Alcohol already exists. Run once with `psql -f`. |
| `fix-container-units.sql` | One-off data fix for databases seeded before container units were told apart: adds Package (a count unit for a box, bag, packet and the rest), Jar and Bottle to `measurement."Measurement"` when no unit of that name exists, and sets `IsContainer` on Can, Package, Jar and Bottle so a line in any of them is weighed only by a stated or an assumed size (`ContainerWeighing`). Safe to run again. Needs the `IsContainer` column (`./db/apply.sh` first) and should be run before the API version that reads packages is started: until the Package, Jar and Bottle rows exist, an imported line in such a unit is stored without an amount (Quantity 0, logged as a warning), never counted in grams. Run once with `psql -f`. |
| `fix-restriction-kinds.sql` | One-off data fix for databases seeded before restriction types had a kind: sets `RestrictionKind` on every restriction type `seed.sql` ships, by id (`allergy`, `intolerance`, `condition`, `diet`, `practice`, `preference`), where it is not set yet, and prints the count per kind. The stored diet gate reads it to put each severe type in the allergy tier or the severe tier (`docs/architecture/diet-gate.md`); a severe type without a kind is served by the allergy tier. Needs the column (`./db/apply.sh` first). Safe to run again. Run once with `psql -f`. |
| `fix-learning-mode-attribute.sql` | One-off data fix for databases seeded before the learning mode: adds reference row 11079 `Learning Mode` to group 6011 (Person Attribute Types), as `seed.sql` now ships it, and prints the row. The profile and the recipe page save it like `Unit System` (`on` or `off`, off when absent), a profile save that leaves it out keeps it, and the recipe page asks `GET api/Recipe/{id}/learning` only while it is on (`docs/architecture/cooking-theory.md`, `docs/architecture/learning-mode-ui.md`). Until the row exists a save of the attribute fails on its reference. Stops without a change if reference 11079 exists under another name. Safe to run again. Run once with `psql -f`. |
| `custom-objects.sql` | DDL not represented in the EF model: the `reference."ReferenceGroupView"` view, the trigram indexes, and the diet gate's functions and triggers, which make what a writer touched undecided and log it in `plan."DietGateWrite"` (an EF table) in its own transaction (see `docs/architecture/diet-gate.md`). Input to `sync-from-model.sh`. |
| `apply.sh` | **Deploy**: creates/provisions an empty database, or diffs an existing one against `schema.sql` (via `pgdiff.py`) and applies only the delta. `--dry-run` prints the delta. |
| `sync-from-model.sh` | **Build**: re-derives `schema.sql` after C# entity changes (EF `dbcontext script` + custom objects → dump). `--check` mode is a CI drift guard. |
| `pgdiff.py` | **Internal schema differ** (stdlib Python + `psql`/`pg_dump`, zero third-party dependencies). Compares system catalogs of two live databases and emits delta DDL: schemas, tables, columns (type/null/default/identity), PK/FK/UNIQUE/CHECK constraints, indexes, views. |

## Workflows

**Fresh environment**
```bash
./db/apply.sh                # creates DB, applies schema.sql + seed.sql
```

**Deploying schema changes to an existing database**
```bash
./db/apply.sh --dry-run      # review the computed delta
./db/apply.sh                # apply it
```

**After changing an entity in Nom.Data**
```bash
./db/sync-from-model.sh      # regenerates schema.sql from the model
git diff db/schema.sql       # review, then commit
```

**CI guard** (fails the build if someone changed entities without regenerating)
```bash
./db/sync-from-model.sh --check
```

## Requirements

- `psql`/`pg_dump` (PostgreSQL 18 client) and `python3` — nothing else.
  All tooling is open source (PostgreSQL license) or internal (`pgdiff.py`).
- A superuser (default `postgres`) for database creation and for `seed.sql`
  (it uses `SET LOCAL session_replication_role = replica` to load data with
  circular FKs).
- Connection defaults match dev (`nom`/`dev_password`@`localhost:5432/nom_dev`);
  override via `DB_HOST`, `DB_PORT`, `DB_NAME`, `DB_USER`, `DB_PASSWORD`, `DB_SUPERUSER`.

## Notes & caveats

- **EF migrations are gone.** `Nom.Data/Migrations/` is deleted; the EF model
  remains the *authoring* surface, but deployment never uses
  `dotnet ef database update`. The legacy `refresh_db_and_migration.sh` is
  superseded by `apply.sh` (it still works — it regenerates a migration from
  scratch — but produces nothing that gets committed).
- `pgdiff.py` diffs schemas, tables, columns, constraints, indexes, views,
  standalone sequences, functions (not an extension's) and triggers: a new or
  changed function is emitted as `CREATE OR REPLACE` before the tables, a
  changed or removed trigger is dropped first and a new or changed one created
  after the tables, and a removed function or sequence is dropped last. The
  diet gate's triggers (`custom-objects.sql`) are the first of these. It does
  **not** handle procedures, extensions or RLS policies; if they're ever added,
  put them in `custom-objects.sql` and extend `pgdiff.py`. Renames are
  expressed as drop + add; identity-mode changes emit a warning comment instead
  of DDL.
- `seed.sql` intentionally contains demo recipes (144) alongside reference
  data. If you want production seeds without demo content, split it.
