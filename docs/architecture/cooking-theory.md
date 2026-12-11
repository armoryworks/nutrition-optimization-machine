# Cooking theory: the knowledge base and the soundness check

The owner asked for a cooking and baking theory knowledge base with three uses:

1. **Build recipes** from ratios and technique (the recipe builder).
2. **Check waiting recipes for soundness**: flag, never correct.
3. **A learning mode** that explains what each ingredient does, the tools and the changes of heat.

This first build (branch `cleanup2/theory-soundness`, 2026-12-10) covers the knowledge base and use 2 as a
shadow. The learning mode's content and read path followed in wave theory-2 (branch `cleanup2/learning-content-api`,
section "The learning mode" below); the builder comes later and reads the same files. Groundwork, read only:
`evidence/automation-2026-11/wrapup-2026-11-19/theory/01-data.md` to `04-sources.md` in the audit stack.

## What this build covers, and what it does not

| In this build | Not in this build |
|---|---|
| The knowledge base: `theory-roles.tsv`, `theory-classes.tsv`, `theory-bands.tsv` | The recipe builder, any UI |
| `RecipeSoundness` (the check) and `RecipeSoundnessService` (the run), one row per recipe in `recipe."RecipeSoundness"` | Any write to a recipe; any hold on approval |
| The report mode `Nom.Import --soundness-report` | Any change to the nutrition calculation or to `GramsFor` |
| The golden set `recipe-soundness.tsv` | Any food-safety figure; tools, temperatures per step, servings |

A flag means "look", never "wrong". Of the 40 ratio outliers the groundwork read, 23 were real faults,
12 valid unusual recipes and 5 in the wrong class. A valid unusual recipe may be flagged; its row says
why, and nothing is corrected.

## The knowledge base

Three content files under `nom-api/Nom.Orch/Contents/`, embedded in Nom.Orch and read by
`Services/Support/CookingTheory.cs`. Every row cites its source. `CookingTheory.Version` (`theory/1`) is
raised by hand; `CookingTheory.Signature` adds the FNV-1a fingerprint of each file
(`DietTextSignature.Of`), so a file changed without a raised version is still a new signature. The
check's rule version (`RecipeSoundness.RuleVersion`, `soundness/1;theory/1:...`) carries it, and every
stored row records the rule version it was read with.

There is one definition of a role and of a dish class. No class or role name stands in code: the code
reads kinds and columns, the files name the roles and classes.

### `theory-roles.tsv`

Columns `role`, `kind`, `words`, `classes`, `method`, `source`.

- **kind**
  - `food`: a culinary role. The roles are flour, starch, oats, egg, fat, liquid, sweetener,
    chemical-leavener, yeast, salt, acid, vegetable, fruit, nut, chocolate, flavouring and cheese.
  - `none`: a phrase that holds a food word and names another thing ("cream of tartar" holds no cream,
    "peanut butter" no butter). The longest phrase at a place wins, so it hides the shorter phrases
    inside it.
  - `vessel`: a pan, a board or the cook's hands. A food word of the method beside one is the vessel's
    coat ("butter the moulds", "the board with flour"), not a food of the dish.
  - `serving`: a word that starts a sentence that serves the dish ("Serve with whipped cream"). Such a
    sentence is not read for the dish's foods.
  - `measure`: a word of amount (cup, peck, stone, lump, glass, "size of").
  - `verb`: a phrase of a method that uses a food word as a verb or a likeness ("cream the butter",
    "beat to a cream", "milk-warm"), or that names the frying medium ("fry in deep fat"). It is read in
    a method only, never in a line or a food's name.
- **words**: phrases, whole words. A phrase also matches its plural (s, es, and a y read as ies).
- **classes**: `*`, or the class keys in which the phrase plays this role. A role belongs to a food in
  a class, not to the food alone: rice is a starch in a cream soup and no role elsewhere.
- **method**: `yes` when a method that names the word, while no line carries the role, names a food the
  lines lost.

A food's role is read from its name as the diet gate reads it (`ReadName`: the words a purge froze for a
name it replaced, else the name) and from the line's own wording.

### `theory-classes.tsv`

Columns `class`, `variant`, `title`, `not_title`, `evidence`, `not_evidence`, `requires`, `without`,
`must`, `sections`, `source`.

A recipe is a member of the first row, in file order, whose rule it meets. A named variant stands before
its class. The rule has these parts:

