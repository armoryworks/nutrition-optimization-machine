# Link re-check: links already made, put through the gate again

The link gate (`link-gate.md`) judges every new answer to "which food is this wording". The links
made before it existed are re-checked here (plan C3): about 66,000 waiting model picks, about
111,000 applied model links (October and the unguarded 2026-11-03 auto-apply), the trusted aliases
the alias classification gave (the potato skins and dried herbs), the alcohol lines on a food of
another sense (alcohol A4), can lines on a raw food (containers 2.6) and the lines on prepared foods.

Code: `LinkRecheckService` and `LinkRecheckRules` (Nom.Orch), `LinkRecheckController`
(`api/FoodCatalog/link-recheck`), `LinkRecheckHostedService` (the lane). No model decides anything;
a model only audits a sample.

## Withdraw the waiting picks

`POST withdraw-picks?apply=` withdraws every pending `ai:` link proposal no person reviewed (soft
delete), one `LinkRecheckWithdraw` journal entry each, all under one stamp. None is applied as it
stands (37 % were right). The link lane then asks each wording again, and every answer it makes
passes the gate before it applies. The journal entries have their own change type on purpose: the
time-window `relink/undo?sinceUtc=` and a wording retract take back `ProposalWithdraw` entries, and
neither may reopen 66,000 picks. The catalog admission pass journals its own withdrawals as
`CatalogPickWithdraw` for the same reason. `POST undo?stamp=` puts them back, except a pick that changed since
or whose ingredient got a newer link proposal (the lane asked again).

## Rule sets

`POST run/{set}?apply=&max=&sampleSize=` runs one set over at most `max` wordings, most lines first.
The unit is one wording on one food: the live scraped ingredient lines on the food whose own text
names the wording (`LineRelinkService.NamesWording`), or, for the alcohol and container sets, the
lines of one wording and one reading. Run them in this order (plan 3.3 step 8):

