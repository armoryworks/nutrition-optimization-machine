# Alcohol retention: how much alcohol stays after cooking

Alcohol design A7 and A8, owner answer 6 (2026-11-20). Branch `cleanup2/alcohol-retention`.
Rules and a published table only; no model reads or writes anything here, and no food's stored
nutrition is changed.

## A single value only where the steps determine it (`alcohol-retention/10`, branch `cleanup2/ck15-retention`)

Fifteen draw-and-patch rounds of the reader below never met the bar (at most 2 of 40 recipes wrong, none on the low
side). The reader was changed in approach, not patched again. `AlcoholRetention.ReadRecipe` now gives:

- **A single value** only where the steps determine it: the drink is named, and the heat that reaches it is read from
  the **certain run** (`CertainSegment`): the drink's clause and the sentences after it while they go on with the same
  mixture. The run ends before a separate preparation, a new bowl or pan opened by the sentence, a new part ("For the
  glaze", "RISOTTO:", "To make the sauce"), a new mixture or preparation of something else ("Beat the egg whites",
  "Melt the chocolate", "Heat the oil"), a sentence that cooks a food the run has not named ("Bake the shortcakes"), and,
  for a drink in a side part (an icing, sauce, filling, whipped cream and the like), any heat that does not name the part
  or go on with it on the stove. It ends after a sentence that serves the dish, puts a cold part on a finished food, or
  sets the mixture aside, chills or cools it, except a rest of the same dough or mixture before it goes on uncooked. A
  sentence that offers a choice ("if using", "Optional:", another method) is left out, and times offered as choices
  count at the shortest (`ChoiceTime`, `OrMethod`, seconds count as none). A batter or dough goes on after a separate
  preparation only where the steps make that clear (`Return`): a separate bowl that joins back within two sentences, the
  batter or dough named again, the dry ingredients stirred into it, an "x mixture" whose x the run named, or the run's
  mixture already in its pan, dish, crust or cups and the next oven sentence after any part put over or into it.