- `title`: the title holds one of these phrases (`^` in front means the title starts with it).
- `not_title`: the title holds none of these.
- `evidence`: the method or a line holds one of these.
- `not_evidence`: neither the method nor any line holds one of these.
- `requires`: the lines carry these roles. Groups are separated by `|`, alternatives inside a group by
  `/`.
- `without`: no line carries these roles.

`must` lists the roles a member must have. `sections` lists the words of a heading that splits off a
part of the lines (a frosting, a filling).

The title rules leave ambiguous titles unclassified. A title that starts with "pound" is often the verb
("Pound Veal and Ham") or a confection, so only "pound cake" and "pound loaf" name the pound cake. A
title that starts with "cake" reads as a butter cake only while it names no confection, savoury or
foreign cake ("Cakes of Quinces", "Cakes alla Livornese", "Cake and Custard"). The "rising" of a
self-rising flour is no yeast word, so a yeast bread's evidence never comes from it.

| Class | Variants | Source |
|---|---|---|
| `butter-cake` | `pound-cake` (own bands), `bread-dough` (cakes made from a quartern of bread dough: no flour or egg required) | 03-corpus.md App. B and section 5 |
| `yeast-bread` | | 03-corpus.md App. B |
| `drop-cookie` | `no-flour` (oats or nut butter in place of flour: no flour band) | 03-corpus.md App. B and section 5 |
| `baked-custard` | | 03-corpus.md App. B |
| `cream-soup` | | 03-corpus.md App. B |
| `muffin` (quick muffins), `pancake` (quick griddle cakes), `pie-dough` (plain pie paste) | | written by the builder from the corpus copy |

### `theory-bands.tsv`

Columns: `class`, `ratio`, `textbook_low`, `textbook_high`, `textbook_basis`, `textbook_source`,
`corpus_low`, `corpus_high`, `corpus_n` and `corpus_date`.

A ratio is the grams of the first role per 100 g of the second (baker's percent).

- **Textbook band**: written by hand from the cited figures, from half the lowest to one and a half
  times the highest figure (a figure of 0 keeps 0 as its low end).
- **Corpus band**: the 2nd to 98th percentile of the Approved recipes of the class whose ratio could be
  read. It is measured by the report mode on the staging copy through the read-only role and recorded
  with n and the date. It is `-` when fewer than 20 recipes could be read (`CookingTheory.MinCorpus`).
- A band with no corpus band never flags.

The corpus bands of 2026-12-10 are wide where the class's Approved recipes still hold faults (pancake
liquid/flour p98 1,562). A ratio therefore flags rarely, by design: only outside both bands.

### Sources

The sources follow `04-sources.md`:

- Federal and pre-1931 texts and the CC BY 4.0 textbooks may be quoted with credit. Rows cite
  *Understanding Ingredients for the Canadian Baker* (BCcampus, CC BY 4.0) for what a role does.
- Reserved books are reference reading only. Their facts stand in NOM's own words with the citation:
  Ruhlman's *Ratio* for the bread, pie dough, pound cake, custard, muffin, pancake and cookie figures.
- The household figures are those `03-corpus.md` weighs by NOM's own densities: the 1-2-3-4 cake, the
  Toll House cookie, the cup custard, the thin white sauce, and 1 teaspoon of baking powder to a cup of
  flour.
- No food-safety figure stands in any file.

## The check: `RecipeSoundness.Check`

Deterministic, no model. Its input is the title, the steps and the lines (amount, unit, stored kind,
food, whether the food is curated, its density and item weight, wording). A line with no stored kind is
read through the deterministic pre-pass `RecipeLineClassifier`, so a heading is not read as an
ingredient.

| Code | Reason | Evidence |
|---|---|---|
| `cut-off` | The last step ends mid-sentence (on `,` `;` `:` `-` `(` or a word such as "of", "the", "and"), or the first step starts mid-recipe ("and", "or", "but", "then", or a lower-case grammar word, or a `,` or `;`). A lower-case verb at the start ("cut the chickens...") is book style, not a cut. | The last three or first three words |
| `method-food` | The method names a food of a role marked `method` that no line carries, by its wording or its food. Not read when a line sits on a placeholder food whose words carry no role, because that line may carry it. | The phrase and the role |
| `one-line` | A line names at least two roles with at least two amounts ("2 cups flour, 1 teaspoon salt"), or four roles with an amount. A choice ("corn-starch or flour") with two roles is one food. | The line and its roles |
| `piece-measure` | A line read as a Piece whose wording carries a measure word ("a peck of flour", "2 tbp butter", "butter the size of an egg"). | The line and the word |
| `core-unmeasured` | In a class, a line of a role the class must have has no amount. Reference lines count. | The line and its role |
| `missing-role` | A class member none of whose lines carries a role it must have. Not given when a line on a placeholder food with no role could carry it (that is `placeholder`). | The role |
| `ratio` | A class ratio lies outside both the textbook and the corpus band. Read only where every line of both roles weighs without the Piece fallback, and only when every line of a must role weighs. A ratio whose two roles one line carries (self-rising flour is a flour and a chemical leavener) is left unread. | The ratio and both bands |