| Set | Wordings | Acts on |
|---|---|---|
| `alcohol` | every line on a curated food with an alcohol word whose sense (`AlcoholLineContext.Read` with the recipe's title, lines, steps and source) refuses the food, and every model, context-free or re-check alias on a curated food whose sense refuses it (alcohol A4) | `alcohol-drink`, `alcohol-no-food`, `alcohol-not-drink` |
| `part-herb` | applied model links and rule-given trusted aliases (including the re-check's own) | `part`, `fresh-herb` |
| `compound` | the same | `compound`, `heading` |
| `container-form` | every can, tin or jar line on a food whose USDA entry is not canned, and every drained line on the whole can | the container line rule |
| `prepared` | every line on a prepared food (USDA categories 3, 21, 22, 25) | `prepared` |
| `free-of` | every line on a curated food whose wording is marked free of what the food's own name holds ("vegan butter" on Butter; `LinkRecheckRules.FreeOfHold`) | `free-of` |
| `applied-1103` | model links applied on 2026-11-03 | every gate rule |
| `applied` | every other applied model link | every gate rule |
| `aliases` | trusted aliases with a `deterministic:recheck:`, `deterministic:recheck2:` or `link:deterministic:` context | every gate rule |
| `wordings` | verified wording rows (report only: writes nothing) | every gate rule |

For each wording the gate is asked about the food it is on, with its lines. A set other than
`alcohol` reads the three alcohol rules only when the wording itself is refused
(`LinkRecheckRules.ForSet`): the alcohol set reads every line by its own sense, and one line of a
wording that reads as a drink or a flavouring ("garlic, minced (for a milder garlic flavor)") never
decides for its 662 other lines. When the gate holds the pair with a rule the set acts on, the
re-check asks whether the hold is **positive evidence that the food is wrong** (`link-recheck/2`,
staging checkpoint 2 M22; `LinkRecheckRules.Refutes`):

| Refutes the food | Only fails to prove it right (not proven) |
|---|---|
| `heading`, `retired`, `branded`, `prepared`, the three alcohol rules, `form`, `fresh-herb`, `head-lead`, `polarity`, `group` | `containment`, `lead-noun`, `generic`, `state`, `marked`, `variety`, `word-order`, `rule-other`, `other-alias`, `shortlist`, `uncurated`, `incomplete` |
| `compound`, unless the wording gives alternatives ("or", a slash) and one of them is the food (`LinkGate.NamesAlternative`): a line of alternatives counts its first by the compound lane's own rule | `compound` on alternatives one of which is the food ("butter or olive oil" on Butter, "light or dark brown sugar" on Brown Sugar) |
| `part` the wording names that the food lacks ("lime leaves" on Limes); `part` on the food's own segment unless it is the ordinary eaten part of a food named whole | `part` on the food's own segment flesh, meat, "meat only", leaf ("baked potatoes" on "Potatoes, baked, flesh", "goose" on "Goose, meat only") |
| `percent` when the wording states the percent; `head-noun` when the food has the head noun only as an addition ("with crumb") | `percent` from the description alone; `head-noun` of two readers |
| `other-food` when a word of the wording is also missing from the food ("olive oil" on Canola Oil) | `other-food` on a food that holds every word ("15 oz black beans (canned)" on Canned Black Beans while "Black Beans" exists) |

A marked variant the wording does not name ("ketchup" on "Ketchup, restaurant", "tomato sauce" on
"... with salt added", "thin cream" on light cream, "non-dairy milk" on imitation milk) is the same
food in another make, not another food, so it is never proof.

Since `link-recheck/6` (staging checkpoint 4, P13), three more holds are no proof:

- a `part`, `group`, `form`, `percent` or `polarity` hold on a wording that names the food as its
  first alternative (`LinkGate.NamesFirstAlternative`): "butter or margarine" on Butter, "nutmeg or
  lemon peel" on Nutmeg, "lemon juice or vinegar" on lemon juice. A line of alternatives counts its
  first, so the hold comes from another alternative. A single first word that leads foods of its own
  is an alternative, not an adjective ("lemon juice or white vinegar" on vinegar stays refuted);
- a `form` hold whose form a cook gives the food at home or keeps it in (`PreparationForms`: cooked,
  boiled, stewed, baked, fried, steamed, braised, grilled, broiled, poached, roasted, toasted, browned,
  frozen): "toasted pine nuts", "roasted garlic", "frozen mango chunks" are the food prepared or kept;
- a `compound` hold on a wording that names no other food (`LinkGate.NamesOtherFood`: no word of it
  leads foods of its own in the catalog and is missing from the food, a form, a state or an "-ed"
  preparation word apart): "heavy cream, whipped", "eggs, preferably at room temperature", "dates
  stoned and sliced" are one food.

Since `link-recheck/7` (staging checkpoint 5, Q14 and Q15), two more:

- a `fresh-herb` hold when every fresh cue of the wording and its lines qualifies a later item, not the
  food named first (`LinkRecheckRules.FreshOfLaterItem`): the cue stands in an item (split at a comma,
  semicolon, colon, bracket or "or") after the first item that names a word of the food, and a word
  follows it there that the first item does not hold. "1 cinnamon stick, 1-inch piece of fresh turmeric"
  on Cinnamon (38519) and "cayenne pepper, 1/2 teaspoon, or chopped sweet pepper, 1 small" on Cayenne
  Pepper (49500) keep their spice; "rosemary, chopped" and "rosemary, 2 sprigs fresh rosemary" on the dried
  rosemary are still taken off it (golden lr-ck10s-01 to lr-ck10s-03);
- a `group` or `compound` hold that only the part after a ratio phrase raises
  (`LinkRecheckRules.BeforeRatio`: "per", "for each", "for every", "to each", "to every", "to a
  <measure> of"; a bare "each" or "every" is none, since "1 cup each sugar and flour" spreads one amount
  over two foods, review CK10S-7): the gate checked again on the wording cut before the phrase no longer
  raises it. "sugar per quart of juice", "sugar, 10 oz. for each pound of juice", "sugar to a gallon of
  vinegar" on Sugar (lr-ck10s-04 to lr-ck10s-06). The gate already read the ratio for its part rule
  (P13); these classes now read it too. Both classes stay below the bar and write nothing; the rule
  only takes wrong refutations out of their candidates.

The `separable lean only` and `lean only` segments of a meat entry are its ordinary eaten part, as
"meat only" is ("shoulder of veal" on Veal Shoulder). Fixes in the gate itself (`link-gate/13`, see
`link-gate.md`) remove other wrong refutations the checkpoint's rows showed: "not sweetened" is
unsweetened, a stated 100 %, 0 % or 2 % is met by a pure, nonfat or lowfat food, "fresh or frozen" gives
alternatives, the raw entry of a legume, grain or seed is the dry product, the food's own name counts
for its part, form and group, leaves are greens, a part word that qualifies another food word or follows
"per" is no part, a group word after "in" is a packing medium, and a grated spice or a handful of one that
is no leaf herb is the dried spice.

### Re-check classes and the bar (link-recheck/6, staging checkpoint 3 N12, review CK6R-1, CK6R-2, CK6R-5, ck7 judged rows, staging checkpoint 4 P13)

A refuting hold belongs to a **re-check class**: the three alcohol rules are one class (`alcohol`),
the container line rule is `container-form`, and every other refuting rule is its own class
(`prepared`, `part`, `fresh-herb`, `compound`, `form`, `other-food`, `group`, ...;
`LinkRecheckRules.ClassOf`). A class may move or take back lines **by rule** only when it holds at
least 95 % of its checkpoint-judged golden lines right over at least 40 of them
(`LinkRecheckRules.ClassPrecisionBar`, `ClassMinimumJudged`). The judged lines are
`Fixtures/Golden/link-recheck.tsv`, status `agent`: every sampled group (a wording on a food, with
its example lines) the operators of staging checkpoints 2 and 3 judged, with both verdicts (`judged`
wrong: the food was wrong, and for a move `rightFood` is the food the operator judged right; right:
the re-check was wrong to act, or a kept line was right to keep; doubtful: kept as doubtful and left
out of both sides of the figure). The checkpoint operators were agents, not people, so these are
operator readings by an agent (`source` `agent-operator-checkpoint3-...`, `agent-review-ck2-...`,
`agent-review-ck3-...`), never a person's judgement. Checkpoint 3 read every alcohol, container-form,
prepared and move sample of its dry runs (`lr-dry1-<set>.json`) and named its other verdicts; a row
exists only for a group the log judged. Rule-given rows (status `ok`: the alcohol sense table, and
the owner's rule that a prepared food is never a line's food) must be right too, but they never
count toward the 40: they test take-backs by construction and say nothing about the food a move
picks.

Lines from scraped web sources are not committed as their authors wrote them. The checkpoint
samples do not say which source a line came from, so every `agent` row is treated as scraped and its
`lines` and `wording` are masked (review CK7R-1). A word keeps its form only when it is one of:

- a word of the name or description of the row's own food or `rightFood` in `gate-catalog.tsv`;
- a word of `link-recheck-words.tsv`, which lists each kept word with its kind: units, numbers and
  function words (`unit-or-function`), the drink words of the alcohol sense table (`drink`), words
  of the string tables of the gate, the re-check rules and the compound splitter (`gate-rule`), and
  the few other words a row's decision was found to read (`decision`, such as "depending" in a
  cook's note about wine).

Every other word (a cook's aside, a brand, another food, a serving note) becomes a stable
pseudo-word (`qkuvur`), the same word always the same pseudo-word. The masker started from that
vocabulary and, for the 23 rows whose decision changed, kept back only the words the decision
needed. Each row was then decided in both forms by the scorer (`--rows`). Outcome, class, every
class the row counts for, what it would write, the new food and whether that is right are identical
for all rows, so the masked rows test what the readable ones test.

What stays as written is a plain ingredient statement: an amount, a unit, the food's catalog words,
and a drink, form or part word, such as "1 teaspoon smoked paprika" or "1/2 pint of cream, whipped".
On this build that is 568 of the 928 `agent` rows (145 of the 242 rows of staging checkpoint 4). Every row with an aside, a brand or another
food's name is masked in part. The golden test `A_checkpoint_row_keeps_only_its_foods_words...`
refuses an `agent` row that keeps any other word, so a word is kept only by an edit to
`link-recheck-words.tsv` that shows in the diff. The readable rows stay with the staging evidence,
outside the repository. The history of the integration branch still holds the readable lines of the
first ck6 rows; this file masks them from here on.

The classes allowed to write are `LinkRecheckRules.ProvenClasses`, read from the committed per-class
record `Fixtures/Golden/scores/link-recheck-classes.json` (built into the API,
`LinkRecheckClassRecord`), never written by hand. The scorer writes it with `--record` (refused under
CI): each class's figures and the classes at the bar, under the rules' version and **decision
signature** (`LinkRecheckRules.DecisionSignature`, the signature without the proven classes). A
record scored under other rules proves nothing (`ProvenProblem`, shown on `GET link-recheck/status`
as `provenProblem`). The golden test `The_proven_classes_are_the_committed_record...` re-scores the
rows and refuses a record that differs from them, so a class is added or taken out only by the
rows; `Every_class_that_writes_by_rule_holds_the_bar_on_its_judged_rows` refuses a proven class
below the bar; `Rule_given_rows_never_lift_a_class_over_the_minimum...` holds out any class whose
checkpoint-judged rows are fewer than 40, whatever its rule rows; and
`A_class_below_the_bar_writes_nothing...` checks that no other class writes. After a change to the
rules or the rows: run the scorer with `--record`, commit the record with the change, and build
again.

The per-class scorer prints the table (no database, no model):

    dotnet run --project nom-api/Nom.Import -- --recheck-classes [--rows] [--record] [--golden <dir>]

It decides every row with `LinkRecheckRules.Judge` (the same call a run makes) over the frozen
catalog of `gate-catalog.tsv`. It scores each class as if it were allowed to write: a take-back is
right when the food was wrong, and a move when the food was wrong and the new food is the row's
`rightFood`. A row counts for **every class whose hold refutes its food**
(`RecheckVerdict.Classes`), not only for the class that decides it today. Once proven, any of
those classes would make the same move or take-back, so a class is scored on exactly the rows it
would write, and no figure depends on which classes are proven when the rows are scored (review
CK7R-2; `A_class_is_scored_on_every_row_it_refutes_whichever_classes_are_proven`). It prints judged rows, precision, the agent and rule split, coverage (the share of
all rows judged wrong the class puts right), whether it meets the bar and whether it writes by rule;
`--rows` adds every row's decision. On this build (`link-recheck/7`, 998 rows: 663 judged wrong, 275
right, 60 doubtful; the 242 rows of staging checkpoint 4's reading, section 10 of its log, are lr-751 to
lr-992, source `agent-operator-checkpoint4-2026-11-23`, read from the unread groups the ck7 build listed; lr-ck10s-01 to
lr-ck10s-06 are rule rows of staging checkpoint 5, Q14 and Q15):

| Class | Checkpoint-judged right / judged | Rule rows | Precision | Writes |
|---|---|---|---|---|
| alcohol | 302 / 302 | 20 / 20 | 100 % | **by rule** |
| prepared | 86 / 86 | 40 / 40 | 100 % | **by rule** |
| fresh-herb | 55 / 55 | 1 / 1 | 100 % | **by rule** (since `link-recheck/6`) |
| part | 64 / 69 | | 92.8 % | candidates only: **not proven** |
| compound | 23 / 35 | | 65.7 % | candidates only: **not proven** |
| form | 15 / 26 | | 57.7 % | candidates only: **not proven** |
| container-form | 18 / 18 | | 100 % | candidates only (22 lines short; staging holds no more groups) |
| other-food | 11 / 14 | | 78.6 % | candidates only: **not proven** |
| group | 9 / 12 | | 75.0 % | candidates only: **not proven** |
| percent, polarity | 5 / 5, 3 / 3 | | 100 % | candidates only (too few rows) |
| head-noun, head-lead, heading | 0 / 2, 1 / 1, 1 / 1 | | | candidates only |

Written by rule: 522 rows, 504 of them rows judged wrong and put right (lr-ck10s-03 the new one), the rest doubtful. None is
written against its judgement. Part, compound, form, group and other-food still fail the bar on the
checkpoints' rows after the fixes above, and percent and polarity have too few: their refutations
stay candidates, which the model audit decides on their own tiers (`candidate:<class>`); none of them
is proven by rule. The rows they still refute wrongly are cooks' alternatives the rules cannot read
("spelt, white, or oat flour", "butter _or_ margarine"), measures ("butter, the size of an egg"), a
food's own variety ("smoked paprika", "pounded white sugar"), and the seeds of pomegranate, which are
its eaten part.

These figures are the rows, not the checkpoint's own reading, and for five sets they lean against
the class (review CK7R-3). The log read every alcohol, container-form and prepared sample and every
move, so those rows are the whole reading. For part-herb, compound, applied-1103, applied and
aliases it read unlinks at random. It named every wrong one but only some of the right ones, and it
did not record which samples it read, so the unnamed right unlinks have no row.

| Set | Unlinks read (log) | Wrong (log) | Right unlink rows | Unread or unnamed unlink groups |
|---|---|---|---|---|
| part-herb | 45 | 15 | 11 | 128 |
| compound | 40 | 21 | 5 | 173 |
| applied-1103 | 30 | 10 | 10 | 138 |
| applied | 30 | 17 | 7 | 129 |
| aliases | 30 | 22 | 3 | 141 |

So compound, part, form and group are scored on fewer right take-backs than the operator saw. For
compound, the log's own count is 19 of 40 right (47.5 %), against 16.9 % on the rows. No class
below the bar would reach it on the log's counts either, so no verdict changes. A later reading
records every sample it reads, by index, right or wrong, so the rows can be the whole reading.

A refutation by a class that is not proven is a **candidate**: the lines stay where they are, the
run counts them (`candidates`, `candidateLines`, `byCandidate` by class; the sample outcome
`candidate` with the move or take-back it would make). Each class decides its candidates on a
**tier of its own** on the lane frame, `candidate:<class>` (`LinkRecheckRules.CandidateTier`, with
its own signature, `TierSignature`), never on the tier of the set they came from: an applied run or
a lane batch records each candidate there in shadow, with the set as its stratum, as a decision that
would write, and after each round the lane has the frame's auditor (the link-audit lane, `phi4`
confirmed by `mistral-nemo`) sample each class tier and evaluates it against the committed
`scores/link-audit.json`. So a set whose would-write decisions are mostly a class that is right
(alcohol holds) can never carry a compound or part candidate into writing. A candidate is written
only while its class tier is live, in a lane batch whatever the set's mode (not while the set or
the lane is paused) and in an operator's applied run alike (counted in a dry run the same way);
`byQualified` counts them by class. A lane batch writes each class's candidates as a run of that
tier under a stamp of its own, so the tier's pause undoes only its own writes, and the status lists
those runs beside the sets. A wording already decided under the set's signature in the last 30
days is not decided again, except a candidate recorded in shadow (by the lane or by an operator's
run) whose class tier has since gone live: the lane decides it again and writes it. To let a class
write by rule instead, add the lines a staging checkpoint judged to link-recheck.tsv (masked) until
it holds the bar, then run the scorer with `--record` and commit the record: the class is then in
`ProvenClasses` and the lanes' signature changes with it.