- **Heat before the drink goes in is never its heat.** A mention that holds the drink back ("all the ingredients except
  the rum", "everything but the brandy", "reserve 2 tablespoons of the wine"; `HeldBack`) does not place it: the drink is
  read from the step that adds it, and when no step does, the reading is all of it, an upper bound with reason `unnamed`.
  A heat that the drink's own clause says is already done ("Add the wine after the sauce has simmered for 30 minutes",
  "once boiled"; `PriorHeat`) is left out of its run. When the drink is added again inside its own run ("Stir in the
  remaining wine just before serving", "Brush the warm cake with the rest of the brandy"; `AddsAgain`), that addition is
  read too, and a higher reading makes the line an upper bound with reason `lines` (review of the branch, ck15-ret-1 and
  ck15-ret-2).
- **An upper bound** everywhere else (`Bound`), marked "up to" and estimated, with its reason: the most that may stay,
  from the heat that is certain. The cost is over-statement, never under-statement.

| Reason | When |
|---|---|
| `parts` | the full reading (`ReadAt`: parts resumed, joined or assembled) takes heat beyond the certain run, or the run ends at a new part and heat follows |
| `pause` | the run ends by setting aside, chilling or cooling before any heat, and heat follows |
| `unnamed` | no step names the drink: all of it, unless one step mixes all the ingredients (read from there) or steps name a drink word of its kind (the highest of those readings, and all of it when the word is "liquor") |
| `lines` | several lines of one drink whose amounts the steps do not tie to a sentence (equal amounts are read in turn; stated amounts are matched), a drink named again outside its run or added again inside it, or part of a sauce or mixture served apart ("Serve with the extra sauce") |
| `choice` | the times or methods offered as choices shorten the certain heat |
| `flamed` | a flaming: how long it burns is not stated, so up to the warmed row 5002 (85 %), or the timed heat after it |
| `marinade` | the drink soaks or marinates a food: up to the certain run's reading |

An upper bound takes the USDA row of what is certain (`RowFor`): a timed heat of 15 minutes or more its timed row, less
or no time the method's highest row (5002 on the stove, 5010 in the oven), a hot liquid or a flaming 5002, a certain
stand overnight 5001, and no certain heat all of it. Ranges count at their lower end in the certain run, even after heat
with no time.

The stored basis carries the reason as a fourth part (`up-to:no-heat::parts`, `up-to:simmer:30:pause`); a basis
without one is read as before (`up-to:simmer` is heat with no time). The factor stored is the bound, so everything that
uses the retained alcohol uses the bound: the label's calories, the recipe page's note, and the No Alcohol decision
(`RecipeAlcohol.Excludes`), whose diet match then reads "Up to 2.1 g of alcohol per serving stays after cooking, more
than 0.5 g." (`RecipeAlcohol.UpperBound`). Halal and Whole30 exclude every drink line whatever the retention, so a bound
does not change them. The note (`RecipeAlcoholNoteModel.UpTo`, `Reason`) says, for example, "The recipe has more than one
part, and the steps do not make clear that the part with the alcohol is the one cooked, so up to 100% may stay (USDA
retention table): up to 3 g per serving. This is an upper bound; calories count only the alcohol that may stay." The
run counts the upper bounds, the recipes that carry one and the reasons (`UpperBound`, `RecipesUpperBound`, `ByReason`;
each sample carries its `Reason`).

The bar was then met on fresh staging draws read against their stored steps (build report `ck15-retention.md`): draw
12 of twelve had no low-side reading, no single value wrong and 2 upper bounds where the steps clearly give a lower
value. About a fifth of the recipes of a draw (15 % to 28 %) get an upper bound with a reason, and about two fifths
(32 % to 60 %) carry some "up to" reading once heat with no time is counted.

## The table

`nom-api/Nom.Orch/Nutrition/usda-retention-r6-alcohol.tsv` holds the ten alcohol rows of the
USDA Table of Nutrient Retention Factors, Release 6 (2007), Nutrient Data Laboratory, ARS, page 12,
food group 14, retention codes 5001 to 5010 (the alcohol column, nutrient 221; every other column of
those rows is 100). They come from the analytical study of Augustin et al. 1992 (J. Am. Diet. Assoc.
92:486-488). Each row carries its title, publisher, year, page and locator; `AlcoholRetention.Problems`
refuses a row without them, and a test pins the ten percentages.

| Code | USDA description | Kept |
|---|---|---|
| 5001 | no heat, stored overnight | 70 % |
| 5002 | stirred into hot liquid | 85 % |
| 5003 | flamed | 75 % |
| 5004 | stirred, baked or simmered 15 min | 40 % |
| 5005 | 30 min | 35 % |
| 5006 | 1 hour | 25 % |
| 5007 | 1.5 hours | 20 % |
| 5008 | 2 hours | 10 % |
| 5009 | 2.5 hours | 5 % |
| 5010 | not stirred in, baked 25 min | 45 % |

No heat at all, and a recipe with no steps, keep 100 % (nothing heated, nothing lost); that is a
rule, not a USDA row.

## The step reader (`AlcoholRetention.Read`)

Input: the recipe's steps in order and the drink line. The steps are split into sentences.

1. **Find the drink.** The words that name it are the line's alcohol words (the alcohol sense rules'
   trigger, `AlcoholLineContext.Trigger`), and for a flavouring the word before it ("vanilla" for
   "vanilla extract"); a line with no alcohol word on an alcoholic food ("1 teaspoon vanilla" on
   Vanilla Extract) is found by its first word that is no amount, unit or modifier ("vanilla"). A
   step that names the drink only as "liquor", "spirits" or "alcohol" with no determiner ("add the
   spice and liquor") names it; "the liquor", "their liquor" and "oyster liquor" are cooking liquids
   and do not. The first sentence that names it is the drink's sentence; reading starts at
   the clause that names it (a clause ends at a comma or "then" when what follows names a verb), so
   "Simmer the onions 10 minutes, then add the wine" does not count the onions' 10 minutes, and
   "Stew in water, white wine, sweet herbs" still stews the wine.
2. **Drink never named.** When a step names some other drink word of the same kind (the trigger
   again: "When cold, pour the spirits over", "the wine", "their liquor"; a wine word for a wine, a
   spirit word for a spirit, and "spirits", "liquor" or "alcohol" for any drink, so "Serve with white
   wine sauce" never places the brandy of the line), the drink may have gone in there, so the
   reader reads from each such step and from "up to" below, and keeps the highest factor; the
   mix-all step is not used. When no step names any drink word and a step mixes all the ingredients together ("Mix all the ingredients
   well together", "Combine all the ingredients", "Whisk in the remaining ingredients", "fold it all
   in"; a step that mixes the dry ingredients does not count), the drink is in that mixture and reading starts there: the USDA
   rows 5004-5009 measure exactly that, a drink stirred into a mixture that is then baked or simmered.
   Otherwise heat anywhere in the steps gives "up to" (85 % on the stove, 45 % if only the oven); no
   heat gives no heat (100 %). Every reading of this step is an **estimate** (`Unnamed`), and so is
   every "up to" reading: the run counts them (`estimated`, `unnamed`) and marks each sample, so a
   figure read from a step that names the drink is never mistaken for one placed by rule.
3. **Heat after the drink.** Heating words: simmer, boil, parboil, stew, braise, seethe, coddle,
   fricassee, reduce, poach, cook, heat,
   fry, sauté, sear, steam, scald, deglaze, blanch, grill, microwave, thicken, "over a low flame"
   (stove), and bake, roast, broil, oven (oven). "Cook" and "heat" in a sentence that bakes, roasts
   or names the oven are the oven's heat ("cook in a moderate oven"). "Blanched" describes a
   ready food ("almonds blanched and shredded"), not heat on the dish. "Every 30 minutes" ("basting
   every 30 minutes") is how often, not how long, and is not a time. "Remove from the heat", "preheat", "baking soda" and
   the like are not heating. A heating sentence's first time ("30 minutes", "1 1/2 hours",
   "1-1/2 hours", "1½ hours", "half an hour", "an hour and a half", "1 hour 15 minutes", "20 to 25
   minutes" read as 20, number words) is added up over the sentences that cook the drink: from its
   clause on, stopping before a sentence that starts a separate preparation ("Meanwhile boil the
   pasta", "In another pan", "separately", "While the stew simmers") and after a sentence that
   chills, cools, refrigerates, freezes, sets aside, reserves or serves the dish. Heat past that
   point is for something else ("Whip the cream with the brandy; chill. Bake the shortcakes for 20
   minutes." keeps all of the brandy), so it is not read; this can only raise the factor.
   - 15 minutes or more: the stirred-in rows by the largest time not above it (5004 to 5009); oven
     only and under 30 minutes: 5010 (45 %, the higher of 5004 and 5010).
   - Under 15 minutes, or heat with no time: "up to" the method's highest factor: 85 % (5002) on
     the stove, 45 % (5010) in the oven.
   - Flamed (flame, flambé, ignite, set alight, set fire to, ablaze, light the brandy): 75 % (5003),
     unless a timed heat after it gives less.
4. **No heat after the drink.** Frozen after the drink ("freeze", "into the freezer", "until
   frozen"): 100 %, whatever came before, since a frozen or uncooked dish keeps all its alcohol. Off
   the heat in its sentence ("remove from the heat and stir in the sherry", "whisk in off the heat"),
   or stirred in right after a stove step: 85 % (5002), unless the sentence says the mixture is cold
   before the drink goes in ("When cold, add the brandy"). Stored overnight or for days: 70 % (5001).
   Otherwise 100 %.

The reader errs on the side of more alcohol: "up to" figures, the lower end of a range, seconds not
counted as time, a drink the steps do not name read as "up to", heat after a chilled, set-aside or
separate step not read. A dish whose drink is heated after a marinade is discarded still reads the
heating (the alcohol left in the dish is small either way). A sauce set aside and later returned to
the pot and simmered reads as not heated after the pause (more alcohol than stays, the safe side).
The stored basis says what was read: `no-steps`, `no-heat`, `overnight`, `hot-liquid`, `flamed`,
`timed:<simmer|bake>:<minutes>`, `up-to:<simmer|bake>[:<minutes>]`.

### Staging checkpoint 2: the doubtful items, decided by the table (`alcohol-retention/3`)

| Item (checkpoint 2, section 20) | Decision and the USDA row | Golden row |
|---|---|---|
| A drink the steps never name read at the stove's 85 % in an oven dish (17180 card cakes, vanilla) | "Cook in a quick oven" is the oven: up to 5010, 45 % | ar-067 |
| The same in a two-hour boil (24825 Hunting Pudding, brandy) | The first step mixes all the ingredients, so the brandy is in the mixture boiled 2 hours: 5008, 10 % | ar-068; ar-020's expected value changed by hand (up to 85 % to 5006, 25 %) for the same reason |
| Plum Pudding (23122) "add the spice and liquor" | "liquor" names the brandy; boiled six hours: 5009, 5 % | ar-069 |
| Vanilla in baked batters at 85 % (24490, 23938) | The line "1 teaspoon vanilla" is found by "vanilla"; baked 18 minutes: 5010, 45 % | ar-066 |
| `simmer:1` on a roast (22351) | Kept: heat under 15 minutes with an untimed roast is no timed row, so the highest row of the heat seen, 5002 (85 %), stays; a basting frequency is no longer read as a time (ar-070) | ar-071 |
| Wrong (safe side): "Set fire to the rum" read as no heat (22994) | Flamed: 5003, 75 % | ar-065 |
| 22883 codfish soup, wine `no-heat` | Not a reader fault: the stored steps were cut in the store | none |

Review of the branch (`alcohol-retention/4`): a drink the steps name only as "the spirits" and pour
over the cold cake after a mix-all step and a three-hour bake was put in the mix-all step and read
at 5 % (timed bake, 5009), an understatement for a No Alcohol household. A step naming any drink
word now keeps the mix-all step out and the highest reading wins: ar-074 (no heat, 100 %), ar-075
(another drink word, no heat), ar-076 (a drink word in a timed boil may not lower the reading below
the "up to" row, 85 %).

### Staging checkpoint 3: four factors too high (`alcohol-retention/5`)

40 recipes read on staging, 4 wrong, all on the high side (N20). The staging step texts were not
read again for this fix (no staging access in the build); the golden rows are written for the rule in
the shape the log gives.

| Item | Cause and decision | Golden row |
|---|---|---|
| 17180 card cakes, vanilla `up-to:simmer` 85 % where the only heat is "bake in slow oven" | A made thing such as "boiled icing" read as heat on the dish; it is no heat, so the oven's up-to row, 5010, 45 % | ar-077 |
| 24825 HUNTING PUDDING, brandy `no-heat` although step 1 mixes all and step 4 boils two hours | "Tie it up in a clean cloth" was read as a separate preparation and ended the reading; a clean cloth, towel, napkin or bag wraps the dish. 5008, 10 % | ar-078 |
| 24040 zucchini bread, vanilla `up-to:bake` 45 % with "Bake for 50-55 minutes" | The range is read (the time reader takes "50-55 minutes" as 50); the reading had ended before the bake, at "In a separate bowl, whisk the flour ...", after only "Preheat the oven" had been seen as oven heat. Preheating cooks nothing, and a separate bowl of the dry ingredients (flour, dry ingredients, baking powder or soda, with no heat of its own) is the batter's other half. 50 minutes is row 5005, 35 %: the row at or below the time, as for every timed reading (the log's 25 % is the nearer row) | ar-079 |
| 72005 Real Christmas Pudding, rum `up-to:simmer` 85 % where the soaked fruit and its liquor are boiled five hours | A step that names the drink only as "the liquor" made the reader keep the highest of every reading and the up-to row. A drink that soaks an ingredient (soak, steep, macerate, plump) goes where that ingredient goes: the method is read from that step to its end, past the rest that soaks it. 5009, 5 % | ar-080, ar-081, ar-082 |

ar-083 keeps a separate preparation with heat of its own (a hard sauce beside boiled cream) separate.

Review of the branch (CK6-1, CK6-2), same version: the soak is read like any other reading, up to a
separate preparation ("Meanwhile, in a saucepan ..."), passing only the pause in its own sentence and
the sentences right after it that only rest it overnight (ar-084, ar-087). When the steps name the drink
only by a drink word, the soak's reading is one of the readings from each step that names it, and the
highest is kept (ar-085: soaked fruit baked, then the cake brushed with more of the liquor, is no heat).
A separate bowl of dry ingredients is passed over only when the next step stirs it into a mixture the
drink's own sentence names ("the egg mixture" after "beat the eggs ... and vanilla"); into any other
mixture it ends the reading as before (ar-086: a bourbon glaze, then a batter baked 30 minutes, is no
heat).

### Staging checkpoint 4: four readings wrong, one on the low side (`alcohol-retention/6`)

40 fresh recipes and the four N20 examples read on staging (P15); in three of the examples the drink
is named in no step. Golden rows are step texts written for the rule in the shape the log gives.

| Item | Cause and decision | Golden row |
|---|---|---|
| 17180 card cakes, vanilla `up-to:simmer` 85 % | "almonds blanched" read as stove heat; "blanched" is a ready food. Up to the oven, 5010, 45 % | ar-088 |
| 24825 HUNTING PUDDING, brandy `no-heat` 100 % | "Serve with white wine and butter sauce" named a drink word, so its no-heat reading won; a wine word does not place a spirit. Mix-all, boiled two hours, 5008, 10 % | ar-089 |
| 24040 zucchini bread, vanilla `up-to:bake` 45 % | "whisk in the remaining ingredients" was no mix-all step. Baked 50 minutes, 5005, 35 % | ar-090 |
| 70087 Timbale of Chicken, sherry `up-to:simmer` 85 % | No step names the sherry or mixes all the ingredients, so nothing places it: the safe-side "up to" row stays and the reading is counted as estimated (the log's 25 % needs a placement the steps do not give) | ar-091 |
| 70187 Ice Pudding, brandy 85 % (low side) | Added "when cold" to a boiled custard and frozen: no heat, 100 % | ar-092, ar-093 |
| 73328 BEEF VINGRETTE, white wine `no-heat` 100 % | The comma before "white wine" ended the clause; a clause starts only where a verb follows. "Stew" heats it: up to 5002, 85 % | ar-094 |

ar-095 to ar-097 cover braise, seethe and fricassee as stove heat.

### Staging checkpoint 5: six readings wrong (`alcohol-retention/7`)

40 fresh recipes read 26 right, 6 wrong and 8 doubtful (Q18). The heat that counts is the heat of the step in which
the drink goes in and of the later steps of the same part of the dish; where that is unknown (no step places the drink)
the safe-side "up to" factor stays and the reading is counted as estimated, as before (ar-091). Golden rows are step
texts written for the rule in the shape the log gives (no staging text copied).

| Item | Cause and decision | Golden row |
|---|---|---|
| 22358 wine boiled with the broth, chicken simmered 12 to 15 minutes, read `up-to:simmer:12` 85 % | A range read at its lower end, under 15 minutes. A range after heat the steps give no time for counts at its upper end: 15 minutes, 5004, 40 % | ar-ck10s-01 |
| 17337 vanilla in a butter cake baked 1¼ hours, read `up-to:bake` 45 % | "one and a quarter hours" (and "an hour and three quarters", "two and a quarter hours") were no time; with the vanilla named, 75 minutes, 5006, 25 %. With no step naming it the safe side stays | ar-ck10s-02 |
| 74304 a glass of white wine stewed with celery till tender, read `up-to:simmer` 85 % | A sentence that only states how long ("It will take about an hour") now times the heat of the sentence before it: 5006, 25 %. A time of standing, resting, chilling, setting, soaking or rising ("It needs to stand two hours") is no heat and adds nothing (review CK10S-1) | ar-ck10s-03, ar-ck10s-10 |
| 74359 white wine in the stewpan the ham boils in for 1¾ hours, read `up-to:simmer` 85 % | "h" is an hour ("1 3/4 h"): 105 minutes, 5007, 20 % when a step names the wine; unnamed it keeps the safe side | ar-ck10s-04 |
| 70088 sherry in a sauce made on the fire, read `no-heat` 100 % | "on the fire", "on a slow fire", "on the stove" are stove heat like "over the fire": no time, up to 5002, 85 % | ar-ck10s-05 |
| 24434 vanilla in an uncooked icing, read `hot-liquid` 85 % from the frying of the dough (the low side) | The sentence before a drink's own counts as its heat only when the drink's sentence does not start a part of its own ("For the icing, ...", "Make the sauce", "Glaze:"); such a sentence after the drink's also ends its segment. No heat, 100 % | ar-ck10s-06, ar-ck10s-09 |
| 74884, 74588 (doubtful) a drink stirred into a hot sauce, tossed till hot | "into the hot ...", "on the boiling ...", "till hot" is a hot liquid: 5002, 85 %. Only the part of the clause before a serving word counts: "serve with hot plum pudding" names the dish the cold mixture goes with, not a liquid the drink goes into (review CK10S-4) | ar-ck10s-07, ar-ck10s-08, ar-ck10s-11 |

## Where it is stored and how the label uses it

Two nullable columns on `recipe."RecipeIngredient"`: `AlcoholRetention` (numeric(5,4), the share that
stays) and `AlcoholRetentionBasis` (varchar(64)). Null means not read: all of the line's alcohol
counts.

`RecipeNutritionService.RecalculateAsync` lowers each counted line's alcohol by what does not stay
and its energy by 6.93 kcal per gram of it (the FDC calorie factor for alcohol; never below 0).
Nothing else changes, and the food's stored values are never touched. Half a cup of white wine
(118 g, 12.2 g alcohol) simmered 30 minutes keeps 35 %: 4.3 g, and the recipe loses about 55 kcal.

## The run, its journal and its undo

`POST api/FoodCatalog/alcohol-retention?apply=false&maxRecipes=20000&afterRecipeId=0&sampleSize=50`
(curation-gated, `IAlcoholRetentionService.RunAsync`) reads every live line on a food that stores
alcohol, in recipe order, and writes the factor and basis only where they change, each with an
`AlcoholRetention` journal entry (`AuditLogEntry`, old and new `factor|basis`), then recalculates
those recipes. It answers the lines read, the lines changed, the recipes recalculated, the counts by
kind, the lines read as estimates (`estimated`: the drink named in no step or an "up to" heat;
`unnamed`: the drink named in no step) and a sample, each sample marked `estimated` and `unnamed`;
the log line carries both counts. The journal keeps the factor and basis the undo matches on, as
before. A dry run writes nothing. Running it again writes only what changed (new lines,
edited steps).

`POST api/FoodCatalog/alcohol-retention/undo?sinceUtc=<stamp>&apply=false` gives each line back the
value it had before every entry at or after the time, newest first, skipping a line read again since
(its value is no longer the entry's new value) and a recipe rebuilt since, and recalculates the
recipes it changed. Every skip but a rebuilt recipe's is named in `skippedByReason` (a purged recipe, a journal value
another step rewrote, a line no longer there or on another food, a line written again after the run). A recipe a retire
took and no purge has deleted yet keeps its lines, deleted with it: the undo gives them back their earlier retention too,
counts them in `restoredOnRetired` and lists the recipes in `retiredRecipeIds` (staging checkpoint 10, V16: the 1,727
entries of 1,455 retired recipes were skipped with no reason, kept the run's values and came back on every later call),
and recalculates no label of a deleted recipe. The dry run follows each line through the entries it would restore, so when two
runs changed the same line it counts both as restored, as the undo then does.

**Batches, resume and the failure of checkpoint 8 (T15, `cleanup2/ck19-store-moves`).** On staging the apply over every
recipe failed after ten minutes with HTTP 409 (`DbUpdateConcurrencyException`, "expected to affect 1 row(s), but
actually affected 0") and left 7,868 lines written. The cause was the diet store's EF clearer
(`DietRecipeStateClearer`): a save that writes a recipe's lines removed that recipe's `DietRecipeState` rows as tracked
entities, so the save expected each row read a moment before to still be there; the build job replaces a recipe's state
(delete and insert) in its own chunk transaction, and when it did so between the clearer's read and the save's delete,
the delete waited for the job's commit and then found the old row gone. On a relational database the clearer now logs
the recipe in the write log instead (an insert, which never conflicts; `Standing` holds the recipe from the commit, as
the triggers do). And the apply writes in batches of `AlcoholRetentionService.Chunk` (200) recipes, each in its own
transaction: the lines, their journal entries (stamped with the batch's own time, never before the run's stamp), the
labels of the recipes it touched (`RecalculateManyAsync`) and a batch mark (`AlcoholRetentionRun`/`AlcoholRetentionBatch`,
the run's stamp as old value). A batch that fails is tried once more; a second failure stops the run with nothing of
that batch written and the answer says `completed: false`, the `error` and `resumeAfterRecipeId`. `resume=true` goes on
after the last batch of the latest run that did not finish (no `AlcoholRetentionDone` mark), under that run's stamp
(`resumedRunUtc`), after a failure or a restart alike. The dry run counts what the whole apply does (`batches`, `lines`,
`changed`, `recipesTouched`, the kinds and reasons); the apply adds `batchesWritten` and `recipesRecalculated`. The undo
by the run's stamp takes back every batch of a stopped and resumed run, each chunk of entries in its own transaction
with its labels, and removes the run's marks (`runMarksRemoved`) so no later resume goes on with a run taken back.
Proved on the production-sized generated data beside the build job's cycles
(`DietGateStorePostgresTests.The_alcohol_retention_apply_over_every_recipe_completes_beside_the_build_jobs_cycles_and_a_stopped_run_is_resumed_and_taken_back_whole`).

**After a purge (staging checkpoint 9, U18).** A purge replaces the journal values of a purged recipe's rows with its
marker (`(purged with the recipe, sha256:...)`), and the undo failed with HTTP 500 on the first one (`FormatException` in
`ReadJournalValue`), so once any purge had run the retention apply had no undo. The undo now skips, and names, every entry
of a recipe whose removal row is purged or whose value carries the marker (`skippedByReason`
`purged: its source wording is deleted for good, so it cannot be put back`, the recipes in `purgedRecipeIds`), and any
entry whose value another step rewrote into something that is no retention (`its journal value was rewritten by another
step`); it never fails on such a value. `UndoAfterPurgeTests` runs every undo handle of the data order, in checkpoint 9's
order, as a dry run and an apply after a purge.

Operator notes (staging checkpoint 2): on the 2026-11-20 production data after the admission (66
more alcoholic foods than the design counted) the dry run reads about 14,048 lines in 12,832
recipes, not about 10,184 recipes. The factor and basis are kept by an order-only reprocess pass
and its undo, and the retention undo follows a line such a pass moved; run the retention again
after a full rebuild, which writes its lines without a factor.

## The recipe page note (A8)

`RecipeResponseModel.Alcohol` (`RecipeNutritionService.AlcoholNote`) counts the recipe's lines with
`RecipeAlcohol.Count`: drinks (a line on a food that stores more than 0.5 g alcohol per 100 g that is
not a flavouring), flavourings (a USDA Spices and Herbs food, or a food or line read as an extract or
flavouring, unless the line's own text reads as a drink), and drink lines that cannot be counted (a
drink line on a food with no alcohol figure, a drink line on a flavouring food such as "1/4 cup
brandy" on Vanilla Extract, or one with no gram weight). Under the nutrition label (`nom-nutrition-label`,
`data-testid="nutrition-alcohol-note"`, with `-drinks`, `-cooking`, `-flavouring`, `-uncounted`):

- "Contains alcohol: Dry White Wine. As written, about 3 g alcohol per serving."
- "Simmered about 30 minutes, so about 35% stays (USDA retention table): about 1.1 g per serving.
  Calories count only the alcohol that stays." ("Cooking time not stated, so up to 85% may stay";
  "Flamed, so about 75% stays"; "Not cooked after the alcohol is added, so all of it stays.")
- "Vanilla Extract adds a trace of alcohol (under 0.5 g per serving)."
- "The alcohol in “a glass of sherry” can't be counted yet, so a household that avoids alcohol is not
  offered this recipe."

The FDA-style label itself is unchanged.

## The diet gate (owner answer 6)

No Alcohol carries the alcohol nutrient row with `MaxAmountPerServing` = 0.5 g
(`DefaultRestrictionCriteria.MaxPerServingByName`; `EnsureAsync` moves an untouched uncapped default
row to it, and leaves an admin-edited type alone). Halal and Whole30 carry the uncapped row and
exclude a recipe with any drink line, however long it cooks: many Halal observers avoid wine as an
ingredient whatever the cooking (lead decision after wave 6, `cleanup2/ck3-small`; Halal was capped
from `cleanup2/alcohol-retention` until then, and `EnsureAsync` moves an untouched capped Halal row
back to the uncapped default). Flavouring extracts get the page note only, for all three.
So a beef stew with a cup of wine braised 2.5 hours (about 0.16 g per serving of 8) is offered to a
No Alcohol household and kept out for a Halal one (`diet-gate.tsv` dg-33 to dg-40).
`DietCriteriaMatcher`:

- A capped alcohol criterion forbids no food that stores an alcohol figure. A food with no alcohol
  figure whose own name reads as a drink is still forbidden, and the word patterns still flag names
  with no figure.
- `RetainedRecipesAsync` excludes (`RestrictedIngredientSet.RecipeIds`: meal plans, search,
  "Surprise me") every recipe where more than 0.5 g of its drinks' alcohol stays per serving (the
  label's servings, or the whole recipe when it gives none), or where a drink line cannot be
  counted. The whole-catalog count (`RecipeAlcoholAsync`) is kept in `DietGateCache` under
  `recipe-alcohol:<nutrient>`, warmed at start-up, and marked stale by `DietGateCacheInvalidator` on
  writes to recipe lines (which hold the retention), foods, nutrients, a recipe's servings
  (`recipe."Recipe"` inserts, deletes and updates of `Servings`, `RecipeServings` or `IsDeleted`)
  and measurements (`measurement."Measurement"`, whose factor and container flag weigh a drink line).
- The recipe page's diet matches name each drink line of an excluded recipe, with "About 3 g of
  alcohol per serving stays after cooking, more than 0.5 g.", or each drink line that cannot be
  counted.
- Flavourings never exclude (a note only). A line whose own text reads as a drink is never a
  flavouring, whatever its food.
- A type with an uncapped alcohol row (Whole30) forbids every alcoholic food and every drink line,
  however long it cooks; an uncapped row on the same type wins over a capped one.

### Staging checkpoint 6: six of 40 fresh recipes wrong, three on the low side (`alcohol-retention/8`)

R14: 40 fresh recipes read 30 right, 6 wrong (3 low, 3 high) and 4 doubtful; 24434, 74588 and 70088 still
wrong by id. The bar for an apply is at most 1 in 20 wrong and none on the low side. Golden rows are step texts
written for the rule in the shape the log gives (no staging text copied).

| Kind | Cause and decision | Golden rows |
|---|---|---|
| Two lines of one drink (23883 frosting vanilla read with the batter's bake, 24279 whipped cream's vanilla; the low side) | Every line was read from the first sentence naming its drink. A recipe's lines are now read together (`AlcoholRetention.ReadRecipe`, which the run uses): when several lines name the same drink, each but the last reads from the sentence that names it in the same turn, and the last from its turn on, keeping the highest of those readings. A line the steps name no turn for keeps all of it (no heat, estimated). A drink named on one line only reads as before | ar-ck11-01 to ar-ck11-04 (the golden file's `before` and `after` columns hold the recipe's other drink lines) |
| Heat of the sentence before taken for a new mixture (24434 an icing of sugar and milk after a fry, 73932 brandy after a rind boiled then beaten in a mortar; the low side) | "Stirred in right after a stove step" now needs the stove to be the last act before the drink (a last clause that beats, pounds, chops or the like works the food cold), no "cold" in the drink's clause, and a drink clause that does not start a new mixture (mix, beat, whisk, whip, cream, blend or combine with something other than "it", "the sauce" and the like) | ar-ck11-05 to ar-ck11-08 |
| A part set aside and later heated (24207 a muffin filling; 22490 a marinade before a stir-fry; the high side) | When the drink's reading stops before any heat, it resumes at the first later sentence that names the part (an icing, filling, sauce, marinade or "x mixture" its sentence names, or, when its reading marinates, soaks or coats, the meat or fish it holds but is not only "for", with "marinade"), read from that name on, or from the sentence's start when only a verb leads to the name ("Grill the lamb chops"); a sentence that serves the part first ("Serve the shrimp with crackers", "before serving it with the sauce") ends the search, and a dipping sauce "for the chicken" never resumes at the chicken's grilling (branch review, the low side); a marinade is read like a soak. Only heat found that way is taken | ar-ck11-09 to ar-ck11-12, ar-ck11-16 to ar-ck11-18 |
| Heat words the scan did not read (74588 "toss it up till hot through" after the wine; 70088 "make a sauce with butter, flour, strained gravy, sherry"; 72743 port added to the gravy; the high side) | "Till hot", "hot through" and "make it hot" after the drink's sentence are stove heat with no time; a sauce or gravy made with flour, a roux, gravy, stock or broth is cooked; a drink put into gravy goes into a hot liquid | ar-ck11-13 to ar-ck11-15 |

The four doubtful readings (73317, 73581, 17191, 74008) and the high-side 24207's 40 % against the reader's 45 %
(oven only, under 30 minutes, row 5010, as documented above) were not changed by rule. The fresh draw that proves
the bar was not run by the builder (see the build report `ck11-alcohol.md`); the operator step is a fresh 40.

### Fresh draws on staging, read-only (`alcohol-retention/9`)

Fifteen draws of 40 recipes each, none in an earlier sample or golden file, were read against their stored steps
through the read-only staging role (build report `ck12-alcohol-proof.md` lists every draw). No draw met the bar
(at most 2 of 40 wrong, none on the low side); the best had 2 wrong. Every wrong kind found was fixed, among them:

| Kind | Rule |
|---|---|
| Parts that end before another part begins | A part applied to the finished food ("Dip the doughnuts into the frosting") or put into its pan ends at a new mixture or a new bowl; a no-heat reading ends at a new mixture whose next sentences only heat on the stove |
| Parts that go on to the bake | The reading resumes at a later "x mixture", "x filling" or "x batter" whose x the drink's sentences name, also named by the sentence before when the drink's own sentence does not begin a new mixture ("Whip the cream with the vanilla" is its own part, so a later "cream cheese mixture" is not its bake), at the dough or batter of a reading that mixes flour, at the chilled pieces ("Place scones on the sheet and freeze"), after a chill when a bake follows within three sentences, at the dish taken out of the refrigerator or baked "the next morning", and at the bake of a dish put in its baking dish before a separate topping. Of these the first that heats is taken |
| Times that are not more cooking | "Out of the oven", cooling or sitting in a turned-off oven, "for the first 20 minutes", a caution ("Do not open the oven", "Check after 18 minutes to avoid over-baking"), "recommended", "if still wiggly, continue baking" (only when more time is needed), a second method ("To bake in the oven:", "for mini muffins") and the shorter of two times joined by "or" |
| Words that are not heat | "Oven-safe", "baking mats", "no-bake", "if baking", "stewed apricots" as a food, blanching almonds, "to reduce the strength", thickening in the refrigerator, a blowtorch on the sugar, boiling water poured on fruit or into a water bath |
| Safe side | No heat offered as an alternative ("Refrigerate until firm or bake"), "one hour or overnight" (not stored overnight for certain), a bottled and corked infusion (no overnight loss), chocolate melted in the microwave (warm, not boiling), a custard stirred till cold after the fire, and the highest of several "mix all the ingredients" sentences for a drink the steps never name |
| More time after "then" | A later "then" clause adds its time only when it heats again ("then lower the oven to 350°F and bake for 25 minutes"); a clause that only names the cooked food or the heat ("let the roast rest", "the baked cake", "from the heat") or lets the dish rest, stand, sit or cool adds nothing (review of this branch, the low side) |
| Names that are not the drink | "Vanilla bean", "vanilla batter", "vanilla frosting", "vanilla custard sauce" and the like; a sentence that sets the drink aside "for later"; "flavor" as a noun ("For best flavor") |

The rule rows ar-ck12a-01 to -32 pin these (28 fail on `alcohol-retention/8`; 17, 25, 31 and 32 are boundaries that a
draft of this change broke); ar-ck12a-33 to -36 pin the review's two low-side readings (resting after "then", a
whipped-cream part taken into another part's bake). The doubtful readings of checkpoint 6 are settled as agent rows from their stored
cookbook text: 73317 port hashed with gravy, up to 85 %; 73581 and 17191, whose stored steps end before the bake,
100 % by the text; 74008 pigeons done a quarter of an hour in the wine pickle, 40 %; 74884 brandy and sherry stirred
into the sauce just thickened over the fire, 85 %. The apply stays held: the bar is not met.

### Staging checkpoint 9: alternatives added up, bounds too high where every part is baked (`alcohol-retention/11`)

U12 found one reading on the low side in 20 fresh recipes: 32511 baked 18 to 25 minutes and offered 30 minutes for a
firmer result, read as 48 minutes, 35 %. The full dry run over the staging copy (11,639 recipes, 12,614 drink lines, read
offline through the read-only role with the old and the new reader) found eight more of that kind (brownies baked
35 to 40 minutes, or 30 to 35 for a softer middle, read as 65 minutes, 25 %). The rules of `/11`:

| Kind | Rule |
|---|---|
| A time offered for another result ("For a firmer bar, bake for 30 minutes", "For gooier brownies", "For a darker crust"; a comparative after "for" or "if you like") | The sentence is a choice: it is left out of the certain run, its time is never added to the time before it, and a reading timed before it becomes an upper bound with reason `choice` at the shorter of the two times: when the sentence offers a shorter time by the same heat ("Bake for 30 minutes. For a softer cookie, bake for 15 minutes"), the bound is at the shorter time (`cut`); a time it adds ("5 minutes more") or a heat of another kind ("For a crisper top, broil it 1 minute" after a bake) cuts nothing. |
| A conditional sentence that offers a shorter time as enough ("If not thick, an hour or an hour and a half will be sufficient") | The shorter time counts (`cut`), as a `choice` bound. A conditional sentence about something else ("If the crust darkens early, lay foil over it after 20 minutes") offers no time. |
| A new preparation that its own sentence adds back into the run's mass ("Beat the whites ..., and add them ... with the rest of the flour"; "Chop the apples and stir them into the bowl of oats") | The run goes on from the clause that adds it back, into "the bowl", "the mixture", "the batter", "the dough" or a food the run named; the heat of the preparation before that clause ("Melt the gelatine in boiling water and stir it into the cream") is not the drink's. A preparation added to something the run never named still ends the run. |
| Scraps of the dough put back in the fridge; a dough frozen "for later use" as the alternative to chilling | A rest of the same dough, and no choice of heat: the dough is baked either way. |
| "Do not cook", "do not boil" inside a sentence ("Stir thoroughly but do not cook"; a pickle "but do not boil it at all") | No heat. "Do not let it boil" still says the dish is on the heat, below a boil. |
| A mould laid with the soaked food, filled with a part made next and boiled or steamed ("lay them in a mould ... Make a custard ... Fill up the mould ... boil or steam it for an hour") | The run goes on, past the part that fills the mould, to the sentence that boils or steams it; a soak keeps the reading a bound (`marinade`). |

What the full dry run changes (lines whose factor or basis moves against `/10`, before any new apply): 23 lines on 23
recipes of 12,614 drink lines; the build report `ck23-readers.md` lists every one with its reading. Seven go up (three
summed alternatives now read as the shorter time, as a bound; two "do not cook" or "do not boil" read as no heat; an
egg-nog whose milk is added "hot or cold" now an upper bound of all; one choice bound of 70 % now 100 %), fourteen
bounds of 100 % or 85 % come down to the heat every part gets (85 %, 45 %, 35 %, 25 %, 20 %), and two keep their factor
with a new basis. A fresh draw of 40 recipes read against their steps on the final code: none on the low side, no
single value wrong, one bound clearly too high (a mixture warmed on the stove, then baked with no time: up to 85 %
where the bake gives 45 %), two doubtful.
The rule rows ar-ck23r-01 to -07 and -11 pin the kinds (each fails on `/10`); -08 to -10 and -12 are boundaries.

### Staging checkpoint 10: bounds clearly too high where the steps take the part to the heat (`alcohol-retention/12`)

V13 found 3 of 10 fresh drink-line recipes read through the API, and 1 of the fresh 20, with a bound clearly too high,
none on the low side: shrimp tossed in wine and set aside, then laid on the sheet pan and baked 8 to 10 minutes (100 %
`pause`); wine stirred into a sauce, a cup of it tossed with the noodles and the rest layered in the pan and baked 30
minutes (85 % `parts`); wine deglazing a pot simmered 30 to 45 minutes beside "a splash of red wine vinegar" to serve
(100 % `lines`); vanilla in a cookie dough set on the sheet and baked 20 to 25 minutes in the next sentence, with a fruit
part set aside and folded in (100 % `parts`). A bound is lowered only where the steps prove that the part reaches the
heat:

| Kind | Rule |
|---|---|
| The food the drink's clause puts the drink with is set aside and taken up again by its name ("Toss the prawns ... with the wine, then set them aside ... Lay the prawns on a baking tray ... Bake") | The run goes on from the first later sentence that names that food as the thing worked (not as the first word of another: "the cream cheese mixture" is no cream) and starts no separate preparation, when the dish is heated from there on. A sentence that serves the dish or offers another method first ends it; a soak or a marinade keeps its bound from the heat that certainly reaches it. |
| The remaining part of the run's mass goes into the dish ("half of the sauce ... the remaining sauce" layered in the pan) | After a separate preparation ends the run, the first later sentence that names "the remaining", "the rest of the" or "the remainder of the" thing the run's mass named takes the run on. "Serve the rest of the sauce on the side", and a sentence that serves first, does not. |
| A drink word named again only in a vinegar ("red wine vinegar", "sherry vinegar") | No mention of the drink in a step, and a line of the vinegar is no second line of the drink. |
| The side part the drink is in is set on its tray or pan and the next sentence bakes ("Drop spoonfuls of dough on a greased baking sheet. Bake for 20-25 minutes") | The bake is the part's. A broil, a grill, a salamander or a torch of a part spread on the dish is not (a frosting broiled a minute or two keeps its bound: the oven's 45 % bound is for a bake). |
| "a cup of the sauce" | A portion of the sauce, as "half of the sauce" is: with "serve the rest of the sauce" after it, the reading is an upper bound from the heat before the portion (`lines`), never the bake of the portion alone. Found while building this rule: such a recipe read 35 % (the low side). |

**On the staging copy (read-only, offline with the new reader over every live drink line: 11,612 recipes):** 19 lines on
17 recipes change against `/11`; 15 lines on 13 recipes come down (100 % or 85 % bounds to 45 %, 35 %, 25 % or 10 %, the
heat their steps take them to), the others keep their factor with another reason (`parts` to `pause` where the part was
set aside, a wine poured with a marinade read as `marinade`). The four V13 recipes (retired on the copy, read from their
kept rows) read 35 %, 35 %, 45 % and 45 %. Re-read for the low side: all 17 changed recipes and 25 fresh drink-line
recipes off every judged list (`md5(id||'ck24s')`): none on the low side. Rule rows `ar-ck24s-01` to `-08` (`-05`, `-06`
and `-08` are the other side).

### Staging checkpoint 11: no heat that is not heat, later days, unknown times (`alcohol-retention/13`)

W9 found two readings on the low side: a buttercream never heated read 85 % (a piping pressure "reduced" read as a
reduction), and a port added "the next day when reheating" read 70 % as stored overnight. W8 found an unknown heat time
read as a single value: a mixture melted over the fire "till it be all melted", then boiled "halfe an hour" (read as "an
hour"), 25 %. The rules:

| Kind | Rule |
|---|---|
| A mixer's speed or a setting that is not heat ("on medium speed", "mix on low, then raise to high speed", "turn the mixer to high", "reduce pressure") | No heat. "On low", "on high" and the like are dropped when the sentence names no heat, flame, burner, stove, hob or oven. |
| A heat on a later day or in a later step | "Reheat" is heat. It counts when it is applied to the drink's own part ("add the port the next day when reheating"; "the next day, simmer the sauce for 30 minutes"); a heat on another part does not ("the next day, reheat the pudding and serve it with the cold sauce": a side part named only to serve it with is not the part heated). |
| An untimed heat that runs till a state ("let it stand over the fire till it be all melted", "stir it over the fire until smooth") beside a timed one | The time is unknown, so the timed minutes are the least it is heated and the reading is an upper bound of the same USDA row (`up-to:simmer:30`, reason "time"). Bringing to the boil, "until hot", "until it simmers" and an open heat the next sentence times ("stew it till tender. It will take about an hour") stay single values. Old spellings "halfe", "houre", "howre" are read as "half", "hour". |
| A time given only by a clause that stands off the heat, cools or is kept warm by the fire ("remove it from the fire and let cool for thirty minutes", "set it by the fire side, and let it stand there two hours") | No cooking time. A stand in the oven is ("set it in a slow oven ..., let it stand two hours"). |
| Found in the fresh draw: a food cooked before it is worked cold ("Rub the apricots through a sieve after they have been cooked. Add the cream and the vanilla") | The prior heat is no heat of the drink: no hot liquid. |
| Found in the fresh draw: the drink named again where another food is cooked with it ("Boil the sturgeon gently with ... the sherry") | A second portion, read on its own; the line's reading is the highest of its portions, as an upper bound (`lines`). |

**On the staging copy (read-only, offline with the new reader against `/12` over every live drink line: 11,118 recipes,
12,061 lines; the copy is a fresh production copy, so its lines carry no stored retention):** 102 lines change; 93 keep
their factor and become upper bounds of the same row (an untimed heat till a state beside a timed one); 8 go up (the
three W8 and W9 recipes, two creams of cooked fruit 85 % to 100 %, a second sherry portion 25 % to 85 %, a cream cooled 30
minutes 35 % to 85 %, a wine with "halfe an hour" 25 % to 35 %, a claret 45 % to 85 %); 1 comes down (a cake with sack
baked "three houres", 45 % to 5 %: right, row 5009). **Low side:** the judged rows of checkpoints 10 and 11 (103 recipes
read from their kept rows) change only in the three W8 and W9 readings, all up; a fresh draw of 40 drink-line recipes off
every judged list (`md5(id||'ck27pr')`) read against their steps: 38 right, 2 bounds too high (safe side), none on the low
side, after the two kinds the draw found were fixed (they read 85 % for a cold cream and 25 % for a sherry partly boiled
gently, both on the low side). Rule rows `ar-ck27pr-01` to `-13` (`-04`, `-10` and `-11` are the other side), and
`ar-ck15-r25509-1` changed by hand from `timed:simmer:60` to `up-to:simmer:60` (same factor; the note says why).

### Staging checkpoint 13: no heat means no cooking reading, and the heat of the drink's part found (`alcohol-retention/14`)

Checkpoint 13 read 40 fresh recipes on `/13` and found Y4, one reading on the low side (a cordial: more brandy added
to a cold infusion "till you reduce it to the temper you like", read 85 % `up-to:simmer::lines` though nothing is
heated), and Y5, five bounds clearly too high (bar: 4): a braise, a boiled panada and a baked custard read 100 %
`up-to:no-heat::parts`, and two risottos whose 20 to 25 minutes of broth stand in the step after the wine read 85 %
`up-to:simmer`. The rules:

| Kind | Rule |
|---|---|
| A "reduce" that measures nothing, in a method with no other heat word and no pan, pot, skillet, kettle, stove or fire | No heat ("reduce it to the strength wanted" dilutes). A reduce by or to an amount, until or over something, in a liquid, or of the sauce, wine, stock and the like stays heat. So with no heat anywhere no line gets a cooking reading, however many lines name the drink. |
| A step with no heat word that goes on stirring the pan the step before heated on the stove ("Add the broth a ladle at a time, stirring, until creamy, 20 to 25 minutes") | Its heat, timed by it. Not when it or the step before takes the pan off the heat, or it cools, rests, works the food cold, or moves it to a bowl, dish or mould. "The rest" of the stock is no rest. |
| The drink's part made apart while another food is browned or prepared, then poured back ("Pour the braising liquid over the meat ... simmer 2 hours") | The run goes on from that step: "the liquid", "the sauce", "the mixture" or "the marinade", qualified by a word the run names or by braising, cooking, reserved or prepared; unqualified only when no step since the stop names that noun or, for "the mixture", makes a mixture of its own ("Beat the yolks with the sugar. Pour the mixture over ..." is not the drink's). Never when the part is kept cold or chilled (except "the marinade"), or a later step serves the dish with it ("Serve with the brandy cream"); "the liquid" is not the part's when a step since the stop heats another food in water, stock or broth the part does not hold (review of wave 39, RB-1: a cold dressing read 10 % from the meat's braising liquid, the low side). |
| A separate preparation put into the drink's mixture ("Meanwhile, crumble some bread. When the mixture boils, put in the bread") | Joins back, in the certain run and in the full reading. |
| A new mixture that ends "and fold all together" or "mix gently all together" | Joins back from that clause. |
| "Upon the fire" | On the fire. |
| A drink that bastes a roast ("roste them, and baste them with the claret"; "roste", "rosted", "rosting" read as roast) | On the heat for a time not stated: up to 85 % (`up-to:hot-liquid`). |
| A time not reached ("nearly two hours", "under an hour", "almost", "not quite") | A minute short of it, so the row below holds (`timed:bake:119`, 20 %). Found by the fresh draw (69214, read 10 %: the low side). "Not less than", "no less than" and "not under" are at least that long: the time itself (review of wave 39, RB-2). |
| A drink no step names, among "the remaining", "the above" or "the following" ingredients, or "all the ingredients" a step lays or places in the pan | Read from that step (found by the fresh draws: gravies given one boil and a fish simmered half an hour read 100 %). |
| A drink only listed in its sentence ("Take three quarts of water, a pint of white wine ...") | A later step that mixes the other, remaining or above ingredients is not a new mixture of something else. |
| A heat whose object is given by its amount ("Boil two quarts of water with the sugar") | That food is the object: when the run never names it, its heat is not the drink's (found by the replay: brandy steeped apart and strained into the cold syrup read 25 %, the low side). |

**Measured offline on the local copy of a fresh production copy** (11,118 recipes, 12,061 drink lines, no stored
retention; `/13` against `/14`): 59 lines on 56 recipes change, 8 up, 33 down, 18 keep their factor. Every changed
line was read against its steps; the 33 that come down are risottos and other pans whose time stands in the next step,
the custard, the panada, gravies and a fish whose drink is among "the remaining" or "all the" ingredients, puddings and a
wine jelly boiled or baked for a stated time, and roasts basted with the drink; one is doubtful (a white wine put to the
gravy of a spit-roasted calf's head, read 45 % `up-to:bake`, whose stored method breaks off mid-sentence). **Two fresh
draws** of 40 recipes with a line on a curated drink food (Dry White Wine #164 and the alcoholic foods
287396 to 287461; not extracts), off every judged list, read against their steps: the first (`md5(id||'rb39-ar40')`)
on the Y4 and Y5 build gave 1 low side (the "nearly two hours" pie) and 4 bounds too high (two unnamed gravies, the
wine jelly, a potato pudding baked or boiled); the rules for the first three kinds and the low side were added; the
second draw (`md5(id||'rb39-ar40b')`, the first draw excluded) gave **no low side and 1 bound too high** (a fish laid in
the pan with "all the ingredients but the butter and flour", since read 35 %), 2 single values too high (a sack posset
of warmed sack, a claret added to a liver pan on the fire) and 3 doubtful. On `/13` the second draw had one low side (a
fish stewed "nearly an hour", 25 %). Rule rows `ar-rb39-01` to `-15` (`-02`, `-05` and `-07` are the other side), and
from the branch's review `ar-rb39-16` to `-22` (`-20` and `-22` are the other side).

### Staging checkpoint 14: an addition after the dish's main heat is read by its own heat (`alcohol-retention/15`)

Checkpoint 14 read 40 fresh recipes and 20 low readings on `/14` and found Z3, one reading on the low side: a pie is
baked, then "being baked, make a lear with white wine, the oyster liquor and an onion"; the wine was read 45 %
`up-to:bake` though it goes in after the bake and is heated once, in the lear (85 %). Within bar it found a daube whose
wine marinade is poured back ("Moisten with the _marinade_") and braised six hours, read 100 % `up-to:no-heat::parts`
because the stored text marks the word with underscores, and two single values of 100 % `no-heat` on cooked dishes (sack
"made very hot" before it goes into a posset; a wine sauce thickened with corn-starch). The dry run's answer carried the
version but not the signature the operator steps check; it now carries both (`AlcoholRetentionRunResult.Signature`).

| Kind | Rule |
|---|---|
| Text marks | Underscores and asterisks that open or close a word are stripped once, where the reader takes the steps and the lines ("_marinade_", "Bake _45 min._"). |
| A heat already done, said as "being baked", "having been boiled" (not after "is", "are", "was", "were", "while") | Like "when baked" and "after it has boiled": not the drink's heat. |
| A sauce made with a starch that thickens only when heated (flour, roux, corn-starch, cornflour, arrowroot, potato starch), or with stock or gravy, "make sauce" with or without an article, and a lear | Heated by its own making: up to 85 % (`up-to:simmer`). A sauce of wine, juice and sugar with none of these names no heat. |
| The drink poured into the dish just heated ("being baked, liquor it with white wine"; "when it is baked, put into it"; "pour in ... after baking") | Goes into a hot dish: 85 % (`hot-liquid`), unless the dish is cold, cooled or set aside. |
| The drink, or the dish, "made very hot" ("Make the sack very hot and add it") | Heat on the stove; not a dish, plate, oven, pan, iron or fat made hot. |
| A stated time before serving ("About ten minutes before serving, put in ... a pint of white wine"), the dish on the stove | Cooks in the pot for no more than that time: `up-to:simmer` (85 %); the time is a ceiling, so no timed row is claimed. Not when the drink's sentence or what follows keeps it cold, sets it aside or by, or stores it ("keep it in a cool larder"), nor when a sentence since the last heat sets the pot by or stands it. |
| A sentence that says not to add the drink yet ("Do not add the wine before the beans are soft") | Not another addition. |
| "Stir in a saucepan till it thickens" | Heat, and the saucepan is the drink's mixture's, not a new vessel; not when the thickening is a chill, a cooling or a stand ("in a saucepan, and set aside till it thickens"). |
| A new food cut and put apart ("Cut a breast of veal in pieces and put it in a stewpan ...; stew it a quarter of an hour") | A new part: its time is not the drink's; the drink's mixture goes on where "the rest of" it is added. |
| A food cooked before ("raisins that have been cooked a little", "the boil'd skirrets") | No heat of the drink. Old past forms ("boil'd", "fry'd", "bak'd") read as "boiled", "fried", "baked"; "scauld" as "scald"; "boiled together" stays a heat. |
| "The fish", "the meat", "the bird", "the roast" or "the joint" for the trout, beef, fowl and the like the run named; "the liquor" or "the liquid" of the run; "it" put into a pot of boiling water (a pudding in its cloth) | The drink's own food: its heat is the drink's. An adverb after the heated food ("Cook the trout gently") is not a food. The kind word must name the food itself, not a stock, broth, gravy, dripping, roe or the like made of it ("the beef broth", "the cod roe"), and the verb "chop" is no meat. "The liquor" or "the liquid" is the run's own only when it stands bare (or "the last", "the same" liquor) and the run holds water, stock or broth or is in a pan: "the poaching liquid", "the cooking liquid" and "the oyster liquor" name another food's. |
| A heat after the drink's mixture is stirred till cold, stood to settle or bottled | The drink added after is cold, not hot (found by the fresh draws: brandy added to almond milk stirred till cold read 85 %, the low side). |
| A sentence the cook may do ("You may put into the stewpan, a quarter of an hour after ...") | A choice: its time is not the drink's. |
| "Nearly or quite two hours" | Not reached, like "nearly": the row below holds. "2 or 2½ hours" is a choice of hours, not two minutes. |
| "Garnish with ... fried" | The garnish's heat is not the dish's, up to a later ", and bake it". |
| A drink named in "a wine jelly" | Names the dish, not the drink. |

**Measured offline on the local copy of a fresh production copy** (11,118 recipes, 12,061 drink lines, no stored
retention; `/14` against `/15`): 78 lines on 74 recipes change, 32 down, 32 up, 14 keep their factor. Every changed
line was read against its steps; the ones that come down are the lears and liquors after the bake, sauces thickened with
starch, drinks made very hot or put in before serving, puddings boiled in their cloth for hours, marinades and braises
poured back, fish and roasts cooked under a generic name, and drinks timed in italics; the ones that go up are drinks
added cold after a heat (a custard cooled and frozen, brandy into cold or bottled liquor), heats of foods cooked before,
and a sentence the cook may do. **Five fresh draws** of 40 recipes with a line on a curated drink food and 20 with a
reading below 100 %, each off every judged list and the draws before it (`md5(id||'rah40-ar40')`, `-ar40b` to
`-ar40e`, and `-ar20-low` to `-ar20e-low`): the first four found low sides each time (a veal's quarter hour given to the
wine's gravy, a custard's brandy added cold read 85 %, brandy into a cold or bottled liquor read 85 %, a quarter hour of
a sentence the cook may do, "nearly or quite two hours" read as two hours), all pre-existing on `/14` and fixed by the
rules above; the fifth, read on the final build, gave **no low side in the 40 and none in the 20, 3 bounds too high**
(a sherry cream cooked in a double boiler then named again, a mincemeat baked later in pies, a tripe stew whose wine
"makes a thin sauce": all 100 % where 85 %, 45 % and 25 % are supported) and 1 single value too high (port into a soup
tureen, 100 %). Rule rows `ar-rah40-01` to `-25` (`-04` and `-25` are the other side), and `ar-ck27pr-03` changed by
hand from `up-to:overnight::parts` (70 %) to `up-to:simmer` (85 %): its 70 % was reached only because "gently" was read
as a food apart; the note says why.

**Branch review** (four findings, each with the finding's texts as tests and reworded golden rows `ar-rah40-26` to
`-35`): a time before serving had been read as the least the drink simmers (`up-to:simmer:120`, 10 %) even when the
pot was then kept cold or set by (RAH-1); a poaching or cooking liquid or an oyster liquor heated for another food was
read as the drink's own liquor (RAH-2); a stock, broth or roe of a kind and the verb "chop" made a roast or bake of a
separate main food the drink's heat (RAH-3); a saucepan mixture chilled or set aside to thicken was read as heated
(RAH-4). All four read too low and are fixed by the rules in the table above; `ar-rah40-09` changed by hand from
`up-to:simmer:10` to `up-to:simmer` (same factor). On the corpus copy the fixes change one more line's basis (that row's
kind, same factor) and no factor, so the fifth draw's readings stand.

### Staging checkpoint 15: a drink in a hot soup, sauce or gravy, or on hot embers (`alcohol-retention/16`)

Checkpoint 15 read `/15` on its fresh draw (40 by kind, 20 below 100 %) and found both bars met, but five single values of
100 % `no-heat` on drinks that go into something hot (A5: sherry added to a mock-turtle soup made as the previous recipe,
port in a gravy made from the bones and thickened with cornflour, claret infused a day upon hot embers, port stirred into
collops served very hot, port put back into the saucepan of boiled broth and served quite hot; 85 % or less supported),
two bounds of 100 % clearly too high in the 40 (pancake batter poured thin over the pan; brandy in a pound cake "if yet too
soft add flour and bake slowly") and one in the 20 (brandy in a forcemeat poêled an hour and a half, read 85 %).

| Kind | Rule |
|---|---|
| A drink no heat follows, put into a gravy (the gravy named before it in its sentence, a serving clause included: "Serve with a good gravy ..., and a glass of port wine") | The gravy is hot: 85 % (`hot-liquid`). Not a gravy said to be cold, nor when a semicolon comes between or the drink's clause puts it over, on or into another food or names something cold after it ("Thicken the gravy, and pour a glass of rum over the cold pudding"). |
| A method that makes its soup, stock or gravy as the previous recipe does ("Proceed as in the previous recipe, but color the stock ...") | The drink goes into that hot soup: 85 %. |
| The run serves the drink's dish hot ("Serve quite hot", "Serve the collops very hot", "add the wine and serve it up hot") | 85 % when nothing is named as served (or "it", "them", "to table") and the drink's sentence or the one before it is on a pan, pot or the heat; or when the dish served hot is named in the drink's sentence. A dish served hot with something else says nothing of the drink's part ("Serve the pudding hot with the sauce"), nor a hot dish the drink is eaten with ("Send them to table hot and eat them with ... white wine"), nor a sentence after the drink's that starts a new sauce ("Prepare a sauce of white wine ... Serve hot"). |
| The drink's mixture set or infused upon hot embers, ashes or the hearth | Heat for no time the reader can take: up to 85 % (`up-to:simmer`). The drink's own sentence counts when the embers come after the drink or it infuses the mixture on them; a later sentence of its run only when it infuses or sets the mixture, its jar or pot, or "it", "them" or "the whole", on them ("Set it upon the hearth all night"). In a method of one part an earlier sentence that infuses the mixture, its jar or pot on the embers counts when nothing cold comes between ("Liquor" strained after it). Shoots or chestnuts roasted in the embers, before the drink or after it, or hot ashes put into a drink, put no drink on the fire. |
| "Pour it (or the batter) thin over the pan" | Frying, for no time: up to 85 %. |
| "If yet too soft add flour and bake slowly" | The condition is on the flour; the bake is the dish's own and certain. |
| "Poêle" (poéle, poele) | A pot-roast in the oven, with the time given ("for one and a half hours": `timed:bake:90`, 20 %). |
| "Mix it well" as the only mixing of a recipe that never names its drink | The mixture of all the ingredients, read from there (an estimate, as "mix well"). |

**Measured offline on the local copy of a fresh production copy** (11,118 recipes, 12,061 drink lines; `/15` against
`/16`): 22 lines on 22 recipes change, 21 down and one only in its basis (92909, same factor), none up; every changed
line was read against its steps: the five A5 kinds (sweetbreads with sherry in the gravy poured under them, a shrimp
sauce in a stewpan, a sturgeon's sauce of gravy and white wine, red wine in a brown gravy, a white sauce made like No. 2 with
white wine, a veal dish "when nearly done, add the wine and serve it up hot", a carp's gravy with port, a stewed round of
beef's gravy, a pan of game served very hot), the three bounds, a pie liquored when baked and served hot, and Escoffier's
pullet poêled in white wine (`up-to:bake`, 45 %). None reads below what the steps support. Before the narrowing of the
served-hot and embers rules a first pass read five lines too low (cider with hot ashes put in, ale warmed beside roasted
shoots, wine eaten with fritters, a wine sauce made after a pudding's boil); they are the other-side rows. Rule rows
`ar-oh42-01` to `-17` (`-09` to `-16` are the other side; `-15` to `-17` from the branch's review, which changed no line
of the offline diff). Not done: 68160 (wine boiled down from three gallons to four
quarts, read 85 % as a marinade bound) stays as it was.

## Golden set and scorer

`alcohol-retention.tsv` (356 rows since `alcohol-retention/16`: ar-oh42-01 to -17 rule-given; 339 rows since `alcohol-retention/15`: ar-rah40-01 to -35 rule-given; 304 rows since `alcohol-retention/14`: ar-rb39-01 to -22 rule-given; 282 rows since `alcohol-retention/13`: ar-ck27pr-01 to -13 rule-given; 260 rows since `alcohol-retention/11`: ar-ck23r-01 to -12 rule-given; 241 rows since `alcohol-retention/10`: the 189 below, 49 of them changed by hand to the upper
bound (the note of each says what it was), ar-ck15-01 to ar-ck15-20 (rule-given, step texts written for the rule) and
32 cookbook recipes of the fresh draws, `agent-review-alcohol-retention-2026-11-24-ck15`, `agent`; earlier: 189 rows since `alcohol-retention/9`: 162 rule-given, `rule:alcohol-retention`, `ok`, ar-ck10s-01 to ar-ck10s-11 from staging checkpoint 5 and its review, ar-ck11-01 to ar-ck11-15 from staging checkpoint 6, ar-ck12a-01 to ar-ck12a-36 from the fresh draws and their review; 9 realistic methods
judged by the builder, `agent-review-alcohol-retention-2026-11-21`, `agent`, and 17 cookbook recipes from the fresh
draws plus ar-107 (the fondue kirsch, re-judged from that review's 100 % to 85 %), `agent-review-alcohol-retention-2026-11-24`, `agent`). The optional `before` and `after`
columns hold the recipe's other drink lines (` | `-joined), which the scorer reads with the row's line through
`AlcoholRetention.ReadRecipe`. No-model scorer lane
`alcohol-retention` in `model-lanes.json` (`required`, floor 100 %, no false accept; a false accept is
a factor below the row's). Record: `dotnet run --project nom-api/Nom.Import -- --golden-score --lane
alcohol-retention --record`; `GoldenAlcoholRetentionTests` checks every row, that every kind and every upper-bound
reason has a rule-given row and every timed USDA row is reached, and that the record is current.

## Not built here

- No lane on the lane frame and no model auditor: the reader is rules over a published table, gated
  by its golden set at 100 %; its error is on the safe side by construction ("up to").
- The run is not scheduled; re-run it after imports and rebuilds (it writes only what changed).
- Retention is not read on every recalculation: a recipe saved after a run counts its new lines as
  written until the next run, so an undo stays an undo.