**Weighing** uses `RecipeNutritionService.GramsFor` with no reference serving weight. A count line
weighs only by the food's item weight, a container never, and a `piece-measure` line never. Since
wave theory-2 the nutrition calculation reads the same test (see "The label and a misread Piece"
below); its other Piece fallback, to the food's reference serving, is unchanged.

**Sections**: a heading (`note` kind) holding one of the class's section words starts a part. The part
is left out of the role and ratio checks until the next heading. A section word on an ingredient line
with no heading leaves the recipe not checkable for ratios.

**Not checkable** is the verdict when nothing is flagged and the check could not read the recipe in
full. The first reason applies, in this order:

| Code | Reason |
|---|---|
| `no-lines` | The recipe has no ingredient line |
| `no-class` | No class matched: only the structural reasons apply |
| `placeholder` | A line of the class's own part sits on a food not in the catalog, out of the role checks until it is relinked |
| `section-unsplit` | A frosting or filling among the lines with no heading to split it off |
| `not-weighable` | A line of a must role does not weigh without the Piece fallback |

**Verdicts**:

- `flagged`: any reason.
- `not-checkable`: no reason, but one of the not-checkable reasons applies.
- `sound`: the recipe was read in full and nothing was found.

A row keeps at most 12 findings of at most 160 characters each. The first finding of every reason is
always kept, so a row's `Reasons` and the counts by reason hold every reason the check gave.

## The run: `RecipeSoundnessService`

The run is a shadow. It is stored on the reprocess detector's shape and run on the alcohol retention
run's mechanics.

- **Table** `recipe."RecipeSoundness"`: one row per recipe (unique `RecipeId`). Columns: `Verdict`,
  `ClassKey`, `ClassMatch` (how the class matched), `Reasons` (codes, `|`-separated), `Evidence` (a JSON
  array of `{ code, evidence }`), `NotCheckable`, `RuleVersion`, `CheckedAt`, `RunStamp`. Nothing is
  written to `recipe."Recipe"` or its lines, and no approval reads the table.
- **Batches**: `RunAsync` reads every recipe but Rejected (or the statuses given), by id, in batches of
  200. An apply writes each batch in its own transaction: the rows whose reading changed, a
  `RecipeSoundness` journal entry for each, with the row's reading before (empty for a new row) and
  after and the run's stamp as `PropertyName`, and a `RecipeSoundnessBatch` mark. A run that ends writes
  a `RecipeSoundnessDone` mark.
- **Dry run**: it walks the same steps and writes nothing. Its `Changed`, `New` and counts by verdict,
  reason, not-checkable reason and class equal the apply's.
- **Resume**: `resume=true` goes on after the last committed batch of the latest unfinished apply,
  under its stamp. A dry run with `resume=true` walks the same recipes under the same stamp, so it
  previews the resumed apply. A recipe read the same as its row is not written again.
- **Undo** `UndoAsync(stamp)` gives back what that run wrote: a row it created is deleted, and a row it
  rewrote gets its earlier reading. A row written again since (`its row was written again after the
  run`) or gone (`its row is gone`) is skipped. The run's journal entries and marks are removed.
- **Purge**: the purge of removed recipes deletes their rows and rewrites their soundness journal values,
  like the recipe's own (`RecipeRemovalService`), because the evidence quotes a few words of the method.
- **Controller**, curation-gated: `POST api/Curation/soundness?apply=false&maxRecipes=&afterRecipeId=&resume=`
  and `POST api/Curation/soundness/undo?stampUtc=&apply=false`.

## The report mode

```
dotnet run --project nom-api/Nom.Import -- --soundness-report --out <readings.tsv> \
  [--summary <summary.txt>] [--statuses 9000,9002,9003] [--max N] [--after <recipe id>] [--corpus <text>] \
  --ConnectionStrings:NomConnection="<the read-only role's connection>"
```

