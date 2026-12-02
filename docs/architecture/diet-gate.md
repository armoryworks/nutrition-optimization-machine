# Diet gate: what a restriction's criteria count

A household restriction saved from the UI names a restriction type ("Halal", "Celiac Disease",
"Peanut Allergy"); the type's rows in `plan."RestrictionCriterion"` say what it forbids. Meal
planning, "Surprise me" and search read the household's or person's set
(`HouseholdRestrictionResolver`); the recipe page and the severe-conflict filter read the matches of
one recipe (`RecipeOrchestrationService.GetDietMatchesAsync`). Both go through
`DietCriteriaMatcher`, so they agree.

A prepared meal has no lines; for a household judged by contents its named ingredients and allergens,
read from an authoritative statement, are judged by the same criteria as a recipe's lines
(`PreparedContentsGate`, `prepared-contents.md`).

A criterion is one of:

- an exact food (`IngredientId`);
- a nutrient (`NutrientId`): the alcohol rows of No Alcohol, Halal and Whole30, read as in
  `alcohol-context.md`;
- a word pattern (`\mrum\M`), matched on word boundaries (`~*`);
- a name pattern with `%` (`%pork%`, `%flour%`, `%peanut%`), read by words (below). These are most
  rows of `DefaultRestrictionCriteria`: every allergy (severity 5), intolerance (4) and diet (3).

## A food counts by what is its own (staging checkpoint 1, K9)