With a refuting hold of a class that writes:

1. **Move** to the first food a deterministic tier names that the gate lets through, in the
   pipeline's order: the verified wording row, a trusted alias, a staple or the name matcher, a
   curated food of the wording's name, then the drink the lines' alcohol sense allows (the sense
   table's foods in order). The container set's only tier is the one curated canned food that shares
   the food's lead word and holds every word of the wording (drained when the line is drained). The
   alcohol and canned tiers vouch for the food's identity themselves, so the gate's word rules
   (containment, lead noun, head noun, generic, state, word order, percent, rule-other, other-alias, and
   since `link-recheck/6` variety, which the distinguishing rule of `link-gate/13` raises on a canned sister)
   are not read for them; every other rule is.
2. Else **take back** (refuted, no tier names a food): the lines go to the uncurated food of the
   wording's name (created when none is live, after a retired row holding the name is renamed out of
   the way). Like every wording food it may sit beside a curated or USDA food whose name differs only
   in case ("cheese tortellini" beside "Cheese Tortellini"). When the food the lines leave holds the
   very same name (the prepared baby food named "zwieback"), that food is first renamed to its USDA
   description, journaled under the stamp, so the lines can leave it and later imports stop landing
   on it (M24). Only another curated or USDA food holding the very same name stops it (the unique
   index on the name), and the lines then stay, counted `noHome`. No food is better than a wrong one.
   The recipe stays out of planning until the wording lanes find the right food, and the link lane
   asks about the new ingredient through the gate.