It needs no deploy. It sets its session `READ ONLY` and refuses to run when the session will not take
it. It runs the service's dry run. On a database with no `recipe."RecipeSoundness"` table (its schema
step not applied) it reads with no stored rows. It writes:

- a TSV with one line per recipe: `recipe`, `status`, `class`, `verdict`, `reasons`, `not_checkable`,
  `evidence`, `ratios`, `match` and `title`;
- a summary: verdicts, reasons, not-checkable reasons and classes by curation status, and the p2, p10,
  p50, p90 and p98 of each class's ratios among Approved recipes (the corpus bands are taken from these).

"Waiting" means Non-Curated and Requires Revision, reported apart.

## Measured on the staging copy, 2026-12-10

These are the figures of the read-only run over 113,238 recipes (every status but Rejected) with
`soundness/1;theory/1`. The full tables are in the build report
(`auto/build/theory-soundness.md`).

| Verdict | Non-Curated | Requires Revision | Approved | All |
|---|---:|---:|---:|---:|
| sound | 231 | 32 | 540 | 803 |
| flagged | 11,005 | 2,554 | 3,452 | 17,011 |
| not checkable | 52,460 | 25,245 | 17,719 | 95,424 |

Most recipes are not checkable because no class matched (93,153). The ten classes reach 3,725 recipes.
The structural reasons carry most of the flags, as the groundwork expected:

- 6,992 recipes with a Piece line that carries a measure word
- 6,697 with a food named only in the method
- 2,574 with several foods on one line
- 921 with cut-off text
- 72 with a ratio outside both bands

## Golden set

`nom-api/Nom.Api.Tests/Fixtures/Golden/recipe-soundness.tsv`, scored by `GoldenRecipeSoundnessTests` at
100 %. It holds the real faults among the read outliers (`agent`) and one rule row per reason, per
not-checkable reason and per guard (`ok`). See `golden-sets.md`.

## Operator steps (none run by this build)

1. The schema step: `./db/apply.sh --dry-run` shows the new table `recipe."RecipeSoundness"` with its
   two indexes. Staging first, production only in a release.
2. The report mode needs none of it and may run against any copy through a read-only role.
3. An apply (`POST api/Curation/soundness?apply=true`) writes only the table and the journal. It is
   undone by the stamp it prints.

## The label and a misread Piece (wave theory-2, `cleanup2/nutrition-piece-measure`)

The owner said yes on 2026-12-10 to the nutrition fix the measured run pointed at. A line stored as a
Piece whose own text carries a measure word the parser did not read is no longer weighed by the Piece
fallback. Before, "30 lumps sugar" weighed 30 reference servings of sugar (5,640 g).

- **One definition.** `RecipeSoundness.PieceMeasureWord(unit, quantity, wording)` gives the measure
  word: the line is a Piece with an amount and its words hold a phrase of the `measure` row of
  `theory-roles.tsv`. The `piece-measure` reason and `RecipeNutritionService.UnreadMeasure` both call
  it. The label reads the line's own text only; a line with no text is not read.
- **The line's own words** (`RecipeSoundness.OwnWords`). Where a line states several foods' amounts (the
  `one-line` test), only the words up to the first amount after the line's own food are read, so the
  cups of sugar on "The whites of fifteen eggs, one and one-half cups of powdered sugar, ..." or the
  water of "1 egg + 1 teaspoon water" do not make the egg line a misread Piece. An amount after
  "about", or one followed by nothing but a measure ("3 cherry tomatoes (2 ounces)"), restates the
  line's own and is still read. A food named as a likeness after "size of" is no second food.
- **A food named with a measure word.** Rows of `theory-roles.tsv` hide the measure word where it is
  part of a food's name or the stone of a fruit: peanut butter cups (chocolate), lettuce cups
  (vegetable), and phyllo, filo or wonton cups, free-stone and cling-stone fruit, lamb stones, stones
  removed and cut from the stone (none). "A stone of flour" and "½-stone green gooseberries" are still
  measures.
- **The label.** `GramsFor(line)` gives such a line no weight, so it is `no-conversion`, the totals
  leave it out, no % Daily Value is given, and the page lists it under the label's own wording ("Incomplete:
  1 ingredient is not counted ... — this unit has no gram weight for this food; enter it in grams or
  ounces"). A derived label whose only counted lines were such lines is removed, as for a container
  line; the page then shows "Nutrition data is not yet available for this recipe." with the line
  listed. Nothing else in `GramsFor` changes, and no weight is put in the line's place.