Aliases in `recipe."IngredientAlias"` hold whole recipe lines: a line once linked to a food left its
wording there ("bacon or butter" on Butter, "1 cup sugar and 2 cups flour" on Sugar, "vegetable or
peanut oil" on Vegetable Oil). Checkpoint 1 found the alcohol words reading such aliases and keeping
about 4 in 10 recipes out of No Alcohol, Halal and Whole30 plans, every recipe with sugar or milk.
The name patterns had the same flaw: "bacon or butter" on Butter kept every butter recipe from a
Halal household, and "vegetable or peanut oil" every vegetable oil recipe from a household with a
peanut allergy.

Since `cleanup2/ck2-diet-gate` a name or word pattern counts a food by:

- its own catalog name;
- its USDA category, for the patterns of `DietCriteriaMatcher.CategoryPatterns`: every food in
  Pork Products (category 10) counts for `%pork%`, so a pork cut whose catalog name does not say
  pork still counts. Only a category every food of which is the restricted thing is listed;
  Dairy and Egg Products (eggs), Finfish and Shellfish Products (both) and the grain categories
  (rice, corn) are not;
- an alias a rule or a person gave it (`IngredientAliasTrust`): its USDA description
  (`fdc:description`), an admin's alias (`admin:`), a deterministic rule's (`deterministic:`,
  `link:deterministic:`) or the name of a duplicate retired into it (`retired:`).

An alias with no source, or one a model pick left (`link:ai:...`), never counts: it is a wording
seen on a recipe line, and that line decides for itself. A word pattern's alias also needs a
trusted source, and as before must hold no alcohol word.

## The line decides for the line

A food a pattern of a type matches only through an alias that does not count is *alias only* for
that type. A recipe with a live line on an alias-only food stays out of the plans and flagged when
any of its live lines, on any food, names a pattern of the type by its own text
(`DietCriteriaMatcher.LineNames`: the name pattern names it by words, or a word pattern matches it
and the alcohol rules count it). So "1/4 lb bacon or butter" keeps its recipe from a Halal
household, and so does "4 slices bacon" still linked to Olive Oil in a recipe whose butter line was
the alias's only reason; "1 cup butter" alone is offered. No recipe the old rule flagged through an
alias loses its flag while one of its lines names the restricted thing.

The household set carries these recipes in `RestrictedIngredientSet.RecipeIds` (with the drink
lines); the recipe page names such a match by the line's text. The severe set
(`ResolveSevereForPersonAsync`, severity 4 and 5) reads the same rule, so search hides them for a
person with an allergy or intolerance.

## Every line is read by its own text (staging checkpoint 2, M27)

Checkpoint 2 found a Peanut Allergy household offered recipe 75943, whose line
`canola, (vegetable or peanut oil for frying)` sits on the uncurated wording food `canola`: no
pattern names that food, and the rule above read lines only in recipes touching an alias-only food.
Since `cleanup2/ck4-diet-containers` every live line of the catalog is read by its own text, for
every restriction type, whatever food the line is on: a line whose text names a name pattern of
the type keeps its recipe out of plans and search and flags it on the page
(`DietCriteriaMatcher.LinePatterns`, `TypeProbe.LineRecipes`). The paths by which such a line
escaped before, each closed and each with a golden row or a test:

| Path | Example | Now |
|---|---|---|
| A food no pattern names, curated or an uncurated wording food | `canola, (vegetable or peanut oil for frying)` on `canola` (dg-41) | out by the line |
| A wrongly linked food in a recipe touching no alias-only food | `4 slices bacon` on Olive Oil (dg-45; the case this document used to leave out) | out by the line |
| An alternative in parentheses or after "or" | `2 tbsp vegetable oil (or melted butter)` (dg-43), `2 cups water or chicken broth` (dg-46) | out by the line |
| A note or garnish line | `For serving: chopped peanuts` on a wording food (dg-44) | out by the line; the probe reads every live line, whatever its `LineKind` |
| A line on a retired (soft-deleted) food | `2 tbsp roasted peanut oil` on `groundnut oil (deleted #...)` | out by the line; the recipe page reads the line's food name with the query filter off, so the line is not dropped from its matches either |

A line has no other way to escape: every line carries a food (`IngredientId` is part of the line's
key), its text is the whole raw line with its parentheses and alternatives (a compound split keeps
each part's text on its own row), and the probe reads lines, not foods. Word patterns are read the
same way for a type with no alcohol criterion (an admin's `\mtripe\M`); a type with the alcohol
criterion (No Alcohol, Halal, Whole30) leaves its drink words to the alcohol rule
(`alcohol-context.md`, `alcohol-retention.md`), so a drink a capped type lets through once it cooks
off is not kept out by its word. A synonym the patterns do not list ("groundnuts" for peanuts) is
not read, by the food or by the line: it belongs in the type's patterns (stop rule below).

Cost: one more probe per type, a single scan of the live lines with every name pattern of the type
joined in one regular expression (`~*`, no join; since `cleanup2/ck5-diet-patterns` the word rule's
`DietCriteriaMatcher.LineRecipeSql`, below), returning the distinct recipe ids; the answer is part of the type's cached probe and refreshed with it. On the
checkpoint copy (about 843,000 live lines) a type with many patterns (Whole30, Vegan) reads every line
once; the warm computes the types with a word or nutrient criterion and every type a restriction
names, as before. Operator step 2 below times it.

## A name pattern is read by words (cleanup2/ck5-diet-patterns)

Since every line is read, the crude ILIKE reading of the `%` patterns hit line text as it had long hit
food names: `%ham%` in "graham", `%egg%` in "eggplant", `%corn%` in "peppercorn", `%rice%` in
"licorice", `%oat%` in "goat", `%cola%` in "chocolate", `%icing%` in "slicing", `%wine%` in "kitchen
twine", `%lard%` in "collard greens", `%butter%` in "peanut butter", `%milk%` in "coconut milk". Since
`cleanup2/ck5-diet-patterns` a name pattern is read by words, the same way in a food's name, an alias,
a recipe line and a prepared meal's statement (`DietPatternRule`, `diet-patterns/5` since `cleanup2/ck10-diet-coverage` and `/4` from `cleanup2/ck9-diet-terms`, see below; `/3` from `cleanup2/ck6-prepared-diet`, which added exceptions scoped to types; `/2` from the ck5 review):

- the term counts where it begins a word, whatever follows: plurals, stems and compounds ("eggs",
  "anchovies", "buttermilk", "cornstarch", "eggnog");
- inside a word it counts only as a whole part of a compound: at least three letters before it, and
  after it nothing, an inflection (s, es, ed, ing) or at least three more letters ("shortbread",
  "popcorn", "horseradish", "monkfish"). So "goat" is not oat, "spears" not pear, "slicing" not icing,
  "avocados" not cod, "chocolate" not cola, "twine" and "swine" not wine, "champagne" not ham;
- a term followed by "less" or "free" ("eggless", "flourless", "peanut-free") says the food is absent,
  but "free-range", "free range" and "free-run" describe the food and leave it counted ("1 egg
  free-range" still names egg);
- a compound food that holds the term but is not its food is a named exception with a cited reason
  (`DietPatternRule.All`, about 130 phrases): "graham" is not ham, "buckwheat" not wheat (Celiac
  Disease Foundation), "peanut butter" not dairy (21 CFR 164.150), "coconut milk" not milk, "water
  chestnut" not a tree nut, "nutmeg" and "coconut" not tree nuts (FDA, Questions and Answers Regarding
  Food Allergens, edition 5, 2025), "scalloped potatoes" not scallops, "oyster mushroom" not an oyster,
  "shellfish" not a fish for Fish Allergy (FALCPA names them apart), "sweetbreads" not bread; since staging
  checkpoint 9 (U2, U13) "rye nuts" not nuts, "noix de veau" not walnuts, garbanzo flour no gluten flour (for the
  gluten and wheat types and Grain-Free only: Paleo, Whole30 and the FODMAP types keep it), a "nondairy" or
  "plant based" milk no milk, and "creamy or crunchy peanut butter" no cream. An
  exception blanks only its phrase: "1 cup coconut milk or whole milk" still names milk;
- a term of two words matches across any spaces or punctuation ("brazil-nut"), but an exception's
  words only across spaces or hyphens: "2 cups cooked rice, flour for dusting" is two foods, not rice
  flour, and still names flour ("chopped peanuts, butter" still names butter, "shredded coconut, milk
  chocolate" still names milk);
- a criterion that asks for a substring on purpose keeps the ILIKE reading: a pattern that starts or
  ends with `%%` (`%%nut%%`, which ILIKE reads exactly as `%nut%`), or one with `_` or a `%` inside its
  term. Anchors keep their meaning: `oat%` reads the term only at the start of the text, `% oat%` only
  where a word begins.

The rule never reads more than ILIKE did, apart from the separators of a two-word term
(`GoldenDietPatternTests`). An exception is listed only where every default type that holds its term
either does not restrict the compound or still names it by another of its own patterns, and the
reason says which ("coconut milk" stays out of Coconut Allergy plans by `%coconut%`, "turkey bacon" out
of Vegetarian ones by `%turkey%`); a test checks each pattern a reason cites. Where an exception would
otherwise clear a food a type means, the type holds a companion pattern
(`DefaultRestrictionCriteria.Companions`, each with its reason): `%hamburger%` beside `%ham%` for the
meat types (hamburger is chopped beef under 9 CFR 319.15(b)), `%buckwheat%` beside `%wheat%` for Paleo
and Whole30 (pseudo-cereals), `%root beer%`, `%ginger beer%`, `%birch beer%` and `%maltodextrin%`
beside `%beer%` and `%malt%` for Paleo and Whole30 (added sugar; maltodextrin for Grain-Free too),
`%licorice%` beside `%rice%` for Paleo, Whole30, Grain-Free and Carnivore (licorice candy is made with
wheat flour), `%soy milk%`, `%soymilk%`, `%oat milk%`, `%soy yogurt%`, `%honeycrisp%` and
`%pearl barley%` for the two FODMAP types, `%eggplant%` for Jain, `%goldfish cracker%` for the vegan
types (cheddar), `%scallopini%` (veal) for the meat types holding `%scallop%`, and for db/seed.sql's
Pancreatitis and Gallbladder Disease the nut, seed and cocoa butters and turkey and beef bacon, which
they restrict for fat, not for dairy or pork. The companions are part of the defaults, and
`DefaultRestrictionCriteria.EnsureAsync` adds them on every start to a type that holds the pattern
however its criteria were seeded or edited (an admin-edited Vegetarian gets `%hamburger%`), at that
pattern's severity, unless the type already has a row for the companion, an admin's deleted one
included. The start-up log names the types it gave companions and the seeded or edited types it left
without default top-up. Every compound a shipped type (the defaults and db/seed.sql's types) lets
through by an exception is listed in `nom-api/Nom.Api.Tests/Fixtures/diet-pattern-clears.tsv`; a change
to the exceptions, the defaults, the companions or the seed shows there as a diff a person reviews
(`DietPatternCompanionTests`). Carnivore's patterns name food groups
("vegetable", "fruit", "rice"), not every plant, so a plant compound an exception clears ("vanilla
bean") was held for it only by a look-alike; that is a gap in its patterns, as "groundnuts" is
for the peanut types, not something the look-alike should cover.

Exceptions scoped to types (`cleanup2/ck6-prepared-diet`). An exception that is right for some types only
names them (`DietPatternException.Types`) and is read only for their patterns (`DietPatternRule.For(pattern,
typeName)`; the criterion carries its type's name, `DietDataCriterion.TypeName`): "sweet potato" is no
nightshade (a morning glory) for Nightshade Sensitivity and Nightshade-Free, while Jain still avoids it as a
root and Carnivore as a plant; "sugar snap" peas hold no added sugar for Sugar-Free, while Carnivore means
them; "licorice root" is the herb, cleared for the gluten types, which hold `%licorice%` for the candy. An
admin's type of another name reads none of them (the stricter reading). `ops/diet-gate-count.sql` reads every
pattern without type-scoped exceptions, so its figures for those types count those lines as kept out.

Composite foods (`cleanup2/ck6-prepared-diet`). ck5 left two gaps on the unsafe side: Milk Allergy and
Dairy-Free never read "Goldfish crackers" (cheddar), the gluten types never read "licorice" candy (wheat
flour). The class is closed by the composite rows of the label-terms table (`StatementLabelTerms.Composites`,
see `prepared-contents.md`): each composite food (Goldfish crackers, licorice, Worcestershire sauce, Caesar
dressing, pesto, mayo, custard, hollandaise, ranch dressing, Alfredo, béchamel, tempura, brioche, challah,
naan, pretzels, croutons, cookies, biscuits, pastry and pie crust, muffins, pancakes, waffles, crêpes,
dumplings, wontons, udon, ramen, soba, matzo, phyllo, roux, baklava, doughnuts, teriyaki, hoisin, ponzu, shoyu,
soy sauce, tamari, miso, za'atar, gomasio, furikake, dukkah, tahini, hummus, halva, lox, caviar, bottarga,
dashi, bonito, surimi and imitation crab, scampi, langoustine, satay, groundnut, frangipane, amaretti,
gianduja, orgeat, romesco, nougat, marzipan, praline, Nutella, quiche, frittata, soufflé, carbonara,
zabaglione and the cheeses, yogurt dishes and milk sweets whose names do not say so) lists what it is made
of, from a standard of identity or the leading brand's label. A type one of whose patterns names one of
those contents holds the composite's patterns (`DefaultRestrictionCriteria.CompositeCompanionsFor`), at that
pattern's severity, unless its own patterns already name it: Milk Allergy, Dairy-Free, Vegan and the other
dairy types hold `%goldfish%`; Celiac Disease, Gluten Sensitivity, Gluten-Free and Wheat Allergy hold
`%licorice%` and `%liquorice%`; Fish Allergy holds `%worcestershire%` and `%imitation crab%`; the peanut
types `%satay%` and `%groundnut%` (the "groundnuts" gap ck5 named). The companions of the defaults are part
of `ByName` (`CompositeCompanions`); `EnsureAsync` gives every type them on start, seeded, edited and
admin-named types alike, from the type's own patterns, with the note `composite food, by %x% (label-terms/3)` (`/2` before `cleanup2/ck10-diet-coverage`, `/1` before `cleanup2/ck9-diet-terms`),
and respects an admin's deleted row. A composite whose name another food begins with is left out ("edam"
would name edamame, "romano" romano beans; since `label-terms/3` "flan" and the wheat term "cake" are read with "flank" and "rice cake" as named exceptions); "ranch" alone is not a
composite name, only "ranch dressing". Some readings are wider than a person would choose and lie on the
safe side: a type holding `%bean%` (Carnivore, the FODMAP types) holds soy sauce, tamari and miso through
"soybean".

Admin-named types (`cleanup2/ck6-prepared-diet`). A type an admin creates under a new name gets the
companions of the default type it was copied from: the defaults none of whose own patterns it lacks, the
largest of them (`DefaultRestrictionCriteria.OriginsOf`; Vegan and Ethical Vegan hold the same patterns, so a
copy of either gets both's companions). A type that holds no default whole gets none of the exception
companions, only the composite foods its own patterns restrict. The start-up log names the admin types it
read as copies (`admin types read as copies of a default: ...`).

Branded foods with a read statement (`cleanup2/ck6-prepared-diet`). A food that is not a prepared meal and
carries a read FDC ingredient statement (`recipe."IngredientContents"`, `--prepared-contents <dir>
--all-branded`) counts for a type when its statement names what a pattern of the type restricts, as
`PreparedContentsGate.RestrictedNames` reads a prepared meal (its named ingredients, what their label terms
contain, its Contains line); so a recipe line linked to a branded "snack crackers" food whose label names
cheddar cheese stays out of a dairy type though neither the line nor the food's name says so. It is part of
the type's cached probe, which a write to a statement now marks stale. Today no branded food is a recipe
line's food (`catalog-branded`), so this changes nothing until one is.

Alternatives. A line that offers a restricted food beside another ("chicken broth or vegetable broth",
"2 tbsp vegetable oil (or melted butter)") keeps its recipe out for every type: allergies and
intolerances, where the unsafe side must not open, and diets too. For a diet the recipe page, the
plan's shopping list and its nutrition follow the food the line is linked to, and nothing tells which
alternative the cook picks; religious diets (Halal, Kosher) are severity 3, and "bacon or butter"
offered to a Halal household is the failure the gate exists to prevent. The cost is a vegetarian
recipe that offers chicken broth as an alternative leaving vegetarian plans; `ops/diet-gate-count.sql`
counts such recipes per type (`gained by line text only`).

The whole-catalog line probe stays one scan of the live lines with no join
(`DietCriteriaMatcher.LineRecipeSql`): a line must first hold some pattern's term (all expressions
joined); a term with no exceptions then counts as it is, and a term with exceptions counts when it is
still found once its exceptions are blanked out of the line (`regexp_replace`), as
`DietPatternRule.IsMatch` reads it in memory. The expressions are written once in two dialects (.NET and
PostgreSQL's advanced expressions, which differ only in their letter classes); a test reads every
golden line with the PostgreSQL ones in Tcl's regular-expression engine, from which PostgreSQL's is
taken, when `tclsh` is installed. Food names and aliases are probed by the PostgreSQL expression
(`~*`) and their exceptions read in memory.

## Staging checkpoint 4: the unsafe and over-flagging side (cleanup2/ck9-diet-terms)

Checkpoint 4 read 127 recipes through the API for six types and found four misses on the unsafe side and six
over-flags (P3, P4, P12, P17, P18, P19). `diet-patterns/4` and `label-terms/2`:

- **"free from" and "free of" something else (P12).** "bread free from crust", "stale bread free of crust" and
  "fish free from bones" were read as "bread-free" and "fish-free", so five recipes were not kept from Celiac
  Disease, Wheat Allergy and Fish Allergy. The "free" negation now holds only for "<term>-free" or "<term> free"
  as a label of the food itself: "free" followed by spaces or a hyphen and "from" or "of" is no negation, in both
  dialects. "peanut-free", "egg free noodles", "wheat-free, of course" and "egg free often" still read as absent.
  A unit test reads every named exception the same way: "<term> free from lumps" names the term, the phrase
  before "free from" is still its exception, and the term after the phrase still counts.
- **"flower", the old spelling of flour (P12).** The types that hold `%flour%` (Wheat Allergy, Celiac Disease,
  Gluten Sensitivity, Gluten-Free, Grain-Free, Paleo, Whole30) hold the companion `%flower%`. The blossoms are
  named exceptions of `%flower%` with their reasons: cauliflower, sunflower, safflower, cornflower and corn
  flower (corn types hold them by `%corn%`), elderflower, orange flower and flower water, the edible blossoms
  (rose, squash, zucchini, pumpkin, banana, chive, lavender, chamomile, hibiscus, nasturtium, jasmine),
  flower pepper, petals, buds, flowerets and "flowering". A blossom the list lacks stays held, on the safe side.
  Since `diet-patterns/8` (staging checkpoint 12, X7) the kinds of the USDA catalog and the checkpoint's lines whose
  "flower" names no flour are exceptions too: the Bellflower apple ("bell-flower apples" held 116517 for Wheat and Celiac),
  the Sesbania flower and the white-flowered gourd (calabash). And for `% nut%`, which Peanut Allergy and the tree nut
  types hold: "nut-like" is a likeness ("nut-like cereal nuggets (Grapenuts)" held 22354 for Peanut), written with its
  hyphen so it is read only where the hyphen stands ("nuts (like ..." and "nuts like ..." stay held), and Grape-Nuts is a
  cereal of wheat and malted barley with no nut. Left as they are: the cereals and bars the catalog names with "nut"
  that do hold nuts (Honey Nut, Banana Nut Crunch, Nut Bar), and "chopped nuts (English walnuts or pecans)" on Mixed Nuts
  (31099), which is the link's food, not a pattern (Mixed Nuts hold peanuts; on the safe side).
- **Cream tartar and USDA descriptions in reverse (P18).** "cream tartar" (also "cream-tartar"), the older
  spelling of cream of tartar, is a named exception of `%cream%`. A USDA description alias (`fdc:description`)
  is read as it stands, and is cleared only when a named exception blanks out of its order of speech
  (`DietPatternRule.IsDescriptionMatch`, `SpokenOrder`: "Flour, almond" also reads "almond Flour") every place
  the term holds there, so "Flour, almond", "Flour, coconut", "Flour, buckwheat" and "Cheese, goat" no longer
  flag their foods for the gluten types or Halal while "Flour, wheat, all-purpose" still does. The order of
  speech never decides where a term begins or ends: `% oat%` and `oat%` still read "Cereals, oats, regular and
  quick" as written (review CK9T-5), and a substring pattern has no exceptions to clear. A wording alias or a
  recipe line is never reordered: "flour, almond extract" is two foods. `ops/diet-gate-count.sql` reads a
  `fdc:description` alias the same way on its rule side (`rule_alias`), so the drops the order of speech makes
  are counted and sampled with the other rule drops (review CK9T-3).
- **Peanut Allergy (P3).** Peanut Allergy holds the companion `%nut butter%`: a nut butter that names no nut may
  be peanut butter. Reese's (Pieces, Peanut Butter Cups) is a composite of peanut, milk and soybean, so the
  peanut, dairy and soy types hold `%reese's%`. A tree-nut butter whose name holds "nut butter" (hazelnut nut
  butter) is held for Peanut Allergy too, on the safe side.
- **Marshmallows (P17).** Marshmallows are a composite of gelatin and corn syrup, so every type that restricts
  gelatin (the meat types, Halal, Kosher) holds `%marshmallow%`, and so do the corn and sugar types. Marshmallow
  creme is a composite of egg white and corn syrup (the leading labels name no gelatin); the gelatin types still
  hold it by `%marshmallow%`, on the safe side, and "marshmallow cream" is a named exception of `%cream%`.
- **Prepared foods the link re-check creates (P19).** Composite rows for tortellini, ravioli, spaghetti
  (21 CFR 139.110, so Wheat Allergy now holds `%spaghetti%`), zwieback, potstickers, taquitos, Spanish rice,
  pizza dough and corned beef hash, and the wonton split into the filled wonton (pork or shrimp, on the safe
  side) and the empty wrapper (a named exception of `%wonton%`, held by `%wonton wrapper%` where wheat or egg
  is restricted). Pasta composites contain "pasta" and zwieback "bread", so the types that hold `%pasta%` or
  `%bread%` (Carnivore among them) keep them. See `link-recheck.md` for the guard that keeps a take-back from
  lowering a recipe's flags.
- **An exception phrase inside a longer name (review CK9T-4).** "peanut butter cups", "peanut butter cookies"
  and "coconut cream pie" hold an exception phrase ("peanut butter", "coconut cream") inside a food made with
  the restricted thing, so they are composite rows: peanut butter cups of peanut, milk and soy (the milk
  chocolate), peanut butter cookies of peanut, wheat flour, butter and egg (butter and egg on the safe side),
  and coconut cream pie of coconut, milk, egg and wheat flour.
- **Over-flags left on the safe side.** `%spaghetti%` and `%pasta%` still hold "spaghetti sauce" and "pasta
  sauce"; granola is held for Celiac Disease (oats).

## Staging checkpoint 5: a derived and measured vocabulary (cleanup2/ck10-diet-coverage)

Five checkpoints extended the severe types' patterns by example and each fresh sample found new misses
(checkpoint 5: Celiac Disease showed 16 of 32 wheat recipes drawn by word, Q5; Egg Allergy missed Allemande
sauce and Sulfite Sensitivity maraschino cherries, Q19; the sulfite types offered prepared meals whose statements
name sodium bisulfite, Q7). `diet-vocabulary/1`, `diet-patterns/5` and `label-terms/3` stop adding terms one by
one:

- **Derived from the catalog by category (`DietVocabulary.Derive`).** For each class (wheat, milk, egg, soy,
  peanut, tree nut, fish, shellfish, sesame, sulfite) the rule takes the head term of every food of the frozen
  USDA catalog (`gate-catalog.tsv`) in the categories that carry it: Baked Products and Cereal Grains and Pasta
  for wheat; the dairy entries of Dairy and Egg Products for milk; the `Fish,` entries of Finfish and Shellfish
  Products for fish and its `Crustaceans,` and `Mollusks,` entries for shellfish; the `Nuts,` entries of Nut and
  Seed Products for tree nuts; the soy, peanut and sesame foods of their categories. The head is the first part
  of the description after the class's lead part and any brand written in capitals, its last word singular.
  Coating and treatment words give a term of their own: `batter` (breaded and battered foods), `meatless` (the
  meat analogues of the legume category, soy protein), `dried <fruit>` (sulfured fruit). The committed file
  `Nom.Orch/Contents/diet-vocabulary.tsv` keeps every derived term with the categories and the number of foods
  that gave it; `DietVocabularyTests` checks the file against the catalog row for row.
- **Decided, never guessed.** Each term is `in` (its pattern joins the class's defaults), `covered` (another
  pattern of the class already reads it) or `out` (free of what the class restricts, with a cited reason:
  sorghum, millet, teff, quinoa and the other gluten-free grains, corn tortillas and taco shells, leavening
  agents, coconut, a maker's name). The test reads each decision against the class's reference type: an `in`
  term is read by its own pattern and no other, a `covered` one by another, an `out` one by none, so the named
  exception that takes it out (`sorghum flour`, `rice noodle`, `corn tortilla`) is in force.
- **Label names from an authority (`basis` `label`).** The names a label uses for each class: the sulfiting
  agents of 21 CFR 182 (sulfite, bisulfite, metabisulfite, sulfur dioxide, sulfured), FDA's other names of
  sesame (benne, gingelly, til, sesamol, tehina), and FARE's names for egg (albumin, ovalbumin, lysozyme, yolk
  ...), milk (curd, lactose, lactalbumin, half-and-half, creme fraiche, pudding), soy (TVP, okara, yuba, bean
  curd), peanut and tree nuts (arachis, goober, a nut a line does not name, nutmeat, pignoli, filbert ...),
  shellfish (escargot, cockle, langouste ...); the pasta shapes of 21 CFR 139.110 and the breads of 21 CFR
  136.110 for wheat; "cereal" for the gluten types only (a ready-to-eat cereal is made with wheat, barley malt
  or oats). The prepared-meal gate reads a statement's named ingredient by the same patterns, so a statement
  naming sodium bisulfite is held for the sulfite types.
- **Classic composites (`label-terms.tsv`).** Sauces and pastries whose name hides what they are made of, cited
  from public-domain references: Allemande, velouté, espagnole, Mornay, suprême and mousseline sauces, crème
  anglaise, pastry cream, sponge cake, ladyfingers, angel food and pound cake, madeleines, choux pastry,
  popovers, panettone and pandoro (Italian decree of 22 July 2005), biscotti, scones, graham, Bisquick, pizza
  rolls, stuffing, egg rolls, French toast, spaetzle, pierogi, empanadas, samosas, calzones, flan, crème
  brûlée, tartar and rémoulade sauce, bouillabaisse, maraschino cherries, and the peanut candy bars.
- **Fortified wines (Q13).** Sherry, port, Madeira, Marsala, vermouth, claret, champagne, Shaoxing and the other
  semi-generic wine names of 27 CFR 4.24(b)(2), and hard cider, are companions of `%wine%` for the sulfite types
  and Histamine Intolerance, so the re-check guard reads a take-back of a sherry line off a wine vinegar by the
  line's own words. A companion an alias would add to a food whose name already holds its pattern adds no
  restricted word (`LinkRecheckRules.RestrictedWords`): "dry sherry" may still become an alias of a dessert wine.
- **The over-flags of Q19.** A USDA description is read in each order of speech, each later part before the
  first (`DietPatternRule.SpokenOrders`: "Tortillas, ready-to-bake or -fry, corn" is corn tortillas, "Squash,
  winter, spaghetti, raw" spaghetti squash), and cleared when a named exception blanks the term out of any of
  them; the count script reads the same orders. Sorghum flour, broccoli flower clusters, fruit butters, flax and
  chia eggs and meatless bacon (for the meat and pork types) are named exceptions. A statement that lists the
  parts of an ingredient is decided by them (Q8): "vegetable oil (soybean and/or canola oil)" names its oils, so
  what a bare vegetable oil may be is not read (`PreparedContentsGate.UncertainNames`), but only a part that names a
  source decides and only for its own occurrence (`prepared-contents.md`).
- **Review of the derived terms.** A short term read where a word begins also reads the words that begin with it,
  and a compound reading reads it inside a longer word, so each such word is a named exception: "piece" (`%pie%`),
  "unpeeled" (`%eel%`), "Tillamook" and "till" (`% til%`), "for stuffing" (the stuffing composite). An exception
  of a fish term whose phrase is no animal at all (linguine, lingonberry, pikelet, the moringa drumstick, San
  Francisco, shadow) holds for every type the fish patterns feed, the vegetarian and vegan types too; only a
  phrase that is meat (linguica, carpaccio, poutine, spotted dick) stays scoped to Fish Allergy. A bird's
  drumstick is read by its bird where the line names one, as before the fish vocabulary (review CK10C-3 to
  CK10C-7).
- **Measured (`diet-coverage.tsv`, `GoldenDietCoverageTests`).** Per severe type at least 150 foods of the frozen
  catalog, seven a category and 25 from the categories that carry the class, read by name and USDA
  description, and constructed lines: no row that names what the type restricts is missed, and under 5 % of
  each type's clear rows are flagged. Prepared foods are kept as unasserted rows (their ingredient statement
  decides), and so are foods whose contents their name does not say (a branded cereal's grains, a candy bar's
  soy lecithin): name reading cannot know them, and the report counts them.

## Staging checkpoint 6: words, dishes and the recipe's own text (cleanup2/ck11-diet-coverage)

Checkpoint 6 (R3, R5, R6, R7) found the gate reading parts of words ("til" in until, a nut in a maker's name),
missing what a dish holds by definition (six toasts, a panada, a Béarnaise with its accent), and offering a pie
whose lines left out the crust. `diet-patterns/6`, `diet-dishes/1`, `diet-vocabulary/2` and `recipe-text/1`:

- **A term is read where a word begins, and to where its meaning ends.** `Nom.Orch/Contents/diet-term-words.tsv`
  gives each term an end (`start`: any continuation, `flour` in flours and floury; `word`: the whole word and its
  inflections, `spot` but not spotted) and lists the compound words that are still the food (`in`: cornbread,
  buckwheat is `out`). Every word of the corpus a term starts is in the table; a word it leaves out becomes a named
  exception, so nothing substring matching rightly caught is lost unseen. Accents and ligatures fold on both sides
  (`DietPatternRule.Fold`: crème reads creme, œufs oeufs). A maker in the closing bracket of a name (a company word, or any
  bracket of a USDA branded food) is not read (`WithoutMaker`); a food whose name is its own USDA description keeps the spoken-order exceptions of a
  description. `Fixtures/diet-reading-register.tsv` holds every catalog name and description where the word rule
  and ilike disagree, pattern by pattern; `DietReadingRegisterTests` fails on any change until the register is
  regenerated from its output and the diff reviewed.
- **Dishes that hold a food by definition (`DietDishes`, `Contents/diet-dishes.tsv`).** Sauces, pastes, batters
  and preparations of the public-domain references (Escoffier, Beeton, Farmer, Webster) with what they are made
  of: a béchamel is a roux of butter and flour with milk, a forcemeat holds bread and egg, Marmite is barley yeast
  extract. A dish is resolved through other dishes and the label composites into composite companions, so every
  type that restricts a part holds the dish. Food names in the languages of the staged cookbooks (Italian,
  Spanish, French: farina, uova, burro, harina, beurre, oeufs) are vocabulary rows with basis `translation`.
- **The recipe's own text (R3, `DietRecipeText`).** For a book recipe (no web source) the method is read sentence by
  sentence, and the title for a dish made in a crust or a dough (pie, tart, pasty, dumpling, cheesecake; egg, fish
  and shellfish species), for a dish the title names as served with it ("Boiled leg of mutton, caper sauce"), and
  for every rule where the method is empty or a line sends the reader to another recipe ("Sauce made as directed in
  No. 1"). What a serving clause, an "instead of" or an imitation ("mock turtle") names is not read, nor what an
  accompaniment's title says it is for ("pour over the fish" under Sauce for Fish). A hold from the title or the
  method is an Unknown verdict for the severe types only, with its own reason (`DietFlagReason.Title`, `Method`),
  and the recipe page says it was "named in the title" or "named in the method". A recipe whose every line is an
  extraction placeholder ("Not specified in the text", "None provided") has no line and is unknown, and so is a book
  recipe built on another the lines do not give (`DietRecipeText.BuildsOnAnother`: "Make Biscuit dough", "Make like
  \"Brown Gravy\"", a line "batter as for suet pudding" or "ingredients for oyster sauce", a line that is only an
  amount, a method that says it is incomplete). Only a recipe imported from a book is read this way (`FromBook`: it
  has a scrape time and no web source); one a household writes in the app is read by its lines. The per-type counts
  (`DietStoredTypeCount`, `ops/diet-gate-count.sql`) give the recipes held for no line, an unknown food, the title and
  the method apart.
- **Measured, not built: an unrecognised line held for the severe types.** Holding a recipe whose line names no
  food word would have held 23,968 recipes; for Peanut Allergy 23,514 new holds against 3,476 held, far over the
  over-flag bar. It stays out; the proof draws below found the lines that matter by kind.
- **The proof loop.** Eighteen draws read locally with the build's reader against the read-only staging copy (30
  shown and 20 held per severe type, no recipe of an earlier sample): every miss and over-flag was fixed by kind
  before the next draw. Draws 1 to 17 each found at least one kind (draw 17: nouilles, an amount-only line, an
  incomplete method, "ingredients for oyster sauce", oyster mushrooms in a list, "the fish" of a potted-shrimp
  recipe); draw 18 found no miss and no over-flag of the reader's own, only two link errors and rows judged doubtful.
  The build report lists every draw and every link error found (links are listed, not patched).

## Staging checkpoint 7: safe only when understood (cleanup2/ck16-diet-known)

Four checkpoints failed diet coverage on words nobody had listed (checkpoint 7, S3: sponge-fingers, gaufrettes, a
skillet brownie, lo mein, chocolate chip cookies, Spry, balsamic, dried currants, dried cranberries). Listing does not
converge, so an unlisted word no longer means safe for a severe type. `diet-food-words/1`, `recipe-text/3`:

- **Three values for every line no curated food decides (`DietFoodWords`).** A line on a curated food is decided by
  that food, as before. A line on any other food (a wording food, a pending or retired food), or a line with no food,
  is read by its food words: its words without amounts and measures (the parser's own measure and number words), the
  grammar of English, and the line words of `Nom.Orch/Contents/diet-line-words.tsv` (chopped, divided, softened,
  garnish, optional: derived from the corpus, words that stand beside a curated food's own name in the lines of at
  least 20 curated foods, more often than they name one, that no severe criterion reads and that no 20 lines hold
  alone). For each severe set, each word of the live curated foods' names and USDA descriptions is:
  - **flagged** when the catalog knows it only on foods the set flags: on a flagged food whose name holds a term of
    the set, the term's one-word term; on one whose name holds none (flagged by an alias, a category or its contents),
    the words of its description's first part; and the one word of the second part of a description whose first part
    is a term of the set, when no clear curated food holds it ("Vinegar, balsamic": balsamic; "Cookies, brownies":
    brownie);
  - **clear** when it is known only on plain curated foods the set leaves clear. Plain foods are those of the USDA
    categories of single commodities (`DietFoodWords.PlainCategories`); a prepared mixture's clear verdict is no
    knowledge of its words, since its name does not list what it holds ("Restaurant, Chinese, vegetable lo mein" is
    clear only because its name says no noodle);
  - **unknown** otherwise: known on both sides, known only on prepared mixtures, or not known at all (sponge-fingers,
    gaufrettes, Spry).
  A line is flagged when a word is flagged, unknown when a word is unknown or the line names no food word at all ("one
  cupful of chopped", whose food the extraction lost), clear otherwise; a word that is a one-word term of the set is
  left to the term's rule, which reads the line first (so "peanut butter" stays clear for Milk Allergy).
- **Processing facts by kind.** The vocabulary's marker terms of two words give a kind: "dried apricot" (from
  "Apricots, dried, sulfured") makes "dried" with a head word of any curated food of Fruits and Fruit Juices a flag for
  Sulfite Sensitivity, on every line whatever its food, so dried currants linked to fresh currants and dried cranberries
  on Dried Cranberries are held. The vinegar and wine words come by the flagged rule above.
- **Severe types only.** A flagged word is a Contains verdict with its own reason (`DietFlagReason.FoodWord`); an
  unknown word an Unknown verdict with its own reason (`DietFlagReason.UnknownWord`), held for a severe set only and
  counted apart (`DietStoredTypeCount.RecipesUnknownWord`, `RecipesByFoodWord`; `ops/diet-gate-count.sql`
  `unknown_word`, `by_food_word`). A diet of choice reads as before. The recipe page says "Ingredient not understood"
  or "Named by an ingredient".
- **The words follow the catalog.** Each cycle the build reads the live curated foods (name, USDA description and
  trusted aliases) and builds every severe set's vocabulary from its stored facts; the signature of all of them is part
  of every recipe's fingerprint, and a cycle over the changes that finds the signature moved (a food curated, a curated
  food renamed or decided otherwise) runs a whole cycle, so every recipe is decided again under the new words. The
  food write trigger (`plan."DietGateFoodsWritten"`) now also fires on a change of `CurationStatusId`.
- **The recipe's own text follows the same rule (S4).** A book recipe whose method sends the cook to another recipe or
  preparation ("make the same as vanilla", "use recipe for Calumet One-egg Cake", "as for pie crust", "see page 34",
  "prepared as above", "according to directions previously given"), says it is incomplete anywhere, or breaks off
  ("Beat sixteen eggs very well in"), or whose lines only change another recipe's amounts (a line "only 1/2 cup of
  milk": 69144 Scones), builds on another and is unknown (`DietRecipeText.BuildsOnAnother`). A baked good of flour in
  the title (the Baked Products heads of the wheat vocabulary: bread, cake, biscuit, muffin ...) is read when no line
  names a flour, a meal or a starch ("Bread" whose lines are milk, sugar, nut meats and salt). A book method that names
  a food no line carries holds the recipe as unknown (Method, review ck16-2 and ck16-5; `DietFoodWords.HoldsInMethod`):
  - a word the catalog flags or knows on both sides, where it is what a flagged food is: the one word of its USDA
    description's first part ("Wafers, vanilla": wafer; "Candies, ...": candy), not a word of a first part of more
    words ("ice" of "Ice creams", "ring" of "Onion rings", "leavening" of "Leavening agents") or of the second part
    ("evaporated" of "Milk, evaporated", "mince" of "Pie, mince"), which a method uses as a verb or a tool ("mince the
    onion", "a buttered baking dish", "set on ice", "until evaporated", "a brick oven");
  - such a qualifying word too when a food word the set does not read as clear follows it right after ("slices of
    sponge cake", "hand sponge fingers with it", "dinner rolls"), and a second-part word that the corpus names as a food
    at one tenth of its method uses ("add cider, scalding hot" for Sulfite Sensitivity);
  - a word no curated food knows (or only a prepared mixture) that is the whole name of uncurated foods the corpus's
    lines are linked to, in at least 2 recipes and at least one fifth of the recipes whose method names it
    (`Nom.Orch/Contents/diet-method-foods.tsv`, derived, 1,216 words with the one-tenth rows: "rizotto" of 133979
    Poularde Valencienne, "pullet", "forcemeat", "cocoanut"; a word methods use far more than lines list is a tool or
    a thing the recipe makes, and is not read: pan, oven, cloth, paper, crust, icing, filling, stuffing, liquor,
    dripping, ice).
  The terms a method is not read for (`DietRecipeText.MethodSkips`) are left out of all three.
- **Holds by title or method alone (S5).** The method is no longer read in an optional addition, and only there
  (`DietRecipeText.WithoutOptional`, review ck16-1): what "if desired", "if liked" or "optional" follows is the phrase
  back to the last break ("Sift the flour with the salt and add sugar if desired" still reads the flour), what it leads
  is the phrase up to the next break ("Add, if liked, a little sherry and stir in the flour"), what "may be added" says
  of is its clause, and a variant ("another sauce", "variations") is its whole sentence; nor in a use clause ("This sauce is used for boiled chicken or fish"), "pass separately", a
  negation ("made without eggs") or a simile ("like a loaf of bread", "the size of a walnut", "come noci"), and an
  accompaniment's "pour/strain/serve over the ..." is read as what it goes with.
- **A statement that names its nut (R7).** A prepared meal's allergen that names a member of the tree nuts ("coconut",
  "cashews") is no longer read by the class's words that name no member ("tree nut", "nuts"), so Peanut Allergy's
  unnamed-nut term `% nut%` does not hold the six coconut and cashew meals (`IngredientStatementReader.GateWords`).
- **A drink offered as an alternative (S12).** A line's bracketed alternative ("beef stock (or I used dry red wine)") is
  read for drink alcohol (`DietCriteriaMatcher.LineCounts`), whatever the alias table holds.

The price is large and measured, not barred: on the read-only staging copy of 2026-11-25 every severe type holds
26,358 (Milk Allergy) to 50,430 (Sesame Allergy) recipes as unknown (Peanut Allergy 49,646, of them 43,265 by an
unknown word and about 1,640 by a method that names a food no line carries), against 1,171 to 67,197 flagged. The
work list of unknown words by frequency (`build/ck16-diet-known.unknown-words.tsv` in the audit evidence) is what the
wording and link lanes shrink: a wording linked to a curated food is decided by that food.

## Old cookbook words: the verified wording batch w02 (cleanup2/ck17-words)

The price above is cut by the verified wording table, not by a diet-side word list. Batch `w02`
(`nom-api/Nom.Api.Tests/Fixtures/VerifiedWordings/batch-w02.tsv`, old cookbook wordings only) gives each judged
wording either the curated food it is (`food`: "treacle" is molasses, "eschalots" are shallots, "Zucchero" is sugar,
"graham bread" is whole-wheat bread), whose lines `relink/verified` moves onto that food, or, when no single catalog
food is it, the USDA category and description head of the foods it is one of (`category`, `diet-food-words/2`):

- **What a category decides.** For each severe set, a group (the live curated foods of the category whose USDA
  description starts with the head at a comma or its end, `WordingCategory`) reads as **flagged** when every one of its
  curated foods is flagged, as **clear** when none is flagged, aliased or of unknown contents and the category is one
  of single commodities (`DietFoodWords.PlainCategories`), and as **unknown** otherwise. "isinglass" (Webster 1913:
  gelatin from the air bladders of sturgeon) is category 15, head "Fish": flagged for Fish Allergy, shown to Peanut
  Allergy. A flagged group flags the line; a clear group clears it unless its words are flagged; an unknown group adds
  nothing and the line is read by its words as before, so a group never holds a line its words understood ("chickens"
  stays shown to Egg Allergy although a curated batter-fried chicken is in the Poultry group).
- **Which lines.** Only a line on an uncurated row whose lower-cased name is the wording and whose own text names the
  wording as the verified relink reads it (`LineRelinkService.NamesWording`); a stray line an import parked on the row
  is still read by its words. A kind of the set ("dried" with a fruit) still flags such a line, and the line rules of
  the set read its text first, as for every line. Nothing moves and no nutrition is claimed.
- **Signature.** The category rows and every set's class of every group are part of the words signature, so loading,
  unloading or retracting a category row makes the next cycle a whole cycle.
- **What stays unknown.** A wording whose meaning the cookbooks leave open (stock, white stock, dripping, jelly, soup,
  forcemeat, consomme, marrow, "two cloves"), a consommé or a fumet even with its qualifier ("chicken consommé" is
  clarified with egg white, Escoffier's fish fumet is made with white wine, so the qualifier settles the meat or the fish
  but not what the cookbook adds), a sauce or composite the cookbook makes from another recipe (drawn butter,
  Espagnole, buttered crumbs), and things that are no food (saltpetre, alum, cochineal) get no row. Every row was judged
  twice, each time on five lines whose own text names the wording (a stray line an import parked on the row does not
  count), the second time from the definition and five other lines, and a row the two passes did not agree on was
  dropped. Measured on the staging copy: see the build report `build/ck17-words.md` in the audit evidence.

## The three-valued reading and its whole draws (cleanup2/ck17-diet-proof)

Version `diet-food-words/3` (the words of a set) and `recipe-text/4` (the book text rules). Every rule below is derived
from the catalog or the corpus, or is a kind a whole draw showed; no rule lists a food by hand.

- **Shapes and dish forms never clear a line alone** (`DietFoodWords.FormKind`). A shape of the catalog ("patty",
  "roll") is read as not understood when no other food word of the line is; a dish form is the whole first part of a
  prepared mixture's USDA description outside the single-commodity categories ("pie", "sauce", "pudding") and is read as
  not understood. Derived from the curated catalog when the words load.
- **A method dish no line carries** (`Contents/diet-method-dishes.tsv`, derived from the corpus: a word that ends at
  least 3 book titles that are two fifths of the book recipes whose method names it) holds the recipe as unknown when no
  curated food holds the word and the recipe's own title does not name it ("a garnish of rizotto").
- **Old spellings** (`Contents/diet-spellings.tsv`) map only by the derived rule: one letter from a curated catalog
  word (inserted, dropped, changed, or two neighbours swapped), the same first letter, and at least half of the
  spelling's lines on curated foods (at least 3) on foods that hold that word. Measured before adoption: it released
  153 to 517 type-recipes per type, all of them by spellings. A spelling is written in its own case ("Prepare Cocoanut
  Pudding." is read as "Prepare Coconut Pudding."), so the referral rules that need a capitalised recipe name still read
  it (review ck17dpr-1; on the staging copy the case changed no verdict).
- **The consommé of a clarifying book.** A line that names a consommé holds the recipe as unknown for a severe set that
  flags egg white when the recipe's own book (`SourceAttribution`) has a consommé recipe whose lines or method clarify
  it with egg white (`DietRecipeText.ConsommeClarifiers`). On the staging copy it holds 57 Egg Allergy recipes from 6
  books; a book whose consommé is strong broth (Francatelli) is not held. A write of a recipe's `SourceAttribution` makes
  it undecided, by the trigger and the EF clearer, since the hold reads it (review ck17dpr-2).
- **A dough the lines lost.** A title whose last word is a dough dish (`DoughTerms` and the derived
  `Contents/diet-dough-titles.tsv`, a word that ends at least 10 book titles of which nine tenths carry a dough line)
  while no line names one; a title's number in a series is dropped first ("RHUBARB PIE No. 2"). A method that bakes, boils or wraps
  the dish in a paste, a crust or a pastry, bakes it between two crusts, fills the lower crust or tops the pie "after the
  pie is baked", while no line names a paste, a crust, a dough or a shell (`DietRecipeText.PasteLost`).
- **A recipe built on another** (`DietRecipeText.BuildsOnAnother`) is held as having no readable ingredient list: a
  method that sends the cook elsewhere ("the same as given under No. 38", "see No. 185", "as directed on page 168",
  "Article 58", "as directed on package", "Prepare Duchess Potato.", "in a similar way to Cumberland pudding", "Make
  exactly as you would a beef-steak pie"), only varies another recipe ("Use Champagne instead of Madeira wine"), ends
  mid-sentence, begins by stirring something in ("Stir in the corn and bake"), or says it is incomplete; a line that is
  another dish's base ("dressing (such as is used for turkey dressing)", "batter as for suet pudding"); and melted or
  drawn butter measured by the pint, the gill or the boat, the English butter sauce of flour, butter and water ("three
  parts of a pint of melted butter").
- **A cake the method uses** ("spread between layers of cake", "dip small pieces of cake", "spread over hot cake") is
  read as the food, though a method's "cake" is otherwise a shape ("make into flat cakes"): a filling or an icing spread
  on a cake no line gives is unknown.
- **A line that leaves its food to the cook** ("Fillings of your choice", `DietRecipeText.LeavesChoice`) is not
  understood whatever food it is linked to.
- **A one-line recipe** whose method names a flagged, mixed or dish-form word no line carries is unknown: its line list
  is the dish's main food alone ("Layer sliced turnips with sauce and cheese, then bake").
- **A method's food words** are paired with the head of the words right after them ("soy bean sauce"), and a run of
  three words with no grammar is also read without its middle word.
- **A size given by a food** ("a walnut-sized piece of butter", "butter the size of an egg") is dropped from the text
  before it is read (`DietFoodWords.Respell`).

**The proof.** Whole draws on a local copy of the staging snapshot with w02 applied (30 shown and 20 held per severe
type, 10 of the shown weighted to recipes w02 releases, ids in no earlier sample, checkpoint, draw or fixture), read on
both sides and fixed by kind. Draws 6 to 17 are logged in `build/ck17-diet-proof.draws.tsv` in the audit evidence;
wrong flags stayed at 0 to 3 of 110 per draw. The stop rule (two consecutive whole draws with no miss among the shown)
is not reached, so the reading is not proven and is not to be released as proven: every draw from 6 to 17 found one to
five misses. Two known misses are catalog facts, not gate kinds, and are still shown: a curated condensed cream soup
read as clear for wheat, and the book's Protose linked to Fresh Coconut Meat. Since `cleanup2/ck18-composites` both are
held (next section).

**Price after w02**, type-recipes shown, flagged, unknown, of 116,557 live recipes: Celiac 26,194 / 55,427 / 34,936;
Milk 18,261 / 67,195 / 31,101; Peanut 50,701 / 2,984 / 62,872; Sesame 51,644 / 1,171 / 63,742; the build report has
every type, before and after w02.

## Made products by their brands' label statements (cleanup2/ck18-composites)

Draws 6 to 17 left two kinds of miss that no word rule could close: a curated made product whose category and name do
not say what it holds (`Condensed Cream Of Chicken Soup` read clear for Celiac Disease and Wheat Allergy), and a trade
name a model pick linked to a food it is not ("Protose", the vegetarian books' wheat-gluten and nut meat, on
`Fresh Coconut Meat`). Versions `diet-food-words/4` and `recipe-text/5`.

- **The branded consensus** (`BrandedConsensus`, `Contents/diet-branded-consensus.tsv`, `branded-consensus/2`). A
  curated food that is a made product (USDA categories Fats and Oils, Soups, Sauces and Gravies, Sausages and Luncheon
  Meats, Breakfast Cereals, Baked Products, Sweets and Snacks; a food of no USDA category; or any other category but the
  prepared and the American Indian/Alaska Native ones whose description holds a made marker: canned, dried, pickled,
  cured, sauce, paste, spread, mix, dressing, meatless ...) is matched to the US branded foods of FoodData Central that
  are the same kind. The rule: the product a branded description names (its first part, the flavour it repeats and an
  addition "with ..." left out) holds every word of the food's key and ends with the key's head; it holds no form word
  the food's description does not ("dried", "frozen", "instant", "pickled", "frosted" ...); the word before its head is
  no other food's head ("rice cakes" are no corn cakes) and names no class of the vocabulary the food's own words do not
  ("white clam sauce" is no white sauce, "cheddar popcorn" no popcorn; "mayo mayonnaise" stays); a later part of three or more words names no other food (a
  pizza that names the cheese); and it is not of a whole-meal category. Only the branded categories that hold a fifth of
  a food's matches count. A maker's own product (a description naming its brand in capitals) and a food with another
  food in it ("milk chocolate, with almonds") are not matched. Measured on 60 matches read by hand, 52 are the same kind
  (87 %; an earlier form of the rule 55 of 60; the class-word form of review ck18 again 52 of 60): the build report
  lists every read.
- **Foods made at home.** A food USDA describes as home-prepared, homemade, a home recipe, home preserved or prepared
  from a recipe is matched as any other, but takes from its brands only a *usually* row (what the dish is made of: the
  flour of a pie, the eggs of a sponge cake) and never the sulfite class. Where the brands are split, the split is what
  each maker adds, and a home recipe's own choice is in its own lines; a sulfiting agent is a preservative a maker adds,
  and a home kitchen does not (refrigerated mashed potatoes with sodium bisulfite are no home-prepared mashed potatoes).
- **Stating.** Each matched statement is read by the prepared-contents reader and the label terms with no catalog, as
  the gate reads a prepared meal's statement, against the default criteria of each vocabulary class's type; a "may
  contain" warning is no statement of contents; a declared allergen states only its own class (a "Contains: tree nuts"
  line is no statement of peanut); coconut does not state the tree nuts (the Tree Nut set does not read coconut); the
  sulfite class is stated by the sulfiting agents a label names, not by vinegar or wine.
- **The verdict per class.** From at least 10 read statements: three in four or more stating the class make the food
  *usually contain* it; more than one in ten and fewer than three in four make its contents for the class *split*;
  fewer leave it as its own data reads. Ten because below it one product moves the share by more than the whole clear
  band; one in ten because at the measured match precision (about one match in eight is another kind) mismatches alone
  can raise a clear kind toward a tenth, so a lower bar would hold foods on noise; three in four because the data is
  bimodal for the large classes (wheat, gluten: most foods under 5 % or over 90 %) and a true 85 % kind stays above it
  after that noise. No model reads or decides anything and no nutrition number is touched.
- **What the gate does with it.** Only a severe criterion (severity 4 or 5) reads the rows: a criterion reads a class
  when it names the class's probe word as a line would ("wheat"; "barley" for gluten, so Wheat Allergy does not read it;
  "almond" for the tree nuts, so Peanut Allergy's unnamed nut does not). A usually-contains food is flagged
  (`DietFoodFact.Source` `consensus`); a split food is unknown (`consensus-split`) for that set; a diet of choice reads
  nothing. A row applies to a curated food by its name and FDC id (catalog ids differ between databases); a food of a
  made category with no FDC id of its own takes every row of its name (so Corn Tortillas is split on wheat, as the real
  food is, and Sugar and Apple Butter are decided by their branded statements), and is of unread contents only where no
  row of its name exists. When a food's facts have several sources, the one stored is its own data's (name, alias,
  category, statement), so a consensus that agrees with them does not take the food's word knowledge away. Rows are
  part of the food's fingerprint, so a changed file decides the food again. A consensus fact is no knowledge of a food's words:
  "soup" in an old book's "soup stock" is not a can of condensed soup. The line-move guard reads a split food as
  unknown, as the store does, so a relink, merge or undo that would move a line off it onto a clear food is held.
- **Unproven links.** A line on a curated food whose wording an applied model pick linked there (`ai:` link proposals
  not proven by a verified wording row, nor applied by a person: since `cleanup2/ck28-allergy-tier-links` a pick whose
  reviewer is a person, not the system, is confirmed) and whose every food word no curated food knows is read by its words, not as the
  food: "Protose, ½ pound." on `Fresh Coconut Meat` is not understood. The set of such links is part of the words
  signature. On the staging copy it held 49 to 134 type-recipes per type, where ck17's rule for every curated line held
  523 to 1,725.
- **Draw kinds.** A composite word (dressing, mayonnaise, margarine, sauce, catsup, gravy, mix ...) is not made clear by
  a curated food of a single-commodity category ("salad dressing" read clear for Egg Allergy); a line read by its words
  that carries a free-of marker ("Vegan Parmesan") is not understood; and the referrals of draws 18 to 21 (`BuildsOnAnother`).

The draws 18 to 21 and the price are in the build report `build/ck18-composites.md`. The stop rule is not met: each of
the four draws found four to six misses among the shown.

## Cost and cache

The whole-catalog answer of each type (its foods, its alias-only foods and the recipes their lines
keep out) is one value of `DietGateCache`, computed once and refreshed when a food, alias, nutrient
or recipe line is written, as `alcohol-context.md` describes. A name pattern costs a name probe
(the word rule's expression, `~*`, on `recipe."Ingredient"."Name"`, which the trigram index serves,
with its exceptions read in memory; ILIKE for a substring pattern), an alias probe that reads
each alias's source, the category probe for `%pork%`, and, for a type with alias-only foods, one
probe per pattern over the lines of the recipes that touch them (`EXISTS` on the alias-only foods,
no join). Since `cleanup2/ck6-prepared-diet` (staging checkpoint 3, N2: the warm ended about three minutes
after a start) the name patterns of one type are probed together, one name query and one alias query with
every expression joined, and each pattern is read in memory on the rows they return, instead of two queries
per pattern (Vegan holds about 70). The start-up warm (`DietCriteriaMatcher.WarmAsync`) computes the types
with a word or nutrient criterion and every type a restriction names, each at full severity and at severity 4
and above (the set a person's severe check reads, which was computed in line before), up to four probes at
once on their own contexts (`WarmParallelism`), so the log line "Diet gate: N catalog probes computed and
kept" counts those probes plus the drink lines. A household set asked for during the warm never gets a
partial answer: a probe that is not kept yet is computed by the first reader, and every other reader of the
same probe, the warm included, waits for it (`DietGateCache.GetAsync`; tested). The recipe page reads only the recipe's
own foods and lines and is not cached; it names a line kept out by its own text by that text.

The paragraph above is how the in-line matcher still works (tests on an in-memory database, the recipe page's scoped
probes). Since `cleanup2/ck9-diet-speed` the API never computes a probe for a household set; see the next section.

## The line index: no request probes the catalog (staging checkpoint 4, P1, P5, P23)

Since `cleanup2/ck10-diet-store` no request reads the line index or the kept probes: the gate's results are stored in
the database (next section). After staging checkpoint 6 proved the store, `cleanup2/ck11-diet-moves` removed the index
(`DietLineIndex`), the cache's peek path (`DietGateCache.PeekAsync`, `EnsureFreshAsync`, the warm of the food probes
and retained counts) and the old count (`DietGateCounts`). The build job reads lines with `DietLineRules` (the same
rules and seeded first-word check), and the golden tests compare the store with the in-line matcher only.

On the production-sized copy (843,636 live lines) the joined line probe (`LineRecipeSql`) of a type with a large
severe set ran past Npgsql's 30 s command timeout: the warm never finished, and search, plans and the prepared check
answered HTTP 400 after 43 to 236 s for Celiac, Wheat, Milk, Egg, Lactose, Vegetarian, Vegan and Paleo (P1). The read
is now split so that no user request runs a probe:

- **Lines: `DietLineIndex`**, kept in the API's memory. For every pattern criterion of every restriction type (a
  name pattern keyed by its pattern and the type its exceptions are scoped to, or a word pattern) it keeps the
  recipes with a live line whose own text names it, read by `DietCriteriaMatcher.LineNames` (the matcher's own
  reading, not a SQL translation of it); beside them the lines whose text reads as a drink (`LineCounts`) and the
  recipes on each food. A pass reads `recipe."RecipeIngredient"` in windows of 2,000 recipe ids (one bounded range
  query on the primary key each, `DietGate:Window`), and reads a line for a rule only when it holds the rule's first
  word, an ordinal check on the lower-cased line; a line with a character a match without case may read as an ASCII
  letter (the long s, the Kelvin sign, the Turkish i's) is read for every rule, so the prefilter never drops a match.
  A recipe whose lines carry the same fingerprint (foods, order and text) as the last pass read keeps its reading and
  is read only for rules newer than its reading, so a later pass costs one read of the lines plus the changed recipes.
  The reading is published as an immutable snapshot every 10 s during a pass and at its end, so a reader never waits.
- **Foods: the food probes stay SQL** (names and aliases, which the trigram indexes serve) but are read with
  `DietGateCache.PeekAsync`: the kept value, fresh, or stale while one refresh runs apart; never computed in line.
  `DietCriteriaMatcher.FoodsProbeAsync` keys them `foods-only:` (no line read). The retained alcohol of a capped
  alcohol criterion is counted on the index's drink lines (`RetainedPeekAsync`). Each count is kept with the published
  reading it was made on and is fresh only while that reading is still the published one, so the warm counts again
  after every pass, and a count a request refreshed on an earlier or part-read reading is served only while it is made
  again and holds every recipe above the recipe id that reading had read (review CK9S-1).
- **The warm: `DietGateHostedService`** (replacing the start-up `Task.Run`). At start it computes the food probe of
  every type with a pattern or nutrient criterion, at full severity and at 4 and above, the types a restriction names
  first (`WarmFoodsAsync`), then one index pass, then the retained counts. Every `DietGate:PollSeconds` (30) it runs
  again when `DietGateCache.Generation` moved (a write to a food, alias, nutrient, line, a recipe's servings or a
  measurement), when a reader met a rule the index has not read (a criterion an admin added or edited), or after
  `MaxAge` (15 min, for writes from another process), never sooner than `DietGate:MinIntervalSeconds` (60) after the
  last run. `DietGate:Warm=false` turned it off. Since `cleanup2/ck10-diet-store` the setting is `DietGate:Build`.

**The safe side while something is not read.** `HouseholdRestrictionResolver` (on a relational database, with
`DietGateCache.Shared` and `DietLineIndex.Shared`) reads only what is kept. A type whose food probe is not kept yet
makes the set `Pending`: every recipe is held (`RecipeIds` gets every recipe id) and `PreparedContentsGate` holds
every prepared meal (`diet_gate_pending`). Each rule knows the recipe id up to which it has been read; every recipe
above the lowest such id the set needs (`ReadUpTo`: every recipe before the first pass reaches it, a recipe made since
the last pass, or every recipe for a rule not read at all) is held. So before the warm ends a request answers at once
and never errors, a recipe not yet read is held for a severe restriction and never shown as fine, and a non-severe
restriction shows it flagged. One gap is accepted: a recipe already read whose line changes keeps its old reading until
the next pass (at most about `MinIntervalSeconds` plus one pass after the write), as the cached probes did before.

**Cost.** On generated data of the production copy's size and shape (843,636 lines over 122,580 recipes, every
default type's 738 rules; `DietLineIndexTests`) the first pass reads every line in about 5 s on the desktop (32
threads; the matching runs in parallel), every type's read (its line recipes, its named recipes and its alias-line
recipes) takes under 15 ms, and a pass after 1 % of the recipes changed reads only those, in about 1 s. Memory: the
recipe ids per rule, one fingerprint and the matched rule keys per recipe, the drink lines and the recipes per food,
tens of megabytes. On the server the pass adds the line read (about 70 range queries of about 12,000 rows each); the
warm's log line gives both times (operator steps).

**Results are the matcher's.** `GoldenDietGateTests` and `GoldenDietPatternTests` resolve every golden row a second time
through a warmed index (`DietLineIndexTests.AssertIndexAgreesAsync`) and require the same foods and recipes, for the
household and for the person's severe set; the production-sized test checks 300 recipes per type line by line against
`LineNames`.

**Aliases never read a measure (P5).** "wine glassful of salt" (Salt) and "Wineglass Water" (Water) were trusted
aliases (`deterministic:recheck:name-key`, `:staple`), so Sulfite Sensitivity's `%wine%` counted Salt, Water, Milk and
Olive Oil and hid 71 % of recipes. A pattern now reads an alias with every measure named after a drink or a food
blanked out (`DietMeasureWords`: wine, claret, sherry, port, liqueur, cordial, whisky, brandy, champagne and beer
glasses and spoons; tea, coffee and breakfast glasses, cups and spoons; saltspoons; one word or two, with "ful" and
plurals). A drink's cup is no measure: "claret cup", "champagne cup" and "wine cup" are punches, so such an alias
still counts for the drink (review CK9S-3, golden dg-64). The alias
re-check (`IngredientLinkService.RecheckRule`) gives no rule to an alias that holds one. A recipe line is read as
before ("a wineglassful of water" still holds its recipe for `%wine%`, the safe side). Aliases already marked keep
their mark; the gate no longer reads the measure in them.

**The count (P23).** `GET /api/DietAdmin/gate-counts` (curation admins) reads the same kept values for every type
with a criterion, at full severity and severe: foods counted, recipes by food, recipes kept out as a whole (a line's
own text, a drink line, retained alcohol, or not yet read), both together, the read-up-to id and whether the type is
pending, with the index's time, recipes, lines and rules. Only recipes that are not deleted are counted, as the SQL
count does, and `recipes` gives their total, the base of a share such as Sulfite's 71 % (review CK9S-4); the index's
own recipe count also holds the live lines of deleted recipes. It answers in seconds and needs no database scan.
`ops/diet-gate-count.sql` stays for what only it does (the crude-versus-word-rule comparison and the samples); it now
blanks measures in an alias as the gate does, and it still takes about 40 minutes on the copy, so it is run alone
(nothing else on that database) and only for a release that changes the rule itself. It cannot read the gate's
stored results: they live in the API's memory, not in the database.

## The stored results: the gate in the database (staging checkpoint 5, Q2, Q3, Q4, Q6, P23)

Checkpoint 5 showed the in-memory gate failing a second time:

- The warm took 948 to 972 s, almost all of it food probes, and it could not be timed per type (Q3).
- After the warm, refreshes of stale probes ran with no bound. Under ordinary load (an import, the API's own
  nutrition rewrite, `gate-counts` itself) they passed Npgsql's 30 s command timeout.
- A failed refresh dropped the value, so large restricted households got no recipes, plans or prepared meals for
  minutes at a time (Q2).
- Search took 1.0 to 1.6 s with no restriction and up to 11.3 s with one (Q4).

Since `cleanup2/ck10-diet-store` the results live in the database, in six tables of the `plan` schema:

- **`DietGateBuild`**: one build per rule version. The version (`DietGateStore.Version`) joins the store's own
  `diet-store/1` with the pattern, label-term, measure-word, alcohol-context and statement-reader versions. A build
  is `building`, `active` (the one requests read) or `retired`, and it records its timings and its last cycle.
- **`DietGateSet`**: one restriction set per type and reading:
  - `all`: the type's nutrient, word and name-pattern criteria, which a household's plans read;
  - `severe`: those of severity 4 and 5, which a person's search reads, stored only when that list differs.

  A request finds a set by `CriteriaKey`, the SHA-256 of its criteria as the gate reads them (ids, severities,
  patterns, nutrient, cap and the type an exception is scoped to). `Severe` says whether a criterion is of severity 4
  or 5. The row records the set's food and recipe times and counts from when it was built. `State` is `building`,
  `complete` or `superseded`: when a type's criteria change (a deploy's `DefaultRestrictionCriteria.EnsureAsync`, or
  an admin), the active build keeps the type's old set, marked `superseded`, until the set of the new criteria is
  complete, and removes it at the end of that cycle (review CK10S-2).
- **`DietFoodFact`** (`SetId`, `IngredientId`): a food the set counts (`Verdict` 1) with:
  - the criterion that decided it (the highest severity, the lowest id among equals);
  - every criterion that counts it;
  - how it was counted: `name`, `alias`, `category`, `contents`, `nutrient` or `drink-name`.

  A food a pattern matches only through an alias that does not count has `Verdict` 3. A decided food with no row is
  free.
- **`DietFoodState`** (`BuildId`, `IngredientId`): that the build decided the food, with the fingerprint of what the
  decision read. That is the name, liveness, USDA category, data type, weights, aliases with their sources, the
  criteria's nutrient rows, and the latest FDC statement's id, outcome, reader version and change time.
- **`DietRecipeFlag`** (`SetId`, `RecipeId`): a recipe the set flags, with the food and criterion that decided it.
  `Verdict` 1 (contains) gives its `Reason`:
  - 1: a line's food;
  - 2: a line's own text names a pattern read in every line;
  - 3: a line on an alias-only food, beside a line that names a pattern;
  - 4: a drink line on a food not counted;
  - 5: retained alcohol over the cap.

  `Verdict` 2 (unknown) gives 6 (no live ingredient line) or 7 (a line on a food the build has not decided). A
  decided recipe with no row is free.
- **`DietRecipeState`** (`BuildId`, `RecipeId`): that the build decided the recipe, with the fingerprint of its live
  lines (food, order, text, amount, unit, kind, retention) and its servings.

**The build job.** `DietGateStoreBuilder`, run by `DietGateHostedService`, brings the current version up to date in
one cycle:

1. It reads the food catalog once: foods, aliases, the criteria's nutrient rows and the latest statements. It loads a
   statement's text only for a food it decides.
2. It decides every food whose fingerprint changed, and every food for a set not yet built, with `DietFoodReader`.
   The reader reads as the matcher's food probe (`DietCriteriaMatcher.ProbeAsync`) does, in memory:
   - a name by `DietPatternRule.IsMatch`;
   - an alias by `IsAliasMatch`, with its measures blanked;
   - the USDA category;
   - the statement by `PreparedContentsGate.RestrictedNames`;
   - a nutrient above 0.5 g per 100 g, and a drink name.

   Each food is decided from its own data only, so a batch of changed foods is decided as the whole catalog would
   decide them.
3. It reads every live line in windows of 2,000 recipe ids. Each changed recipe's lines are read with the line
   rules (`DietLineRules`, the seeded first-word check); since `cleanup2/ck11-diet-moves` only the recipes it decides.
4. Per set, it decides every recipe whose lines or servings changed, every recipe on a changed food, and every recipe
   for a set not yet built. It counts retained alcohol for those recipes only (`RecipeAlcoholAsync` with a scope).
   It writes 5,000 recipes per transaction, so a recipe's flags and state are replaced together, with `COPY` on
   Postgres. A recipe is changed when its stored state is missing or its fingerprint differs from the stored one, read
   from `DietRecipeState` window by window, so a state another process removed is decided again.
   The fingerprints of the foods decided in the cycle are stored only after their recipes are (review CK10S-1). A
   cycle that fails between the two keeps the old fingerprints, so the next cycle, in this process or after a
   restart, sees those foods as changed again and decides their recipes.
5. A new rule version creates a new build beside the active one. Requests keep reading the active build until the new
   one is complete. The old build is then retired, and its rows are removed set by set.

The job keeps the food and recipe fingerprints and the sets' food facts in memory between cycles; since
`cleanup2/ck11-diet-moves` it no longer keeps a reading of every recipe (R9). After a restart it reloads them from the
stored rows, re-reads the catalog and the lines, and decides nothing that did not change. That whole cycle is the
sweep. Between sweeps a cycle over the changes (`RunChangesAsync`, next section) reads only what a writer made
undecided.

When the job runs (since `cleanup2/ck11-diet-moves`):

- a whole cycle at start and every `DietGate:SweepSeconds` (900; was 300) as a backstop for a write made with the
  triggers disabled (`session_replication_role = replica`, a restore); every table the gate reads has its trigger, a
  measurement's category, factor and container mark included;
- a cycle over the changes within `DietGate:PollSeconds` (15) of a write to what the gate reads, by this process (the
  `DietGateCacheInvalidator` generation) or by any other (a committed row of the write log, `plan."DietGateWrite"`,
  written by the triggers in the writer's transaction);
- never sooner than `DietGate:MinIntervalSeconds` (20) after the last cycle.

On Postgres one API process builds at a time (`pg_try_advisory_lock`). A failed cycle is logged and noted on the
build (`Note`), and the job reloads its memory from the stored rows; nothing stored is lost. Each cycle logs one line:
`Diet gate build B (version) state: S sets; foods F of N decided in x s; recipes R of M decided in y s; cycle z s`.
Each set built logs its own line with its food and recipe times. `DietGate:Build=false` turns the job off, and
requests then read what is stored; the process then only trims the write log every `DietGate:SweepSeconds` of the rows
older than `DietGate:WriteLogKeepSeconds` (3600, at least 60), so a log no build reads does not grow without end
(`DietGateStoreBuilder.TrimWritesAsync`). A process that builds empties the log itself, so the trim never takes a row a
running build has not read yet unless that build has been down for longer than the age kept.

**What a request reads.** No request runs a pattern, a probe or a build, waits on one, or loses a value because a
cycle failed:

- `HouseholdRestrictionResolver` reads the active build's id and the set ids of the household's types
  (`DietGateStore.SetsAsync`, two small indexed queries). Its `IngredientIds` and `RecipeIds` hold only the foods the
  restrictions name directly.
- Search, "Surprise me", plan generation and shuffle filter recipes with `DietGateStore.WithoutHeld`: one
  `NOT EXISTS` on `DietRecipeFlag` by (`SetId`, `RecipeId`), plus `EXISTS` on `DietRecipeState`: a recipe the active
  build has not decided is held by every set (review CK10S-3).
- A save that writes a recipe's line or servings removes that recipe's `DietRecipeState` rows in the same save
  (`DietRecipeStateClearer`, an EF save interceptor registered in the API and in `Nom.Import`). The edited recipe is
  then held by every set until the build has decided it again, instead of being read with the decision made on its
  old lines. Since `cleanup2/ck11-diet-moves` every other writer does the same in the database itself (next section).
- The food-group top-up and the prepared pool filter foods the same way on `DietFoodFact` and `DietFoodState`; a food
  the build has not decided is held by every set, as a recipe is (since `cleanup2/ck11-diet-moves`; before, only by a
  set that holds unknowns).
- The prepared check and the verification lane load the facts of the meals and of their statements' foods
  (`RestrictedIngredientSet.LoadFoodsAsync`).
- The recipe page reads the facts of the recipe's own foods (`DietGateStore.PageAsync`).
- `gate-counts` groups the stored rows.

**Unknown is held for a severe set, and counted (Q6).** These are unknown:

- a recipe with no live ingredient line;
- a recipe the build has not decided yet (made since the last cycle, or its lines written since), which every set
  holds, severe or not;
- a recipe with a line on a food the build has not decided;
- a recipe with a line on a food of unknown contents (since `cleanup2/ck16-diet-store-moves`: a wording food the link
  re-check took lines back to although the take-back would lower a flag, see "Catalog-wide writes");
- a prepared meal the build has not decided.

A set holds unknowns when one of its criteria is of severity 4 or 5, or when a household member holds the type at
severity 4 or 5. Such a set keeps them out of search, plans and prepared meals (`diet_gate_pending`), and the recipe
page names them "Ingredients not known". A diet of severity 3 holds what contains its foods and shows what it cannot
read. A type with no severe criterion whose criteria changed reads its previous set until the new one is built, so a
deploy or an admin edit never empties the gate for a diet of choice. A severe type whose criteria changed (an admin's
edit, a renamed type or nutrient) is held, as a type with no set is, until the set of its new criteria is built: the
previous set never read what the new criteria restrict (lead answer to CK19SM-3, wave 31). A type with no set at all (no build yet, or a type the build has never decided) holds every
recipe, and the recipe page names it "Not checked yet". `gate-counts` gives, per set, `recipesUnknown` and the flags
among decided recipes, `recipesNotDecided` (held by every set) and `recipesHeldOnlyForUnknown`: the price of the safe
side.

These are not unknown:

- a line on an uncurated wording food, which is a decided food like any other (the line's own text is read for it as
  before);
- a recipe whose lines leave out the restricted food (Macaroni and Cheese with no pasta line), which is decided by its
  lines. The title is not read.

**Budgets.** `DietGateStorePostgresTests` runs against a throwaway `postgres:16` made from `db/schema.sql` and
`db/seed.sql`, with `NOM_DIET_STORE_PG` set; otherwise it is reported skipped. Its data is generated: 88,000 foods
(44,000 aliases, 2,000 read statements), 122,000 recipes (26 with no line), 850,000 lines and 94 restriction types (102
sets, more than production's 79).

| Measure (desktop, `postgres:16` with `shared_buffers=1GB`) | Budget | Measured |
|---|---|---|
| First build (all foods and recipes, 102 sets) | 20 min | 46 to 55 s (foods 18 to 22 s, recipes 28 to 34 s) |
| Slowest set to build (Halal, `all`) | per-type time logged | foods 2.5 to 3.0 s, recipes 0.1 s |
| Rows stored | — | 822,451 food facts, 4,030,767 recipe flags (flags table with indexes 422 MB) |
| Cycle after a restart, nothing changed | — | 6.6 to 8.8 s, nothing decided |
| Cycle after one food changed | within a minute (with the 15 s poll) | 1.8 to 3.0 s, 1 food and its 10 recipes decided |
| `gate-counts` | seconds | 0.7 to 0.8 s |
| `ops/diet-gate-count.sql` (default) | seconds | 1.8 s |
| Search, any one restriction ("chicken" or empty query, 94 types) | under 1 s | slowest 468 ms |
| Search without a restriction | — | "chicken" 163 ms, empty query 342 ms |
| Search with a restriction, median over types | no slower than without | "chicken" 163 ms, empty 386 ms (worst type 115 ms above the unrestricted empty query) |
| Gate's part of a shuffle (household set, 30-recipe draw, top-up foods), 94 types | under 1 s | slowest 109 ms |

The search figures include a fix outside the gate. Search used to page with split-query includes, and each split
query ran the ranked, paged subquery over every recipe again (about 290 ms each on this data, about 2 s for an empty
query). That is why checkpoint 5 measured search at 1.0 to 1.6 s with no restriction at all (Q4). Search now picks
the page's ids in one query and loads the includes for those ids only.

**The results equal the in-line matcher's on every golden diet row.** `GoldenDietGateTests` and
`GoldenDietPatternTests` build the store on each row's database. They compare the recipes and foods the store lets
through with the matcher's, for the household and for the severe person (`DietGateStoreTests.AssertStoreAgreesAsync`).
The recipe page and the severe conflicts of `diet-gate.tsv` are then read from the store. `DietGateStoreTests` also
checks `DietFoodReader` against `ProbeAsync` for every default type in both readings. It uses a generated catalog of
names, USDA descriptions, trusted and untrusted aliases, alcohol figures, categories and statements.

**The count (P23).** `GET /api/DietAdmin/gate-counts` reads the stored rows. Per set it gives the foods, the recipes
by food, by text, unknown, not decided, held and held only for unknowns, and the live recipe total. `GET
/api/DietAdmin/gate-build` gives the builds with their timings and every set's food and recipe seconds (Q3).
`ops/diet-gate-count.sql` reads the same rows by default, in seconds. The crude-versus-word-rule audit it ran before
still runs with `-v audit=1` (about 40 minutes, alone, and only for a release that changes the rule).

## Every writer, every process (staging checkpoint 6, R12, R9; `cleanup2/ck11-diet-moves`)

Checkpoint 6 found the raw-SQL line writers (the rebuild, its undo and re-apply, the order-only pass, the re-check sets,
the relink undo, `Nom.Import`) never clearing `DietRecipeState`: the EF save interceptor never saw them, so moved
recipes were served from their old state, unheld, for up to 159 s (300 s bound), 17 of them with changed flags (8 that
gained Soy Allergy).

**Held, not stale, in the writer's own transaction.** `db/custom-objects.sql` carries statement-level triggers
(transition tables) on every table the gate reads, and `db/schema.sql` carries them by `sync-from-model.sh` (pgdiff
now diffs standalone sequences, functions and triggers, so `apply.sh` and `--check` carry them too):

| Table | Writes | Made undecided |
|---|---|---|
| `recipe."RecipeIngredient"` | insert, delete; an update that changes a line's food, order, text, amount, unit, kind, retention or liveness (a `LastModifiedDate`-only update does not) | the line's recipe (`DietRecipeState`) |
| `recipe."Recipe"` | an update of `Servings`, `RecipeServings`, `IsDeleted`, or the title and source a book recipe is read by (`Name`, `SourceUrl`, `ScrapedAtUtc`), or its book (`SourceAttribution`, which the consommé hold compares with the books that clarify their consommé with egg white: review ck17dpr-2) | the recipe |
| `recipe."RecipeStep"` | insert, delete; an update of a step's text, number or liveness, on a recipe with a scrape time (a book recipe's method is read, `DietRecipeText`), and on every recipe while `diet-second-reader-gate` or `diet-allergy-tier` is on (both read every recipe's method: the reader text's fingerprint, and the tier's completeness; since the review of `cleanup2/ck26-allergy-tier`) | the recipe |
| `recipe."Ingredient"` | delete; an update of name, liveness, USDA category or data type, or a weight | the food (`DietFoodState`); every recipe with a line on it is held through the write log (since `cleanup2/ck16-diet-store-moves`, see "Catalog-wide writes") |
| `recipe."IngredientAlias"` | insert, update, delete | the food; its recipes held through the write log |
| `nutrient."IngredientNutrient"` | a row of a nutrient some criterion reads | the food; its recipes held through the write log |
| `recipe."IngredientContents"` | a statement of no household | the food; its recipes held through the write log |
| `plan."RestrictionCriterion"` | insert, update, delete | nothing (a log row, so the job sees the criteria) |
| `measurement."Measurement"` | delete; an update of category, factor, container mark or liveness | every recipe with a line in that unit (retained alcohol weighs drinks by it) |
| `recipe."IngredientWording"` (since `cleanup2/ck19-store-moves`) | insert, delete; an update of a row's wording, verdict, food, category, head or liveness | every recipe with a line on a food whose name, lower-cased, is the wording (a category row is read on those lines), and every recipe on the row's food when an applied model pick links that food (a food row proves the pick); held through the write log |
| `curation."FoodCatalogProposal"` (since `cleanup2/ck19-store-moves`) | an applied `ai:` link pick inserted, deleted, or changed in field, status, source, wording, food or liveness | every recipe on the picked food (the unproven links the reading reads by their words); held through the write log |
| `nutrient."Nutrient"`, `reference."Reference"` (since `cleanup2/ck19-store-moves`) | update, delete | nothing (a log row, as for a criterion: a nutrient's and a type's name are part of the criteria a set is keyed by) |

Every trigger also logs what it touched in `plan."DietGateWrite"` (a recipe id, a food id, or neither for a criterion
or a new food), the write log every process's build job polls. A log row is a row of the writer's own transaction, so
the job sees it exactly when the write commits; a rolled-back write takes its clearing and its log rows with it. (The
first version moved a sequence instead; a sequence moves when the statement runs, not when it commits, so a poll could
read the count of a write still open, run its cycle before the commit, and then see no reason to run again until the
sweep, review CK11-DM-1.) The EF interceptor stays (it is what the in-memory tests see). Requests hold an
undecided recipe or food for every set, so a moved recipe is held from the writer's commit until the next cycle.

**The cycle over the changes.** `DietGateStoreBuilder.RunChangesAsync` first reads the committed rows of the write log
(at most `WriteBatch`, 100,000), then the foods and recipes the active build has no state for, the logged foods and
recipes, and the recipes with a line on those foods; it loads the catalog for those foods and the foods of those
recipes only (`DietFoodCatalog.LoadAsync` with `foodIds`), reads the lines of those recipes only, decides each whose
fingerprint moved or that has no state, and at the end removes the log rows it read. It falls back to a whole cycle
when the build or a set is not complete or a type's criteria changed; a whole cycle consumes the log the same way. A
write that commits while a cycle runs keeps its log row, so the next poll runs again: a recipe whose state the cycle
built from the lines before that commit is decided again then (its fingerprint moved although it has a state), and a
recipe the commit left undecided is held until then.

**No verdict from older lines (since `cleanup2/ck12-links-small`).** Before, a recipe whose state the cycle built from
the lines before such a commit was served from that verdict until the next poll (15 to 35 s). Now each log row carries
the writer's transaction (`Tx xid8 DEFAULT pg_current_xact_id()`), and the cycle takes a snapshot
(`pg_current_snapshot()`) before it reads the lines. In the transaction that stores a chunk's states, after the insert,
one statement removes again the state and the flags of every recipe of the chunk with a log row whose transaction that
snapshot could not see (`pg_visible_in_snapshot`): a write that committed between the reading and the storing. Such a
recipe stays undecided, so every set holds it, and the next cycle decides it from the new lines; the cycle line counts
them (`N written while read left for the next cycle`).

That statement sees only committed log rows. A writer whose transaction is still open when the chunk is stored (its
trigger ran before the store, found no state row to remove, and its log row is not committed yet; a long batch apply
is the usual case) commits after it, and nothing it ran can see the new state row (review ck12ls-r1). So each stored
state also carries `ReadXmin`, the xmin of the cycle's snapshot (the oldest transaction still running when it began to
read the lines), and requests read a state only while no log row for its recipe has a `Tx` at or above it
(`DietGateStore.Standing`, used by `WithoutHeld`, the page reading and the counts): from the writer's commit, when its
log row becomes visible, the recipe is held as undecided, and the next cycle decides it and removes the row. Before
that commit the stored verdict agrees with every committed line. The test is conservative (a transaction at or above
the xmin may have committed before the snapshot), which can only hold a recipe until the next cycle. No lock is taken:
a writer never waits for the build, and the build never waits for a writer. In-memory contexts (the tests) compare the
log row ids seen before the reading instead of a snapshot and store no `ReadXmin`.

**Memory (R9).** The API held 1.1 to 1.9 GiB after the build and logged `High memory usage detected` up to 38 times a
minute. Two causes: the build job kept a reading of every recipe (its rules, drink lines with their text, foods) in
memory between cycles, and every cycle (every ~31 s while the API wrote anything) loaded the whole food catalog and every
line again. Now the job keeps no recipe reading, reads only the recipes it decides, and a cycle over one change reads a
few hundred rows; the whole catalog is read at start and once per sweep. The memory warning of
`ContainerSecurityMiddleware` was logged on every request while the managed heap was above 500 MB; it is now logged at
most once a minute.

**Measured** (`DietGateStorePostgresTests`, the generated production-sized data on a throwaway `postgres:16` made from
this branch's `db/schema.sql`):

| Measure | Before (ck10) | Now |
|---|---|---|
| First build, 102 sets (the larger pattern sets of ck10-diet-coverage) | 46 to 55 s on ck10's sets | 128.5 s (foods 69.6, recipes 58.7) |
| Whole cycle after a restart, nothing changed | 6.6 to 8.8 s (every recipe re-read by the matcher) | 2.8 s |
| Whole cycle, nothing changed | — | 3.9 s |
| One food changed (whole cycle) | 1.8 to 3.0 s | 1.9 s |
| Cycle over the changes: 8 raw-SQL writes (order, insert, delete, servings, rename, alias) | — | 0.21 s, 2 foods and 18 recipes, 122 foods read |
| Cycle over one line change, five times | — | 0.11 to 0.14 s; managed heap 259 -> 260 MiB |
| Raw update of 200,086 lines' order, with and without the triggers | — | 3.26 s against 2.98 s |
| Raw update of their `LastModifiedDate` only (nothing cleared) | — | 4.35 s against 3.45 s |

The sweep stays as a backstop only (every table the gate reads has a trigger, the measurement table since review
CK11-DM-4); at 900 s it reads the catalog four times an hour instead of twelve (and instead of every ~31 s while the
API wrote). 900 s is the right interval: the sweep now catches only a write made with the triggers off, and raising it
further gains little, since a whole cycle with nothing changed costs about 3 s.

## Catalog-wide writes (staging checkpoint 7, S2, S6; `cleanup2/ck16-diet-store-moves`)

Checkpoint 7 measured the cycle over the changes after each catalog-wide write (the admission, its undo and re-apply, the
prepared contents, the alcohol re-check set with its 92 new foods and 245 alias rows, the w01 unload): `recipes 116639 of
122580 decided in 315.9 s` where a whole cycle decides `122103 ... in 66.7 s`, so 58 to 95 % of recipes were held for
every restricted household for 4 to 6 minutes after each write (never stale). Two causes, both fixed:

- **One by one.** The cycle over the changes read its recipes one at a time; the whole cycle reads them on every core
  (`Parallel.For`). The API ran at about 500 % CPU during the build, which is the factor of five. The cycle over the
  changes now reads on every core too (`ReadScope`), and above `DietGateStoreBuilder.LargeScope` (5,000) recipes it reads
  every line in windows of recipe ids as the whole cycle does (`windowed` in the report and `(read in windows)` in the
  cycle line), so its cost is about a whole cycle's whatever the scope.
- **Recipes read again for a food whose decision did not move.** A write to a food (`DietGateClearFoods`: a rename, an
  alias, a criterion nutrient, a statement, a category, a weight) removed the state of every recipe with a line on it.
  Now it removes the food's state and logs the food and, for each recipe with a line on it, a row with both ids
  (`plan."DietGateWrite"` with `RecipeId` and `IngredientId`); the recipe's state stays. `DietGateStore.Standing` holds
  such a recipe from the write's commit, as it holds any logged recipe, so nothing is served from the food's old facts.
  The cycle decides the food first; only when its decision moved for some set (a fact changed, or for the first time),
  or what weighs a drink's retained alcohol moved (the capped nutrient, a weight, its name, category or liveness), are
  its recipes read again (`FoodsMoved`). Otherwise the cycle removes the log rows and the recipes stand again unread
  (`RecipesConfirmed`, `N held by a food write released unread` in the cycle line). Which catalog writes change a diet
  fact is measured by that line on every cycle, not assumed: the admission's 12,341 foods (energy check, categories,
  descriptions) are expected to move few facts; the prepared contents and the re-check sets' new aliases move some.

The cycle line now reads: `changes cycle: N sets; foods F of T decided in X s, M moved a decision; recipes R of T decided
in Y s (read in windows), C held by a food write released unread, L written while read left for the next cycle`.

**Measured** (`DietGateStorePostgresTests.A_catalog_wide_food_write_is_decided_within_a_whole_cycles_time_and_one_that_moves_no_decision_releases_its_recipes_unread`,
the production-sized generated data): 12,000 foods carrying more than 90 % of the recipes are given an alias no pattern
reads (every recipe on them held at the commit, released unread by the next cycle, faster than a whole cycle), then
renamed with " wheat" (every recipe on them decided again, windowed, no slower than 1.2 times a whole cycle that decides
every food and recipe, plus 5 s). The test could not run in the build of this branch (no Postgres was available to the
builder); the operator runs it (operator steps below). Expected on staging: the admission apply, its undo and the
re-apply each decided within about 2 minutes (a whole cycle's 124.5 s at most; far less where few facts move), and the
alcohol set's alias rows within about 1 minute.

**Shuffle with a restriction (S6).** The per-type round measured a shuffle median of 0.445 s with a restriction against
0.10 s without (checkpoint 6: 0.120 s), Walnut Allergy once 1.07 s while the nutrition sweep rewrote labels. A shuffle
runs one random draw per (recipe type, meal type) pool, and a second when the meal-affine draw is short; with a
restriction each draw also evaluates the gate over every visible recipe (`ORDER BY random()` must see the whole filtered
set): the anti-join on the set's flags, the semi-join on `DietRecipeState` with, since `cleanup2/ck12-links-small`, the
anti-join on the write log inside it (`Standing`), and for a severe type the curated-only test over every line. Searches
pay this once per call, a shuffle once per pool (six to twelve times), which is why search stayed at its old median and
shuffle did not. A restricted pool is also smaller, so the second, fallback draw runs more often. Not changed here: the
cost could not be measured on this branch (no Postgres), and every cheaper form found either serves a verdict read
before the request's own snapshot (a list of held recipes read once per shuffle) or changes which recipes a shuffle
draws. `DietGateStorePostgresTests.A_whole_shuffle_with_any_one_restriction_answers_under_a_second` measures the whole
shuffle per type against one without a restriction; if it fails, the next step is one query that draws every pool's
candidates at once.

**A food of unknown contents (S15).** A food whose contents a rule marked not known (an alias of its own name with the
context `deterministic:recheck:contents-unknown`, written by the link re-check) is decided `Unknown` for every set whose
criteria do not count it; a recipe with a line on it is unknown (`UnknownFood`), held by every set that holds unknowns
(a severe type, or a member at severity 4 or 5) and shown by a diet of choice, and the food-group top-up holds the food
for such a set too. The move guard reads the mark the same way (`LineMoveDietGuard`): a move off such a food to one
that does not flag a type is a lowering move and is held, by an undo too unless the operator chose `restoreLowered`.

## Every table the reading reads (staging checkpoint 8, T7, T6; `cleanup2/ck19-store-moves`)

**T7.** Since `cleanup2/ck17-words` the reading reads the verified wording table (category rows), and since
`cleanup2/ck18-composites` the applied model picks (the unproven links); neither had a trigger. A wording write changed
the reading of thousands of recipes and held none: after the w02 unload 1,212 recipes that gained a severe flag or hold
were served their earlier clear verdict for up to 1 min 51 s, until the whole cycle the new words signature forced had
read them. Now `plan."DietGateWordingsWritten"` and `plan."DietGateProposalsWritten"` hold, in the writer's transaction,
every recipe whose reading the write can change (table above), through the write log (`plan."DietGateHoldRecipes"`: a
log row per recipe, no state removed), and a write to a nutrient's or a type's name logs a row as a criterion does.
The reading reads a nutrient's or a type's name only through a criterion that names it (`DietCriteriaMatcher.CriteriaAsync`),
and that name is part of the set's `CriteriaKey`, so a rename is a change of criteria, as an admin's edit of a criterion
is: a type with no severe criterion reads its previous set until the set of the new key is built (review CK10S-2),
and a severe type holds every recipe until then (lead answer to CK19SM-3, wave 31). The
branded consensus is a file, not a table: it reaches the reading through the build's version. The wording rejections
are not read by the reading.

**Measured at staging checkpoint 10 (v0.3.135):** the w02 load took about 1.4 s and held about 5.5 % of recipes (6,790
of 122,580) for 2 to 4 minutes, until the cycle that read every recipe again decided them; the load's `recipesHeld` (97)
counts the writer's own holds only, not the recipes its trigger's name part holds (V1). The 17
`DietGateStorePostgresTests` take about 50 minutes on a throwaway `postgres:16`. The read-only role needs
`GRANT SELECT ON plan."RecipeDietReading"` and `GRANT SELECT ON plan."RecipeDietJudgedHold"` beside `ro-grant.sql`,
whose `plan."Diet%"` loop misses both.

**A wording batch write (staging checkpoint 9, U1 and U11; `cleanup2/ck23-store-undo`).** The trigger held every recipe
with a line on any food of a written row that carries an applied model pick (Salt, Sugar, Flour, Eggs ...), once per
statement: the w02 load held 100,187 of 122,580 recipes for about two minutes and took 26.6 s, and the w01 unload with its
lines (232 rows, one save of one statement per row, each inserting the recipes of its food again) ran past the 30 s
command timeout, so nothing of it was written. What a food row changes is narrower: it proves (or, taken out, unproves)
the applied picks of its food whose wording key is the row's wording (`DietGateStoreBuilder.UnprovenAsync`), and that
changes the reading only of the lines on that food whose text names the pick's wording (`OnUnprovenLink`). The trigger
cannot read a line's wording as the reading does, so the writer does: `DietGateWordingHolds.HoldAsync` holds exactly those
recipes in the writer's transaction and sets the transaction-local `nom.diet_wording_holds = writer`, and
`DietGateWordingsWritten` then leaves its food part out. A writer that does not (raw SQL, another process) still holds
every recipe on the picked food, as before. The trigger now also reads only what the reading reads: the name part only for
a live category row (before or after the write), the food part only for a live food row, and its name lookup uses the
trigram index (`ILIKE`, then `lower(Name) =`) instead of lowering every food's name. The load, unload and retract use the
precise holds; a load and an unload write in batches of `VerifiedWordingService.Chunk` (50) rows, each in its own
transaction with its own journal time and, for an unload with lines, that batch's lines; a failed batch writes nothing.
An unload then answers `completed: false` with the `error`, and the same call again goes on with the rows still in the
batch; a load raises the error (the lanes that load through it see it as before), and the same load again finds the
batches it wrote unchanged and writes the rest. On the generated production-sized data with 20,000
more recipes, 80,000 lines on eight picked staples (`DietGateStorePostgresTests.A_wording_batch_of_staging_size_...`): before the change the
load took 31.3 s and the unload with lines failed with staging's `Timeout during reading attempt`; with it the load takes
8.4 s, the unload with lines 30.1 s in five batches, the reload 6.6 s, the unload holds 2,732 recipes instead of all
20,000 on the batch's foods, every one of the 2,320 recipes whose stored flags the unload changed was held from its
commit, and the round trip (load, relink, re-check marks on ten rows, unload with lines, reload, relink) ends
byte-identical in lines, foods, aliases, proposals, wording rows and stored flags, with no move held by a mark (T14).

The list of tables is no longer written by hand. `DietGateWritersTests.Every_table_the_gate_reads_has_a_trigger_for_every_write_that_makes_what_it_touched_undecided`
runs a whole cycle and a cycle over the changes of the build job on a kitchen that reaches every part of the reading,
takes every table its queries root at (an EF query expression interceptor, mapped to tables by the Postgres model), and
fails when one of them has no trigger for an insert, an update or a delete in `db/custom-objects.sql` or `db/schema.sql`.
The writes that need none are listed with their reason (a new recipe, unit, nutrient or type is undecided or unread
until something refers to it; a recipe is deleted with its lines).

**The release count.** The cycle after a write of more than `WriteBatch` log rows read the rest in the next cycle and
counted them as `held by a food write released unread` although that cycle's predecessor had already decided those
recipes (`86747 ... released unread` after the admission). The count now takes only the recipes the rows held when the
cycle began: no state, or a state whose reading could not see the row's transaction (`Standing`).

**T6.** The first shuffle after the first build switched took 18.7 s and every later one under a second. The build wrote
its rows by COPY faster than autovacuum's analyze follows, so the first requests were planned on the statistics of
nearly empty tables. The cycle that switches a build now readies it first (`WarmAsync`): it analyzes the store's tables
and reads the build's states and every set's flags once by the indexes a request uses; the cycle line says `(readied
for requests in N s before the switch)` and the report carries `WarmSeconds`.
`DietGateStorePostgresTests.The_first_shuffle_after_a_new_build_switches_answers_under_a_second` empties the store and
its statistics, builds, and times the first shuffle with a restriction.

## The second reader in the stored gate (plan item ck21, `cleanup2/ck21-approved-pool`)

Households see only the public pool (`RecipeVisibilityExtensions.VisibleTo`: public, Approved, no verbatim source
prose, not withheld): on the staging copy 21,920 of 116,557 live recipes. Every earlier draw and price figure was taken
over all live recipes; the figures for the pool people see are in the build report `build/ck21-approved-pool.md`.

**The setting.** The platform feature `diet-second-reader-gate` (`DietSecondGate.FeatureKey`, off by default). While it
is on, a recipe the rules find clear for a severe set of one of the second reader's eleven types
(`OllamaDietSecondReader.Types`; `SetState.SecondIndex`) is shown only when both models of the pair
(`DietSecondGate.Pair`: mistral-small:24b and phi4) have a stored reading of it under the reader's current prompt
signature and the recipe's current text, and both call it clearly free of that type. Otherwise the set holds it as
unknown:

- `DietFlagReason.SecondUnread` (13), "Not yet read by the second reader": a model of the pair has no current reading
  (none, another prompt, other text, or an unreadable reply);
- `DietFlagReason.SecondReader` (14), "Not clearly free to the second reader": a current reading says contains or may.

The readers never clear what the rules hold: the rule reasons are decided first. A diet of choice, a severe type the
reader does not read (Corn, Mustard, a single-nut type) and the recipe page's other reasons are unchanged. With the
setting off the build reads no reading and every flag and recipe fingerprint is what it was
(`DietSecondGateTests.With_the_setting_off_...`).

**The readings** live in `plan."RecipeDietReading"` (`RecipeDietReadingEntity`, key recipe and model): the model, the
prompt signature, the text signature, the store version (`diet-second-gate/1`), readable or not, whole or not, one letter
per type (`c`, `m`, `f`) and the reply as JSON. The text signature (`DietSecondGate.TextSignature`) is taken over the
title, every live line in order (its text, or its food's name) and the method, with all white space folded, so the
build job (which reads the method as one string), the lane (step by step) and the auto-approval (from the loaded
entity) sign alike. Only the shadow lane writes a row (below); nothing in a reading is a nutrition number.

**How the build reads them.** While the setting is on, each cycle loads the pair's readings (all of them in a whole or a
windowed cycle, those of its scope in a cycle over the changes) and folds the pair's summary into the recipe's
fingerprint (`Print(..., second)`), so a new or changed reading moves the fingerprint and the recipe is decided again.
The setting itself is read every cycle; a change of it makes the cycle over the changes a whole cycle (every recipe's
fingerprint moves). `DietGateStore.Version` carries `DietSecondGate.StoreEntry` (the rule's version and a hash of the
prompt signature and the pair), so a new rule, prompt or pair builds a new build beside the active one; the version
column was widened to 1,023 characters for it (the version was already 249 characters).

**Triggers** (`db/custom-objects.sql`, carried into `db/schema.sql`):

| Table | Writes | Made undecided |
|---|---|---|
| `plan."RecipeDietReading"` | insert, delete; an update of a row's prompt or text signature, readability or letters, only while the setting is on | the recipe, held through the write log (`DietGateHoldRecipes`) |
| `auth."PlatformFeature"` | insert, update, delete of the `diet-second-reader-gate` row (its key, on/off or liveness) | nothing (a log row, as for a criterion, so the job runs its next cycle) |

A method rewritten on a web recipe (no step trigger for a recipe without a scrape time) makes its reading stale: the
whole cycle of the next sweep (`DietGate:SweepSeconds`, 900) reads the new text signature and holds the recipe as not
yet read until the lane reads it again. `gate-counts` gives `recipesNotReadBySecondReader` and
`recipesHeldBySecondReader` per set.

**The shadow lane** (`DietSecondReaderLaneService`, run by `DietSecondReaderHostedService`, lane `diet-second-reader`):
off unless `DietSecondReader:Enabled=true`, and held by its own switch `ai-pause-diet-second-reader`, quiet hours and the
host breaker (`AiLaneGate`), the switch and the quiet hours read again before each reading. Since plan item ck23 (U4) it
is **not held by `ai-pause-all`**: it only reads and stores readings in `plan."RecipeDietReading"` and never writes to a
recipe, a line or a food, so it is no writing lane (`AiLanes.ReadingLanes`; the Pipeline status shows
`heldByPauseAll: false` for it). `ai-pause-all` stays the switch that holds every lane that writes; an operator lets the
reader run with `ai-pause-all` on by leaving `ai-pause-diet-second-reader` off, and stops it with that switch alone. It reads the approved pool first, then the recipes
waiting for approval that nothing but the reading keeps waiting (`ApprovableAsync`: the sweep's candidates under the
configured `Curation:AutoApprove` options that pass its policy and vetting and that `DietApprovalHolds` holds for no other
reason; a recipe waiting for an unmeasured line or held as unknown is read once it is understood), each with both models, one call per recipe and model at
the measured prompt (version 1, unchanged, so ck20's figures hold for it), and stores each reading as it comes, with a
`curation."LaneDecision"` row (mode shadow, `Writes` false) as its journal. It never reads a recipe again while its text,
the prompt and the model are unchanged, so a stopped lane resumes where it was; an unreadable reply (no reply in the
HttpClient's 300 s, a reply missing a type, a request the host refuses with a 4xx status) is stored as unreadable, holds
the recipe, and is read again after `DietSecondReader:RetryUnreadableHours` (24). A host fault (the host marked down, no
connection, a 5xx status) is not a reply: the pass stops with the fault, stores nothing for that recipe and backs off
five minutes, so an outage leaves no recipe unread for a day. **Batches by model** (ck23, U4): the production model host holds one model at a time (ck22: in 1,270 `/api/ps` samples two
models were never loaded at once), so a pass takes the next `DietSecondReader:BatchSize` (100, at most 1,000) recipes of
the scope that a model must read and reads the whole batch with mistral-small, then the same batch with phi4: one model
load a batch instead of one a recipe (about 52,000 swaps over the pool before). Each reading is stored as it comes, so a
pass stopped between the models (a pause, quiet hours, a restart) resumes with phi4 on the recipes mistral-small has read.
`DietSecondReader:PauseSeconds` (5), `DietSecondReader:IdleMinutes` (60). The host is `DietSecondReader:OllamaUrl`, else
`Ai:BatchOllamaUrl`, else `Ai:OllamaUrl`. `GET /api/DietAdmin/second-reader` gives the scope (approved, waiting as above), the
recipes read by the pair, per model the current, stale and unreadable readings, the recipes left, the readings of the last
24 hours and the latest, and the hours of model time left at each model's mean seconds over its latest 500 timed readings
(an imported reading without a time does not count; ck20's 22.1 s and 13.1 s until a model has 20). **The scope** counts only
recipes a household can see or that wait for approval: live (a retired recipe is deleted), of no source an admin withheld,
and of no source whose rights class is `forbidden` (`DietSecondReaderLaneService.InScope`); on checkpoint 9's copy the
endpoint counted 22,934 approved recipes where 21,920 were the pool, the difference being the forbidden hosts' recipes not
yet retired. The only types that take the reader are this lane and `DietSecondGate` (its prompt signature and type order); the
IL test of `GoldenDietSecondReaderTests` holds that only the lane builds one.

**Approval follows understanding** (`DietApprovalHolds`, read by `RecipeAutoCurationService`): a recipe the auto-approval
policy and vetting pass still waits, counted in the sweep's refusals by reason, while

- the active build has not decided it, or builds a severe set (a set being built has decided nothing, and requests of
  its type hold every recipe until it is complete) (`not yet decided by the diet check`),
- a severe set holds it as unknown by its rules (`held as unknown by a severe diet type`; the second reader's own holds
  do not count: the recipe is understood and stays held for that type only), or
- the pair has not read its current text (`not yet read by the second reader`).

`Curation:AutoApprove:RequireDietUnderstood` and `Curation:AutoApprove:RequireSecondReading` (both true) turn either off.
`GET /api/Pipeline/auto-approve/waiting?sample=20` (ck23, U7) is the sweep's dry run: every candidate under the configured
options, as the sweep would decide it now and also while it is paused, counted by reason (refused by the policy or vetting
by rule, waiting as not yet decided, held as unknown by a severe type, or not yet read by the second reader) with the
number it would approve now and the first recipe ids of each reason. It writes nothing.
A recipe already approved is never taken back; it stays held for the severe types that do not understand it. On a
database where the stored gate is not in use (in-memory, no build) nothing waits. The sweep's change signal
(`AutoApproveChangeSignal`) moves with a reading, a recipe state the active build decides, a write logged or consumed
and a set being built, not with a gate cycle that changes nothing, so an idle database still skips sweeps.

## Judged holds (plan item ck23, `cleanup2/ck23-second-reader`)

Every draw and checkpoint has judged rows of one kind: a recipe the rules show to a type, which a person (or the agent
judging the draw) read and found to hide a food of that type: a lost base fat, a crust no line names, a dish named only by
its icing, figs cooked from dry. Checkpoint 9 (U5) found seven Approved recipes of earlier draws still shown (26393, 101944,
130715, 124919, 29073, 105702, 113768) because no wave had a rule for their kind. A judged hold keeps every such miss held by
its id, whatever the rules do afterwards.

**The table** `plan."RecipeDietJudgedHold"` (`RecipeDietJudgedHoldEntity`): the recipe, the restriction type, a short word for
the food (never recipe text), who judged it and when, the name of the evidence file, the load's stamp and person; one row
per recipe and type. No nutrition number.

**How the gate reads it.** Every cycle loads the table (a few hundred rows) and folds each recipe's judged types into its
fingerprint, so a load or an undo moves the fingerprint and the recipe is decided again. For every set of a judged type,
severe or not, a recipe the rules do not flag as containing is flagged `DietFlagReason.Judged` (15, contains, "Judged to
contain"; the recipe page names the food: "People who read this recipe judged that it holds ..."). The rules' own flag
stands where they flag it; an unknown hold of the rules becomes the judged flag, which is stronger. A judged hold only
holds: nothing in it clears a recipe, and it does not keep a recipe from auto-approval (it is understood). `gate-counts`
gives `recipesJudged` per set. The store version is unchanged: with the table empty every fingerprint and flag is what it
was, so no new build is needed.

**Triggers** (`db/custom-objects.sql`): an insert or delete of a row, and an update of its recipe or type, hold the recipe
through the write log (`plan."DietGateJudgedHoldsWritten"`, three statement triggers); an update of the food word,
judge or evidence holds nothing.

**The load** (`IDietJudgedHoldService`, `POST /api/DietAdmin/judged-holds?apply=`, `GET` lists, `POST .../undo?stamp=`):
a dry run unless `apply=true`; a type that is no restriction type, a recipe that is not live, a missing or long food word,
judge, date or evidence, and a row given twice are refused; a recipe and type already held is left as it is, so the same
file loads twice to the same table. The file names the judged type by its name; the hold is added for **every restriction
type of that name and every type whose criteria cover one of them** (`DietTypeCoverage`, since `cleanup2/ck24-diet-gate`;
staging checkpoint 10, V2: Egg Allergy, Fish Allergy, Shellfish Allergy and Gluten-Free are each two types with stored sets,
2013/60701, 2015/60702, 2016/60703, 2000/60085, and the loader that took the name's lowest id left the 6 Egg, 2 Fish and 1
Shellfish judged recipes shown to households on 60701, 60702 and 60703). A type covers another when each of the other's
criteria is one of its own (the same pattern, word pattern or nutrient row) or a name pattern of its own names that
pattern's food, read as the line "1 cup <food>" with its own exceptions (Vegan's `%anchov%` names Milk Allergy's composite
`%anchovy sauce%`). So what a type restricts decides where a hold lands, never its name: a wheat food holds the gluten types
(their criteria hold every wheat pattern), a gluten hold holds every gluten type and Grain-Free, Paleo and Whole30, a milk
hold Dairy-Free and the vegan diets, a shellfish hold Kosher; nothing holds Wheat Allergy for a gluten food, since gluten
also comes from barley and rye, so a gluten food that is wheat is given for Wheat Allergy in the file. A hold for a type
not named in the file carries the evidence "...; implied by <name>" and is counted under `implied`; the report's `heldFor`
lists, for each name the file gives, the types its holds are added for (a name two types share is shown with its id,
"Egg Allergy #60701"), and `GET` and `byType` use the same labels. Every added row, implied or not, is a
`DietJudgedHoldLoad` entry in `audit."AuditLogEntry"` under the load's stamp, written in the same save as the rows (a load cut
off while journaling stores no hold the undo could not find), and the undo by that stamp deletes the rows that load added
that are unchanged since and still carry that load's stamp; a row a later load added again is that load's. An entry an
earlier undo already took back is counted as `alreadyUndone`, apart from `skipped` (V3: a repeated undo dry run answered
"undone 0, skipped 195"). `DietJudgedHoldTests` walks every pair of types sharing a name in `db/seed.sql`: each covers the
other, and a hold judged for the name holds every set of both.
`ops/diet-judged-holds.py` sends a judged-holds TSV (recipe, type, food, judged_by, judged_at, evidence) in calls of at most
5,000 rows, each holding whole recipes: every row of a recipe goes in the call of its first row, wherever it stands in the
files. A dry run cannot see the holds an earlier call of the same run would add, so a recipe split over two calls had the
implied holds its types share counted in both (the production load of 2026-12-02: dry run 19,570 against 19,566 applied,
recipe 123929 across calls 2 and 3); with whole recipes the dry run equals the apply whatever the order of the rows. The judged files hold web recipe text and stay in the evidence folder outside the repo;
`ops/diet-judged-holds/judged-misses.tsv` holds ids, types, food words and file names only: every judged hidden-food miss
of checkpoints 6 to 8, the ck16 measuring rows, draws 6 to 24 and the ck20 measuring set (78 recipe and type rows; the food
words were taken from the judges' notes), and a Wheat Allergy row for each of the 20 Celiac misses whose judged food is made
of wheat (bread, toast, cake, crust, pasta, flour, a flour-thickened sauce or gravy, wheat gluten), 98 rows, and checkpoint 10's Celiac miss 88718 (toast) with its Wheat Allergy row: 100 rows in all. Sixteen referral misses whose judge named no food of the type (a recipe made "as
the last", "finish same as peaches") are not in it: their content is unknown, not judged to contain the food, and the
referral rules hold them as unknown already.

## Covering types, served-on foods and the cycle after a wording write (`cleanup2/ck24-diet-gate`)

Staging checkpoint 10's findings V1, V4 and V14, in store version `diet-store/2` with `recipe-text/10` (a whole store
build beside the active one).

**A diet takes the unknown holds of the allergies its criteria cover (V14).** A set that is not severe takes, from each
severe set of another type in the same build whose criteria it covers (`DietTypeCoverage`, as for judged holds above), every
food that set holds as of unknown contents (contents marked not known, brands split on the class, made products whose brands
were never read) where it has no fact of its own or only an alias match, as a fact of source `covered`
(`DietGateStoreBuilder.TakesFrom`). The diets are found by their criteria, never by name. Checkpoint 10 found the Vegan set
without the Milk set's unknowns: Semi-Sweet Chocolate Chips (brands split on milk, 52 of 78) held 186 recipes for Milk
Allergy and none for Vegan; of the 4,764 recipes held for Milk as unknown food, 1,311 (274 Approved) were shown to Vegan.
On the staging copy after checkpoint 10 (read-only, the active build's flags) the recipes each diet newly holds, of those it
showed: Vegan, Ethical Vegan and Raw Vegan 1,442 (286 Approved), Plant-Based 1,549 (311), Dairy-Free 4,094 (692), Hindu
Vegetarian 2,889 (654), Jain 1,904 (448), Gluten-Free 1,505 (308), Low-FODMAP 1,889 (414; it covers the cashew and pistachio
allergies), Grain-Free 1,029 (236), Paleo 476 (103), Whole30 379 (94), Vegetarian 19 (6), Buddhist Vegetarian 7 (4);
Pescatarian, Kosher, Halal and Nightshade-Free 0. A household holds a set's unknowns only where the set is severe or a member
holds the type at severity 4 or 5 (`DietGateStore.SetsAsync`), as for every unknown hold of a diet; a Vegan held at severity 3
still sees them. Since staging checkpoint 11 (W1: 24047 Easy Chocolate Fudge Bars was held from a Vegan's plan at severity 4
and shown to the same person on its page and in search) the recipe page and search read a person's restriction the same way:
a type the person holds at severity 4 or 5 is read with all its criteria and the unknown holds of its set, at the person's
severity (`HouseholdRestrictionResolver.ResolveSevereForPersonAsync`, `DietGateStore.PageAsync` with the person's severe types,
`RecipeOrchestrationService.QueryDietMatchesAsync`), so "Ingredients not known" shows for Vegan and search hides the recipe.

**What a dish is served on, in or with is read (V4).** A book recipe's serving clause that offers a choice ("Serve on toast
with their own gravy, or use as a garnish" under 88718 Fresh mushrooms saute in butter; "Serve one or two on a slice of toast or
fried bread" under 113768) was dropped whole, as a clause that names what the dish goes with ("serve with cold meat or
fish"). The bread, toast, crackers, biscuits, crust, paste or pastry, noodles, pasta, rice, tortillas, muffins, wafers, rolls
or sauce by name that such a clause gives as what the dish itself is served on, in or with (after its first "on", "in",
"with", "over" ...) is now read as a sentence of the method of its own (`DietRecipeText.ServedOn`); the rest of the clause is
still not read, and an accompaniment's own clause (a recipe titled for a sauce) is not read at all. Measured on the staging
copy (read-only, the rules over every recipe and the eleven severe types, judged holds left out): 748 type and recipe pairs on
265 book recipes move from shown to held (727) or between holds (21), none is released; of the 115 judged misses (hidden-food and referral)
of the checkpoint and draw files, 14 were still shown by the rules alone and 11 are now (88718 for Celiac, 113768 for Celiac
and Wheat held); of the 905 judged-safe rows, 742 shown, none is newly held. Forty of the new holds, drawn at random and read
whole: 31 right (toast, crackers, wafers, croutons, white, butter, anchovy, caper, Bechamel and wine sauces, a vinaigrette, a
Hollandaise for Egg and Milk), 1 already held before, 8 over-holds, every one a sauce by name (Hollandaise, Robert, cullis,
Americaine, "any piquant sauce") that no table measures, which the method reader holds for every severe type, as it does a
sauce a method step names; no bread, toast, cracker or crust hold was an over-hold.

**The cycle after a wording write reads only what the write moves (V1).** A recipe's fingerprint took the signature of the
whole of the cycle's words, so a wording write that changed a category row or an unproven link changed every recipe's
fingerprint and the next cycle read all of them (122,580 in about two minutes) while 5.5 % were held. The fingerprint now
takes the vocabulary and clarifiers every reading depends on (`Words.Base`) and, per line, only what the rows give it: its
group's key and classes over the sets, and whether it sits on an unproven link (`DietGateStoreBuilder.WordsPrint`). A cycle
over the changes whose base is unchanged adds to its scope the recipes on the foods named like a wording whose group or
classes moved and on the foods whose unproven links moved (`WordsMovedFoodsAsync`), and reads those; a changed base still
reads all. A full cycle afterwards finds nothing moved.

## The two severe tiers and the allergy tier (`cleanup2/ck26-allergy-tier`)

The owner's bars of 2026-11-29: a severe type that is not an allergy (Celiac Disease, Sulfite Sensitivity, Gluten
Sensitivity, Pancreatitis, ...) may show at most 1 recipe in 1,000 that hides the restricted food, proven by sampling; a
severe allergy (Wheat, Milk, Egg, Peanut, Tree Nut, Soy, Sesame, Fish, Shellfish and every other allergy type) at most 1 in
10,000, met by construction. Rollout is staged: both tiers sit behind platform settings that are off by default.

**Which types are allergies** is read from the type's own data, never from its name: `reference."Reference"."RestrictionKind"`
(`ReferenceEntity.RestrictionKind`, `RestrictionKinds`): `allergy`, `intolerance`, `condition`, `diet`, `practice` or
`preference`. `db/seed.sql` classes every restriction type it ships (by id, in its closing updates), and
`db/fix-restriction-kinds.sql` classes them on a database seeded before. The two reference groups do not tell the tiers apart
(Allergies & Intolerances holds Lactose Intolerance and Sulfite Sensitivity; Restriction Types holds both Egg Allergy and
Vegan), so the column was added. A severe type (a criterion of severity 4 or 5) is of the **allergy tier** when its kind is
`allergy` or not set yet (a type an admin creates later is served by the stricter tier until it is classed;
`GET /api/DietAdmin/allergy-tier` lists such types under `unclassed`), otherwise of the **severe tier**
(`DietAllergyTier.Of`). `DietAllergyTierTests` holds that every severe type `db/seed.sql` ships has a kind and is in exactly
one tier, with the owner's names where the owner put them, and that the gate, the report and the import read the tiers alike.
A kind is read every cycle (`DietGateStoreBuilder.Spec.Allergy`); the trigger on `reference."Reference"` logs a new kind as a
criteria write, and a changed set of allergy types makes the cycle over the changes a whole one.

**The severe tier** is the gate as it stands: the rules, the judged holds and, under the setting `diet-second-reader-gate`
(`DietSecondGate`), both second readings. No third reading.

**The allergy tier**, setting `diet-allergy-tier` (`DietAllergyTier.FeatureKey`, off by default). While it is on, a severe
set of an allergy type shows a recipe only when, after the rules find it clear (a rule's own hold keeps its reason), every
condition holds; the first that fails is the set's flag, each its own reason, held as unknown (so a household with the
allergy does not see it) and named on the recipe page in plain words:

| Condition | Fails when | Reason (flag) | Recipe page |
|---|---|---|---|
| (a) read by catalog foods | a line of it is read by its words: it sits on a food that is not curated and live (a wording or category row, an uncurated food). A curated food with unknown or split contents is held by the rules already | `AllergyWords` (16) | "Not every ingredient is a checked food" |
| (a) an unproven link with clear words | a line sits on its curated food by an unproven link (an applied `ai:` pick that no verified wording and no person confirmed; a proven re-check class moves the line off it) and its own words, read as text for the type, are not clearly free: a word not understood, known on both sides or flagged, no food word at all, a free-of marker, a choice or a reference (`DietGateStoreBuilder.LinkWordsClear`; since `cleanup2/ck28-allergy-tier-links`, the owner's answer of 2026-11-30; before it, review CK26-1 held every such line whatever its words) | `AllergyLinkWords` (21) | "Ingredient match not confirmed" |
| (b) complete | a line refers elsewhere (the rules hold it first), people judged it to hide a food for any type (a judged hold), the book reader finds a lost base, dough, flour, dish or nut, or its title or method names a word no line carries that is, for the set, a food it flags or reads by its own rule, a food the corpus names that no curated food holds, or (in the method) a dish (`DietGateStoreBuilder.Named`, `NamesUncarried`) | `AllergyIncomplete` (17) | "Recipe not complete" |
| (c) both second readings clearly free, by the answers that cover the type | a model of the pair has no current reading (`SecondUnread`, 13); a current reading of a covering answer is not free (`SecondReader`, 14). Not applicable to a type no answer covers (`AllergyNotSecondRead`, 18, is no longer given since `allergy-tier/2`) | 13, 14 | "Not yet read by the second reader", "Not clearly free to the second reader" |
| (d) a current third reading calls it clear | no third reading of the recipe's current text for the type (`ThirdUnread`, 19); one that is not clear (`ThirdReader`, 20) | 19, 20 | "Not yet read by the third reader", "Not clearly free to the third reader" |

(c) is required whether or not `diet-second-reader-gate` is on. An allergy type the second reader does not read is read by the
answer of a type it reads whose criteria cover it (`DietGateStoreBuilder.CoverSecond`, `SecondCover`, `DietTypeCoverage`: free of
tree nuts is free of almonds, cashews and the other single nuts; Soy covers Soybean; the shellfish kinds are covered by
Shellfish), otherwise by the fewest answers that together cover each of its criteria, all of which must be free: Nut Allergy is
read by the Peanut and the Tree Nut answers together (the lead's ruling of 2026-11-30). Each severe set is read by the answers
that cover its own criteria; a criterion of severity below 4 that no answer covers never takes away the answers that cover
the type's criteria of severity 4 and up, so the set of all criteria is never read by fewer answers than the severe set of the
same type. A type for which some criterion of severity 4 and up no answer covers (on the seeded data Corn, Mustard, Celery,
Coconut, Kiwi, Lupin, Buckwheat, the fruit allergies and Alpha-Gal Syndrome; derived from the criteria every cycle, never from
names) has no reading of the pair that speaks for it, so (c) does not apply: it is decided by the rules, (a), (b) and the third
reading, and the work list and the third readings' import and export carry it like any allergy type. The answers that cover
only part of such a type are not used: on the seeded data that part is dishes' names (tortilla, quesadilla, taquito and
marshmallow creme of Corn, soba of Buckwheat, sauce Robert of Mustard), whose Celiac, Milk or Egg answers say nothing of corn,
buckwheat or mustard. `GET /api/DietAdmin/allergy-tier` shows per severe set (`minimumSeverity` 0 or 4) the answers it is
read by (`secondReadBy`, empty where (c) does not apply) and the holds of (a)'s second row (`heldByLinkWords`). For (b) a word known only on plain foods
the set leaves clear, and a word no food holds ("mix", "bake", "time"), is not a lost food; the title's own dish ("pudding" in
"Chocolate Pudding") is the recipe itself. The tier reads web recipes' methods too, which the rules do not.

**The third reading** (`plan."RecipeDietThirdReading"`, `RecipeDietThirdReadingEntity`): one row per recipe and allergy type:
the fingerprint of the text read (`DietSecondGate.Fingerprint` of `DietSecondGate.ReaderText`, the text the second reader is
shown), the reader's name and version, the date, clear or not with a short food word, the evidence file, the import's stamp
and person. A reading is current only while the recipe's text has that fingerprint, so a changed line, title or method makes
it stale and the recipe waits on the third reader again. No service of the product calls a model for it: the readings are
made outside (the lead's agents read each recipe, as a curator would) and imported. `IDietThirdReadingService`:

- `GET /api/DietAdmin/third-reader/work?page=` (`ops/diet-third-readings.py work --out DIR`): the work list in files of 200,
  Approved first, then the recipes waiting for approval, by id: those an allergy set holds as `SecondUnread` or `ThirdUnread`
  (the conditions are decided in order, so these passed (a) and (b), and (c) where readings exist), each with its reader text
  and fingerprint and the allergy types it waits on. Only recipes whose wording may be served
  (`DietSecondReaderLaneService.Served`) are given; the others are counted in `notServed` (their third reading cannot be made
  outside). It is read from the stored flags, so it exists only while the tier is on; on staging the operator turns it on to
  take the list.
- `POST /api/DietAdmin/third-reader/readings/import?apply=` (at most 5,000; `ops/diet-third-readings.py import FILE`): a dry run
  unless `apply=true`. A reading is taken only for a live recipe of the second reader's scope, an allergy type (by id, or a
  name standing for every allergy type of that name, which must cover each other), a fingerprint equal to the recipe's text
  now, with reader, version, date and evidence, and a food word when not clear; given twice or already read so is skipped.
  Every row taken is a `DietThirdReadingImport` entry in `audit."AuditLogEntry"` with the row before and after, saved with the
  rows. `POST .../import/undo?stamp=&apply=` puts back the row before (or removes the row) where it is unchanged since; an entry
  an earlier undo took back counts as `alreadyUndone`. `GET .../readings?after=` exports the stored readings
  (`ops/diet-third-readings.py export`) to import into another copy of the same recipes.

**Triggers and the store version.** `plan."DietGateThirdReadingsWritten"` (insert, delete, and an update of recipe, type,
fingerprint or verdict; only while `diet-allergy-tier` is on) holds the recipe through the write log; the second readings'
trigger now also fires while the tier is on; the steps' trigger holds a step written to any recipe, scraped or not, while
either setting is on (review CK26-2: a method changed by hand in SQL on a recipe not scraped was not logged, so a stale third
reading kept showing it); the platform-feature trigger logs a cycle when either setting's row moves; the existing trigger on
`reference."Reference"` logs a kind change. While the tier is on, each recipe's fingerprint carries the
allergy types, its text's fingerprint, the pair's summary and its current third readings, so a reading, a text change or a new
kind decides it again. `DietGateStore.Version` carries `DietAllergyTier.StoreEntry` (`allergy-tier/1`; `allergy-tier/2` since
`cleanup2/ck28-allergy-tier-links`), so the deploy starts a
whole store build beside the active one. With the setting off nothing is read and every flag and fingerprint is what it was
(`DietAllergyTierTests.With_the_setting_off_...`).

**Approval.** None of the tier's holds keeps a recipe from auto-approval (`DietApprovalHolds`): a recipe is approved and stays
held for the allergy types until read. `GET /api/Pipeline/auto-approve/waiting` counts, of the recipes it would approve,
`awaitingThirdReader`: those an allergy set holds as not yet read by the third reader (while the tier is on), or that an allergy
set shows with no current third reading for its type (while it is off), with sample ids under "approved, but held for allergy
types until the third reader has read it".

**Figures.** `GET /api/DietAdmin/allergy-tier`: both settings, the types of each tier, the unclassed severe types, the third
readings stored and current, the work list's size, and per allergy type of the active build what the approved pool shows and
holds by the rules and by each condition. The admin's diet categories page shows them (`nom-diet-allergy-tier`); the settings
are switched in Platform features, which now lists both.

**Measured on the staging copy** (read-only, the rules of this branch over the 21,713 Approved and 16,409 waiting recipes,
kinds as `db/fix-restriction-kinds.sql` gives them, the 1,195 stored second readings re-signed where their text is unchanged
in reader order, judged holds as loaded; build report `build/ck26-allergy-tier.md`): of the Approved pool, for Peanut 14,558
pass (a), 11,110 pass (a) and (b), 224 of those have both second readings, which clear 190; Milk 4,541, 3,532, 101, 84; Wheat
7,544, 5,985, 158, 126. With the tier on before any third reading exists an allergy household sees no recipe; once the
third reader has read the work list it sees at most the recipes that pass (a) to (c), which grows as the second reader's full
pass lands. The work list holds 16,202 recipes (11,360 Approved), 14,673 of them servable (74 files of 200). These figures
were taken before review CK26-1, which held every line on an unproven link: staging checkpoint 11 (finding W4) measured that
rule holding 99.7 to 99.9 % of what the rules clear, 16 to 30 Approved recipes per allergy type passing (a) and (b) and a work
list of 73.

**An unproven link with clear words, and the covering answers (`cleanup2/ck28-allergy-tier-links`).** Measured read-only on
the staging copy holding a fresh production copy with the rollout order applied (21,711 Approved, 16,325 waiting, kinds from
the column, no second or third readings stored, 43,241 unproven link rows; build report `build/ck28-allergy-tier-links.md`):
of the Approved pool, (a) as CK26-1 built it passes 22 (Milk), 29 (Wheat), 42 (Peanut) recipes and (a) with (b) 18, 23, 30;
with this rule (a) passes 3,140, 5,582 and 9,432 and (a) with (b) 2,426, 4,462 and 7,137. The new reason holds 1,399 (Milk),
2,001 (Wheat), 5,143 (Peanut). The pair clears none of them yet, as no readings are stored on that copy. The work list grows
to 10,578 recipes (7,283 Approved), 10,180 of them servable: 51 files of 200. In 60 recipes that pass (a) only by the new rule
(20 each for Milk, Wheat and Peanut) no link was wrong in a way the line's words hid: the wrong or partial links found
(horse-radish root on Radishes, strawberry ice cream on Strawberry Ice, compound lines on one of their foods) either name
nothing of the type or name it in words the reading flags.

## Bulk writers and restarts (staging checkpoint 12, X3, X2; `cleanup2/ck27-part1`)

**One statement per batch.** The diet triggers are statement triggers, and a write to a food's alias (or a criterion
nutrient, a statement, a model pick) logs every recipe on that food. A writer that sends one statement per row through
the change tracker logs those recipes once per row: the alias classification wrote one `UPDATE` per alias, 500 aliases
on 30 foods logged 3,553,115 rows, and its second chunk timed out (X3). The classification and its undo now write in
batches of whole foods, one statement each (`food-catalog-ingestion.md`, "Rechecking the aliases with no context"), and
the purge deletes its aliases in one statement (`Support/IngredientAliasWrites.cs`) and rewrites its proposals' text in
one (`RecipeRemovalService.PurgeProposalTextsAsync`), since many purged wordings were picked onto the same staple.
Measured by `DietGateStorePostgresTests.The_alias_classification_marks_seven_thousand_aliases_...` (7,000 aliases on
300 foods in 100,000 recipes: 15 batches in 1.4 s, one write-log row per recipe and food, undo by one stamp and by time
exact) and `A_bulk_alias_delete_writes_each_recipe_on_its_food_to_the_write_log_once`.

Checked and left (each row is a different food, so a set-based write logs the same rows, or the writer is one row per
call): the admission's food updates, the importers' nutrient rows (one criterion nutrient per food), the prepared
contents, the wording loads and unloads (the trigger's `writer` setting, ck19), the relink by food and its retire, the
compound and unfold writes and every line writer (a line logs its own recipe only), the link re-check sets (per wording
group; four sets in about ten minutes at checkpoint 12).

**Link groups and their undo (review CK27P1-1).** A link group's apply (`ApplyLinkGroupAsync`, `ApplyProposalsAsync`, and
the link lane's auto-apply, which now goes through `ApplyProposalsAsync`) and the applied-link undo (`LinkApplyUndoService`)
wrote each proposal in its own transaction, and each pick's alias, food and status statements logged and held every recipe
on its target again: sixty picks onto a food in 20,000 recipes wrote 2,403,840 write-log rows, 120 per recipe. A pick is
not one statement (its merge, its journal, the diet guard's checks between them), so it stays the journal unit, but the
proposals now go in transactions of 100 (`ApplyBatchSize`, `UndoBatchSize`), each proposal in a savepoint, and the food
triggers are deferred for the transaction (`Support/DietGateFoodWrites.cs`): with the transaction-local setting
`nom.diet_gate_foods = 'writer'`, `plan."DietGateClearFoods"` and the food parts of the proposal and wording triggers only
note their foods (`plan."DietGateDeferFoods"`, in the settings `nom.diet_gate_cleared` and `nom.diet_gate_held`), and the
writer calls `plan."DietGateFlushFoods"()` before it commits, which clears and logs each noted food's recipes once and
holds each recipe on a noted model-picked food once. A savepoint rolled back drops what its statements noted; a proposal
that throws is rolled back alone, the ones before it commit, and the exception goes on. Measured by
`A_link_group_of_sixty_picks_onto_a_staple_and_its_undo_log_and_hold_each_recipe_on_the_staple_once` (40,241 rows for the
apply, 40,181 for the undo; each recipe on the staple logged with it once and held once, from the commit).

**Restarts (X2).** A restart inside a cycle's write left the old container's backend in `COPY plan."DietRecipeFlag"`
holding its transaction; its socket was never closed towards the server, the server's TCP keepalives were off (about
2 h 11 min to notice), and every later cycle waited on it until it was ended by hand. Now the build job works on
connections of its own (`Support/DietGateConnection.cs`): application name `nom-diet-gate <host> <pid>`, server-side
`tcp_keepalives_idle=30`, `_interval=10`, `_count=3` (a client that is gone is dropped in about a minute), client TCP
keepalives, `idle_in_transaction_session_timeout` of `DietGate:IdleInTransactionSeconds` (default 600), and no pooling.
On shutdown (`DietGateHostedService.StopAsync`) the token is cancelled, so the cycle cancels its command, and the job
ends this process's own backends from a connection of its own, so no transaction outlives the stop even when the
container is killed before the process closes its sockets. When the job takes the build lock (the session advisory lock
`DietGateConnection.BuildLockKey`), it ends any backend of its name that started before the process and holds a
transaction that wrote or sits idle, logs each (`ended backend <pid> of an earlier process`), and goes on. Only the
process holding the lock runs cycles, so while it is held elsewhere the transaction is that live process's own cycle and
nothing is ended (review CK27P1-2: a second API process, or an overlapping start during a deploy, used to end the live
cycle); a short read of a process that does not build is never ended; a backend of its name holding no transaction (an
earlier process's advisory lock) is left to its keepalives, and the new process takes the build once they drop it.
Tests: `The_build_jobs_connections_carry_its_name_server_keepalives_and_an_idle_in_transaction_timeout`,
`At_start_the_build_job_ends_a_backend_of_its_name_left_holding_a_transaction_and_leaves_every_other` (a COPY left
open, as at checkpoint 12; nothing ended without the lock; a running read left),
`A_process_that_starts_while_another_builds_never_ends_the_live_cycles_transaction` and `A_cycle_stopped_on_shutdown_cancels_its_command_and_closes_its_connection_at_any_point_of_the_cycle`
(stopped inside its write transaction three times: none left holding one after 0.1 s).

## An alias names its food (staging checkpoint 13, Y1 and Y3; `cleanup2/alias-diet-words`)

A trusted alias is read as its food's own words (above, K9). The alias classification (C1) marked 6,861 aliases with
no context as trusted, each a right link, and three kinds of them gave their food words it does not hold: a measure
("few grains of pepper", "grain of cayenne", "few grains of mace", "grain of Saffron" put Pepper, Cayenne Pepper, Mace,
Cardamom Seeds and Saffron under Carnivore's `%grain%`: 14,071 more recipes held), an alternative ("arrowroot or
flour", "flour or arrowroot" put Arrowroot flour under `%flour%` for Celiac, Wheat and the other gluten and grain
types) and another food's words or word order ("milk of the rice" put rice milk under `%milk%`; "each corn-meal and
flour" held Fine Yellow Cornmeal for Celiac and Wheat, 104365 SOUTHERN BATTER-BREAD). The relink guard then held
right moves off those foods as lowering (C5 64646, C6's 25 arrowroot lines). All were over-holds: an alias only adds
words.

A trusted alias now counts as its food's words only when it names that food, by one rule (`Support/AliasNaming.cs`,
`alias-naming/1`) the classification and the gate share:

- a measure named after a drink or a food is blanked first (`DietMeasureWords`, `diet-measures/3`), now with a grain
  or a few grains of something that is no cereal ("a few grains of cayenne", "grains of paradise"); grains of a cereal
  ("grains of barley", "grains of pearl barley", "grains of the wheat") are the cereal and stay read;
- an alias a rule gave (`deterministic:`, `link:deterministic:`) that offers an alternative or joins foods ("or",
  "and", "nor", "each", "&", a slash between words) does not name its food when one of its parts is the food by itself
  (every word of the part is a word of the food's name: "arrowroot" of "arrowroot or flour" on Arrowroot flour,
  "corn-meal" of "each corn-meal and flour" on Fine Yellow Cornmeal), since the other parts are then other foods;
  unless the food's own name joins foods too ("Surf and Turf", "Macaroni & Cheese"). An alias none of whose parts is
  the food ("basil and pine nut sauce" on Pesto) describes the food as a whole and still counts (review ADW-3: refusing
  every joined alias could take the only word that holds a food, and a line "1/4 cup pesto" names no pine nut). A
  refused alias is read as one with no source: the food is matched only through it, and the recipe's own lines decide
  (a line "1 tbsp arrowroot or flour" keeps its recipe out);
- an alias a rule gave written "x of the y" counts for a name pattern only where the pattern reads it in its order of
  speech too ("milk of the rice" is rice milk, a named exception of `%milk%`; "milk of the cow" is milk either way),
  as a USDA description is read in each of its orders;
- the food's USDA description (`fdc:`), an admin's alias and a retired duplicate's name name the food by their source
  and are read as written.

The classification gives no rule to an alias that does not name its food (`food-catalog-ingestion.md`). The marks
already written stay: the gate reads them by this rule, so nothing in the alias table needs to change. The rule only
reads fewer alias words than before; no food's own name, category, contents or brands are read differently, and a line
is read by its own text as before, so a recipe a line keeps out stays out.

**A bracket that offers another dish (Y3, 38981).** "1/2 cup rolled oats ((Or make these Keto Pancakes))" held
Flourless Pancakes for Egg Allergy by the other recipe's "pancakes". Only the dish word of such a bracket is not read
(`DietRecipeText.WithoutOtherDish`, in `DietPatternRule.IsLineMatch`, `diet-patterns/9`), and only where the bracket
says "or make these", "this" or "those", ends on a baked or fried dish (`DietRecipeText.OfferedDishes`: pancake,
waffle, muffin, cookie, cake, pie and the like) and the line outside the bracket does not name that dish. Every other
word of the bracket is read ("(Or make these Peanut Butter Cookies)" still names peanut butter). A bracket that offers
another food is read as it stands: "2 tbsp coconut aminos (or try the soy sauce)" still holds for Soy, "1/4 cup oil
(or try the melted butter)" for Milk (review ADW-1: the first form of the rule took out any "(or make / try / see the
...)" bracket and with it an alternative ingredient, a miss), as is one that says what to make it with, using, from or
instead of, and one that offers the line's own dish ("1 cup crushed cookies (or make these Sugar Cookies)"). Because
`IsLineMatch` is read by the link re-check's diet guard too, `diet-patterns/9` moves the re-check's decision signature;
the per-class record was scored again on the same judged rows.

**Left as they are (Y3).** "corn-flour" (a deterministic link) and "Flour, corn, yellow, fine meal, enriched" (the USDA
description) on Fine Yellow Cornmeal are not read as flour: the first is the named exception "corn flour", and the
description clears in its order of speech; the cornmeal was held by "each corn-meal and flour" alone. 25449 (`brown
gravy` on Brown Gravy Mix, Soy) and 130801 (Acton's `soup` on Fish Soup, Fish) are links, held by what they are linked
to: the link lanes' business, not the gate's.

The store version moves (`diet-patterns/9`, `diet-measures/3`, `alias-naming/1`): the first cycle after the deploy builds a
whole store beside the active one and switches to it when it is complete.

## Group types and their members; a lost paste and a bare meal (staging checkpoint 14, Z8 and Z1; `cleanup2/group-food-facts`)

**Z8.** The single-nut allergies (Almond, Cashew, Walnut, Pecan, Pistachio, Macadamia, Brazil Nut, Hazelnut, Pine Nut) held
no fact for a food or a line that names nuts without saying which: Mixed Nuts with "1 cup nuts, chopped", chopped nuts,
nutmeats. Of the 74 Approved recipes with a Mixed Nuts line, 51 to 56 were shown to each of them on v0.3.139. A food or a line
that names a group without naming the member is now unknown for every member, by one rule read from reference data and the
criteria, never from the types' names (`DietTypeGroups`, `diet-type-groups/1`):

- **Group and members.** A severe type is a member of a group type of the same kind (`RestrictionKind`; an unclassed type is
  read as an allergy) when the group's criteria cover the member's and the member's do not cover the group's
  (`DietTypeCoverage`); a type is a group when it has two members neither of which covers the other. On the shipped types the
  groups are Tree Nut Allergy (the nine single nuts), Shellfish Allergy (Shrimp, Crab, Lobster, Clam, Mussel, Oyster,
  Scallop) and Nut Allergy (Peanut, Tree Nut and the nine). Celiac Disease covers Wheat Allergy and FODMAP Sensitivity covers
  the cashew and pistachio allergies, but they are of another kind (a condition, an intolerance): barley is no wheat and onion
  no cashew.
- **Foods.** A member set takes, as a fact of source `group` (`DietGateStoreBuilder.GroupFactSource`), every food the group
  set holds by its own reading (as containing, or of unknown contents) that no member set holds as containing, where it has
  no fact of its own or only an alias match. Mixed Nuts, nut butter and a granola whose brands split on tree nuts are unknown
  for each single nut; Walnuts, held by Walnut Allergy, names that member and is decided for every other member by its own
  reading. A diet that is not severe and whose criteria cover a member set (Low-FODMAP covers Cashew and Pistachio Allergy)
  takes these facts from the member as it takes its other unknown facts (source `covered`), so it holds Mixed Nuts too. The
  group facts are decided for every member before any diet takes from a member, and a set that reads a set decided again is
  decided again itself at any remove (`DecidedAgain`), so what a covering diet holds never rests on the order of the sets
  or on which of them a cycle decided again.
- **Lines.** A line whose own text a group's line rules name and no member's line rule names ("1 cup chopped nuts",
  "nutmeats", "1 quart shellfish stock") is unknown for every member with the reason `UnknownWord` and the line's food, on
  whatever food it is linked to; "1 cup pecan nuts" names Pecan Allergy. A nut a book title names and no line carries
  (`DietRecipeText.LostNuts`) is read the same way, with the reason `Title`. Each line is read alone only where the recipe's
  lines together name a key of a group.
- **What it holds that is no group word.** A food or a line the group holds by a nut or shellfish no member type names is
  unknown for every member too: chestnuts, acorns, beechnuts, ginkgo, hickory and pili nuts for the single nuts; squid,
  octopus, crayfish and the other shellfish of the group's vocabulary for the single shellfish. The rule cannot tell a nut no
  member names from a nut the member's own words miss ("pignoli", "noci", "marrons" are pine nuts, walnuts and chestnuts the
  single types' patterns do not list), so it holds both: unknown is held. A type for such a nut, or a member's pattern for
  the word, releases it by the same rule.
- **Signature.** The groups and their members' line rules are part of the words' base signature, so a criteria change that
  moves a group reads every recipe again.

**Z1.** Three recipes holding wheat left the Celiac and Wheat holds when wrong aliases were rightly removed (checkpoint 13, Y1
and Y3): 29368 A Pudding Of Corn Meal ("bake it in paste") and 29364 Arrow Root Pudding ("bake it twenty minutes in paste"),
whose lines name only the pudding's own corn meal or arrowroot, and 48632 SEED CAKE (6) of Dr. Allinson's book, whose
"twice their weight in meal" is his wholemeal wheat, linked to Fine Yellow Cornmeal. `recipe-text/12`:

- **A lost paste is a wheat dish word.** A book method that bakes, boils, lines or wraps the dish in a paste, a crust or a
  pastry (now also after a time: "bake it twenty minutes in paste"), bakes it between two crusts or fills the lower crust, while
  no line names a paste, a crust, a pastry, a dough or a shell, is read as "pastry" (`DietRecipeText.LostPaste`): unknown, with
  the reason `Method`, for every severe set whose line rules read it (the wheat and gluten types, by `%pastry%`). A line's flour
  or meal no longer hides the paste, since it is most often the filling's. Where the method makes the paste of a flour or a
  meal it names ("a paste of rice flour") that phrase is read instead, so a named wheat-free flour clears it and "a crust of
  fine flour" holds it. Only the crust's own paste counts: one the phrase that bakes or lines the dish in it names ("bake it
  in a paste of rice flour"), or one made of a flour no line gives and the method does not refer back to ("make a paste of rice
  flour and water, line the dish"). A paste of the lines' own meal or starch ("make a paste of the corn meal and boiling
  water, beat in the eggs, and bake it in paste", "a paste with a little cornmeal") is the filling's and leaves "pastry"
  read. The lost dough of `PasteLost` (every set the dough's classes hold, when no line names a flour, a meal
  or a starch) is unchanged but for the time.
- **A bare meal is of no known grain.** A book line whose food words are "meal" alone ("twice their weight in meal", "2 oz. of
  meal", "a teaspoonful of fine meal"; `DietRecipeText.BareMeal`) is unknown, with the reason `UnknownWord`, for every severe
  set whose line rules read a meal of a cereal grain the curated catalog knows (the head words of USDA category 20 with
  "meal": wheat, rye, barley, corn ...), whatever food the line is linked to, unless the line's book names a meal of a grain
  in its lines and every such meal is corn meal ("corn meal", "Indian meal", "maize meal", "cornmeal";
  `DietRecipeText.CornMealBook`), as the Southern and Laurel books do. A book that names wheatmeal, oatmeal or rye meal too,
  or no grain meal, leaves its bare meal unknown. The books are read from every book line that names a meal each cycle (one
  scan of the lines), and a change to them makes the next cycle a whole one. This also holds 48630 SEED CAKE (4) and 48718
  GREEN PEA SOUP, shown for Celiac before on the uncurated food "meal".

Both rules only hold: no hold is taken away, so no miss opens.

**What the rule does not reproduce of production's judged holds of 2026-12-02.** The file of 12,503 rows on 1,402 recipes
(unspecified nuts, unspecified seafood, the five Z1 recipes) is a test set for the rule, not a set the rule replaces. Read
line by line with the shipped types, the group rule names Tree Nut Allergy without a member on the evidence line of 1,263
of its 1,393 nut recipes (11,236 of its 12,390 single-nut rows); the rest rest on food facts (Mixed Nuts, nut butter), on the
types' own unknown readings, or on nothing the rule reads: nut-meat products the tree-nut patterns do not list (protose,
trumese, nutmese, Emprote, 'Nutter'), "trail mix", misspelt nuts ("wallnut", "cokernut") and lines that hold no nut at all
("butter the size of a nut"). The 17 shellfish rows are not reproduced: 49596's food names lobster, crab and shrimp "or other
sea food", so it names members and Clam and Oyster are left to the judged rows, and Shellfish Allergy does not read "sea
food" at all (119642, 119772). The judged holds therefore stay loaded; operator step 4 below lists which of the file's pairs
the rule holds by itself. The store version moves (`diet-type-groups/1`,
`recipe-text/12`): the first cycle after the deploy builds a whole store beside the active one and switches to it when it is
complete. No schema change.

## A step that writes aliases or names changes no other recipe (staging checkpoint 15, A4 and A6; `cleanup2/store-side-effects`)

**A4.** The nut-meats relink (`nut-meats/1`) gives 21 trusted aliases to Mixed Nuts ("pounded nut meats", "nut meats,
pounded to a paste" ...). The store's vocabulary of understood words is built from the curated foods' names, USDA
descriptions and trusted aliases, so those aliases taught it "pounded", and lines such as "pounded mace", "4 pounded cloves",
"chicken breasts, pounded thin" and "ice, pounded fine" in 111 recipes the relink does not touch stopped counting as unknown
in every severe set (26 Approved). It is checkpoint 14's Z7 kind (a catalog write moving the vocabulary), now from a link
re-check. Two changes close it, by rule and by a check, not by the 111 pairs:

- **State words are understood by rule** (`DietFoodWords.StateWords`, `diet-food-words/6`): pounded, bruised, pulverized
  and pulverised, slivered, snipped, riced, sieved, scalded, flattened, shucked, husked, sectioned, segmented. They say what a
  cook did to a food's shape, texture or temperature and add nothing to it. A line drops them as it drops its line words
  (`Contents/diet-line-words.tsv`, whose derivation needs a word beside 20 curated foods and so missed the rare ones), a method
  never names a food by them, and the vocabulary's table never holds them, whatever food name, description, alias or frozen
  reading carries them; so a step that writes an alias holding one does not change how any other line is read. A word of the
  list names no food alone, no severe criterion or vocabulary term reads it, it is no kind's treatment word ("dried" is), no
  held, dish, composite, method or spelling word, and no curated food's name or USDA description holds it
  (`DietFoodWordsTests` checks the list against every such table). A word that says something was added ("buttered",
  "floured", "creamed", "breaded"), a dish was made ("mashed", "whipped", "scalloped", "smashed", a lost-dish word for milk) or
  that names a food ("ground nuts") is never one. A line whose only food word was a state word ("pounded") names no food and
  stays unknown.
- **Every step that writes aliases or food names lists what it would change elsewhere.** `DietGateStoreBuilder.SideEffectsAsync`
  reads the active build's sets and facts and takes each set's reading twice by the store's own rules: as the catalog stands,
  and with the step laid over it (`DietCatalogOverlay`: the aliases it adds and removes, the names it gives, the lines it
  moves), the facts of the foods it writes decided again as a cycle would decide them (`FreshFacts`, the computation
  `DecideFoodsAsync` stores). It reads the recipes on a food the step writes or on a wording whose group moves and, when a
  word's reading moves for some severe set (a word the vocabulary learns or forgets, or whose class, form or hold in a method
  moves), every recipe whose lines, line foods' names, book title or method (any recipe's when the allergy tier is on) hold
  the word, with the book recipes that refer to any of them. The answer (`sideEffects`) gives the (set, recipe) pairs outside
  the recipes whose lines the step moves whose verdict or reason moves (`pairs`, `byType` as recipes per type,
  `approvedRecipes`, the first 200 in `sample` with the reading before and after), the moved words (`words`) and the pairs
  that move only through a found referral to a recipe whose lines the step moves (`throughReferral`, a part of `pairs`, since
  such a recipe is outside the step's own too). Nothing is written. The expected answer is none, and the operator stops on any.
  It covers the link re-check family through its one writer (`LinkRecheckService.WriteAsync`): the nut-meats relink's dry run
  and apply (an apply with any pair, or when the check could not run (`checked` false), applies nothing and says why in
  `problem`), every re-check set's dry run that is no lane run, and the catalog-name check's dry run (its
  renames). Not covered, with their own proofs: the purge (`IngredientDietFreeze`, "What a purge took off a food that stays"),
  the verified wording loads (a wording row changes groups, which the cycle after it reads), the link lane's apply (paused) and
  a person's edit in Admin.

**A6.** The food a passed-on unknown hold cites (reason `ReferralUnknown`) moved from cycle to cycle (31303 "Three Good-Sized
Cakes": Rye Bread #279899, then unsweetened chocolate #30872, with each retention apply, undo and purge). A cycle over the
changes loaded the catalog of its scope's own lines only, so a named recipe outside the scope was read with every line on no
known food, by its words, and its first unknown line was another than a whole cycle's. Such a cycle now loads the foods of the
named recipes' lines too, so the cited food is the one a whole cycle cites (`DietBookReferralTests`). Within one cycle,
different sets may still cite different foods: each set cites the first line or food that holds it.

The store version moves (`diet-food-words/6`): the first cycle after the deploy builds a whole store beside the active one and
switches to it when complete. That build releases what the state words held by themselves; see the operator step below.

## Golden set

`diet-gate.tsv` (see `golden-sets.md`): one food with its aliases and sources and one recipe line on
it under one default restriction; the recipe is `out` (kept out of plans, flagged on the page and,
at severity 4 or 5, hidden from search and a severe conflict) or `in`. The rows carry the K9 class
to Halal, Whole30, Kosher, Celiac Disease, Lactose Intolerance, Milk Allergy and Peanut Allergy in
both directions: the line the alias came from stays out, a line that does not name the restricted
thing is offered, and foods counted by name, category, USDA description, an admin's alias and a
retired duplicate's name stay out. `GoldenDietGateTests` also checks that no row the old rule kept
out is offered while its line names a pattern. Rows dg-41 to dg-50 (staging checkpoint 2) carry the
line rule above: a line naming the restricted thing on a food no pattern names, an alternative in
parentheses, a note line, the bacon line on a wrong food, a diet's alternative, each with a row the
other way, and `ratafia cakes` (almond biscuits) read as no drink line for No Alcohol and Halal.
Rows dg-51 to dg-59 carry the word rule end to end on foods named graham crackers, eggplant, coconut
milk (with its USDA description), peanut butter, buckwheat groats and hamburger. Rows dg-60 to dg-63
(staging checkpoint 4, P5) put Salt, Water and Milk with an alias made of a wine glass or a coffee cup
under Sulfite Sensitivity and Caffeine Sensitivity (offered), and a wine line on Water (kept out). Row dg-64 (review
CK9S-3) keeps a food whose trusted alias is "Wine Cup", a punch, under Sulfite Sensitivity. Rows dg-65 to dg-70
(checkpoint 4, P18) put almond, buckwheat and coconut flour with their reversed USDA descriptions and Cream
Of Tartar with its "cream tartars" alias on the gluten and dairy types (offered), and keep all-purpose flour
by its description and a "coconut flour or flour" line out. Row dg-71 (review CK9T-5) keeps an oats
description out of Celiac Disease, as `% oat%` reads it as written. Rows dg-cov-01 to dg-cov-10 (checkpoint 5,
Q19) put corn tortillas, apple butter, broccoli florets, sorghum flour, meatless bacon and spaghetti squash with
their USDA descriptions on the types that over-flagged them (offered), and keep flour tortillas, meatless bacon
for Soy Allergy, pizza rolls and maraschino cherries out. Rows dg-aw-01 to dg-aw-14 (staging checkpoint 13, Y1 and Y3)
put Pepper and Cayenne Pepper with "a few grains of" aliases under Carnivore, Arrowroot flour with its "or" aliases
under Celiac and Wheat, rice milk with "milk of the rice" under Milk Allergy, Fine Yellow Cornmeal with its three
aliases under Celiac and Wheat, and a rolled-oats line whose bracket offers Keto Pancakes under Egg Allergy (offered),
and keep pearl barley by "grains of pearl barley", an "arrowroot or flour" line, "milk of the cow", Surf and Turf by
"steak and lobster", Beechnuts for Tree Nut and an oats line "(or make these with an egg)" out. Rows dg-gff-01 to dg-gff-06 (staging checkpoint 14, Z8) keep
Mixed Nuts and a "chopped nuts" line on Walnuts out of the single-nut allergies and a "shellfish stock" line out of Shrimp
Allergy, and offer walnuts to Pistachio Allergy and crab to Shrimp Allergy; the test adds the default types a row's restriction
is grouped with (`DietTypeGroups` over the defaults, severity 5 read as an allergy), so a group and its members are present.
Rows dg-oh42-01 to dg-oh42-08 (staging checkpoint 15, A3, and the fourth lead note of 2026-12-02) offer Cooked Oatmeal to
Walnut Allergy, Farina to Peanut Allergy and "toasted pine nuts" on a piñon food to Pistachio Allergy, and keep Farina out of
Tree Nut Allergy, a mixture of named nuts on Mixed Nuts out of Cashew Allergy, "ground nuts" out of Almond Allergy, "trail
mix" out of Walnut Allergy and "trail mix with almonds" on Almonds out of Peanut Allergy.

`diet-coverage.tsv` (`GoldenDietCoverageTests`): the severe types measured on a judged sample, see the
checkpoint 5 section above.

`diet-patterns.tsv` (`GoldenDietPatternTests`): one recipe line under one default restriction type, on
a food no pattern names, `hit` or `clear`; a food named by the same text must be counted the same way.
Every type that ships by default holds a line that names its food and a look-alike, and every line the
crude reading flagged and the rule clears must be a reviewed `clear` row: no line that names a
restricted food by a pattern loses its flag. Unit tests (`DietPatternRuleTests`) check that every
exception blanks its phrase and leaves the term beside it.

## Operator steps

Before the change is relied on, on staging (read-only), count it. Since checkpoint 2 pass every
type with a criterion (`-v names=...`); the default list now names No Alcohol too:

```
psql "$STAGING_URL" -v sample=20 -f ops/diet-gate-count.sql > dg.tsv
```

The script runs in a read-only transaction. By default it reads every restriction type that has a
criterion, No Alcohol included (`-v names=Halal,No Alcohol` limits it to the types named, plus every
type a restriction uses). Reference rows that share a name (Halal 2011 and 60901, Kosher, Vegan and
others) are read as one type: their criteria are taken together and the type prints once, with its ids
in the `summary` row. Each pattern is matched against the food names, aliases and lines once, however
many types share it, and each set is counted once for all types. Should it still run long on a full
copy, run it in the background and read the file afterwards:
`nohup psql "$STAGING_URL" -v sample=20 -f ops/diet-gate-count.sql > dg.tsv 2> dg.err &`
(it holds only a read-only transaction; `pg_stat_activity` shows it while it runs). For each type it
prints one `summary` row:
foods counted before and after, alias-only foods, recipes kept out before and after, how many of
those the line rule keeps, recipes that lose the flag (and how many are approved) and recipes newly
kept out (the category and the line rule); then, for each severity 4 or 5 type, up to `sample` lost
recipes with their lines on alias-only foods, approved ones first, the rest spread over the whole set
in a fixed pseudo-random order (`-v seed=...` draws another sample). Beside the name patterns it applies the criteria the
change leaves as they were, the same way before and after: the word patterns (by name, and by an
alias with no drink word, which after the change also needs a trusted source), the nutrient
criteria with no per-serving cap (a stored figure above 0.5 g per 100 g; for alcohol not a spice or
a flavouring, plus a food named as a drink with no alcohol figure) and, for a type with the alcohol
criterion, every recipe with a drink line. A capped alcohol criterion (No Alcohol since
`cleanup2/alcohol-retention`, see `alcohol-retention.md`; Halal was capped too until
`cleanup2/ck3-small` made it uncapped again) counts a food named as a drink with no
alcohol figure and every recipe with a drink line, since the script cannot read how much alcohol
stays after cooking; a stored figure of any nutrient criterion, capped or not, decides a word
pattern's food as in the code. So a No Alcohol recipe whose cooked-off wine line would let it back
is still counted as kept out, in both columns; a Halal one is kept out by the code as well. A Halal
recipe whose butter alias goes but whose
brandy line stays is not counted as lost, and a line that names a word pattern counts as "kept by a
line". The script cannot run the alcohol reader, so a drink word is read by the shared drink-word
probe (`AlcoholLineContext.DrinkNamePattern`, kept equal to the code by a test) less a short list of
words that make a name or line no drink (vinegar, extract, juice, non-alcoholic and the like); the
rows of types with only name patterns, which are all the severity 4 and 5 defaults, do not depend on
it. Read every
`lost` sample line of the allergy and intolerance types: a line that names the restricted thing by a
word the patterns lack stops the release, and the word is added to the type's patterns.

Since `cleanup2/ck5-diet-patterns` each summary row also gives the word rule beside the crude reading:
`word rule: foods` (foods the type counts by the rule, and how many the crude reading counted that the
rule does not), `recipes` kept out by the crude reading (foods, alias lines, drink lines and every line)
`->` by the rule, `dropped` (and approved), `added` (a two-word term across punctuation, or a pattern
the release added, once it has run), `gained by line text only` (recipes only a line's own text keeps
out under the rule, and how many are approved), `patterns read as substring` (a pattern written to ask
for one: `%%`, `_` or an inner `%`) and `patterns the table lacks (read by ILIKE)` (a pattern the rule
reads by words that the script's table does not hold, such as an admin's; its figures are the ILIKE
reading, not the rule's, and it should be 0 unless an admin wrote criteria). The table (`rule_pats`)
holds the expressions of every default, companion and db/seed.sql pattern exactly as the code writes
them for PostgreSQL (a test keeps them equal).
For every type, not only the severe ones, it prints up to `sample` of each: `rule-drop` (a recipe the
rule lets back, with the lines and foods the crude reading read), `rule-food` (a food it no longer
counts) and `rule-line` (a recipe gained by line text only, with its lines and their foods). Read every
`rule-drop` and `rule-food` sample of the allergy and intolerance types: a line or food that names the
restricted thing stops the release, and the phrase that hid it comes out of the exceptions (or a word
goes into the type's patterns). The rule adds one ILIKE pass per distinct pattern (its first word, then
the expression on the lines that hold it) over the live lines and the food names.

Each summary row also gives `any-line` (recipes a line keeps out by its own text, whatever its food)
and `gained by any line` (those of them the food rules alone did not keep out, and how many are
approved), and for each severity 4 or 5 type up to `sample` such recipes as `line` rows, each line
with the food it sits on (`[on canola]`). Recipe 75943 must be among Peanut Allergy's gained recipes.
Read every `line` sample of the allergy types: a line that names the allergen only in a way that
plainly is not it ("peanut-free") is the one over-flag to report; it keeps the recipe out, the safe
side. The `line` samples are spread like the `lost` ones (the same `seed`), and a type with two
reference rows of one name prints once, as above. The line read adds one ILIKE pass per distinct
pattern over the live lines, a few minutes on the checkpoint copy beyond its 14.

### The line index (since `cleanup2/ck9-diet-speed`)

No schema change. After the deploy, on staging first:

1. Read the API log after the start: one `Diet gate: N food probes and M retained counts computed; line index read
   R of R recipes (L lines, K rules, K new) up to recipe X in P s; warm W s` line. The budget: W within minutes (the
   production-sized test reads the lines in about 5 s on the desktop; the server adds about 70 range reads), and no
   `Failed executing DbCommand` from the diet gate. A `Diet gate warm failed` warning repeats every 30 s until it
   succeeds; meanwhile every pattern restriction holds every recipe.
2. During the warm (right after the start) and after it, with a temporary Celiac Disease (60800) restriction on the
   API person: `POST /api/RecipeSearch/search {"query":"bread","pageSize":5}` answers 200 at once every time, with no
   result during the warm (every recipe held) and the gluten-free results after it, each under one second. Repeat for
   Wheat Allergy, Milk Allergy, Egg Allergy, Lactose Intolerance, Vegetarian, Vegan and Paleo (checkpoint 4's list),
   a plan generation for one of them and a prepared check (held as `diet_gate_pending` during the warm).
3. `GET /api/DietAdmin/gate-counts` (seconds): the per-type figures the checkpoints follow from now on, beside the
   index's recipes, lines and read-up-to id; no type `pending` once the warm is done. Sulfite Sensitivity no longer
   holds about 71 % of recipes (P5); its recipes by food must not include Salt's or Water's.
4. Write one recipe line (any edit) and confirm the next warm line reads `1 of ...` recipes about a minute later.
5. `ops/diet-gate-count.sql` remains the crude-versus-rule audit for a release that changes the rule itself. Run it
   alone, with nothing else running on that database (about 40 minutes on the production-sized copy); a checkpoint
   that does not change the rule reads step 3's figures instead.

### The stored results (since `cleanup2/ck10-diet-store`)

Schema: six new tables in `plan` (`DietGateBuild`, `DietGateSet`, `DietFoodFact`, `DietFoodState`, `DietRecipeFlag`,
`DietRecipeState`), additive. On staging first:

1. `./db/apply.sh --dry-run` shows exactly those six tables with their primary keys, the two identity sequences and
   the indexes `IX_DietFoodFact_IngredientId`, `IX_DietGateBuild_State_Id`, `IX_DietGateSet_BuildId_CriteriaKey`
   (unique) and `IX_DietRecipeFlag_RecipeId`. Then apply.
2. Deploy. The setting `DietGate:Warm` is gone. `DietGate:Build` (default on), `PollSeconds` (15), `SweepSeconds` (300)
   and `MinIntervalSeconds` (20) replace it.
3. Read the API log after the start. Expect one line per set built (`Diet gate build 1: set S (type T, all) built: ...`)
   and one cycle line: `Diet gate build 1 (diet-store/1;...) active (switched): N sets; foods ...; recipes ...; cycle
   W s`. The budget is W under 20 minutes; the generated production-sized test takes about a minute. Until that line
   appears, every pattern restriction holds every recipe (no build is active).
4. `GET /api/DietAdmin/gate-build`: the build `active`, its `totalSeconds`, and every set's `foodSeconds` and
   `recipeSeconds` (Q3).
5. `GET /api/DietAdmin/gate-counts`, or `psql -f ops/diet-gate-count.sql` (seconds): per set the foods, recipes by food
   and by text, `recipesUnknown`, `recipesNotDecided` and `recipesHeldOnlyForUnknown`. Expect about 26 unknown recipes
   (the live recipes with no line) held for each severe set and none held for unknowns by a diet. Compare the other
   figures with the checkpoint 5 figures of the in-memory gate (the same matcher, so equal within the lines changed
   since). Calling either now starts nothing.
6. With a temporary restriction on the API person, repeat checkpoint 5's per-type pass (79 type ids: search
   "chicken", shuffle, prepared check). Every call should answer under 1 s, with no type `diet_gate_pending` and no
   shuffle that creates 0 meals for lack of a value. Check that 141871 (Maple Pecan Sticky Buns) and 141878 are hidden
   from a Celiac search and shown to a Vegetarian one. Load the API at the same time (an admission import, the
   nutrition rewrite after a start): the answers do not change.
7. Edit one food's name to one a restriction reads (for example append "wheat") and one recipe line. The edited
   recipe leaves every restricted search at once (it is not decided until the next cycle). Within about 15 s the next
   cycle line reads `foods 1 of ...` and `recipes K of ...`, and a search reflects both.
8. Restart the API: the cycle line reads `foods 0 of ...; recipes 0 of ...` within seconds of the catalog read, and
   requests answer throughout the restart (they read the stored rows).
9. A release that raises a rule version builds a second build. `gate-build` shows it `building` beside the `active`
   one, requests keep answering from the active one, and after the switch the old build is `retired` and its rows are
   gone. A release that changes only default criteria (for example the coverage branch's pattern lists) builds the new
   sets in the active build: `gate-build` shows the changed types' old sets `superseded` and their new sets `building`,
   no restricted search, plan or prepared check returns `diet_gate_pending` meanwhile, and at the end of the cycle the
   superseded sets are gone.
10. `ops/diet-gate-count.sql -v audit=1` is the crude-versus-rule audit of a rule change, as before (about 40 minutes,
   alone).

### Every writer, every process (since `cleanup2/ck11-diet-moves`)

Schema: the write log `plan."DietGateWrite"` (identity `Id`, `RecipeId`, `IngredientId`, `WrittenAt`, and since
`cleanup2/ck12-links-small` the writer's transaction `Tx`), eleven functions
in `plan` (`DietGateClearRecipes`, `DietGateClearFoods` and one per table, `DietGateStepsWritten` since the wave 21
merge), twenty-two triggers (`DietGate*Inserted`,
`*Updated`, `*Deleted`, `DietGateCriteriaWritten`, and `DietGateUnitsUpdated`/`DietGateUnitsDeleted` on
`measurement."Measurement"`) and the table `recipe."RecipeNutritionCheck"`, all additive. On staging first:

1. `./db/apply.sh --dry-run` shows exactly those: the two tables with their primary keys (the log's identity
   sequence `DietGateWrite_Id_seq`), eleven `CREATE OR REPLACE FUNCTION`, and twenty-two `CREATE TRIGGER`. Apply; a second
   dry run says nothing to do.
2. Deploy. `DietGate__SweepSeconds` defaults to 900 (was 300); leave it unset. The cycle line now says `whole cycle`
   or `changes cycle`.
3. Run a raw-SQL line writer (the order-only pass, a rebuild apply, a re-check set) while sampling
   `plan."DietRecipeState"` of the touched recipes: the states fall at the writer's commit (checkpoint 6 saw them never
   fall), the recipes leave every restricted search at once, and a `changes cycle` line follows within 15 to 35 s
   deciding them. `SELECT count(*) FROM plan."DietGateWrite"` rises at each commit and falls back to 0 after that
   cycle. Then hold a raw writer's transaction open across a `changes cycle` line and commit after it: the next poll
   runs another cycle that decides the written recipes (review CK11-DM-1). With `DietGate:Build=false` nothing reads
   the log; that process trims it every `DietGate:SweepSeconds` of the rows older than `DietGate:WriteLogKeepSeconds`
   (3600) and logs `Diet gate write log: N rows older than 3600 s removed`.
3a. Since `cleanup2/ck12-links-small` (column `plan."DietGateWrite"."Tx"`, `xid8`, default `pg_current_xact_id()`; the
   dry run shows one `ALTER TABLE ... ADD COLUMN`): commit a raw line write while a cycle is between reading and
   storing (a long whole cycle after a restart is the easiest window). The cycle line says `1 written while read left
   for the next cycle`, the recipe has no `plan."DietRecipeState"` row from that commit until the next `changes cycle`,
   and it is held for every restricted search meanwhile. Since review ck12ls-r1 (column `plan."DietRecipeState"."ReadXmin"`,
   `xid8`, and the index `IX_DietGateWrite_RecipeId`; the dry run shows one `ALTER TABLE ... ADD COLUMN` and one
   `CREATE INDEX`): open a raw writer's transaction, write a line of a recipe that has no state, let a `changes cycle`
   line pass (it decides the recipe from the older lines), then commit: the recipe leaves every restricted search at the
   commit, although its `plan."DietRecipeState"` row is still there, and the next cycle stores it again.
4. Writes of another process (`Nom.Import --admit`, the prepared-contents re-read): the same, without waiting for the
   sweep.
5. `relink/food?fromId=279327&toId=148&apply=false`: the 25 Franco-American lines held (`heldByDiet` 25, Nightshade
   Sensitivity among the types), nothing written; `relink/wordings` dry run the same. The w01 round trip: no Soy Allergy
   flag falls during the trip (139211, 139725 stay flagged). `GET proposals/290250/apply-preview`: not applied, the two
   grape-tomato lines held or Nightshade in `raisedTypes`; approving it leaves it pending.
6. The link re-check alcohol set dry run (`link-recheck/7`, signature moved): the brandy, rum and wine groups off Coffee
   Cream Liqueur and the Madeira and sherry groups off Red Wine Vinegar are no longer `diet flags kept`; the liqueurs
   (elderflower, Kahlúa, Grand Marnier) still are. "large chicken thighs" off Breaded Chicken Thighs moves.
7. After a start, watch `recipe."RecipeNutrition"`: no rewrite storm (checkpoint 6: about 40,000 inserts a minute for
   over an hour). The first sweep logs `N recipes recalculated, M unchanged by their inputs` with M large; later
   sweeps find only recipes whose inputs changed. `docker stats`: the API's memory after the build and at rest, and
   the count of `High memory usage detected` lines (at most one a minute).

### Safe only when understood (since `cleanup2/ck16-diet-known`)

1. `./db/apply.sh --dry-run`: the only delta is the body of `plan."DietGateFoodsWritten"` (it now compares
   `CurationStatusId` too). Apply.
2. The version moves (`diet-food-words/1`, `recipe-text/3`), so the first start builds every set beside the active
   build. Then `GET /api/DietAdmin/gate-counts`: per severe set `recipesUnknownWord` and `recipesByFoodWord`
   (`psql -f ops/diet-gate-count.sql`: `unknown_word`, `by_food_word`), against the build report's table.
3. Curate or rename one curated food (or undo such an edit) and read the next cycle line: it is a whole cycle, since
   the words moved.
4. Walk on the recipe page (S23 viewport) one recipe held "Ingredient not understood" and one "Named by an ingredient"
   for a severe restriction, and the same recipes for a diet of choice (shown).

### Old cookbook words (since `cleanup2/ck17-words`)

1. `./db/apply.sh --dry-run`: two nullable columns on each of `recipe."IngredientWording"` and
   `recipe."IngredientWordingRejection"` (`FdcCategoryId`, `CategoryHead`). Apply. The version moves
   (`diet-food-words/2`): the first start builds every set beside the active build.
2. `POST api/FoodCatalog/wordings/load?batch=w02&apply=false` with the batch file's text: rows, added, unchanged and no
   problem, against the build report. Then `apply=true`.
3. `POST api/FoodCatalog/relink/verified?batch=w02&apply=false&maxLines=20000`: `remaining`, `heldByDiet`, `leftBehind`
   against the build report; then `apply=true` until `remaining` is 0. Note the time `T0` before the first apply.
4. After the next whole cycle, `GET /api/DietAdmin/gate-counts`: `recipesUnknownWord` falls per severe set as the report
   says. Read one isinglass recipe for Fish Allergy (held, "Named by an ingredient") and for Peanut Allergy (shown).
5. Undo: `relink/undo?sinceUtc=T0&apply=false`, then `apply=true` (lines back), then
   `wordings/unload?batch=w02&apply=false` and `apply=true` (rows out, category rows included); one wording alone:
   `wordings/{id}/retract`.

### Unread made products and dish words (since `cleanup2/ck19-diet`)

No schema change. The rule versions move (`branded-consensus/4`, `diet-food-words/5`, `recipe-text/9`; `DietFlagReason.Referral` is a new value of the existing smallint column), and the store
version now carries the text signature of both derived tables (`BrandedConsensus.Signature`,
`DietDishWords.Signature`), so a table derived again is a new build whether or not its version was raised, and the
signature of the referral patterns (`IngredientLineParser.ReferralSignature`: `referral/1` and the first eight digits of
their hash), so a widened or narrowed referral pattern reads every recipe again. The whole version must fit the
build's 255-character column, which a test holds.

- A curated food of a made category (4, 6, 7, 8, 18, 19, 23) with no consensus row (by its name and FDC id, or by its
  name alone when it has no FDC id) is of unknown contents for a severe set on each class at least one in ten of its category's read foods state; its FDC id
  and its category's unread classes are part of its fingerprint. A food read from fewer than ten statements, most of
  them naming a single ingredient, is split on every class one of them states.
- Title and method words hold a class only by their measured share (`Contents/diet-dish-words.tsv`: at least 20
  recipes and 95 % with a flagged line); a title food no line names holds nothing by its name alone. A lost dough,
  flour or method dish holds only the classes most web recipes of its dish carry, for a severe set whose type the
  table measured (the eleven reference types, or a set whose severe patterns are all theirs); any other severe set
  (corn, mustard, a walnut allergy) keeps every lost part's hold.
- A book recipe whose title names a nut that no line and no sentence of the method names ("Nut and Asparagus Soup") is
  held for every severe set whose line rules read that nut as a line would read it: an unnamed nut for Peanut Allergy and
  Tree Nut Allergy alike, a named one ("Hickory Nut Cake") only for what names it (`DietRecipeText.LostNuts`,
  `recipe-text/9`). A dough nut or a ginger nut is no nut; a butter nut ("Butter Nut Cake", "Butter-Nut Taffy") is the
  butternut, the white walnut of the old American books, and is read as "butternut" is in a line (Tree Nut Allergy), while
  a butternut squash is no nut. A word of the lines or the method that only looks like a nut (coconut, doughnut, ginger
  nut, butternut squash, water chestnut, corn kernels) does not stand for the title's nut, so "Nut and Cocoanut Bars" is
  still held for Peanut Allergy.
- A recipe a line of which sends the cook to another recipe or page of its book by number
  (`IngredientLineParser.HasReferral`: "as in recipe No. 12", "sauce, see page 19") is incomplete: a severe set holds
  it as unknown with the reason `Referral` (`DietFlagReason.Referral`, 12; the recipe page names it "Refers to another
  recipe"; `gate-counts` counts it as `recipesByReferral`), after every more particular reason. A diet of choice reads
  it by its lines.
- A severe type whose criteria changed is held until its new set is built (above).

1. To derive the dish words again: `dotnet run --project nom-api/Nom.Import -- --dish-words --out
   nom-api/Nom.Orch/Contents/diet-dish-words.tsv --corpus "<which copy>"` against a copy of the catalog (it reads,
   it writes only the file; `--no-statements` for a role that may not read `IngredientContents`, as the committed
   table was read). Commit the file; the first start builds every set again.

### Made products by their brands (since `cleanup2/ck18-composites`)

No schema change. The versions move (`diet-food-words/4`, `recipe-text/5`), so the first start builds every set beside
the active build, a whole cycle.

1. To derive the consensus again (after a new FDC branded release, or after curated foods were renamed): verify the
   release's sums with `ops/fdc-releases.sha256`, then `dotnet run --project nom-api/Nom.Import --
   --branded-consensus <fdc-branded-csv-dir> --out nom-api/Nom.Orch/Contents/diet-branded-consensus.tsv [--matches
   <file>] [--tallies <file>]` against any copy of the catalog (it reads, it writes only files). Commit the file with
   the counts it prints; read 60 random matches before adopting a changed matching rule.
2. After the deploy, `GET /api/DietAdmin/gate-counts` per severe set against the build report's price table, within a
   few hundred. Walk 124035 Curried Chicken Soup for Wheat Allergy (held, "Named by an ingredient") and 97533 PROTOSE
   HASH for Peanut Allergy (held, "Ingredient not understood").

### Catalog-wide writes and unknown contents (since `cleanup2/ck16-diet-store-moves`)

The function `plan."DietGateClearFoods"` changes (no table, column or trigger): `./db/apply.sh --dry-run` shows one
`CREATE OR REPLACE FUNCTION plan."DietGateClearFoods"`; apply; a second dry run says nothing to do. On staging first:

1. With `NOM_DIET_STORE_PG` set to a throwaway `postgres:16` made from this `db/schema.sql` and `db/seed.sql`, run
   `DietGateStorePostgresTests` (all eight): the new catalog-wide test prints the whole cycle, the alias cycle (no recipe
   read) and the rename cycle (windowed, at most 1.2 times the whole cycle plus 5 s); the shuffle test prints the whole
   shuffle per type (under 1 s). Keep the output under `staging/`.
2. On staging, while sampling the touched recipes as in checkpoint 7 (`gsampler.sh`): run the admission apply, its undo
   and the re-apply, the prepared contents and the alcohol re-check set. At each commit `DietRecipeState` keeps its rows
   but `Standing` holds the recipes (`stale states served 0`); the next `changes cycle` line names `M moved a decision`
   and `C held by a food write released unread`, and its recipes are decided or released within about 2 minutes
   (checkpoint 7: 5 min 44 s to 6 min 10 s). Write down M for each write: it is the measure of which catalog writes
   change a diet fact.
3. The per-type round (`pertype.sh`) after the admission's cycle: shuffle median and slowest; compare with search.
4. The link re-check sets (dry run first): `diet flags kept` no longer appears; `unknownGroups` and
   `foodsMarkedUnknown` count the take-backs that go to a food of unknown contents (expect about checkpoint 7's 109
   holds: alcohol 63, prepared 16, fresh-herb 1, free-of 29, plus the Spanish rice and other severe flags a dish name
   used to account for). After the apply: `shaoxing wine` is off Red Wine Vinegar, the four Spanish rice lines of 40810,
   80445, 90494, 90497 are on a food of unknown contents and Soy Allergy still holds those recipes (as unknown). The
   run's undo by stamp now holds the lines on foods of unknown contents (`heldByDiet`, `marksKept`); the exact earlier
   state takes `restoreLowered=true`, whose dry run lists the moves (`restoredLowering`).
5. Before the first food write after the deploy: `SELECT count(*) FROM plan."DietRecipeState" WHERE "ReadXmin" IS NULL`.
   Such states (stored before the column existed) are not removed by a food write any more; `Standing` holds them while
   any write is logged for their recipe (review ck16-r5), so the count is for the record, not a blocker.

### The second reader (since `cleanup2/ck21-approved-pool`)

One table (`plan."RecipeDietReading"`), two functions (`plan."DietGateReadingsWritten"`, `plan."DietGateFeaturesWritten"`),
six triggers, and `plan."DietGateBuild"."Version"` widened to 1,023 characters: `./db/apply.sh --dry-run` shows those and
nothing else. `DietGateStore.Version` changes, so the first start runs a whole build beside the active one, as for every
rule change. On staging, with the setting off:

1. Run the ten `DietGateStorePostgresTests` with `NOM_DIET_STORE_PG` (the new
   `A_second_reading_holds_its_recipe_...` prints the whole cycle after the setting is turned on).
2. Set `DietSecondReader:Enabled=true` and the host, leave `diet-second-reader-gate` off, and watch
   `GET /api/DietAdmin/second-reader` (hours left, readings per model); `gate-counts` must not move.
3. Only once `readByPair` covers the approved pool (`approvedReadByPair` equal to `approved`): turn the setting on, wait for
   the whole cycle, and read `gate-counts`' `recipesNotReadBySecondReader` (expect only the waiting recipes not yet read)
   and `recipesHeldBySecondReader` (the pair's price, about one shown recipe in six of what the rules show).

### The reader's batches, its own pause, readings that travel and judged holds (since `cleanup2/ck23-second-reader`)

One table (`plan."RecipeDietJudgedHold"`), one function (`plan."DietGateJudgedHoldsWritten"`) and three triggers:
`./db/apply.sh --dry-run` shows those and nothing else. The store version does not change, so no new build runs. On
staging, first:

1. The read-only role needs `SELECT` on `plan."RecipeDietReading"` and `plan."RecipeDietJudgedHold"` (neither is named
   `Diet%`).
2. Load the judged holds: `./ops/diet-judged-holds.py ops/diet-judged-holds/judged-misses.tsv` (dry run: expect 98 sent, more added by implication, and
   refusals only for recipes not live on that copy), then with `--apply`; keep the stamp. After the next cycle,
   `gate-counts` shows `recipesJudged` per set and the seven U5 recipes are flagged "Judged to contain" for their types.
   Undo: `--undo <stamp> [--apply]`.
3. The second reader with `ai-pause-all` on: `DietSecondReader:Enabled=true`, the host, and `ai-pause-diet-second-reader`
   off. Watch `GET /api/DietAdmin/second-reader` (per model the lane's own readings of the last 24 hours, from its decision journal, so an import does not count, and hours left) and the host's
   `/api/ps` (one model loaded at a time, a swap per batch of 100).
4. Readings made once are taken again: `./ops/diet-readings.py export --out readings.jsonl` on one copy, then
   `./ops/diet-readings.py import readings.jsonl` (dry run: the counts by reason) and `--apply` on the other; the offline
   scorer's answers files the same way (an older file with `--model`, `--prompt` and `--set`). Undo by the stamp.
5. `GET /api/Pipeline/auto-approve/waiting` gives the waiting reasons the checkpoint 9 harness gave, without a harness.

### Covering types, served-on foods, judged holds by what a type restricts (since `cleanup2/ck24-diet-gate`)

No schema change. The store version moves to `diet-store/2` (with `recipe-text/10`): a whole store build beside the active
one, as for every version move. The reader's prompt is unchanged (version 1, `27de91bd21cc1e9f`); its text signature is
`reader-text/2`, so the readings stored before are not current until they are read or imported again
(`diet-second-reader.md`).

1. Judged holds: `./ops/diet-judged-holds.py ops/diet-judged-holds/judged-misses.tsv` (100 rows) as a dry run. On a copy where
   the file was loaded before, the dry run adds the rows of the types the earlier loader missed: the second id of Egg
   Allergy, Fish Allergy, Shellfish Allergy and Gluten-Free, and every diet whose criteria cover a judged type (`heldFor` in
   the answer lists them; on the staging copy after checkpoint 10: 441 added, 432 of them implied, 98 already held). Then
   `--apply`; keep the stamp. Check `recipesJudged` in `gate-counts` for **every** set of each judged type name, 60701,
   60702, 60703 and 60085 included. A repeated undo dry run of a stamp already undone answers `alreadyUndone`, not `skipped`.
2. After the build: `/diet` of 88718 for Celiac Disease shows it held ("Named in the method"), and of the Approved recipe 24047
   (chocolate chips) for a Vegan at severity 4 held as "Ingredients not known".

### The two severe tiers and the allergy tier (since `cleanup2/ck26-allergy-tier`)

Staging first; production only in the one rollout, and both settings stay off there until the second reader's full pass, the
third reader's pass and the proof are done (owner's answer of 2026-11-29, second part).

1. `./db/apply.sh --dry-run`: one column `reference."Reference"."RestrictionKind"` (varchar 32, null), one table
   `plan."RecipeDietThirdReading"` (identity, key, a unique index on recipe and type, an index on the import's stamp), one
   function `plan."DietGateThirdReadingsWritten"` with three triggers, and the changed bodies of `plan."DietGateReadingsWritten"`
   and `plan."DietGateFeaturesWritten"`. Apply, then `psql -f db/fix-restriction-kinds.sql` (it prints the count per kind;
   the update is logged as one criteria write). Grant the read-only role `SELECT` on `plan."RecipeDietThirdReading"`.
2. Deploy. The store version moves (`allergy-tier/1`): a whole store build beside the active one. Nothing a household sees
   changes while `diet-allergy-tier` is off; `GET /api/DietAdmin/allergy-tier` lists no unclassed type.
3. Re-sign the second readings first (`ck24-diet-gate` step 4) so (c) reads them.
4. On staging only: turn `diet-allergy-tier` on in Platform features, wait for the whole cycle, read
   `GET /api/DietAdmin/allergy-tier` (per allergy type: shown 0, the holds by condition) and walk `/diet` of a recipe for a
   Milk Allergy household: "Not yet read by the third reader". `ops/diet-third-readings.py work --out DIR` writes the work list
   (about 74 files of 200 on the staging copy). Keep the files outside the repo: they hold recipe text.
5. The third reader reads each file and writes a readings TSV (recipe, type, text, verdict, food, reader, reader_version,
   read_at, evidence). `ops/diet-third-readings.py import FILE` as a dry run (expect `text signature differs` only for recipes
   changed since the list was taken), then `--apply`; keep the stamp. Undo: `undo STAMP --apply`.
6. Measure the tier on staging as the owner's bar asks (by construction: the work list's recipes, each read), then
   `ops/diet-third-readings.py export --out readings.tsv` on staging and `import readings.tsv` (dry run, then `--apply`) on
   production after the rollout: a reading is taken only where the production recipe's text is the one read.
7. Production, when the pass and the proof are done: turn `diet-second-reader-gate` on (the severe tier) and `diet-allergy-tier`
   on (the allergy tier) in Platform features, each with its own whole cycle; check `allergy-tier` and `gate-counts`. Turning
   either off is the undo; the readings stay.

### Bulk writers and restarts (since `cleanup2/ck27-part1`)

1. Apply the schema (`./db/apply.sh --dry-run`, then `./db/apply.sh`): no table changes; the diet gate's functions
   `plan."DietGateDeferFoods"` and `plan."DietGateFlushFoods"` are new and `DietGateClearFoods`, `DietGateProposalsWritten`
   and `DietGateWordingsWritten` are replaced. Without the setting a writer never sets, they behave as before.
2. Deploy. The diet gate's connections now show in `pg_stat_activity` as `nom-diet-gate <host> <pid>`. A restart no longer
   needs the runbook's R7 check to end an old backend by hand: the stopping process ends its own, and the starting one, once
   it holds the build lock, ends any left holding a transaction and logs `Diet gate build: ended backend ...`. Keep R7's quiet check and its after-check
   (no backend of the old container holding a transaction; the next `Diet gate build ... cycle` line has no `cycle failed`)
   for this rollout, as proof that it holds.
3. C1, the alias classification, can run: `aliases/classify?apply=false` (note `batches`), then `apply=true` (note
   `stamps`); the dry run's figures are the apply's. Undo: `aliases/classify/undo?sinceUtc=<T1>` as a dry run, then with
   `apply=true` (it is a dry run unless `apply=true` now), or `stamp=<one batch>` for one batch.

### An unproven link with clear words, and the covering answers (since `cleanup2/ck28-allergy-tier-links`)

No schema change. The store version moves (`allergy-tier/2`): the deploy starts a whole store build beside the active one; with
`diet-allergy-tier` off nothing a household sees changes (one rule outside the tier moved too: a model pick a person applied is
no longer an unproven link, one such pick on the staging copy). On staging, with the tier on after the whole cycle,
`GET /api/DietAdmin/allergy-tier` gives per type `heldByLinkWords` and `secondReadBy` (empty for Corn, Mustard, Celery and the
other types no answer covers; Peanut and Tree Nut for Nut Allergy); `/diet` of a recipe held by the new reason says
"Ingredient match not confirmed". `ops/diet-third-readings.py work` now gives about 51 files of 200 on that copy, the types no
answer covers among them.

### An alias names its food (since `cleanup2/alias-diet-words`)

No schema change; nothing to run on the alias table. Production holds C1's marks already; the rule changes how the
store reads them.

1. **Dry run, read only (production or staging).** List the trusted aliases the store may no longer read as their
   food's words, for review (a superset: the rule's exemption for a food whose own name joins foods, for an alias none
   of whose parts is the food, and its "x of the y" reading are not in it):

   ```sql
   SELECT a."IngredientId", i."Name", a."AliasName", a."SourceContext"
   FROM recipe."IngredientAlias" a JOIN recipe."Ingredient" i ON i."Id" = a."IngredientId"
   WHERE NOT a."IsDeleted" AND NOT i."IsDeleted"
     AND (a."SourceContext" LIKE 'deterministic:%' OR a."SourceContext" LIKE 'link:deterministic:%')
     AND (a."AliasName" ~* '\m(or|and|nor|each)\M|&|[[:alpha:]]\s*/\s*[[:alpha:]]' OR a."AliasName" ~* '\mgrains?\s+of\M')
   ORDER BY i."Name", a."AliasName";
   ```

   **Food by food, on staging first** (a fresh production copy that ran the rollout). Before the deploy, save the active
   build's food holds (read only, to a file on the operator's machine):

   ```sql
   \copy (SELECT s."CriteriaKey", s."RestrictionTypeId", f."IngredientId", f."Source" FROM plan."DietFoodFact" f JOIN plan."DietGateSet" s ON s."Id" = f."SetId" JOIN plan."DietGateBuild" b ON b."Id" = s."BuildId" AND b."State" = 'active' WHERE f."Verdict" = 1 ORDER BY 1, 3) TO 'holds-before.tsv'
   ```

   Note `GET /api/DietAdmin/gate-counts` per set, deploy, wait for the whole build's switch (`GET
   /api/DietAdmin/gate-build`), run the same `\copy` to `holds-after.tsv` and the counts again. The food holds lost are
   the `(CriteriaKey, IngredientId)` pairs of `holds-before.tsv` with none in `holds-after.tsv`
   (`join -v1 <(cut -f1,3 holds-before.tsv | sort -u) <(cut -f1,3 holds-after.tsv | sort -u)` after joining the two
   columns into one key). Read every lost pair whose old source is `alias` against the food's aliases: it may only be a
   food Y1 and Y3 name (Pepper, Cayenne Pepper, Mace, Cardamom Seeds and Saffron for Carnivore's grain; Arrowroot flour
   for the gluten and grain types; rice milk for the milk types; Fine Yellow Cornmeal for Celiac and Wheat) or another
   food whose lost word is a measure, an alternative it is offered beside, or another food's order of speech. A lost
   pair where the food really holds the restricted thing (its only word for it was a joined alias) is a stop: do not
   deploy to production; report it with the alias. Expected counts: Carnivore holds far fewer recipes (Pepper's 23,374
   recipes no longer held for `%grain%`), Celiac and Wheat show a few dozen more (Arrowroot flour, Fine Yellow
   Cornmeal), Milk a few more (rice milk); no severe set holds fewer than its judged holds, and the diet golden sets are
   green in CI. A type that drops more than that is a stop: read its dropped recipes before going on.
2. **Deploy.** The store version moves (`diet-patterns/9;diet-measures/3;alias-naming/1`): the first cycle builds a whole
   store beside the active one, which keeps answering until the new one is complete. No cycle, rebuild or step is started
   by hand. Undo: deploy the earlier image; its version builds again the same way. The link re-check's decision
   signature moves with `diet-patterns/9`; the committed per-class record in the release was scored under it, so
   `GET /api/FoodCatalog/link-recheck/status` shows `provenProblem` null.
3. **The moves the old reading held (optional, after the switch).** `GET /api/FoodCatalog/relink/preview` and
   `GET /api/FoodCatalog/compound/preview?rules=or-independent` now show the right moves the guard held as lowering
   (checkpoint 13: C5 64646 `finely chopped red bell pepper` off Cayenne Pepper; C6's 25 `arrowroot or cornstarch` lines
   off Arrowroot flour); apply each only as its preview shows (`relink/apply?maxLines=5000`,
   `compound/apply?rules=or-independent`), and its undo is `relink/undo?sinceUtc=<T>&restoreLowered=true` (a dry run
   first).
4. **C1 again** (only on a copy where C1 has not run): `aliases/classify?apply=false` now counts fewer marks; the
   difference is the aliases this rule refuses (no rule, counted as unchanged).

### Another recipe of the same book, named in words (since `cleanup2/referral-same-book`)

Staging checkpoint 13, Y2: three misses in 270 fresh allergy picks were book recipes whose method sends the cook to another
recipe of the same book by its name, not by its number: a jelly omelet "mix and cook plain omelet" (the book's plain omelet
is fried in butter: Milk), a caramel pudding that is added "to the cornstarch mixture" (the book's cornstarch pudding holds an
egg) and a chocolate ice cream strained "into the ice cream" (the book's ice cream takes eggs). `referral/2` reads only a
recipe named by its number. `DietBookReferral` (`referral/3`, part of `IngredientLineParser.ReferralSignature` and so of the
store version) reads it by rule, with no model:

- **Two forms.** A method sentence names another recipe of the book (same `SourceAttribution`) by its whole title, two words
  or more as the gate reads a title (numbering, a parenthesis and a leading "To make" dropped), not a name the recipe's own
  lines carry (the lines or their foods carry a word of it and every word of it the curated catalog knows as a food: "2 cups
  boiled rice" is no referral to Boiled Rice, "pour melted butter over" none to Melted Butter, but a coffee ice cream with
  cream on a line that is frozen "as vanilla ice cream" refers to Vanilla Ice Cream), and not a vessel after it ("the ice
  cream freezer"). Or the method, or a line that is
  itself such a phrase, names a preparation by a food: "the X mixture", "with X sauce", "filling of X" (mixture, batter,
  dough, paste, foundation, filling, custard, sauce, dressing, icing, frosting, syrup, stuffing, forcemeat, crust, pastry,
  meringue), where X is a word the curated catalog knows, the lines do not carry it as above, it is no modifier ("the hot syrup", "the
  following sauce") and no class word standing alone ("the fruit mixture"), and it is not the recipe's own dish ("the cake
  batter" of a cake).
- **Resolved in the book.** A mixture, batter, dough, paste or foundation is the recipe of the book whose title holds X ("the
  cornstarch mixture": Cornstarch Pudding), those that also name the preparation first; any other preparation only a recipe
  whose title names that kind and X ("filling of raisins": Nut and Raisin Filling), with a recipe whose whole title is X. A
  preparation that is itself a curated food's name and no recipe of the book ("with maple syrup") is read as that food by the
  method rules, not as a referral.
- **Three values.** No referral; found (at most 8 recipes); not found (none, or more than 8). For a severe set a recipe whose
  referral is not found is unknown with the reason `Referral`; one whose referral is found is read with each recipe it names,
  read alone by the same rules (its lines, title, method and judged holds), and is unknown with the reason `Referral` and that
  recipe's food when one of them is held for the set. A named recipe with a book referral of its own holds the recipe that
  names it. A diet of choice reads the recipe by its lines. The rule only holds: it never takes a flag or a hold away. The
  allergy tier counts any book referral as incomplete.
- **Kept current.** A recipe's fingerprint carries its referral, and each named recipe's lines, text, words, judged types and
  own referral. A cycle over the changes reads again every recipe whose named recipe is in its scope (the build keeps which
  recipe names which). A recipe added to a book later is found by the next whole cycle (every start runs one). Between a write
  to a named recipe and the next cycle, that recipe is held at once (as any written recipe is) and the recipe naming it keeps
  its decision for those seconds, as it did before this rule.
- **Measured on a copy of staging (read only, 2026-12-01, the store of v0.3.139):** of the 21,713 Approved recipes, 18,907
  are book recipes; 1,550 name a recipe of their book that is found and 77 one that is not. Newly held per type (shown
  before / newly held): Celiac 7,496 / 158, Wheat 7,845 / 163, Milk 4,711 / 92, Egg 8,155 / 210, Peanut 15,148 / 390, Tree
  Nut 14,538 / 385, Soy 12,501 / 349, Sesame 14,459 / 365, Fish 14,829 / 367, Shellfish 15,036 / 384, Sulfite 12,478 / 357
  (2.0 % to 2.9 % of each type's shown recipes; Milk 1.95 % to Sulfite 2.86 %). Most of the found holds come from a named recipe that is itself held as
  unknown (a word not understood, or one that builds on yet another recipe). All three Y2 recipes, checkpoint 12's fruit salad
  (120507) and checkpoint 13's side note (96962) are held. Golden rows: `diet-book-referral.tsv`.

No schema change. The store version moves (`referral/3`): the deploy starts a whole store build beside the active one, which
switches when complete. Operator check after it: `gate-counts` `recipesByReferral` rises by about the figures above for the
eleven measured types, and `/diet` of 139034, 57551 and 140984 says "Refers to another recipe" for Milk, Egg and Egg.

### Group types, a lost paste and a bare meal (since `cleanup2/group-food-facts`)

Staging checkpoint 14, Z8 and Z1 (section above). On production's data the change is applied by the deploy itself: the store
version moves, so the first start builds a whole store beside the active one and switches when it is complete; nothing is
written outside the diet store, and the old store answers until the switch.

1. Before the deploy, on the staging copy of production with the build that runs there: keep `gate-counts` (per set
   `recipesHeld`, `recipesUnknownWord`, `recipesByFoodWord`) and the Approved pool shown per severe type, as checkpoint 14 did.
2. Deploy; wait for `Diet gate build <n> active (switched)` and `gate-counts` with no set left to decide.
3. Expect, and read: only holds are added. Food facts gain rows of source `group` on the single-nut and single-shellfish sets
   only (`SELECT s."RestrictionTypeId", count(*) FROM plan."DietFoodFact" f JOIN plan."DietGateSet" s ON s."Id" = f."SetId"
   JOIN plan."DietGateBuild" b ON b."Id" = s."BuildId" AND b."State" = 'active' WHERE f."Source" = 'group' GROUP BY 1`), and
   no (set, recipe) pair that was held before is shown after. Mixed Nuts (#275940) carries a `group` fact for each of the nine
   single nuts, and its 74 Approved recipes are held for each. 29364 and 29368 are held for Celiac Disease and Wheat Allergy
   with the reason `Method`, 48632, 48630 and 48718 with `UnknownWord`; 104365 (Southern) is not held by its meal.
4. Read the Approved pool shown per severe type after the switch beside step 1: the single nuts and single shellfish lose the
   recipes of chestnuts, acorns, beechnuts, squid, crayfish and the like as well as the unnamed nuts and shellfish; Celiac,
   Wheat and Gluten Sensitivity lose the book recipes baked in a lost paste and the bare meals; a diet that is not severe and
   covers a member set (Low-FODMAP; any type whose criteria cover a single nut or a single shellfish) loses the foods the
   members now hold by their group; every other type is unchanged. Every judged hold still holds (`gate-counts` `judged`, and
   the 12,503 rows of the 2026-12-02 file).
   To see which of the file's pairs the rule holds by itself, on the staging copy only: take the file's load back with
   `ops/diet-judged-holds.py --undo <stamp> --apply`, wait for the cycle, list the file's (type, recipe) pairs with no flag
   in the active build (the file loaded into a temporary table, joined to `plan."DietRecipeFlag"` through
   `plan."DietGateSet"` by type), then load the file again. Pairs left open there rest on the judged rows alone.
5. Undo: deploying the previous build moves the version back and builds its store again the same way.

### What a purge took off a food that stays (since `cleanup2/purge-names`)

A purge of removed recipes deletes the aliases and replaces the names that only the purged lines held (`source-rights.md`,
"Names, dish groups and the diet gate"). The gate read them. On the checkpoint 14 copy the purge moved holds of 132 recipes
it did not touch, and released 47 (staging checkpoint 14, Z7). For each alias it deletes from a food that stays, and each
name it replaces, the purge now keeps the gate's readings of the text in `recipe.IngredientDietFreeze`
(`DietFrozenReading`, no wording). These are the name-pattern rule keys and word patterns it matched, whether it named
its food and counted, its line rules and its single words. A name also keeps its drink and dried-fruit readings, the
words aliases are compared with, and the category wording it was. `DietFoodCatalog` loads the rows as aliases with no
text, or as the food's frozen name while the food still carries the name the purge gave it. The food decision, the
vocabulary of a curated food's trusted aliases, a line's group and fallback words, and the words a recipe's lines carry
read them where they read the text. A frozen name is read as the old name for every rule and word pattern of the purge
(the rules the new name would have matched and the old did not are kept as `NotLike` and `NotWordRaw`); a rule that did
not stand then, a pattern added or a scoped type renamed, also matches the name the food carries, or the old name where
its pattern matched it for any type, so a later rule still reaches a food whose lines stand. A food with no row reads
exactly as before, so no store version moves and nothing is rebuilt at deploy.

Operator check after each purge batch on a rehearsal: `gate-counts` and the (set, recipe) flags of the recipes not
purged are unchanged by the next cycle. Food facts of the purged foods themselves may go; they have no line elsewhere.

### A referral names a dish the recipe does not make itself (since `cleanup2/referral-precision`)

Staging checkpoint 14, Z2: of 40 recipes `referral/3` newly held, 9 rested on a named recipe that holds the food, 15 named the
right recipe but were held only because that recipe is itself held as unknown, 11 were wrong referrals (the recipe's own food
or mixture, a sugar stage, a size, the wrong sauce, a cream sauce among more than 8 titles counted as not found though the
book's plain CREAM SAUCE is clear) and 5 showed no referral in the stored text. Three of the five were words read together
across words the title does not hold ("soak barley while the soup is boiling" read as Barley Soup, "between layers of cake"
as Layer Cake, "cream it as other fondants" as Cream Fondant); the other two do name a recipe of the book ("sweet sauce may
be sent to table", "make a cold sauce for them"). `DietBookReferral` at `referral/4`, by rule, no model, three values as before:

- **Said as the title says it.** A title matches only where the method says its words in order with no word between them
  that the title does not hold, and none the title holds left out but its small words ("plain cake" is no Plain Pound Cake);
  where titles overlap only the longest is read ("steamed apple dumpling" is not also Apple Dumplings). After it a vessel, a
  tool or a size ("layer cake tins", "a griddle cake turner", "cut tea biscuit size") is no referral.
- **Not the recipe's own.** A name the lines carry stays the line's food; so does it with a state the food is in ("some
  boiling sugar"), with the mixture or batter it is made into ("the chicken mixture"), and after a "the" said right before
  the name with a participle ("the stewed peaches", "the shredded cabbage") or with a preparation the recipe makes itself or
  uses in its own work ("the chocolate icing" it spreads, "the raspberry syrup" it pours over), as long as a word of it is
  carried outright (an egg's white does not make "the white sauce" the recipe's own). A preparation the method only serves
  beside the dish stays a referral ("serve with the brandy sauce" of a pudding whose brandy is its own), and so does one after
  "the same as" ("make the same as cranberry sauce"). Also none: the recipe's own dough or batter
  when its lines carry flour or meal ("the biscuit dough"); what the method says it makes ("make a cream sauce of three cups
  of milk", "strawberry sauce made as follows"); the recipe itself ("these drop-cakes", "fruit puddings of this kind"); the
  mixture of what it mixes ("the mixture of juice and water": a mixture, batter, dough or foundation is named by a food
  before it, never after "of"); what a named recipe is made of ("a French dressing of lemon and olive oil" is the book's French
  Dressing); a stage a boil reaches ("boil the sugar to barley sugar"); a clause that begins by telling the cook what to do
  ("Cut sandwiches in strips"); a likeness ("roll up like jelly roll", "thicker than for vanilla wafers", "in the manner of
  buckwheat cakes"; "as" and "the same as" still refer, since "freeze as vanilla ice cream" and "line a form with bread the
  same as Charlotte of Apples" may carry the named recipe's foods, and so does "like" after a verb that makes, prepares or
  cooks: "make like cream sauce", "prepare the sauce like vanilla sauce", "cook like scrambled egg"); an imitation
  ("mock-turtle soup", "called mock cherry pie"); what the recipe is for or eaten with ("For apple puddings.", "ready for
  such goods as Cream Walnuts", "delicious for fried oysters", "intended to eat with roast pork", "answers for Ice-Cream
  Cake", "the cutter you use for Saratoga potatoes"), while "use recipe for Soft Custard", what a sentence goes on to say
  after its "For the filling," or "For caramel custard" ("use Lemon Custard", "add caramel sauce") and a paste or a
  proportion "used for the apple dumplings" still refer; and a food offered among others ("beef steaks, mutton-chops, or any
  kind of meat"), which is the title the choice follows in its list, not every title of the sentence ("cook plain omelet,
  adding sugar or some jelly" still refers). "Make X of" is the recipe's own X only with "a", "an" or "some" before it
  ("make a cream sauce of three cups of milk"; "make white crackers of milk" is the book's White Crackers).
  "Paste" is now a finished preparation (puff paste, pie paste), not a mixture.
- **Resolved to the plain recipe.** The candidates of one name are gathered from both forms (a sauce named by its whole title
  also gathers the titles that end with it: "Rich Wine Sauce", "Brandy or Wine Sauce" for "wine sauce"). The book's plain
  recipe of that name (the title is the name and nothing more) stands for it when there is one: "Cover with Cream Sauce" is
  CREAM SAUCE, not a not-found among a dozen fish dishes with cream sauce. Else the titles that end with the name, never a
  dish served in or with it ("Salmon and Caper Sauce", "Carrots in White Sauce", "Whipped cream in cups"); of those a title
  for another dish ("Wine Sauce for Game", "Sweet Sauce for Venison") is left out where another fits the recipe's title, and
  always when the recipe is a sweet dish (pudding, cake, fritter, dumpling, tart, custard, pancake, puff, snow, trifle,
  souffle, blancmange, charlotte, sherbet) and the title is for none. A name the book has only as a dish served with it is not
  found; one that is a curated food's name and the book has only served in something ("whipped cream") is that food.
- **The unknown hold counted apart.** A found referral still passes on its named recipe's hold (the safe side, as the lead
  kept it), but the store records why: `Referral` (12) when a named recipe contains a food of the set or the referral is not
  found; `ReferralUnknown` (22, new) when no named recipe contains a food of the set and one is held only as unknown (a word
  not understood, no readable line, a referral of its own). The recipe page names it "Refers to a recipe not known";
  `gate-counts` counts it as `recipesByReferralUnknown`, apart from `recipesByReferral`. No schema change (the reason is a
  smallint).
- **Measured on the same read-only copy of staging as `referral/3`** (v0.3.139's flags; the catalog table from curated names
  and USDA descriptions, without trusted aliases): of 18,907 Approved book recipes 1,363 name a recipe that is found (was
  1,550) and 91 one that is not (was 77). Newly held per type, `referral/3` -> `referral/4` (of the latter: named recipe
  contains / not found / named recipe only unknown): Celiac 158 -> 123 (46 / 12 / 65), Wheat 163 -> 126 (49 / 12 / 65), Milk
  92 -> 72 (32 / 6 / 34), Egg 210 -> 163 (42 / 16 / 105), Peanut 390 -> 303 (3 / 60 / 240), Tree Nut 385 -> 299 (15 / 56 /
  228), Soy 349 -> 278 (32 / 43 / 203), Sesame 365 -> 281 (0 / 49 / 232), Fish 367 -> 280 (6 / 59 / 215), Shellfish 384 -> 300
  (0 / 61 / 239), Sulfite 357 -> 288 (67 / 46 / 175). Precision: on a fresh draw of 40 found referrals that newly hold (none
  of them read before), read after the review's changes, 37 name the recipe the method means (two of them by the precedent
  that a manner said with "as" refers and that two recipes of one name are both read; 35 counted strictly); the three wrong
  are a sauce the recipe makes itself ("a very thick brown sauce", "make a cream sauce, using ...") and an imitation that
  the imitation rule now leaves out. Every Approved book recipe whose `referral/3` referral `referral/4` drops or narrows was
  listed, whatever its flags (403 recipes), and the 223 that are not the same name resolved to its plain recipe were read:
  each is a wrong referral of `referral/3`, still held as not found, or one of seven true referrals said in words no title
  rule reads ("one stuffed head of fresh mushroom", "as for plain cakes", "lemon sauce with egg" for Lemon Sauce--Egg,
  "Omelettes of Herbs" for Omelette with Herbs, a variant sentence, a line's "dough of loaf bread", "if you use the bread
  dough"), none of which opens a type today (two are held for the type by their own unknown words). The build report lists
  them. The three Y2 recipes, 96962 and 120507 stay held, and every `br-*` golden row holds its outcome. Golden rows `br-rp-*`
  and `br-rpr-*` in `diet-book-referral.tsv`.

No schema change. The store version moves (`referral/4`): the deploy starts a whole store build beside the active one, which
switches when complete. Operator check after it: `gate-counts` `recipesByReferral` plus `recipesByReferralUnknown` per type
falls by about the figures above against `referral/3`, `/diet` of 139034, 57551 and 140984 still says "Refers to another
recipe" for Milk, Egg and Egg, and `/diet` of 80422 (Eggless Rice Pudding, Egg) says "Refers to a recipe not known".

### A dish used but not made, group words and period nut meats (since `cleanup2/dish-used-not-made`)

The lead's decisions of 2026-12-02 on wave 40's open items, on the rule that an unknown is held for a severe type, read by
one table of reference data, `Contents/diet-held-words.tsv` (`DietHeldWords`, `held-words/1`; its fingerprint is part of the
store version):

- **A dish the recipe uses but neither makes nor names a recipe for (decision 5).** 52006 Strawberry Cake (Whitehouse)
  spreads its fruit "between the layers of cake" and makes no cake; `referral/4` rightly finds no referral, so the method's
  dish word held it for Celiac Disease and Wheat Allergy (by `%cake%`) and Egg Allergy (by its meringue) and showed it to Milk
  Allergy, by the accident of which type's patterns name a cake. A book method that uses a baked good or a custard as a food
  (`DietHeldWords.UsedDishes`: a portion of a cake or a roll or a cake something is spread on, `DietRecipeText.Portions`, and
  a dish word of a method sentence) while no line carries it is now unknown, with the reason `Method`, for every severe type
  whose foods the dish ordinarily holds: the classes of its lost rows in `diet-dish-words.tsv` (at least half of the recipes
  titled by it are flagged for the class), read over the web recipes where 20 or more carry it and over every recipe
  otherwise; `DietHeldWordsTests` checks the table against that file. Cake, bread, bun, cookie, gingerbread, jumble, muffin,
  roll, rusk, wafer: egg, gluten, milk, wheat; biscuit, cracker, shortcake: gluten, milk, wheat; pastry: egg, gluten, milk, soy,
  wheat; custard: egg, milk; macaroon: egg, tree nut. The over-hold is kept small where a rule can tell: a recipe whose lines
  give all the dish is made of makes the dish itself and is read by its lines ("Water Layer Cake" of flour, sugar and water
  stays clear for Milk): a flour or a meal in the measure a dish is made of, never a starch, a spoonful or a flour "to
  thicken", which thicken a filling or a glaze spread on a cake the recipe does not make; a custard's egg and its milk or
  cream, an egg white read only as "whites" or "whites of", never the white of "white sugar" or "white wine"; a dish a referral names ("between layers of Sponge Cake" of a book with a Sponge Cake)
  is read through that recipe; a dish word followed by a vessel, a tool or a likeness ("custard cups", "biscuit cutter",
  "pastry bag", "wafer-like slices", "a pasty consistence"), denied ("but not pasty"), likened to ("knead like bread"), the
  oven's earlier load ("after the bread is done"), a bit of bread that tries the fat, and cakes or rolls the method shapes the
  recipe's own mixture into ("form into cakes"; not "into a cake mould", nor a cake "cut into small cakes") are no food. The allergy tier counts a used dish as incomplete.
- **Seafood (decision 1).** "seafood", "sea food" and "shell fish" name the shellfish without saying which: a line or a
  line's food that says only that is unknown, with the reason `UnknownWord`, for Shellfish Allergy and each of its members,
  whatever food the line is linked to (119642 Roll-Ups, 119772, 81745 "cold boiled fish or shell fish"). A seafood seasoning
  or sauce is held too (safe side), although the `%seafood%` pattern names it as an exception for Fish and Shellfish Allergy's
  own reading. A line that also names a member ("shrimp or seafood seasoning") is read by that member's rule.
- **An open list (decision 2).** What a line names after "or other", "and other" or "any other" is read alone
  (`DietRecipeText.OpenTails`): "walnuts, pecans or other nuts" names Tree Nut Allergy for the single nuts it does not name,
  and 49596's "lobster, crab, shrimp, other sea food" holds Clam, Oyster, Mussel and Scallop Allergy. A line that names a key
  of a group no member of which is a group (Tree Nut Allergy, Shellfish Allergy) and ends its list with "etc." or "and the
  like" (`DietRecipeText.OpenList`) names that group the same way (51512 "pumpkin, cashews, almonds, etc.").
- **Period nut meats (decision 3).** Protose, nuttose, nuttolene, trumese, nutmese, Emprote and "Nutter" (the Battle Creek
  foods, made of nuts, peanuts and wheat gluten) are unknown, with the reason `UnknownWord`, for Tree Nut Allergy and its
  members, Peanut Allergy and the gluten types, whatever food the line is linked to: the corpus links protose to Fresh Coconut
  Meat. Milk and Soy Allergy do not read them.
- **Which types hold a word.** A type holds a word of the table when its criteria read one of the word's classes
  (`BrandedConsensus.Reads`); a member type whose criteria read no class (Walnut Allergy, Shrimp Allergy) holds what its
  nearest group type reads (Tree Nut Allergy, Shellfish Allergy; not Nut Allergy, whose member Tree Nut Allergy is itself a
  group). No type name appears in the code.

Every rule only adds holds: no hold is taken away, so no miss opens. Versions: `held-words/1`, `recipe-text/13` (open tails,
portions, the flour and egg lines), `diet-type-groups/2` (the open-list group reading). No schema change.

**Measured on the read-only corpus copy** (the export of staging after checkpoint 13, books with their lines, foods and
methods; the catalog from curated names and USDA descriptions, without trusted aliases), by building the store in memory
for the 18,907 Approved book recipes and the 1,402 recipes of production's judged-hold file (its 95 web recipes from the
file's evidence line), before and after: no (type, recipe) pair held before is shown after. Newly held Approved book recipes
per type: Milk 77, Egg 85, Soy 31 (pastry), single nuts 9 to 11 (macaroons and the nut meats), Tree Nut and Peanut 4, Celiac,
Wheat and Gluten Sensitivity 2, the shellfish types 0; the review's three narrowings of what makes a dish (a custard's egg
and milk, a thickening flour, a cake mould or a cake cut up) add 37 pairs on 29 recipes over the corpus loaded (Egg 16, Soy
13, Milk 5, Celiac, Wheat and Gluten Sensitivity 1: pies lined with pastry the lines do not make, toast served with a soup
thickened by a spoonful of flour, a cornstarch filling spread between layers of cake) and take none away. Of the judged file's 12,503 pairs the rules now hold 12,449 by
themselves (12,237 before, in the same build); the 54 left rest on the judged rows alone: "ground nuts" (four recipes, read as
groundnuts, peanuts, for the single tree nuts), "trail mix" (62309) and "butter the size of a small nut" (100134, no nut).
The judged holds therefore stay loaded.

Operator check after the deploy (the store version moves, so a whole store is built beside the active one and switches when
complete): `/diet` of 52006 says "Named in the method" (reason `Method`) for Milk Allergy; 119642, 119772 and 81745 are held
for every shellfish type and 49596 for Clam and Oyster Allergy with no judged row needed; a protose recipe (97324) is held for
Celiac Disease and Peanut Allergy; and, on the staging copy only, the judged-file check of "Group types, a lost paste and a
bare meal" step 4 leaves about the 54 pairs above open.

### State words and the side-effect check (since `cleanup2/store-side-effects`)

1. **Before the deploy, on the staging copy**, take the (set, recipe, verdict, reason) snapshot of the active build, as the
   checkpoints do.
2. Deploy. The store version moves (`diet-food-words/6`), so a whole store is built beside the active one; after the switch,
   take the snapshot again and compare. Expected: no pair is newly held; the pairs released are those held only by a line
   whose only unknown word was a state word (about the 112 recipes of checkpoint 15's relink release that hold "pounded" or
   "pulverized", 8 of them Approved, for every severe set, with the nut sets joining, and the recipes with "bruised",
   "scalded", "sieved", "riced", "slivered" and the like on a line read by its words: of the 99,216 book recipes of the
   checkpoint 15 export, 774 hold such a line on a food that is no curated food's name). Record the count per type and the
   Approved among them, and read the released recipes for a miss: a state word adds nothing, so a recipe released is read by
   the same other words that clear a line without it.
3. **Nut-meats relink:** `POST /api/FoodCatalog/link-recheck/nut-meats?apply=false&sampleSize=200` now answers `sideEffects`.
   Expect `checked` true and `pairs` 0 (no word of the 21 aliases moves a reading once "pounded" is a state word). Stop on any
   pair; the apply refuses then too, with `problem` saying so. On `checked` false, `problem` says why (no active build of the
   store's version, or its sets not yet the criteria's): wait for the cycle and run the dry run again.
4. Any re-check set's dry run and the catalog-name check's dry run answer `sideEffects` the same way; stop on any pair before
   applying.

### Vacuum of the store's tables and the write log's size (staging checkpoint 15, A9)

`plan."DietRecipeFlag"` is the store's largest table (about 1.6 GB with 7 million rows on the checkpoint 15 copy). A
`VACUUM (ANALYZE)` of it starts a parallel index vacuum (`max_parallel_maintenance_workers` is 2), which fails in the
database container's 64 MB `/dev/shm` with "could not resize shared memory segment ... No space left on device". Vacuum
it with `VACUUM (ANALYZE, PARALLEL 0) plan."DietRecipeFlag"` (5 s there), or `SET max_parallel_maintenance_workers = 0`
first in the session; vacuum the other tables one at a time. The write log `plan."DietGateWrite"` is drained by every
changes cycle, but a writer that touches many foods (a purge's renames, a sweep, a relink) leaves its dead rows behind:
after the purge of 8,990 recipes it held 507 MB with 0 live rows on checkpoint 15's copy. Checkpoint 16 (B9) found the
same purge leaves a backlog too: 7.2 million live rows (about 2 GB), which the store consumes `WriteBatch` (500,000) rows a
cycle; the first cycles consumed nothing for about 15 minutes ("0 decided", rows held by a food write released unread),
then the log drained in about 12 minutes, with no diet row moved. Wait until `SELECT count(*) FROM plan."DietGateWrite"`
answers 0, and only then vacuum it, with `VACUUM (ANALYZE, PARALLEL 0) plan."DietGateWrite"` like `plan."DietRecipeFlag"`;
size figures taken before that count the backlog.

### Over-holds of the group, dish and meal rules; ground nuts, trail mix, one list of products (since `cleanup2/over-holds-42`)

Staging checkpoint 15 (A1, A3) and the fourth lead note of 2026-12-02. Every change is by rule, with the finding's recipes as
tests (`DietOverHoldsTests`) and golden rows `dg-oh42-01` to `-08`:

- **A bare meal on any line (A1).** 48632 SEED CAKE (6) of Dr. Allinson's book was shown for Celiac Disease and Wheat
  Allergy: its "twice their weight in meal" sits on Fine Yellow Cornmeal, and the bare-meal reading passed over lines a lane
  had given a kind of no food (note, instruction, equipment; the line lanes give such kinds to food lines: "pepper and salt"
  as a note, "buttered bread" as an instruction). `DietRecipeText.BareMeal` now reads every line of a book recipe, whatever its
  kind, and whatever food it is linked to. On the in-memory corpus copy the Allinson line is held by the earlier rule too, so
  the kind is the likely cause on staging, not a proven one; the judged row stays loaded until a checkpoint shows 48632 held
  by the rule alone.
- **A book's bare meal is corn meal when the book names corn meal nine times in ten (A3).** `DietRecipeText.CornMealBook` also
  takes a book whose lines name corn meal ("corn meal", "Indian meal", "maize meal", "cornmeal") at least ten times and in at
  least nine in ten of the meals of a grain they name: Housekeeping in Old Virginia (19 corn meals, one "unbolted wheat meal")
  and Lea's Domestic Cookery (29 corn and Indian meals, one oatmeal, one "com meal"). Their egg breads, batter cakes, pones,
  journey cakes and fried oysters "dipped in meal" are corn dishes. A book whose other grain meals are more than one in ten
  (Aunt Caroline's Dixieland, Things Mother Used to Make, Alcott's Vegetable Diet) keeps its bare meal unknown: the over-holds
  of 129164 and 29111 stay, as the rule cannot tell their meal.
- **What a group passes to its members (A3).** A group set's fact of a food passes to its members only when it is the group's
  own reading of the food (its name, description, aliases, category or contents: Mixed Nuts, nut butter, chestnuts, acorns,
  crayfish) or a consensus that the food usually holds the group's foods (Trail Mix); an unknown the branded consensus gave
  only because the food's category is read (Farina, Crisp Rice Cereal, Corn Flakes, Shredded Wheat: a few breakfast cereals
  of the category name tree nuts) does not, nor a split whose makers state the group's class in fewer than one in five of the
  statements read (`GroupSplitShare`; Cooked Oatmeal, 19 of 118, the flavoured oatmeals). The group itself still holds them.
  A split of at least that share (Granola, 195 of 388; Macaroons, 16 of 69; brownies, 8 of 38) still passes: its food's own
  recipe commonly holds some of the group's foods, which may be any member's (60601, a granola, was judged right at
  checkpoint 15). Almond Allergy reads the tree nut class of the consensus by its own probe word, so it keeps its own unread
  facts on the cereals.
- **A line that names its member (A3).** A member set does not hold a line by a fact its food took from a group when every
  line on that food names members of each group the set belongs to and nothing of the group once those members' words are
  taken out (`DietGateStoreBuilder.MemberFoodsOf`, `GroupRules.NamesMembersOnly`): "⅓ cup toasted pine nuts" on Roasted Shelled
  Piñon Nuts (a food Tree Nut Allergy holds and Pine Nut Allergy's `%pine nut%` misses) is no longer held for Pistachio or
  Cashew Allergy, nor "1 cup brazil nuts" on the dried brazilnuts (one word, which `%brazil nut%` misses) for the other single
  nuts; Pine Nut and Brazil Nut Allergy hold them by the line. A line that names nuts of a mixture beside the nuts it lists
  ("chopped nuts (pistachios, walnuts, almonds, pecans, or a mixture)", 39960, A2) keeps the group's fact for the nuts it
  does not name, since its "nuts" is read by the group's own rule once the named ones are taken out; a line "piñon nuts", which
  no member's pattern names, is still held for the other single nuts (the rule cannot tell a nut no member names from a
  member its words miss). The crayfish tails of 126998 are a lobster by the label terms ("langoustine"), so the single
  shellfish types other than Lobster no longer hold them, as checkpoint 15 judged crayfish held for them an over-hold.
- **Wafers, a biscuit syringe, a crumb that tests the fat (A3).** A baked mixture laid or dropped on wafers or rice wafers (the
  edible paper it bakes on: 28729, 48614), a "biscuit syringe" (106532, 106859) and a crumb of bread in a sentence that tests
  the fat ("To test Crisco, heat until a crumb of bread becomes a golden brown": 141405, 46662) are no dish the recipe uses
  (`DietHeldWords.UsedDishes`). Wafers laid between ice cream, or a crumb that coats the food, are still read.
- **Ground nuts, trail mix (fourth note, 1).** "ground nut" (two words, any plural, or with a hyphen) and "trail mix" are
  group rows of `diet-held-words.tsv`: unknown, with the reason `UnknownWord`, for Tree Nut Allergy and every single tree nut
  (trail mix also for the peanut types), whatever food the line sits on (113476, 120897, 141585, 81712, 62309). A line that
  also names, for each class of the row, a member of a group of that class whose members are no groups ("ground nuts
  (walnuts)") is read by that member's rule; a trail mix's peanuts are of a class no such group reads, so "trail mix with
  almonds" or "trail mix and walnuts" stays unknown for every nut and peanut type it does not name (review of the branch); a
  peanut names no tree nut, so Peanut Allergy's reading of "ground nuts" as groundnuts no longer keeps the row from the single
  tree nuts (`HeldWordsOf` reads the member exception only for the nearest group).
- **One list of period products (fourth note).** Nuttoria and fibrose join the products of `diet-held-words.tsv` (held as
  protose is), and `NutMeatLines` reads its products from that table, so the nut-meats relink and the diet gate keep one list.
  The relink moves nothing it did not move before (`nut-meats/1`).
- **Not changed.** Sea urchin is held for the single shellfish through the vocabulary's FARE row "sea urchin" of the shellfish
  class (no member names it), the kind checkpoint 14 kept for squid and snail; "sea" alone holds nothing. Sea Cucumber linked
  to "Irish moss" (114995) and "Nut Cakes" titles of yeast doughnuts are link and title faults the group rule cannot see.

Versions: `held-words/2`, `diet-type-groups/3`, `recipe-text/14`; the store builds whole beside the active one. No schema
change.

**Measured on the read-only corpus copy** (the 99,216 book recipes of the staging export, every status, the catalog from
curated names and USDA descriptions without trusted aliases, built in memory before and after for 29 severe types):
released (type, recipe) pairs: each single tree nut but Almond 123 to 132 (Farina 81, Cooked Oatmeal 10, other breakfast
cereals 26, a rice cake and a corn cake 2, a brazil-nut or hazel-nut line naming its nut 4 to 13), Almond 12 (the named nuts
10), Peanut 117 (cereals), Tree Nut Allergy 2 (a rice
cake and a corn cake, held only by Nut Allergy's peanut-side unknown), Celiac Disease and Wheat Allergy 6 each (the
Virginia and Lea bare meals), Milk Allergy 4 and Egg Allergy 2 (wafers, syringe, crumb), each single shellfish but Lobster 1
(126998); entered: the five ground-nut recipes for every tree nut type (47 pairs). Every release that is not a breakfast
cereal was read with its lines and method (27 recipes): none holds the released type's food; the cereal releases are the
farina puddings, mushes and porridges of A3. Of the judged-holds file of 2026-12-02, the corpus holds 11,638 pairs by rule before and 11,674
after (the 36 ground-nut pairs); none is released.

Operator check after the deploy (staging first): `/diet` of 61428 shows it to Pistachio Allergy and holds it for Pine Nut
Allergy; the farina puddings 105176 and 111351 are shown to the single nuts but Almond (Almond reads the cereals itself) and
held for Tree Nut Allergy; 113476, 120897, 141585 and 81712 are held for every single tree nut by `UnknownWord` with the
judged rows undone (staging only); 106532 and 141405 are shown to Milk Allergy unless another line holds them; 93378 is
shown to Celiac Disease and Wheat Allergy; 39960 and 42181 stay held for every single nut they do not name; and no (set,
recipe) pair of the judged-holds file is shown. The single-nut pools rise by about the released counts above times the share
of Approved recipes, and Peanut Allergy's by its cereals.

## Release proof (staging checkpoint 16, B1 to B6; lead notes of 2026-12-02, sixth and seventh)

v0.3.143 released 417 recipes from an allergy or Celiac hold; of 200 read, 4 were misses and 10 doubtful. The lead's rule
since then: a build releases a hold only where a rule proves the recipe free, and the next checkpoint reads every recipe that
leaves an allergy or Celiac hold. Every rule of this section only holds; each is reference data or a rule of text, never a
type name in code, and the reading stays three-valued (an unknown is held for a severe type).

- **B1, a corn-meal book's bare meal is corn.** `recipe-text/14` reads the bare meal of a corn-meal book
  (`DietRecipeText.CornMealBook`) as corn meal and so released the gluten types, rightly, and the corn types with them
  (29333, 29400, 93366, 93378, 93379, 93434, 93436, 93608, 94462, 128445). The meal line now holds every severe set whose line
  rules read a meal of corn ("corn meal", "Indian meal", "maize meal": `Words.CornMealKeys`) as containing it, with the
  reason `Line` and the meal line's food (`Reading.CornMeal`, `SetState.CornMealCriterion`); the gluten types stay released.
- **B2, a quoted dish name is a referral.** A whole title of another recipe of the book that the method sets in quotation
  marks is that recipe even where a line carries its words (113393, "Fill with 'German spinach'", the book's German Spinach of
  butter and whipped cream, whose line "German spinach" sits on Spinach; `DietBookReferral`, `referral/5`).
- **B2, a state word never releases a recipe that names a dish it does not make.** Where a recipe's method refers to another
  recipe of its book (found or not), uses a dish it neither makes nor names a recipe for, or names a dish its lines do not
  list, or whose title names a food no line names or a dish the recipe is for that its method uses (`Reading.NamesUnmade`:
  128447 "Corn-Meal Cake with Apples and Suet", whose lines lost the meal, shown to Corn Allergy by v0.3.143; 45458 "Filling for
  Chrimsel", "Fill hollow center of chrimsel with mixture", shown to the gluten types and Egg Allergy; both found reading the
  corpus releases of this branch), or whose method uses a prepared dish of `diet-dishes.tsv` (crumbs, toast, a crust, a white
  sauce) that no line names and whose resolved contents the lines do not all give (`Reading.UsesPrepared`: 59143 and 131818
  Potato Croquettes, "Shape, egg and crumb, and fry", shown to Corn, Soy and Sesame Allergy; found reading every corpus
  release in the branch review; "Make a white sauce of the butter, flour and milk" is made by the recipe), its lines read each state word (`DietFoodWords.StateWords`: riced, pounded ...) as a word no curated food knows, as
  before `diet-food-words/6` (`DietGateStoreBuilder.Stated`, `diet-food-words/7`). A line that itself names a dish, a
  baked good or a custard of `diet-held-words.tsv` ("cake") or a dish of `diet-method-dishes.tsv` no curated food knows,
  reads its state word so in every recipe, book or web: a line is a part of the recipe, so the dish it names is one the recipe
  uses (the branch review's RP-1: 133490 "a heaping spoonful of good yeast cake pounded", a period yeast cake set with meal,
  was released for Corn Allergy). Elsewhere a state word is understood as before.
- **B3, pinders and ground-peas.** `diet-vocabulary.tsv` gains the peanut label rows "pinder", "ground pea" and "groundpea"
  (goober was there), so Peanut Allergy and Nut Allergy read them in lines and methods (135663, "parched pinders"). The period
  "ground-nuts", with the hyphen, are a contents row of `diet-held-words.tsv` for the tree nut and peanut types, held whatever
  nut the line names besides (116707's hold for the single tree nuts is kept, B6; "almonds or ground-nuts", 109429, is held for
  Pine Nut Allergy by rule as well as by its judged row); "ground nuts (walnuts)" in two words stays read by its group row.
- **B5, decision 4: contents rows.** A new kind of `diet-held-words.tsv`, `contents`: a food whose contents its name does
  not tell, held as unknown in a line, a food's name or a book recipe's title (the reason `Title`, `HeldTitleWordsOf`: 68326
  Excellent Mead) whatever members the text names besides. Rows: brandy, cognac, rum, wine, mead, grape juice, prepared
  mustard, made mustard and Dijon for the sulfite types; Worcestershire, Worcester sauce, yeast and brewer's yeast for the
  gluten types (Celiac Disease and Wheat Allergy); sweet meat and sweetmeat for the tree nut, peanut and sulfite types. A
  contents row's made column lists clearing words, read only beside the word (before it, with at most "of" and one word
  between, or right after it): "yeast" is not read where dry, active, instant, compressed, cake, granulated, rapid, quick,
  nutritional, envelope, package, packet or sachet says which yeast it is ("1 package active dry yeast", "1/2 cake of
  yeast", "1 yeast cake"), so modern dry yeast is not held while the period books' "a gill of yeast" is (100027), and so are
  "a teacupful of fresh yeast" (fresh yeast is the period books' home or brewer's yeast), "1/2 cup liquid yeast or 1/2 yeast
  cake" and "1/2 cup yeast and 1 cup granulated sugar" (review RP-2). A row word that ends in y is read in its plural and as a
  participle too: "brandies", "brandied peaches" (review RP-4). Contents rows are no period products: `NutMeatLines` reads only the
  product rows.
- **B5, decision 4: nuts named as examples.** A recipe is unknown, with the reason `UnknownWord`, for every member of a
  group type when a line or a book recipe's method sentence names a member after "for instance", "for example", "such as" or
  "e.g." (96336 Nut Relish, "For instance, 2 parts Brazil nuts ...", was shown to Cashew, Macadamia, Pistachio and Walnut
  Allergy), or names a member in a sentence whose "or other", "or any other" or "or some other" leaves the group open
  ("almonds or any other nuts"). A sentence does not end at the full stop of "e.g.", a single letter or a measure ("oz.",
  "lb.", "tsp."), so "Use any nut you like, e.g. pecans." names its pecans as an example (review RP-3). An "or other" that
  leaves another kind open ("fry in butter, cottolene or other fat" beside
  "fine oysters") says nothing of the group (`DietRecipeText.Examples`, `ExampleGroupsOf`). The members it names keep their
  own `Line` holds.
- **The sixth note: crustaceans of no member type.** A new kind `kin`: a food of a group type's class that no member type
  is. Rows crayfish, crawfish, crawdad, ecrevisse, langoustine, langouste, scampi and krill, class shellfish, member foods
  shrimp, crab and lobster: unknown for every member type whose criteria read one of those foods (the crustacean members),
  never for the molluscs, whatever members the line names (126998's crayfish tails, which the label terms read as a lobster,
  are held for Shrimp and Crab Allergy again). A member set carries the row's key `kin:<word>` in its held classes
  (`GroupSets`).
- **Not taken.** Sea urchin and the "Nut Cakes" titles (the wave 42 builders' open items) would release over-holds no rule
  proves free; they stay held. The retention items of B6 (134128's possibly low reading, 120227's allowed bound, 68160) belong
  to the retention reader and are not changed here.

Versions: `held-words/3`, `recipe-text/15`, `diet-food-words/7`, `referral/5`; the diet vocabulary gains three label rows,
which `DefaultRestrictionCriteria.EnsureAsync` adds to Peanut and Nut Allergy where their criteria are untouched defaults
(`scores/link-recheck-classes.json` re-recorded for the moved decision signature; its proven classes are unchanged). The
store builds whole beside the active one. No schema change. Tests: `DietReleaseProofTests`; golden rows `dg-rp-01` to
`-14`.