Holds that refute nothing **keep** the lines and are counted as not proven (`unproven`,
`unprovenLines`, `byUnproven` by rule), apart from the refuted ones (`moveGroups`, `unlinkGroups`,
`refutedLines`, `byReason`), so a run measures both. No move happens without a refuting hold, even
when a tier names another food. The container rule moves a can line to its one canned sister and
never takes a line back (counted as held); a sister must not carry a state the line does not name
("coconut cream, canned, sweetened" for "1 can coconut cream") or add a food after "with" ("Corn
with red and green peppers" for "a can of green corn"), and a drained line whose wording is the
liquid itself ("pineapple juice (drained juice from the pineapple chunks)") is no wrong form.

The gate's `units` and `grams` rules are not read: the re-check moves a line without its amount and
computes no grams. A line the compound lane put on an alternative on purpose (a `LineAlternative`
entry for its place), a wording the verified wording table gives to its food (taken back by
`wordings/{id}/retract`, which keeps the rejection) and a wording a person approved for the food (an
`admin:` alias) are left and counted. The `prepared` set is the exception: a prepared food is never a
recipe line's food (owner answer 2, second round), so it takes those lines off too and lists the
verified rows it acted against in `wordingRows`; retract each, or imports keep landing on the
prepared food. The `wordings` set lists the verified rows the gate now holds, with the row id, for
that retract.

A move or take-back also removes every alias of the wording on the old food that a rule or a model
pick put there (null, `link:ai:`, `deterministic:recheck:`, `deterministic:recheck2:`,
`link:deterministic:`; never a USDA description, an `admin:` or a `retired:` alias), in name order,
each once in a run by its key (food and name; an alias row has no id of its own, which is why
staging checkpoint 3 saw one of #276291's two aliases go on each apply, N18). A move gives the
wording a trusted alias `deterministic:recheck2:<tier>` on its new food, so a later import follows
it rather than the applied link of the retired holder, **only when the gate accepts the wording for
that food as for any wording** (not as the tier that vouched for the lines) **and the wording names
no restricted food the new food's own name and USDA entry do not** (`LinkRecheckRules.MayAlias`,
the default restriction patterns read by `DietPatternRule`). Otherwise the lines move without the
alias, counted `aliasesRefused`. Staging checkpoint 3 (N21): the alcohol set gave distilled
spirits the alias "corn brandy", and Corn Allergy then kept out 1,040 brandy recipes and Grain-Free
655. That alias and the lines it moved
are read again by the `alcohol`, `part-herb`, `compound` and `aliases` sets, so a move made under an
older gate is checked again when the gate's signature changes. Since `diet-patterns/5` a companion pattern
(`%sherry%` beside `%wine%`) adds no restricted word when every default type that holds it already reads the food
by another pattern, so "dry sherry" may still become an alias of a dessert wine (staging checkpoint 5, Q13).

### The ratio shape in every class and what each class needs (link-recheck/8, staging checkpoint 6, R18)

The ratio cut of checkpoint 5 (Q15) read only the group and compound holds, and kept an amount between the food
and the ratio phrase ("sugar, fourteen ounces for each pound of fruit" stayed compound on "fourteen ounces").
`LinkRecheckRules.RatioCut` now also leaves out comma segments that only state an amount ("fourteen ounces",
"in the proportion of 1/2 oz."), the lines are cut the same way, and every hold but an alcohol, fresh-herb or
prepared one is no proof when the cut wording no longer raises it (form "salt per no. 2 can", part "salt, a
teaspoonful to each pound of meat"). Two foods before the ratio phrase ("mace and nutmeg per quart of vinegar")
stay compound. Golden rows lr-ck11-01 to lr-ck11-06 (rule-given). The proven classes and their figures are
unchanged: alcohol, fresh-herb and prepared write; no other class does.

The checkpoint 6 fresh groups (30 per class where 30 exist, judged by the operator) against the bar of 95 % on at
least 40 judged rows, and what each class needs before it may write:

| Class | Checkpoint 6 fresh (right of read) | Golden record (agent right of judged) | What it needs |
|---|---|---|---|
| compound | 10 / 30 | 23 / 35 | Not a rule fix: most wrong refutations are the food's own name read as two foods (Rotel, "tomatoes with green chilies" on that canned food) and the first-named alternative. Needs a reading of a line's alternatives that names the food first (the compound lane's rule) and a check of the food's own name before it is read as a second food; then 40 fresh judged rows at 95 % |
| group | 13 / 30 | 9 / 12 | The ratio shape is gone; wrong refutations are uses ("water for gravy", "powdered sugar for whipped cream") read as a group. Needs a "for <use>" cut like the ratio cut, then 40 judged rows (the record has 12) |
| form | 9 / 30 | 15 / 26 | Preparation after the name ("pounded", "powdered", "rinsed", "soaked two hours") read as a USDA form, and canned foods named by their own description. Needs the form rule to read only forms before the name or in the food's own words, then 40 judged rows |
| part | 14 / 30 (9 doubtful) | 64 / 69 (92.8 %) | Closest to the bar. Needs the doubtful kind decided (parts of a food named as its use, "potatoes, sliced" on skins is right) and then 31 more judged rows all right (64 of 69 now; 95 of 100 meets the bar), which the checkpoint 6 fresh reading (14 of 30) does not give |
| head-noun | 4 / 24 | 0 / 2 | Wrong in most fresh groups; stays a reason to hold only |
| head-lead | 11 / 23 | 1 / 1 | Too few judged rows and half wrong fresh |
| percent | 9 / 19 | 5 / 5 | Ranges holding the food's percent ("85% to 93% lean") read as another percent; needs the range read as a range |
| polarity | 15 / 16 | 3 / 3 | Right fresh; needs 40 judged rows (staging holds 16 groups) |
| other-food | 17 / 18 | 11 / 14 | Right fresh; needs 40 judged rows |
| heading | 8 / 10 | 1 / 1 | Needs 40 judged rows; too few groups on staging |
| container-form | 21 / 21 | 18 / 18 | Right every time; needs 40 judged rows (staging holds 21 groups), so it stays below the bar on sample size alone |

### The free-of class (link-recheck/8, `cleanup2/ck12-links-small`)

The diet coverage proof draws of checkpoint 6 found wrong links that made the stored gate over-hold or miss
(`ck11-diet-coverage.md`, "Link errors found" and "Link and data errors found in d9-d18"). Sorted by kind and read
against the gate and the re-check on the read-only staging copy:

| Kind | Example | Gate today | Re-check before |
|---|---|---|---|
| a line marked free of what its food holds | "vegan chocolate ice cream" on Chocolate Ice Cream, "gluten-free rolled oats" on Whole Rolled Oats | held (`containment`) | not proven: no refuting hold |
| a generic oil on Soybean Oil | "salad oil", "cooking oil", "oil", "sweet-oil" | held (`lead-noun`, `shortlist`) | not proven |
| another sense of the word | cornflake crumbs on Bread Crumbs, sweet-breads on Pan Dulce, moss on Sea Cucumber, nut meats on Coconut Meat, Protose on meatless luncheon slices, a wheatmeal paste on Sesame Paste | held (`lead-noun`, `containment`, `state`, `variety`) | not proven; the wheatmeal paste a `compound` candidate |
| a food that adds what the line lacks | "3 rolls" on Egg Dinner Rolls, "lasagna noodles" on Spinach Egg Noodles, "whole grain crackers" on Peanut Butter Sandwich Crackers | held (`variety`, `generic`) | not proven; "large chicken thighs" on Breaded Chicken Thighs is taken back by the proven `prepared` class |
| a line that lost its food | "1 1/2 sticks,", "2 cups white,", "one pound" | (no food to judge) | data errors, not links |

The gate would let none of them through as a new link; the re-check could prove only the prepared one wrong. The
first kind is the one with a rule that reads it: the line names a marker (`LinkRecheckRules.FreeMarkers`: vegan or
plant-based for Vegan, dairy-free or non-dairy for Milk Allergy, lactose-free for Lactose Intolerance, gluten-free for
Celiac Disease, egg-free for Egg Allergy, nut-free for Tree Nut and Peanut Allergy, soy-free for Soy Allergy, meatless
for Vegetarian) in its first item (before a bracket, comma, semicolon, colon, "or", slash or spaced dash), the food's own
name and USDA description carry no marker and do not name it a stand-in (imitation, substitute, meatless, vegetarian,
tofu, a plant milk), and a default name pattern of the marker's type reads the food. That hold, `free-of`, refutes the
food. The `free-of` set reads every such line on a curated food, whatever made the link (most of these lines sit on
their food by an alias with no context, which no link set reads).

On the read-only staging copy the rule reads 52 groups; 48 were judged wrong and 4 doubtful (a cream-cheese-flavour
frosting, a special dietary pancake mix, graham crackers of plain or honey), 48 of 48 right, so the class holds the bar
(golden `lr-ck12ls-01` to `lr-ck12ls-52`). Twelve groups the rule keeps are rows judged right (`lr-ck12ls-53` to
`-64`): an imitation sour cream, a tofu mayonnaise, a non-dairy milk, an imitation cheddar, a meatless sausage and
meatballs, a gluten-free pasta, tamari, "butter or vegan butter", "flour or gluten-free flour", eggs with a vegan note,
and a 70 % dark chocolate no pattern reads. A take-back still passes the re-check's diet guard (`RecheckDietGuard`),
which keeps a line whose take-back would lower a flag its own words do not name: on that copy 24 of the 52 groups (47
of 148 lines) lower nothing and are taken back (vegan cream cheese, melted vegan butter, vegan Worcestershire, vegan
pesto, vegan mayonnaise ...); the other 28 stay, counted `diet flags kept`, and hold their recipes on the safe side as
before. Whether a free-of marker may itself count as the line naming what it is made without was put to the owner
(`ck12-links-small.md`); the lead's decision and what it changed follow.

### A free-of marker and the diet guard (recheck-diet/3, `cleanup2/ck15-free-of`)

A free-of marker counts as the line naming what it lacks only for a diet of choice: a type every criterion of which
sits below severity 4 (`RecheckDietGuard.SevereFrom`), and whose every pattern is a pattern of the type the marker
names (`LinkRecheckRules.FreeMarkers`: vegan names Vegan, dairy-free Milk Allergy, gluten-free Celiac Disease,
meatless Vegetarian ...), or a composite companion such a pattern reads ("1 cup <companion>"). So "vegan butter"
covers Vegan, Ethical Vegan, Raw Vegan, Plant-Based, Vegetarian, Hindu Vegetarian, Pescatarian, Dairy-Free and
Kosher; "gluten-free flour" Gluten-Free; "dairy-free cheese" Dairy-Free; "meatless crumbles" Vegetarian, Pescatarian
and Kosher (`RecheckDietGuard.MarkedFree`). The marker is read in the new name's first item only, cut as `FreeOfHold`
cuts it ("butter or vegan butter" covers nothing). A take-back or a move whose new name carries the marker may drop
the flag of a covered type. Every allergy, Celiac Disease, Gluten Sensitivity, Lactose Intolerance and every other
type of severity 4 or 5 (a stored criterion at that severity makes its type severe) reads the take-back strictly as
before, and so does a diet that also restricts what the marker does not name: Grain-Free, Paleo, Whole30, Carnivore,
Low-FODMAP, Sugar-Free, Jain, Buddhist Vegetarian and Halal hold "gluten-free flour" (rice is a grain),
"vegan butter" and "meatless crumbles" (onion, garlic, alcohol) as unknown. The guard's version is part of the
signature, so `scores/link-recheck-classes.json` was re-recorded; no class figure moved.

Measured on the read-only staging copy (default types only; the read-only role cannot read stored criteria), over
the free-of set's 52 groups (148 lines): held 28 groups (101 lines) before and 28 groups (101 lines) after. No group
moves, because every held group also lowers a severe type (Milk Allergy 20 groups, Lactose Intolerance 9, Celiac
Disease and Gluten Sensitivity 4, Egg Allergy 1) or a diet the marker does not cover (Carnivore for gluten-free oats,
4 groups and 61 lines; Paleo and Whole30 11; Jain and Sugar-Free for vegan graham crackers). What changes is the
reason a held group carries: Dairy-Free (20 groups) and Gluten-Free (4) are no longer named, and Vegan, Ethical
Vegan, Raw Vegan and Plant-Based fall from 22 groups to 4 (three dairy-free wordings, which do not say vegan, and
gluten-free egg noodles).

The other kinds stay where they are, each a single wording or a few, too few to be a class: they are left to the
link-audit candidates and the wording lanes, and the generic oils on Soybean Oil match owner rule Q5 (vegetable oil is
held for Soy) for every type but the identity of the food.

## Journal and undo

Every write of a run carries the run's stamp (UTC, whole milliseconds): `LinkRecheckLine` entries for
lines (old and new `food@position`), `LinkRecheckAlias` for aliases (old and new name, context,
deleted), `LinkRecheckFood` for an ingredient created and a name freed, and a `LinkRecheckRun`
header. The header is written before the run's first write and completed with the counts at its end
(`complete`), so a withdrawal, set run or rename cut off partway (a timeout, a restart) still shows
its stamp on the status and is undone by it; the Pipeline page marks such a run "cut off before its
end" (`pipeline-link-recheck-run-cut-off-<set>`, `pipeline-link-recheck-withdraw-cut-off`). A header
not yet complete whose run is still going in the API process carries `running` on the status instead,
and the page shows "still running" (`pipeline-link-recheck-run-running-<set>`,
`pipeline-link-recheck-withdraw-running`), so a withdrawal partway through its chunks is not taken for
one cut off; the process forgets its running stamps when it stops, so after a restart such a header
reads as cut off again. Only a run that writes has a header: a lane batch in
shadow records its decisions on the frame and nothing in the journal. `POST undo?stamp=&apply=` takes the run back: lines through
`LineRelinkService.UndoEntriesAsync` (newest first; a line on a recipe rebuilt after the run stays,
counted `skippedRebuilt`, so undo the rebuild first), then the aliases (an alias the run created is deleted as a row, `ApplicationDbContext.HardDeleteAsync`, so no deleted copy is left behind under a request either, N18), then the created ingredients
that hold nothing again (deleted as rows, not soft-deleted, under a savepoint so one still
referenced is kept and counted `foodsKept`), then the freed and renamed names, newest first (a
created food the undo removes no longer holds the name, so every freed name comes back: M24; run
again on a stamp whose undo under `link-recheck/1` left its wording foods soft-deleted, it deletes
those that hold nothing, an uncurated food with no FDC id created within a day after the stamp that
holds the freed name, and gives the name back). A
withdrawal's undo reports `pickEntries`, `picksRestored`, `skippedAskedAgain` (M23) and `skippedPurged`: a pick
whose wording, target or withdrawal row a recipe purge hashed is left as purged, never put back, and a purge's
rewrite of another proposal on the pick's food is no new ask (staging checkpoint 13, Y9; see source-rights.md). A set's dry
run walks the apply's own steps without writing (homes, created and renamed foods, freed names,
aliases, verified rows acted against, approved recipes), so its counts are the apply's except for
lines that moved since (an alias two groups of one wording on one food share, as the alcohol set's
sense groups can, is counted once, as the apply writes it once); an undo's dry run likewise counts the lines, aliases, foods and names it
would give back. Line moves have their own change type, so the time-window `relink/undo` and a wording
retract never take back a re-check's lines without its aliases; only its stamp does.

**An exact undo, by the operator's choice (staging checkpoint 7, S9).** Since the move guard reads every way back
(`cleanup2/ck11-diet-moves`), an undo whose way back would lower a flag holds that line where the run put it: the alcohol
set's undo held 16 lines, and `relink/undo` after a move that raised flags (Worcestershire Sauce onto Steak Sauce) held
1,017 of 1,018, so the earlier state could only be restored by SQL. Both undos take `restoreLowered=true`: the dry run
lists every move the choice would let lower a flag (`restoredLowering`, and the first 200 in `loweringMoves` with the
types each lowers), the apply puts those lines back too and journals each one (`Recipe`/`UndoLoweredDiet`: the line's
place before the undo, the food it went back to and the types it lowered), each entry written with its move in the
chunk's transaction, so a stop part way leaves no lowering move unjournaled, and only for a move the writer made (a
line or a food gone since is skipped and journals nothing; review ck16-r2, ck16-r3). Without it (the default) nothing
changes: such lines are held and counted `heldByDiet`. The time-window undo's dry run and apply read every retired food the undo
brings back as live and under the name it takes back (`LineMoveDietGuard.Expect`), and a retract's or unload's dry run
counts its import landings as its apply moves them (`landingsMovedBack`, `landingsKept`, `landingsSkipped`), so the dry
run equals the apply (S10: the w01 unload's dry run held 8,348 and moved no landing, its apply held 8,300 and moved 16).

**Marks of unknown contents on the way back (staging checkpoint 8, T13 and T14; `cleanup2/ck19-store-moves`).** The
undo with `restoreLowered=true` keeps a mark the run put on a food only while a line the run moved there is still on
that food (held by the diet guard, on a rebuilt recipe, or not followed to its place): those lines are held by the mark.
A moved line that is gone or now sits on another food keeps nothing, and lines that were on the food before the run
never keep it (the free-of undo with `restoreLowered=true` kept six marks on foods such as "Vegan butter" whose other
113 lines the run never moved, so those recipes stayed held after an undo chosen to be exact). The default undo never
lowers a flag, so it keeps the mark while any live line stays on the food, as before (review ck19 CK19SM-1); its dry
run, like the apply, counts a line entry it cannot follow to a live line as not taken back (CK19SM-2). And a verified wording wins over a
mark: the verified relink reads the wording's own uncurated row without the mark (`LineMoveDietGuard.ReadsVerified`),
since the reviewed row, not a re-check run, says what those lines hold (the alcohol set marked w01's "sweet cider" row,
and the w01 round trip then held 40 lines off Apple Juice). The mark stays for every other reading of the row.

Operator note: after the withdrawal every withdrawn wording is a link-lane source again: expect
`linkQueue` to rise to about 64,000 while the link lane stays paused. A food holding the wording's
very name is renamed to its USDA description, or, when that differs from the wording only in case
("zwieback" described "Zwieback"), to the description with its USDA category ("Zwieback (Baby
Foods)"), or its id when it has none (`LinkRecheckService.RenameFor`, N18).

`POST names?apply=` lists curated foods whose name claims a colour, "whole" or "seed" their USDA
entry lacks while the entry names a form the name lacks, and renames those in the fixed table by
FDC id (170929 "Spices, mustard seed, ground": "Black Mustard Seed" to "Ground Mustard") through
the journaled rename, under one stamp; the same undo gives the name back.

## The lane

Lane `link-recheck` on the lane frame, one tier per set and one per class not proven
(`candidate:<class>`) (`LinkRecheckHostedService`, off unless
`LinkRecheck:Enabled=true`; `LinkRecheck:BatchSize` 2000, `LinkRecheck:MaxPerDay` 2000 a set,
`LinkRecheck:IntervalHours` 24; switch `ai-pause-link-recheck`). Each round runs the sets in order
over the wordings not decided under the set's signature (`LinkRecheckRules.SetSignature`: the
re-check's version and tables, `LinkGate.Signature` and `AlcoholLineContext.Signature`) in the last
30 days, records every decision on the frame, and writes a set's proven refutations only while the
set's tier is live and a candidate only while its class tier is live. After a batch
the roster's auditor (`phi4`) reads a sample of the moves and take-backs blind with the same-food
judge (a move is wrong unless the line is its new food; a take-back is wrong when the line was its
old food), reader B (`mistral-nemo`) confirms a flag, and the frame evaluates the tier: qualify on a
98 % Wilson lower bound, pause when a full window of 300 shows more than 3 % confirmed wrong, or when
more than 5 % of a live batch's lines were no longer where it found them. After the sets, each class
tier is audited and evaluated the same way (a batch's skipped-lines fault goes to the classes it
wrote). A pause undoes the lane's own runs of that tier since the last clean window
(`LinkRecheckLaneUndo`; an operator's runs are left to their stamp).

An operator's apply records its moves and take-backs on the frame too (mode live), and its
candidates in shadow on their class tiers, so `POST audit/{set}` can audit them (`{set}` is a set or
a class tier, `candidate:<class>`). `AuditAndEvaluateAsync` evaluates a set with the committed
`scores/link-audit.json` (lane `link-audit`, scored by the wording readers' scorer, see
`wording-readers.md`): its known-bad and known-good flags are the audit check's score, and a record
that is missing, scored another same-food judge prompt (its `signature`), another auditor or reader B
than the set is audited with, or below its `model-lanes.json` floor (75 %), keeps the set in shadow. Until that record is committed the sets are applied by an operator, one dry run at a time,
and the lane decides in shadow.

## Status

`GET status` (and the Pipeline page block "Link re-check") shows whether the lane is on, the rules'
version and signature, the classes that write by rule (`provenClasses`, and `provenProblem` when the per-class record
is not current, so none does), how many model picks wait,
the last withdrawal and the newest run of each set and of each class tier (with `candidates` and `candidateLines`).

## The diet guard on take-backs and moves (link-recheck/6, staging checkpoint 4, P19)

The prepared set took "cheese tortellini", "zwieback", "frozen potstickers" and canned spaghetti off USDA foods
whose names or descriptions named pasta, wonton and pork, onto new wording foods whose names carry no such word,
so Celiac Disease and Wheat Allergy stopped flagging 111 and 128 recipes. The links were right; the diet side
was not. Two parts close it:

- the composite rows of `label-terms.tsv` for every food the prepared set creates at the checkpoints
  (`diet-gate.md`, checkpoint 4 section), so the new foods' names and the lines keep their flags;
- `RecheckDietGuard`, read by every run of every set after the decisions are made: a take-back (`unlink`) or a
  move (`move`, a promoted candidate included) of a group with lines may not lower the flag of any restriction type
  (every default type, companions and composites included, and every stored type's own pattern criteria) on its
  recipes. Before is read from the food's name, its USDA description and the lines' own text; after from the
  wording (a take-back) or the target's name and USDA description (a move), and the lines. A drop is allowed only
  when the new name reads as label language of the cited table (`StatementLabelTerms.Match`) and nothing the table
  says it is, contains or may contain is a word the type restricts ("chicken thighs" off breaded chicken may drop
  the wheat flag). The diet gate reads a recipe line by its food's name and composite companions only, so a known
  term whose restricted contents its name does not carry keeps the flag (review CK9T-1: "tvp" is soy, "lactose"
  milk, "einkorn" wheat, "lysozyme" egg, "animal rennet" veal; "frozen potstickers" may be shrimp). Otherwise the
  group is `held` with the reason `diet flags kept (contents of the wording not known; it would lower ...)` or
  `diet flags kept (a move to <food> would lower ...)`, and its lines stay on their food, on the safe side
  ("patty" off a fast-food hamburger, whether as a take-back or a move to a curated food named "Patty" (review
  CK9T-2), "the food" off a biscuit, a seasoning off a rice mix, an orange liqueur off orange juice for Citrus
  Allergy, a hard cider off cider vinegar for Sulfite Sensitivity). A diet of choice whose whole restriction a
  free-of marker of the new name states it lacks may drop ("vegan butter" for Vegan and Dairy-Free; never an
  allergy or Celiac Disease; see "A free-of marker and the diet guard"). A group with no lines (an alias only) is not
  judged: no recipe's flag depends on it.

### A hold never keeps a line on a wrong food (recheck-diet/4, staging checkpoint 7, S11, S15; `cleanup2/ck16-diet-store-moves`)

Checkpoint 7 read 20 of the 109 `diet flags kept` holds: 9 kept only the wrong food's flags (brandy lists on Coffee
Cream Liqueur, frozen cheese ravioli on the ravioli with tomato sauce, vegan cream cheese, butter and frosting by the
free-of set, `shaoxing wine` on Red Wine Vinegar for Interstitial Cystitis while `rice wine` left it). And the prepared
set lowered Soy Allergy on four Spanish rice recipes, unheld: "spanish rice" is a composite of the label table (rice,
tomato), and known contents let the take-back drop the soy the USDA mix's description named (margarine). So:

- **No hold on a food the rules prove wrong.** Every group the re-check acts on is proven wrong by its class's rules.
  Where the guard would have held it, the take-back (or the move, which becomes a take-back) now goes to the wording's
  own food as before, and that food is marked of unknown contents: an alias of its own name with the context
  `deterministic:recheck:contents-unknown` (`RecheckDietGuard.UnknownContentsContext`), journaled with the run's other
  aliases so the run's undo removes it with the food. The move guard reads the mark as the store does: a food of
  unknown contents flags every type, so a later move off it (a relink, a link-lane apply, an undo) to a food that does
  not flag a type is held like any lowering move, and the re-check's own undo holds those lines by default and keeps the
  marks of the foods they stay on (`marksKept`, with their journal entries); `restoreLowered=true` takes them back with
  the marks (review ck16-r1). The diet gate decides such a food `Unknown` for every set its name
  does not flag (`diet-gate.md`, "Catalog-wide writes"), so every severe type (and a member at severity 4 or 5) holds
  the recipe as unknown; a diet of choice reads it by its name. The reason is `contents unknown (it would lower ...;
  the severe types hold it as unknown)`; the run counts `unknownGroups` (also in `unlinkGroups`) and
  `foodsMarkedUnknown`, its dry run the same. `held` is no longer an outcome of the diet guard.
- **Known contents never account for a severe type.** The label table's composition lets a take-back drop a flag only
  for a diet of choice (every criterion below severity 4): "chicken thighs" off Breaded Chicken Thighs may drop Gluten-Free,
  but Celiac Disease and Wheat Allergy hold it as unknown; "spanish rice" off the mix keeps Soy Allergy the same way.
  A plain drink's own name still accounts for every type ("brandy" off the cream liqueur drops Milk Allergy).
- **A severe flag from the food's data.** The guard reads the old food by its name and USDA description; the gate also
  reads a statement, a nutrient and a category. A take-back that would lower a severe type the gate counts on the old
  food (`LineMoveDietGuard.SevereLoweredToNameAsync`) but the guard does not read from its name (`RecheckDietGuard.Reads`)
  goes to a food of unknown contents too, unless the wording reads as a plain drink, whose own name accounts for every
  type (review ck16-r4).

`recheck-diet.tsv`: the expectation `unknown` (the line leaves to a food marked of unknown contents, and the store holds
the recipe for every severe type whose flag it had). The test builds the diet gate's store after the three sets and
checks that no take-back but a plain drink's lowers a severe type's stored flag.

### Every other path that moves a line (staging checkpoint 5, Q21)

The w01 round trip (retract, unload with lines, reload, `relink/verified`) moved the 25 "Franco-American Spaghetti"
lines off USDA `Pasta with tomato sauce, no meat, canned`, where the prepared set's guard held them, back onto the
uncurated `Franco-American Spaghetti` of their name, and the reload refused the row (a prepared food), so they stayed:
Nightshade Sensitivity and Interstitial Cystitis stopped flagging the recipes. The unload did what the re-check had
refused to do. Since this build every path that moves a recipe line to another food passes the same guard,
`LineMoveDietGuard` (the re-check's `RecheckDietGuard` read line by line, with each food's name, USDA description and
FDC id read from the database the guard was loaded from, so a dry run on a scratch copy decides as the apply does):

| Path | Where | What a held move does |
|---|---|---|
| relink by name (`relink/preview`, `relink/apply`) | `LineRelinkService.PlanAsync` | left out of the plan, counted `heldByDiet` |
| a food's lines (`relink/food`, before `relink/retire`) | `MoveFoodAsync` | left on the food, counted; the retire then finds lines left and refuses |
| a wording's lines (`relink/wordings`) | `MoveWordingsAsync` | left out, counted by the dry run too |
| a verified wording's relink (`relink/verified`, the reload) | `LinkVerifiedWordingsAsync` | left on its uncurated row, which is then kept |
| the return of retracted import landings (the reload) | `ReturnLandingsAsync` | left where the retract put it, its entry kept; counted once (the verified relink that follows leaves the line out, review CK10S-5) |
| the put-back of import landings (retract, unload) | `PutBackLandingsAsync` | left on the wording's food, its entry kept; no food is made for it |
| the undo sweep (`relink/undo`, a retract's and an unload's line moves, LinkRecheck `undo`, a picked alternative, an unsplit) | `UndoEntriesAsync`, `CompoundLineService.UnpickAsync`, `UnsplitAsync` (read with the joined line it puts back) | left where it is, its entry kept for a later undo, counted `heldByDiet` (not `skipped`) |
| a picked alternative, a split | `CompoundLineService.ApplyAsync` (read with the line's whole text) | left, counted `heldByDiet`, by its preview too (left out of `lines` and the samples) |
| an applied link's undo (`LinkApply/undo-applied`) | `LinkApplyUndoService` | the link is left as it is, with the reason, unless `leaveMovedLines`; then the line stays on the linked food |
| a food merge (a link approval, a person's or a lane's) | `CatalogCleanupService.MergeIntoAsync`; `FoodCatalogReviewService.ApplyFdcLinkAsync` asks `LowersDietAsync` first | the link is held: it stays pending, and neither the merge nor the nutrient copy is made (the USDA food lacks what the ingredient's lines name, so it is another food; review CK10S-2) |

The re-check's own writes pass the guard group by group before its dry run counts them (above), so its writer does not
read them again line by line (`LineMoveDietGuard.Decided`). A move onto a USDA food with its description, a move onto
a food whose name or description still names what a type restricts, and a line whose own text names it are never held;
a move that raises a flag never is (since `cleanup2/ck11-diet-moves` the guard reads both sides as the gate does and a merge that raises its target is held: next section). Results carry `heldByDiet` (`relink`, `relink/undo`, `relink/verified`, the
retract's and unload's `lines`, LinkRecheck `undo`, `LinkApply/undo-applied` as `linesHeldByDiet`, the compound lines) and, where the
service moves lines itself, the first 200 holds with the types each keeps (`dietHolds`). Tests:
`LineMoveDietGuardTests` drives each path with a move that would lower a flag (the Q21 unload and reload round trip
leaves every line where it was), with the held link approval, the reload's single count and the unsplit; the compound
apply and preview by `CompoundLineServiceTests`.

The guard reads what the default patterns and stored criteria read in text; a food's trusted aliases beside its
USDA description, its category probe (`%pork%`) and a branded food's statement are not read, so a flag the old
food had only by those may still drop. The golden scorer of the classes (`--recheck-classes`) judges links, not
diet flags, and does not run the guard. `recheck-diet.tsv` runs the prepared set end to end on one constructed
line of each prepared food the set took lines off at checkpoints 3 and 4, with every default type on its own
household, and fails when a take-back to a wording of unknown contents lowers a recipe's flag.

### The guard reads a move as the gate does (staging checkpoint 6, R16, R17; `cleanup2/ck11-diet-moves`)

Checkpoint 6 found the guard of the table above blind to moves that lower a flag: `relink/food` moved the 25
"Franco-American Spaghetti" lines off USDA canned pasta with tomato sauce onto Spaghetti (Nightshade 27 -> 10, IC
25 -> 1 on those recipes, `heldByDiet` 0, and the route had no dry run), because a USDA target with its description
was trusted outright; the w01 unload moved "mayonnaise dressing" off Mayonnaise and lowered Soy Allergy during the
round trip, because the guard took "mayonnaise" as label language while the gate does not read the line that way;
and a wrong link approval (grape tomatoes -> Coconut Milk) made Coconut Milk itself carry the tomatoes' flags.

`LineMoveDietGuard` now reads both sides as the build job does: each food by the gate's own food decision
(`DietFoodReader` over the food's catalog row, trusted aliases, USDA category, read statement and nutrients), the line
by its own text (`DietLineRules`, with its drink reading), for every stored type with a pattern or a nutrient
criterion and every default type not stored, in both readings (all criteria and those of severity 4 and 5). A move
is held when, in either reading, the line flags the type on its old food and not on its new one. Nothing is trusted
for its name or description any more; the only exception is a line whose own text reads as a plain drink (below). A
food still to be made is read by its name alone, as the gate would read it.

- **Raises (a merge).** A link approval merges the wording's food into its target and keeps the wording's name on the
  target as an alias (and, for a person's approval, may give the target the wording's friendly name). When that would
  make the target newly count for a type (`LineMoveDietGuard.RaisedAsync`), every recipe on the target would carry
  what the wording named, so the approval is held: it stays pending, and no merge or nutrient copy is made.
- **Dry runs.** `POST relink/food?apply=false` counts the lines that would move and the moves held, with the holds,
  and writes nothing (`apply` defaults to true, as before). `GET proposals/{id}/apply-preview` says whether approving a
  proposal would apply, and for a USDA link the lines its merge would move, `heldByDiet` with the holds, and
  `raisedTypes`.
- **Plain drinks (R16).** Of the re-check's 108 held groups, 14 of 20 read kept only the wrong food's flags (the
  coffee and cream of Coffee Cream Liqueur on brandy, rum and wine; the vinegar of Red Wine Vinegar on Madeira or
  sherry; the breading on "large chicken thighs"). `RecheckDietGuard.ReadsAsDrink` lets a take-back or a move drop
  flags when its wording or line reads as a plain drink alone (`AlcoholLineContext`: a spirit, a wine, a fortified
  wine, a beer or a cider with a USDA food of its sense, an unclear wine, or a list of such): the new food is read by
  its own name, so the drink keeps the drink's flags (No Alcohol, Halal, Sulfite by a wine name) and drops the wrong
  food's. A liqueur, a vermouth or a country wine is flavoured with what its name may not say (Grand Marnier is orange,
  Kahlúa coffee) and keeps its flags; so does a drink that shares a content word with the food it leaves ("cherry
  brandy" off cherries). A wording's size words ("large", "small", "medium", "jumbo") are read off before the label
  table is asked, so "large chicken thighs" is chicken. The guard's version (`recheck-diet/2`) is part of the
  re-check's signature, so the record was re-scored (`--recheck-classes --record`, figures unchanged).

What stays held: the elderflower liqueur, Kahlúa and the unnamed liqueurs (contents unknown), "Sazon with achiote" off
a rice mix, and every move the gate reads as lowering. The rebuild (`RecipeReprocessService`) re-reads a recipe's lines
from its stored source and is not a move; its lowered flags (33367's frozen ravioli) are right by the line, and its
writes now make the recipes held at once (`diet-gate.md`, "Every writer, every process").

Tests: `LineMoveGateReadingTests` (the Franco-American relink with its dry run, the mayonnaise move, plain drinks and
liqueurs, the held approval and its preview); `recheck-diet.tsv` rows `rd-ck11-01` to `rd-ck11-07` run the alcohol set
too.

### Dried lines stay on the dried herb (link-recheck/9, staging checkpoint 12, X12)

The fresh-herb rule decides a wording on a dried spice by the wording and by the share of its lines with a fresh
cue, and the class writes every line of the wording. At checkpoint 12 that moved lines off the dried herb that ask for
it: 2 of 15 fresh lines of the `part-herb` set were wrong (`1/2 teaspoon oregano leaves (dried)` off Dried Oregano,
the wording "oregano leaves" carrying the cue "leaves"; `1/2 teaspoon fresh nutmeg` off Nutmeg), and the journal held
`1/4 teaspoon tarragon (dried)` too.

- **A line that asks for the dried form stays** (`LinkRecheckRules.StatesDried`): it says dried, dry, dehydrated,
  ground, rubbed, powdered or crumbled, and says it before any "fresh" and before any word that offers an
  alternative (or, sub, substitute, use, instead). "1 tsp dried thyme or 1 tbsp fresh" and "sweet Marjoram powder'd"
  ask for the dried herb; "2 tbsp fresh basil (or 2 tsp dried)", "4 sprigs rosemary (or 1/4 cup dry)" and "1
  tablespoon oregano leaves (crushed or 1 tsp dried oregano)" ask for the fresh one and offer the dried; "patted dry"
  is a state the recipe brings the herb to (`LinkGate.WithoutReachedState`), no form. A wording whose lines all ask for
  the dried form is no proof (the fresh-herb hold proves nothing and the lines stay); in a wording with fresh lines
  too, the verdict names the lines that stay (`RecheckVerdict.Staying`) and the run takes them out of the move before
  it writes, counting them (`DriedLinesKept` in the run's answer); the aliases and picks of the wording are decided as
  before.
- **"fresh" on a spice sold only dried** (nutmeg, mace, allspice, cinnamon, cardamom, cumin, caraway) is freshly
  ground or grated, as on black and white pepper (`link-gate/17`, `link-gate.md`): "fresh nutmeg" stays on Nutmeg.

What it does on the checkpoint's own set: the 1,483 lines the `part-herb` apply of 2026-11-30 moved (journal stamp
`2026-11-30T04:31:15.785Z` on the staging copy, read through the read-only role), grouped again by food and wording
key and decided with the frozen catalog of `gate-catalog.tsv`, keep 5 lines on their dried food and move the rest:
42120 and 41755 (dried), and the three fresh-nutmeg lines (36953, 64427, 117732). A fresh draw of 40 of those lines
(one per recipe, `md5(recipe-sort-ck27)`, recipes off every earlier re-check sample) was read with each recipe's
method: **right 27, wrong 2, doubtful 11**. Both wrong lines are bare ("sweet marjoram") while the method says the
herb is dried ("rubbed fine", "powder'd"), which a rule that reads the line cannot see; the doubtful ones are bare herbs
of seventeenth- to nineteenth-century books and teaspoon measures with no word of their form (the kind checkpoint 12
counted at about 46 lines: they still move, as before). 2 of 40 is 1 in 20, at the bar and not over it. The verdicts
are with the staging evidence (`ck27-readers.part-herb-draw40.tsv`), outside the repository.

Golden rows `lr-ck27-01` to `lr-ck27-03` (`agent`, the checkpoint operator's readings) hold the three kinds: each
stays. `scores/link-recheck-classes.json` was re-recorded twice with a build between, as above: the class figures are
unchanged (fresh-herb 55 of 55 checkpoint-judged rows and its rule row right; 1,071 rows).

### Nut meats on coconut (`nut-meats/1`, production 2026-12-02)

Production held 149 recipes with a line that says "nut meats" (or "nutmeats", "nut-meats") on Fresh Coconut Meat. "Nut
meats" is the old cookbooks' word for shelled nuts, the kernels of nuts the line does not name; the coconut's meat is its
white flesh. Read by rule, the fault came in through three steps:

- **The shortlist.** The name matcher counts USDA's class word as a word of the food (`FoodNameMatcher.Shortlist`), so
  "Nuts, coconut meat, raw" is the only food that holds both words of "nut meats", and it led the model link lane's
  shortlist. The model picked it, and the unguarded auto-apply of 2026-11-03 applied the picks by merging each uncurated
  wording food ("nut meats", "chopped nut meats" ...) into the coconut.
- **The gate holds it, the re-check cannot refute it.** The gate holds the pair as `lead-noun` (the lead "coconut meat"
  has a word the wording lacks; the rule's own example in `link-gate.md`), which refuses a new link but is no proof that
  a link already made is wrong, so the `applied-1103` and `aliases` sets count these wordings as not proven and leave them.
- **Imports and rebuilds follow the applied pick.** The line builder finds a wording's food through the applied link's
  merged name (`RecipeLineBuilder`, the food an applied link merged the retired ingredient of that name into) when no
  live food or trusted alias of the name exists, so every rebuild and harvest of such a line landed on the coconut again.
  The context-less aliases the pick left on the coconut are no longer followed since the alias classification, and no
  verified wording names nut meats.

`POST link-recheck/nut-meats?apply=&sampleSize=` (`LinkRecheckService.RelinkNutMeatsAsync`, rule `NutMeatLines`) moves
such lines by rule. A line moves when it sits on a curated food whose name or USDA description names coconut (coconut,
cocoanut, cocoa-nut), the first item of its wording (cut at a comma, semicolon, bracket, "or", "and" or "&", and before a
ratio phrase, `LinkRecheckRules.BeforeRatio`) names nut meats, and nothing in the wording names coconut, a single nut
(almond, walnut, hickory, pecan, hazel-nut, filbert, chestnut, cashew, pistachio, macadamia, Brazil nut, pine nut and
pignolia, butternut, beech-nut, peanut and ground-nut, cob-nut, acorn, Barcelona) or a period nut-meat product (Protose,
Nuttose, Nuttolene, Nuttoria, Trumese, Nutmese, Fibrose, Emprote, Nutter: since `cleanup2/over-holds-42` read from the
products of the diet gate's `Contents/diet-held-words.tsv`, one list for both). Such a line goes to the one curated food with
nutrition whose catalog name is "Mixed Nuts" and whose USDA entry is of mixed nuts (Mixed Nuts #275940, "Nuts, mixed nuts,
dry roasted, with peanuts, with salt added"); with none, or more than one, nothing moves and the answer's `problem` says
why. A line that names its nut ("hickory nut meats"), coconut ("grated cocoa-nut meat") or a product stays, counted in
`keptLines` by reason; "Protose ... or other nut-meat" and "chopped fruit per cupful of nut meats" are not read at all, as
their first item names no nut meats. The period products on the coconut (the Protose lines) are left to the diet gate's
own reading, which holds them as unknown.

The run is a re-check run in every other way: one stamp and a `LinkRecheckRun` header (`nut-meats` on the status), a
`LinkRecheckLine` entry per moved line, the wording's model and context-less aliases on the coconut retired and a trusted
alias of the wording put on Mixed Nuts (`deterministic:recheck2:group-food`), each a `LinkRecheckAlias` entry, and
`POST link-recheck/undo?stamp=` takes it all back. The trusted alias is what stops the cause: the builder finds a trusted
alias before an applied pick's merged name, so a rebuild or an import of "chopped nut meats" lands on Mixed Nuts. The gate
holds "nut meats" on Mixed Nuts for the word "meat" and the lead "mixed", which the rule accounts for, so this alias is
given on the rule's word and the restricted-word check alone (`LinkRecheckRules.RestrictedWords`; any other move's alias
still waits for the gate). The dry run walks the apply's steps without writing, so its counts are the apply's.

The run reads wordings, not only lines. Besides the scraped lines on a coconut, it takes every nut-meat wording the
coconut holds without one: the name of a retired ingredient an applied link merged into a live coconut (the very name
the builder follows) and a model, context-less or rule-given alias on a coconut, each by the same rule. Such a wording
gets its coconut aliases retired and its trusted alias on Mixed Nuts with no line to move, so a later harvest or rebuild
of a wording no scraped line says today (a user recipe's line, or one since deleted) lands on Mixed Nuts too. A wording
is taken only while there is something to do for it, so a second run finds nothing.

**Diet gate.** The single-nut, Tree Nut, Nut and Peanut sets hold such a recipe before the move by the line's own words
(nut meats are some nut no line names, `diet-type-groups/1`), after it by Mixed Nuts' facts (its group facts for every
single nut, Tree Nut and Peanut by its entry), and in any state between, since each line is in one place or the other; the
judged holds of 2026-12-02 hold them throughout. The re-check's diet guard reads no lowering on a move to a USDA food with
its entry, as for every set. The move does release what the coconut alone held: Coconut Allergy (the line names no
coconut; coconut is no tree nut for allergen labelling since FDA edition 5, 2025), and the answer's `loweredByName` counts
the recipes per type whose name reading the move lowers, so the operator sees it before applying: each recipe once,
however many of its wordings move, and not a recipe that keeps a line the type still reads (a hickory line or a line
that says cocoanut, left on the coconut, keeps Coconut Allergy). The way back (the undo)
lowers Paleo and Whole30 (Mixed Nuts holds peanuts), so the default undo holds those lines on Mixed Nuts; `restoreLowered=true`
gives back the exact earlier state.

On the production judged-holds evidence (`production/judged-holds-2026-12-02/evidence.tsv`, one line per recipe, food
277456), the rule moves the line of 122 recipes (wordings "nut meats" 52, "chopped nut meats" 37 and twenty more forms),
reads none of the 39 Protose lines and leaves "chopped fruit per cupful of nut meats". `NutMeatsRelinkTests` hold the
rule, the run, the rebuild, the undo and the diet sets before, during and after.

**What it changes elsewhere (staging checkpoint 15, A4).** The 21 trusted aliases the run gives Mixed Nuts once taught the
diet gate's vocabulary "pounded", which released 111 recipes the run does not touch in every severe set. The vocabulary now
reads state words by rule (`DietFoodWords.StateWords`, see `diet-gate.md`, "A step that writes aliases or names changes no
other recipe"), and the run's dry run and apply answer `sideEffects`: the (type, recipe) pairs outside the recipes whose lines
it moves whose diet reading its writes would change, read by the store's rules from the active build with the run's aliases,
names and moves laid over the catalog (`DietGateStoreBuilder.SideEffectsAsync`). The expected answer is none. With any pair
the apply writes nothing and `problem` says why; the operator stops. The same answer comes with every re-check set's dry run
that is no lane run and with the catalog-name check's dry run.

**An operator's acceptance by type (staging checkpoint 16, B4; lead decision 3 of 2026-12-02).** On production's data the
run moves one pair outside its lines: Coconut Allergy on 95572 Nut Bread Sandwiches, a book recipe that refers to the nut
bread whose nut meats leave the coconut. The lead accepted exactly that (Coconut Allergy, on the moved recipes and the
recipes that refer to them); every other type stays a stop. The operator gives the acceptance as an explicit list of
restriction types, `acceptTypes` (repeat it for more than one: `acceptTypes=Coconut Allergy`). The answer then lists
the side-effect pairs apart: `acceptedPairs` and `accepted` (pairs of a listed type on a recipe that changes only
through a found referral to a moved recipe) and `refusedPairs` and `refused` (every other pair, a pair of a listed type
on a recipe that changes directly among them), with `acceptedTypes`. Any refused pair still stops the run: `problem` names it and nothing is applied.
A name that is no restriction type with criteria accepts nothing and refuses the call. The list is signed into the plan:
the answer's `planSignature` covers the target, every wording group with its lines, the accepted types and every
side-effect pair, and an apply with `acceptTypes` needs the `planSignature` of its own dry run (same `acceptTypes`); a
plan that changed since, or an apply without the signature, writes nothing. The run's journal header keeps
`acceptedTypes`, `acceptedPairs` and `planSignature`. Without `acceptTypes` the run behaves as before: any pair stops it.

Operator steps: `POST link-recheck/nut-meats?apply=false&sampleSize=200&acceptTypes=Coconut Allergy`; expect `refusedPairs`
0 and `accepted` only Coconut Allergy pairs (on checkpoint 16's copy, 1: 95572, through a referral); read the accepted
recipes for coconut; then the same call with `apply=true&planSignature=<the dry run's>`. On any refused pair, stop.