- **The inputs' fingerprint** (`RecipeNutritionService.InputPrint`) holds the measure word of such a
  line, so a line edited into or out of the rule is derived again by the nutrition sweep. An honest
  count's text is still no input.
- **The operator step** (`PieceMeasureLabelService`, `POST api/FoodCatalog/piece-measure-labels`,
  curation-gated): finds every recipe with such a line and recalculates its label in batches of 200,
  each in one transaction. The dry run reads the label each recalculation would leave
  (`IRecipeNutritionService.PlanManyAsync`), so its counts are the apply's. An apply journals each
  changed label before and after (`AuditLogEntry` `RecipeNutritionLabel` / `PieceMeasureLabel`, all
  under the run's `StampUtc`). `POST .../undo?sinceUtc=<StampUtc>&apply=true` gives back each label
  that is still the one the run wrote and skips a label written again since. Hand-authored labels are
  never touched. A run cut short by `maxRecipes` answers `Completed` false with `RecipesLeft` and the
  `ResumeAfterRecipeId` to pass as `afterRecipeId`. The report mode
  `Nom.Import --piece-measure-labels-report --out <tsv>` runs the dry run in a read-only session and
  writes every changed label. A removed label is reported apart from the change of a rewritten one:
  the page shows no figure for it, not 0 kcal.
- **Substitutions.** A misread line's substitution rows on the recipe page carry no gram weight
  either, so the page does not weigh the substitute by the Piece fallback beside a line it calls
  unweighable.

**A count with a bracketed note (wave theory-3, `cleanup2/parser-old-measures`, soundness/2).** As
merged, the test read a measure word anywhere in the line, so an honest count with a gloss in brackets
("4 (6-ounce) salmon fillets", "1 stick (8 tablespoons) butter", "4 boneless chicken breasts (about 2
pounds)") lost its weight too: 166 Approved recipes, a salmon dinner at about 60 kcal a serving. The
lead ruled on 2026-12-10 that a fix must not make a right label wrong. Since soundness/2 a count whose
measure word stands only in a bracketed note is no misread Piece: the words outside the brackets
state the count (a number or "a") and no measure, so the label keeps weighing it as before; a note
inside a note ("(about 5 cups (can be peeled))") is a bracketed note too. A line
whose amount stands only in the brackets ("flour (1 rounded teaspoonful)") and a size outside them ("4
6-ounce salmon fillets") are still misreads. The same branch teaches the parser to read the stated
size ("Old measures, stated sizes and compound amounts" in `recipe-reprocess.md`), and the rebuild
over the recipes of `ops/parser-old-measures-ids.sql` puts the stated weight in the count's place.
On the staging copy (read-only role, a simulation of the label after the branch review), 174
Approved recipes had such a count misread under the merged rule (163 with the measure word only in
a bracket, 11 with a size of each before the food): 173 have no misread line left after the rule and
the rebuild, none weighs less than under the merged rule, and the one left ("1  1 1/2 pound head of
cauliflower", recipe 65425) weighed nothing on main either.

Measured on the staging copy (read-only role, dry run, 2026-12-11 UTC, after the branch review):
6,762 recipes with such a line (8,156 lines), 805 of them Approved. Labels that change: 4,071, of
them 747 Approved (697 rewritten, 50 removed). The same dry run with the old rule changes no label,
so every change is this rule's. The full figures are in the build report
(`auto/build/nutrition-piece-measure.md`).

## The learning mode (use 3)

The owner's words: "a toggle can be turned on that allows a user to view ingredients and what they do in context
with definition and purpose. It can also explain the tools being used, temperature changes". Wave theory-2 builds
it on two branches against one contract: `cleanup2/learning-content-api` (the glossary, the read path, the
switch) and `cleanup2/learning-ui` (the page).

### The glossary

Three content files under `nom-api/Nom.Orch/Contents/`, embedded in Nom.Orch and read by
`Services/Support/LearningGlossary.cs`, and a fourth, `learning-sources.tsv`, the register of the places the rows
cite. Every row cites its source; the sources are those `04-sources.md` allows: common knowledge in NOM's own
words (`COMMON`), the CC BY 4.0 BCcampus textbooks *Understanding Ingredients for the Canadian Baker* (`CB-ING`)
and *Modern Pastry and Plated Dessert Techniques* (`MPPD`), and the public-domain Farmer (*The Boston
Cooking-School Cook Book*, 1906 revision) and Escoffier (*A Guide to Modern Cookery*, 1907). The wording is NOM's
own throughout; nothing is quoted, and the modern books are reference reading only.

**A source on a row is a claim that must be true** (wave theory-3, `cleanup2/learning-sources`). The first build
cited textbook chapters by name without reading them; every citation was then read against its row:

- A cited passage is written `CODE place "title"` (`CB-ING 2.5 "The Application of Sugar"`, `FARMER II "Ways of
  Cooking"`, `ESCOFFIER 247 "Ordinary Braisings"`) and must be a row of `learning-sources.tsv`, which records the
  work, the page it was read at and the date. `LearningGlossary.Parse` refuses any other citation, a `THEORY` part
  that names no role or class of the knowledge base, and a place cited twice in one row; a test holds that every
  place in the register is cited by some row.
- A row says only what its cited passages or common knowledge support; `COMMON` beside a citation carries the
  rest. Where a passage did not support the row it moved to `COMMON` (water, vinegar, proofing, punching down,
  cutting in, the double boiler) or was cited where it is said (gelatine is in CB-ING 9.1, not in MPPD's starch
  chapter; caramelising is in CB-ING 2.5, not in MPPD 1.3; the sugar stages are Farmer's table, chapter XXXIII).
  Statements a source contradicts were corrected: cornstarch thickens to a translucent gloss, not clear; rye's
  sourness is the method's, and rye lacks the protein that lets wheat dough stretch rather than forming "little
  gluten"; Escoffier braises with stock to cover the meat, not "a little liquid"; Farmer's bread cube browns in
  forty seconds to a minute, not "in a moment"; hard-ball syrup makes caramels in Farmer, and no source read puts
  marshmallows or nougat there.
- The BCcampus site (opentextbc.ca) refuses automated readers, so the two textbooks were read in their LibreTexts
  Workforce copy, which carries the same CC BY 4.0 text; Farmer and Escoffier in their Project Gutenberg editions
  (#65061, #71395). The register gives each address.
- Compound food names have phrases of their own so a right entry is not lost to the two-families rule below: beef,
  calf's and pork liver, kidneys, brains, giblets and sweetbreads (offal), beef consomme (a family of its own, from
  Escoffier), apple and other fruit butters and named jams (jam), almond paste (a family of its own), onion juice,
  salt mackerel, the named juices, whole wheat, rye and raisin bread, spaghetti squash, the named extracts, beef
  gravy and graham cracker crumbs.

| File | Rows | What a row says |
|---|---|---|
| `learning-ingredients.tsv` | a food family: its words, the culinary role of `theory-roles.tsv` it plays (or none), what it is and what it does in general | "Butter ... tenderises baked goods, carries flavour, browns well" |
| `learning-purposes.tsv` | what a role does in a dish class of `theory-classes.tsv` | "In a butter cake the butter is creamed with the sugar until light ..." |
| `learning-notes.tsv` | a technique, tool or heat a step names, how its words are read, what it is and why it is done | "To fold is to combine a light mixture with a heavier one ..." |

The notes file reads a phrase as a **verb** (any form of its first word, and not after an article, a number or a
heat word, with the prose verb lexicon's own reading where it knows the word), as a **word**, as a **noun** (only
after an article, a number or a word that names a kind of thing, so "whisk the eggs" is a technique and "with a
whisk" a tool), or by a **range** of oven heat in degrees Fahrenheit, which sorts a stated oven temperature into
its row (only in a sentence that names the oven or baking). A **none** row hides the phrases inside it ("brown
sugar" is no browning, "baking powder" no baking). A word written `+word` must stand beside the phrase but is not
marked ("cream +the").

`LearningGlossary.Version` (`learning/1`) is raised by hand; `LearningGlossary.Signature` hashes the version, the
four files' fingerprints and `CookingTheory.Signature`, and every answer carries `learning/1:<signature>`.

**What no row says.** No food-safety figure (no safe internal temperature, no holding time): those come later
from the federal chart, recorded by a person. No health, nutrition or allergy advice. `LearningGlossary.Forbidden`
refuses a row whose title, definition or purpose holds such a word (safe, bacteria, holding time, leftovers,
nutrition, calories, allergy, health and the like), and a test refuses any figure of degrees or of time in the
texts, except the boiling point of water (plain physics). The ranges of the oven rows sort a stated heat and are
never shown.

### The reading: `RecipeLearning.Read`

Deterministic, no model, computed at read time, stored nowhere.

- **Ingredient lines.** A line of kind ingredient (a line with no stored kind read through
  `RecipeLineClassifier`) gets the food family that both its wording and its food's name carry (the name as the
  diet gate reads it, and also with its first two comma parts turned round: "Cheese, cream"). The longest phrase at
  a place wins, and a none phrase of `theory-roles.tsv` ("ice cream", "salt pork") hides a shorter one. When the
  wording and the name share no family, the name's one family stands only if the wording holds every word of one
  of its phrases ("juice of 2 lemons" for Lemon Juice), and not inside a phrase of two or more words that names a
  family of another role ("horse-radish" on a food linked as Radishes is no radish); otherwise the line is absent.
  A bare "currants" names no family: in a cake it means the dried fruit and in a jelly the fresh berry, and the
  line does not say which. When only one of them names
  families, it must name exactly one. Two families of different roles side by side, with only a space or a hyphen
  between them ("whole wheat bread", "rice wine", "chicken sausage"), name a food of their own that the glossary
  does not hold: a food name that sets them so gives the line no entry, and in the wording such a pair counts only
  for the one of them the food's name carries ("whole wheat tortillas" on Tortillas is a tortilla). Two families of
  one role ("whole wheat pastry flour") are one kind of food. A wrong entry is worse than none.
- **In context.** The recipe's class is the soundness build's (`CookingTheory.Match`). A line's purpose speaks of
  the class (`inContext` true) only where the line plays its family's role in that class (`CookingTheory.RolesOf`
  with the class key) and `learning-purposes.tsv` has that role's purpose in the class or its parent class. A line
  under a heading that holds one of the class's section words (an icing, a filling), or whose own wording holds
  one, keeps the general purpose. Anything else keeps the food's general purpose (`inContext` false).
- **Steps.** Each step's text is read for notes, leftmost first; where two overlap the longer stands ("moderate
  oven" over "oven", "dutch oven" over "oven"). `start` and `length` are UTF-16 offsets into the step's text as
  `GET api/Recipe/{id}` serves it. A number of degrees is read as an oven heat only in a sentence that names the
  oven or baking, and never where a thermometer reading or the food's own heat leads up to it ("reaches an internal
  temperature of", "until a thermometer registers"): that is a doneness figure, which this mode does not speak of.
  A Celsius figure in a sentence that states the oven heat in Fahrenheit ("350°F (175°C)") only converts it and is
  not read again (175 °C is 347 °F, which fell in the slow-oven row); a Fahrenheit figure of the food ("Roast at
  200°C until a thermometer reads 145°F") states no oven heat, so the Celsius one stands. A verb right after a word that makes it a noun or
  negates it is no technique ("rich cream together", "the flat slice", "buttered toast", "don't strain", "not to
  brown"), and none rows hide "brown color", "wash hands", "should prove" and a food's purée. A rise or a rest is
  marked at its own word ("let it **stand**"), the "let" standing beside it unmarked.
- **Tools** come from the steps and from equipment lines, by these rules only, never from the model-made tool
  tags (`recipe."RecipeTool"`, which the groundwork found unreliable).
- **Withheld text.** For a recipe whose prose is withheld or whose source is facts-only, the stored steps are read
  for notes, each note once per step, with `start` and `length` null. No answer ever quotes a recipe: every term and
  text is the glossary's own.

### The contract: `GET api/Recipe/{id}/learning`

`RecipeLearningController` (anonymous allowed, by the recipe page's own visibility rule `VisibleTo`; not visible is
404) calls `RecipeLearningService`:

```
{ "recipeId": 1, "version": "learning/1:<signature>",
  "ingredients": [ { "lineId": 10, "term": "flour", "title": "Flour", "definition": "...", "purpose": "...", "inContext": true, "source": "..." } ],
  "steps": [ { "stepNumber": 1, "notes": [ { "kind": "technique" | "tool" | "temperature", "term": "cream", "start": 0, "length": 5, "title": "Creaming", "definition": "...", "purpose": "...", "source": "..." } ] } ],
  "tools": [ { "term": "dutch oven", "title": "Dutch oven", "definition": "...", "purpose": "...", "source": "..." } ],
  "coverage": { "lines": 8, "linesExplained": 6, "steps": 5, "stepsWithNotes": 4 } }
```

- `lineId` is the line's place, from 0, in the recipe's `ingredients` list as `GET api/Recipe/{id}` serves it
  (ordered by sort order, then food). Ingredient lines have no id of their own (the table's key is recipe, food and
  sort order, and sort orders repeat within a recipe on the staging copy), so `RecipeIngredientModel.LineId` now
  carries the same number on the recipe's own answer. The page leaves out a line whose food or unit is deleted, so
  the learning answer leaves it out of its numbering too.
- `term` is the glossary's key; `title` is what the page shows.
- `source` is the row's source as a person reads it (`LearningGlossary.Readable`): each passage cited as its work,
  as `learning-sources.tsv` names it, with the section and heading (`Understanding Ingredients for the Canadian
  Baker, CC BY 4.0, section 2.5 "The Application of Sugar"`), then `Common knowledge` where the row cites it or
  cites no passage, each once, separated by `; `. The knowledge base's own rows (`THEORY`) are left out, and no code
  of the files is ever shown. The page shows the text as it is.
- A line or step with nothing to say is absent. `coverage.lines` counts the ingredient lines (headings, equipment
  and the like left out), `coverage.steps` the stored steps.

### The switch: the Learning Mode person attribute

Reference row 11079 `Learning Mode` in group 6011 (Person Attribute Types), value `on` or `off`, off when absent,
read and written with the profile like `Unit System` (`PUT api/Person/{id}/profile`). A profile save that omits it
keeps it (`PersonOrchestrationService.LearningModeAttributeType`). `seed.sql` ships the row; an existing database
takes it from `db/fix-learning-mode-attribute.sql`.

### Measured on the staging copy, 2026-12-10

Over the 21,711 Approved recipes, read through the read-only role and the committed reader:

| Measure | Count |
|---|---:|
| Ingredient lines (headings, equipment and the like left out) | 107,885 |
| with an entry | 105,784 (98.1 %) |
| with a purpose in the recipe's dish class | 6,014, in 1,044 recipes |
| Steps | 94,886 |
| with at least one note | 70,556 (74.4 %) |
| Recipes with a tool read from their words | 11,392 |

The entries and steps are as measured again after the branch review (the compound-food rule took the entry off
548 lines); the purpose and tool rows are from the first measurement.

An entry is a family both the wording and the food name agree on, so a high share says the glossary covers
the common foods, not that every entry was read by a person; the build report lists the families and verbs
still without one and what a sample read by the builder showed.

**Wave theory-3 (`cleanup2/learning-sources`), same copy, same role.** With the compound phrases and the rules
above, 105,712 of the 107,885 lines have an entry (98.0 %, against 105,784 before). The change is measured in two
steps, so that every line is counted once: the new reading rule (a phrase of two or more words of another role in
the wording keeps the linked food from speaking, "lemon juice" in "one lemon (juice and grated rind)" on Lemon,
"celery salt" on Salt) takes the entry off 77 lines read with the old glossary (105,707); the new glossary then
gives 312 lines one (offal 102, jams and fruit butters 47, breads 31, juices 29, onion juice 22, gravy 15,
consomme 13, yogurt 12, almond paste 12 and the rest) and takes it off 307 (300 bare "currants" lines, 4
horse-radish lines linked to a radish, "consommé" linked to Beef Broth, a peppermint extract linked to
Peppermint, and "crumbled rich stale cake" linked to a sponge cake), and 71 lines move family (36 sponge cakes
from crackers, 13 dried currants to dried fruit, beef heart to offal, peach and currant juice to juice). 105,784 -
77 + 312 - 307 = 105,712. Stale cake and cake crumbs are a family of their own, not sponge cake, since they may be
any cake. Then 60 Approved recipes drawn at random (seed 20261210) were answered by `RecipeLearningService` against
the read-only connection and every entry and note judged by the builder (an agent, not a person):

| | Entries | Right | Right but too general | Wrong |
|---|---:|---:|---:|---:|
| Ingredient entries, as first measured | 318 | 296 | 16 | 6 |
| Step notes, as first measured | 337 | 315 | 4 | 18 |
| Ingredient entries, after the fixes (same 60) | 316 | 305 | 11 | 0 |
| Step notes, after the fixes (same 60) | 326 | 323 | 3 | 0 |

Every wrong one was fixed by a row or a reading rule with a test; the second pair of rows is measured on the sample
the fixes were made from, so it is no independent measure. The build report lists each wrong one and why.
