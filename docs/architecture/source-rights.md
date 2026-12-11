# Source rights: a source's rights as an engine property

What NOM may do with a web source, and with the recipes it took from it, is decided by rule from
recorded facts, not by a judgement each time. The facts are the source check's stored report
(`recipe."SourceCheck"."ReportJson"`, scraper rule `source-check/6`; stored `source-check/5`, `source-check/4` and `source-check/2`
reports are still read; see `recipe-sources.md`); the rule is `SourceRightsRule` (`source-rights/5`,
`nom-api/Nom.Orch/Services/Support/SourceRightsRule.cs`);
the engine is `SourceRightsService`. No model takes part anywhere in it.

This is the closing section of the source re-judging research (2026-11-20) built as code. It is a
reading of what sites publish; it is not legal advice.

## The class

Every web source carries a class on `recipe."ScrapingSource"` (`RightsClass`, with the deciding words
in `RightsQuote` and where they were found in `RightsQuoteUrl`, the check it came from in
`RightsCheckId`, and `RightsRuleVersion`). The rule reads the report and nothing else, in this order:

1. **forbidden**: a sentence of the site's own words that NOM's sentence reader (`RightsSentences`)
   reads as forbidding automated access or reuse. The sentences are the terms and footer prohibitions
   the check quoted and the robots.txt comments; robots.txt comments are read first because they are
   served on the domain itself. The sentence is kept as the deciding quote with its URL. A forbidding
   sentence counts even when the check was cut off.
2. A report under a scraper rule version the rule does not read (it reads `source-check/6` and stored
   `source-check/5`, `source-check/4` and `source-check/2` reports; `source-check/3` was never deployed with NOM, and anything
   that is not `source-check/N` is not read), from a check that did not finish, or for a host with no address
   (`access.homepageOutcome` `NoAddress`: DNS gave no A or AAAA record, so nothing could be read and every
   reason is unknown) gives **no class** (inconclusive): the stored class stands until a later check. A report
   under a **newer** `source-check/N` than NOM reads is classed on the facts NOM knows and flagged
   (`SourceRightsVerdict.NewerRuleVersion`; "newer check version" on the admin page), so a scraper released
   ahead of NOM does not leave every source unclassed (checkpoint 3, S1). Such a report is never **clear**: a
   licence that would make it clear under the version NOM reads gives facts-only instead
   (`SourceRightsVerdict.NewerLicenceUnread`), because the newer version's licence semantics are what NOM has
   not read, and a source already held clear keeps its clear class (no class from that report). A refusal before any fetch (the
   scraper's denylist, an ignored platform) is permission-needed with its reason even when the report is
   marked incomplete. An inconclusive
   report can raise the AI flag (a reservation it did reach) but never clears it: a check that stopped
   before the sample pages has not found the `noai` meta absent.
3. **permission-needed**: the terms could not be read or the site refuses automated fetches: the
   scraper refused to fetch the domain, the homepage was not read (so its footer is unknown) or carries no
   links as served (`access.homepageLinks` 0: a page built by scripts, whose terms cannot be found),
   robots.txt was refused or unreachable or bars NomBot or every crawler, a page answered a bot
   challenge or refused NomBot (`access.botChallengePages`, `access.refusedPages`, a sitemap in
   `enumeration.refusedPages`, sampled recipe pages in `samples.refused`), a linked terms page was not read
   (any outcome but `read`: also one linked on another domain, `off-domain`, which the check never fetches),
   or the TDM reservation file could not be read. A value the rule does not know is never a pass: a robots.txt
   status or a TDM reservation status outside the contract's set is permission-needed ("not established"), a
   terms page outcome other than `read` is a page not read, an AI crawler rule outside the set raises the AI
   flag, and a `mode` other than `full` is read as terms-only (it can neither lift a bar nor allow a full check
   on its own).
   **A refusal never changes a class the site's own words gave** (`source-rights/5`, staging checkpoint 12, X13). A
   reason that is a refusal of the day (a bot challenge on any page, an HTTP 401, 402, 403 or 429 on the homepage, a
   terms page, a sitemap or a sample, robots.txt refused) is marked as such (`SourceRightsVerdict.Refused`), and so is a
   page that did not answer that day (robots.txt unreachable; a homepage that failed, ran out of the check's time or
   answered an HTTP 5xx; a terms page `failed` or `over-budget` with no status or with a 5xx); robots.txt disallowing
   NomBot, a homepage with no links, an unread terms page the site did answer (a 404, off its domain, a recipe page,
   barred by robots.txt) and the scraper's own denylist are not refusals. When a source holds forbidden, facts-only or clear, a check whose verdict a refusal decided gives no
   class: the held class stands. When it holds no class, the class of its last earlier check that the site's own words
   decided is taken (`SourceRightsService.EarlierWordsVerdictAsync`). Either way the refusal is recorded beside the class
   (`ScrapingSource.RightsRefusal`, `RightsRefusalUrl`, `RightsRefusalCheckId`, `RightsRefusalAtUtc`; journaled with the
   class on `Rights`, so its undo restores it; shown on Admin → Scraping Sources as "A check on DATE was refused or not answered: ...",
   `scraping-source-rights-refusal`), beside a class recorded by hand too, and the next check the site answers clears it.
   A refusal confirms a held permission-needed class, and with no class and no earlier reading it still gives
   permission-needed. At checkpoint 12 the terms-only pass met a challenged homepage at ambitiouskitchen (forbidden at
   checkpoint 11 on its privacy policy's words) and a challenged privacy page at 101cookbooks (facts-only on its
   homepage's copyright line), and both came out permission-needed.
4. **clear**: the report's licence is CC0, the Public Domain Mark, a public-domain statement or CC BY,
   and the check's licence reason passed (so no "all rights reserved" stood beside it).
5. **facts-only**: anything else: nothing grants reuse and nothing forbids automated access. Facts
   carry no copyright; the publisher's expression does.

The sentence reader needs a prohibition cue ("may not", "must not", "agree not to", "you agree that
you will not", "is prohibited", "not permitted", "never granted", "does not consent", "without ...
written permission/consent", "no ... may be") together with an object word: automated access (scrape,
crawl, spider, robot, bot, data mining, harvest, automated, aggregation, systematic), reuse (reproduce,
reprint, republish, redistribute, copy, duplicate, derivative works, for publication, used on/in an
application), or AI use (artificial intelligence, machine learning, AI, LLM, training, fine-tuning,
text and data mining). A grant limited to "personal (non-commercial) use only" or "solely for your
personal use" is a reuse prohibition without a cue. A sentence about the site reserving the right to
change things forbids nothing (defect D3 of the research), and neither does a rule of conduct (no
spyware, nothing unlawful, no unsolicited messages). The conduct test is made per prohibited action: a
sentence is split into its actions at ";" and at ", or to" / ", and to", and a conduct word cancels only the
action it stands in, so "you agree not to use any robot ... to access the Website, or to introduce viruses"
still forbids automated access. "Text and data mining" is an AI reservation, not a
ban on fetching. The scraper's own category for a sentence is not read.

### The AI flag

`AiReserved` (with `AiReservedQuote` and its URL) is set apart from the class when the site reserves its
content against AI use: a sentence the reader reads as AI, a `noai` robots meta or `X-Robots-Tag`, a
declared TDM reservation (`tdmrep.json` or a `tdm-reservation` header), a robots `Content-Signal` with
`ai-train=no` or `ai-input=no`, or a named AI crawler blocked (or partly blocked) in robots.txt. While
it is set, no model reads the source's method or description (below).

### Written permission

An admin records a written permission from the publisher: who gave it, when, and its text as written
(`PermissionGrantedBy`, `PermissionGrantedOn`, `PermissionText`; at most 2,000 characters, quote the
sentences that grant it). It is journaled (`SourcePermission` on field `Permission`) and lifts
permission-needed, forbidden or facts-only to **clear** for that source (`SourceRightsService.EffectiveClass`):
the stored class stays what the report says. Undo restores the old facts from the journal.

### A class recorded by hand

A class otherwise comes only from a scraper report, so a host whose own words already forbid automated access
could be classed only by a request to it (staging checkpoint 5, Q22). An admin records a class by hand instead:
`POST api/ScrapingSource/rights/by-hand?apply=` (dry run unless `apply=true`) with the host, the class, the site's
own deciding words (`quote`, at most 1,000 characters), the page they stand on (`quoteUrl`, http or https) and the
date they were read (`readOn`, not in the future), or the form "Classes recorded by hand" on Admin → Scraping
Sources. It is stored in `recipe.SourceRightsRecord` (host without `www.`, class, quote, page, date, who and when)
and journaled twice over: one row on the record (`EntityType` `SourceRightsRecord`, `SourceRightsByHand`) and one
per source it sets (`SourceRightsByHand` on `Rights`, the source's old class kept in the row).

- **What it holds.** Every web source of the host (the bare and the `www.` row) takes the class, the quote and the
  page, with `ScrapingSource.RightsRecordId` naming the record, and its recipes are re-stamped as for any class. A
  candidate of the host, and a host NOM has no row for yet, are held by the record too; a source added later for the
  host takes it at the source lane's next tick (`SourceRightsService.ApplyRecordsAsync`, run before each check and
  discovery run).
- **The lane never overwrites it.** A verdict of a later report (`ApplyVerdict`, the weekly re-check, the stale
  re-derive, a candidate approval) leaves a class recorded by hand as it is; only the AI flag may still rise.
- **A forbidden or permission-needed class by hand is never fetched**, with the rights gate on or off
  (`SourceRightsService.HeldByHand`): no weekly check, no terms-only check (an admin's is refused too), no seed, no
  harvest, no URL import or staged import, and the host goes on every discovery job's exclusion list like any barred
  host, as a source or as a host with no row. A candidate of the host gets no check and cannot be approved.
- **The rule.** A class recorded by hand may be as strict as the class a source's check gave it, or stricter
  (clear, facts-only, permission-needed, forbidden, in that order), never laxer, and never laxer than the class the
  candidate's last report gives; **clear** only when every source of the host holds a recorded written permission
  (the permission rule above). **Forbidden** needs a quote that `RightsSentences` reads as forbidding automated access
  or reuse; a fact such as "the terms page answers a bot challenge" is recorded as permission-needed. One record
  stands per host: the same class, quote and page again is "already recorded"; a different one is refused until the
  standing record is undone.
- **Undo.** Undoing the record's journal row (or a source row it wrote) withdraws the record as a whole: every source
  it set goes back to the class it had before (from that source's own row), a facts-only withhold it made is ended
  where it is still the recipe's latest prose change, each is journaled as `SourceUndo`, and the record is kept,
  marked withdrawn. A source set back to no class keeps no derived time (`RightsDerivedAtUtc` cleared with the class;
  staging checkpoint 6, R21). The lane then classes the host by its own checks again. Those undo rows cannot themselves be
  undone: a class they would bring back stood on a record that is withdrawn, so it is recorded again instead. The
  withdrawal has a dry run like every journal undo (`GET api/ScrapingSource/journal/{entryId}/undo`, see
  recipe-sources.md).
- **Shown** on Admin → Scraping Sources beside the class badge ("Recorded by hand by person N on DATE (read DATE)",
  `scraping-source-rights-by-hand`; a class from a check says "Derived by rule from its check",
  `scraping-source-rights-by-lane`), in the list "Classes recorded by hand" (`scraping-sources-by-hand-item`, with
  its undo) and in the journal. `GET api/ScrapingSource/rights/by-hand` lists the records that stand.
- **Loading a list.** `ops/source-rights-record.py` sends a TSV (host, class, quote, page, date; each quote under 25
  words) through the route, a dry run unless `--apply`; a last column `by` names who read the words (kept in the file,
  not sent). `ops/source-rights/forbidding-hosts.tsv` holds the seven hosts of the 2026-11-20/21 re-judging
  (`source-rejudge.md`, resolution (d)) whose own words forbid automated access or reuse: eatingwell, seriouseats,
  pinchofyum, skinnytaste, budgetbytes (both rows), sallysbakingaddiction, davidlebovitz; and, since staging checkpoint
  12 (X13), ambitiouskitchen on the sentence of its privacy policy the check of 2026-11-21 quoted ("You agree not to
  reproduce, publish, ... derivative content from this Website ... without prior written consent"), so its class no
  longer depends on whether its homepage challenges a check. `ops/source-rights/permission-needed-hosts.tsv` holds
  www.101cookbooks.com, whose privacy page refuses automated fetches with a challenge (the research's own fetch on
  2026-11-21 and checkpoint 12's check); under the owner's ruling of 2026-11-29 the recipes of a permission-needed
  source are removed like a forbidden one's. A test records every row of both files in a dry run under the rule.

## What the class gates

With `SourceRights:Enforce` (true in `appsettings.json`, off when there is no configuration, as in the
unit tests), a web source is fetched only when `SourceRightsService.MayFetch` holds: it is approved and
its effective class is clear, or it is facts-only and an admin approved **facts-only use** of it
(`FactsOnlyApprovedAt`, journaled `SourceFactsOnlyUse`, undoable). Forbidden, permission-needed and
unclassed sources are never fetched. The gate is applied in four places:

- the harvestable list (`GET api/ScrapingSource/harvestable`), which also names each source's effective
  class and AI flag, so the harvester can tell a facts-only source; the Pipeline's `sources.harvestable`
  count is the length of that same list (staging checkpoint 3, N28: it counted 22 while the list was empty);
- the one-URL import and the test scrape (refused before the scraper is called, with the quote);
- the staged import (refused and counted in `refused`);
- discovery seeds (`MayFetch` as above: discovery reads each seed's sitemap and 2 recipe pages, so a facts-only
  class from a check alone does not make a seed; facts-only use must be approved by an admin). Discovery also
  runs only while `SourceDiscovery:FullChecks` is on (off by default); a source is checked in full only after an
  admin approved facts-only use of it (or with a recorded permission) (`recipe-sources.md`).

No automatic check fetches a source whose effective class is forbidden or permission-needed
(`SourceRightsService.RecheckBarred`; lead decision on wave 10's owner question 1): the weekly re-check skips
it and says so on the admin page (`recheckSkipped`) and in the Pipeline count, and a candidate whose last
report classes it so is not checked again either. Sources of the other classes (clear, facts-only, a recorded
permission, unclassed) keep the weekly check, which is how a class is learned and re-learned.

**Terms-only first** (checkpoint 3, S3). A source with no class, or any source or candidate with no terms-only
report that allows a full check, gets a terms-only check from the lane before anything else: the first check of
a restored database's 22 sources reads only robots.txt, the homepage and the terms pages of each. A full check
(20 sample recipe pages) follows only when that terms-only report classes the site facts-only or clear
(`SourceRightsRule.AllowsFullCheck`), or a written permission is recorded. So a site whose terms or robots.txt
forbid automated collection, or that refuses NomBot (a homepage challenge, a refused terms page, a scraper's
denylist), is classed forbidden or permission-needed on its terms-only report and never has a recipe page
requested. A scraper-side refusal is stored as permission-needed with its reason ("the scraper refused to fetch
it (denylist)") and, being barred, is not checked again by itself. A terms-only check of a clear source cannot
see the per-page licence it was found clear on, so its facts-only verdict leaves the clear class standing.

For a barred source, and for one with no class yet, an admin may start a **terms-only check** by hand (`POST api/ScrapingSource/{id}/terms-check`,
"Start terms-only check" on the admin page): the scraper's `sampleSize` 0 mode reads robots.txt, the homepage
and the terms pages, and no `tdmrep.json`, recipe page or sitemap; a terms link or redirect whose path names a
recipe is not fetched (terms outcome `recipe-like`), and NOM reads it as terms not read (permission-needed). The request is queued as a `SourceCheck` with
purpose `terms-only` and status `queued`, journaled (`SourceTermsCheck` on field `TermsCheck`, with the admin and
the reason), and run by the source lane's next tick, before and outside the daily cap (terms-only checks are not
counted against `MaxChecksPerDay` nor in the Pipeline's "Checks today"); its end (completed, failed, or lost,
also when nom-api stopped while it was polling and the next tick finds it past its budget, and the class that
results) is journaled the same way. The check is marked running before the scraper job is started, so a
restart between the two leaves it to be found lost, never queued again to fetch the site a second time. It is refused while
`SourceDiscovery:TermsOnlyChecks` is off (the default), because a scraper without the mode would read a recipe
page; if the scraper still answers with recipe pages read, the check records that it has no terms-only mode.
NOM reads a report whose `mode` is `terms-only`, or whose `samples.requested` is 0, as terms-only.
Its report re-derives the class and the AI flag and nothing else: no admission verdict, licence, harvest pause or
re-check date. Because it reads fewer pages than a full check, it can confirm or find a bar but cannot lift one it
did not read: when the source is forbidden or needs permission on the words or the refusal of a page the terms-only
check did not read (a recipe page's footer, a refused sample or sitemap), a verdict of facts-only or clear gives no
class and the held class stands (`SourceRightsRule.Derive(report, heldClass, heldQuoteUrl, lastFullReport)`), and its
AI flag can only be raised. The pages that hold a bar are the stored quote's and every page of the source's last full
check with a forbidding sentence or a refusal (not only the first sentence quoted); a terms-only check lifts the class
only when it read each of them again. The last full check is the latest check NOM asked as a full one, whatever
mode its report names (or, before the mode was recorded, the latest whose report is not terms-only); terms-only
checks, the lane's and an admin's, are passed over. A lane terms-only check the scraper answered with recipe pages
is stored failed without its report, so it classes nothing. A source a terms-only check lifts to facts-only is due for its weekly full check on its old date.

## What a reader sees of a facts-only recipe

Each recipe of a classed web source carries its source's effective class and AI flag as stamps
(`Recipe.SourceRights`, `Recipe.SourceAiReserved`), set at import and re-set whenever the source's class,
flag or permission changes. For a **facts-only** recipe a reader gets facts and a link only:

- ingredient facts under NOM's own catalog names (the source's line wording, `RawLine`, is not served:
  `ProseWithholding.LineWording` leaves `Notes` empty in the detail response, in search, popular, recent
  and random results, in the smart shopping list, and leaves the line out of the bulk export and print;
  where a response must name one line, a diet warning (`GET api/Recipe/{id}/diet`, the meal plan's severe-diet
  conflicts) or the recipe page's alcohol note, `ProseWithholding.LineName` names it by NOM's own wording:
  amount, unit and catalog food, such as "0.25 cup Vanilla Extract"), times, yield, NOM-computed nutrition,
  the source link. A food is named only when it is a catalog food (curated, or taken from USDA with an FDC id):
  a food the import created from the line's own text can carry the publisher's sentence as its name (a whole tip
  on swapping ingredients, or "optional: a few drops maple extract"; staging checkpoint 4, P31: 5,181
  facts-only lines in 3,440 recipes), so such a line is named by its own food words only
  (`ProseWithholding.FoodName` / `FoodWords`: the line without its amount, unit and notes, up to its first comma,
  colon, bracket or dash, when that is at most four plain words none of which reads as a sentence, such as
  "drops maple extract"), and otherwise "Ingredient". This holds in the detail, search, the smart shopping list,
  a list a recipe is added to, the pantry's needed list, the bulk export, diet warnings, the alcohol note, the
  author dashboard's most used foods and the test scrape. The smart shopping list never adds two items named
  "Ingredient" together, as they may be different foods;
- the method only when it is NOM's own words, that is, when the clean-room prose lane's rewrite stands
  (`ProseLaneVersion` set, `ProseAttempts` 0, not withheld, not quarantined: `SourceRightsService.OwnMethod`);
- never the publisher's description, method text or photo.

This is done by the existing withheld state, not by a second redaction: a facts-only recipe whose shown
method is not the lane's own has its prose withheld (`ProseWithheld`, journaled
`ProseWithholdFactsOnly` on `ProseWithheld`, so the prose lane's undo sees it), which every endpoint
already honours, and the rewrite lane already takes withheld recipes. A quarantined import
(`ContainsSourceProse`) is withheld too, because its author, household, audience and curators still see
it, and so is a recipe with a step a person edited: a typo fixed in one step does not make the publisher's
description and other steps NOM's own. For such a recipe the lane rewrites the whole method clean-room
(not only the description, as it does for other withheld recipes a person edited); the person's edit stays
in the journal. The withhold ends by itself (`ProseWithholdFactsOnlyEnd`) when the source becomes clear (a
licence or a permission), and only while the withhold is still the recipe's latest prose change; it stands
while the source is forbidden or needs permission, because what happens to those recipes is the owner's
decision. `SourceImageUrl` was never served; `Image` stays empty.

While a recipe is withheld, its key facts come from the stored JSON-LD, or, once that has been reduced
(below), from the stored steps, by the same rule.

### Titles

`RecipeTitleRule` (`recipe-titles/1`) keeps a title that is only the dish name and reduces a distinctive or
branded one to the dish name: a tail after ` | `, ` - `, ` – `, ` — ` and bracketed asides go, a trailing
"recipe", a boast ("you'll ever make", "of your life", "to die for"), a leading possessive that names
family (Grandma's, Aunt Bee's) or the source itself (a name in the recipe's author byline or a possessive
site name: "Sally's" for Sally's Baking Addiction), "copycat", then praise words (best, ultimate,
perfect, famous, easy ...) and the articles left in front. "Shepherd's Pie" and "General Tso's Chicken"
keep their possessive; "One Pot Pasta" and "Quick Pickles" stay. If nothing of a dish would be left, the
title is kept. It runs at import for a facts-only source, and as a step over facts-only recipes
(`POST api/ScrapingSource/rights/titles?apply=`), skipping recipes a person edited; each rename is
journaled (`RecipeTitleRule` on `Name`) and a run is undone by its stamp. The test scrape of a facts-only
source (`POST api/RecipeScraping/test-scrape-url`, `POST api/RecipeImport/test-scrape-url`) shows the reduced
title, the times and each line's parsed amount, unit and food, with no description, method, line notes or
photo. Copies of a title stored before it was reduced are not served: a meal-plan entry of a facts-only recipe
takes the recipe's current name (`ProseWithholding.EntryTitle`), and the "From recipe: ..." note of a shopping
item names the recipe as it is now (`ShoppingItemNote`, in the smart shopping list and the grocery export).

### Third-party credit lines

`CreditLines` finds "Adapted from ...", "Recipe from ...", "Recipe courtesy of ...", "Courtesy of ...",
"Reprinted (with permission) from ...", "Excerpted from ..." in a recipe's source text and keeps the cue
and the name, but not a line that credits the author's own work or the page ("adapted from my cupcakes",
"recipe from this website", "recipe from now on": defect D4). The name is the run of capitalised words
after the cue (with "of", "the", "and", "by" and the like between them), ending at a comma or the first
lower-case word, so no clause of the publisher's description is ever kept with it. A title that runs on to
"by" and a capitalised name keeps the whole title, commas, colons and short lower-case words ("to", "et",
"of") included, then the name ("Almonds, Anchovies and Pancetta: A Vegetarian Cookbook, Kind Of by Cal
Peternell", "Coming Home to Sicily by Fabrizia Lanza", "Healthier Together by Liz Moody"); a lower-case word
longer than five letters before "by" is a sentence, and the old reading stands. A title with a colon followed
by "from" and a name credits the person, not the dish ("Dakkangjung: Sweet & Crispy Chicken from Maangchi" is
"Adapted from Maangchi"). Curly apostrophes read as straight ones, so "I’ve" starts a sentence too (staging
checkpoint 4, P29: 7 of 48 wrong). "Inspired by" names an
influence, not the work a recipe was taken from, and is not a credit. The text is read with its HTML
entities decoded, and where the source's markup lost the break between two elements the name ends at the
break: before a word that starts a sentence ("This", "Other", "I've", "The" after a name word), before a
word the name already holds ("by Tara O'Brady Tara writes"), and inside a word glued to the next
element's first word when that word starts a sentence ("James BeardUsing"; "HarperCollins" and
"KitchenAid" stay whole). A word repeated after "by" or "and" starts a new name, so "Ottolenghi Simple
by Yotam Ottolenghi" stays whole. A possessive ending is dropped, a word the length limit (160
characters) cut is left out, and a name made only of places, nationalities or languages ("Recipe from
South America") is no credit (staging checkpoint 3, N26: 18 of 50 proposed credits were malformed;
`credit-lines.tsv`). A person's name after "by" ends where the next sentence's first word runs into it with
no stop between (staging checkpoint 5, Q24: 4 of 48 wrong): a capitalised word after two name words that the
text goes on from in lower case ("by Cal Peternell Red chile flakes", "by Fabrizia Lanza As mentioned"), and a
capital glued to the second name word before lower-case text ("by Rebecca LefflerLentils double", "by Danielle
OronI tend"). A name of two words is never cut, and a word such as "with", "and", "who" or "writes" after a name
ends nothing, nor does a credit word ("copyright", "courtesy", "photography", "via", "reprinted" and the like:
"by Nancy Singleton Hachisu courtesy of the publisher" keeps the surname); a three-word name followed by a verb is the one shape this reads short. A publisher in brackets
before "by" is left out, so the author is kept ("Burma: Rivers of Flavor (Artisan), by Naomi Duguid" is
"Adapted from Burma: Rivers of Flavor by Naomi Duguid"). The credit is stored on
`Recipe.SourceCredit` at import and by a backfill step from the stored JSON-LD or record
(`rights/credits`, journaled `RecipeSourceCredit`, undone by stamp, `ruleVersion` `credit-lines/4`), and shown in the recipe page next to
the source link (`recipe-source-credit`). The reduction below reads credits before the prose goes.

## Prose retention

The publisher's prose is kept no longer than the engine needs it. `rights/retention` reduces the stored
source of a facts-only recipe once its clean-room rewrite has stood for `ProseRetentionDays` (30), or the
lane gave it up that long ago:

- the newest record (`scraper-recipe`), or, when only the JSON-LD was kept, a record built by rule from the
  JSON-LD's ingredient lines, is written again as a **facts record**: NOM's title, the source URL, site and
  author, every ingredient line as the record gave it (raw line, quantity, unit, notes), the times, yield
  and servings, marked `"reduced": true`, as the next version of the `scraper-recipe` format;
- the description, the method, the image URL and the raw JSON-LD are not kept: every older document of the
  recipe is soft-deleted;
- the step is journaled per recipe (`RecipeProseRetention` on `SourceDocuments`: the ids, formats and
  SHA-256 of what was removed, and the id and SHA-256 of the facts record), with a dry run, and a run is
  undone by its stamp while the removed documents are held;
- every other copy of the publisher's prose the engine holds for the recipe is reduced in the same step:
  the description and step values of its journal rows (the prose lane's old values, a re-check's, a marker
  strip's, a step split's), the text of its removed step rows and the step texts of its rebuild journal.
  Each is replaced by `(reduced by prose retention, sha256:...)`; a value is kept only when it is what the
  recipe shows now (its description or a live step, the lane's own words) or a person wrote it. The
  originals are held in one soft-deleted `held-prose` document, which the undo puts back and the purge
  deletes. A prose-lane undo of a rewrite whose old text was reduced is skipped as changed since, and a
  rebuild undo whose steps were reduced no longer matches and is skipped;
- after `RetentionUndoDays` (30) `rights/retention/purge` deletes the held documents for good
  (`RecipeProseRetentionPurge`); an undo is then refused. Only the hashes remain.
- With `RetentionAuto` (off by default) the source lane's tick runs the reduction and the purge.

A recipe given up by the lane keeps its withheld step rows: the owner's rule is that no recipe rests
withheld, so the lane retries it when its version changes, and it falls back to the stored steps when no
JSON-LD is left. Those rows are replaced the day a rewrite stands.

### What a rebuild can still do afterwards

The rebuild (`RecipeReprocessService`, `reprocess-core.md`) reads the newest record before any JSON-LD, so
it reads the facts record:

- it can still re-parse every ingredient line with NOM's parser, restore line order, apply new parser
  rules and links, re-vet, and run the method-fill checks against the recipe's live steps (NOM's own
  rewrite);
- it cannot re-extract steps (it never did for web sources: the prose lane owns those), compare against the
  source's method (the prose re-check, check v2 against the source and the prose stock index skip a recipe
  with no JSON-LD), rebuild key facts from the source text, or give the lane the source method again (a
  Phase C rewrite of such a recipe would need the source fetched again, from a fetchable source);
- the rejection of a non-recipe still works, because the live steps are NOM's rewrite.

## No model reads an AI-reserved source

For a recipe with `SourceAiReserved`:

- the prose lane takes the model-free path only (`ProseCleanRoom.RunRuleOnly`): the method is masked, its
  fact sheets are built by rule, rendered by rule, and written only when the form rules and check v2 pass;
  no extractor, writer, judge or auditor reads it, its decisions are recorded in the `rule-only` tier and its
  journal names `rule-only` as the writer. The `rule-only` tier is a tier of its own on the lane frame: it
  writes only while that tier is live (whatever the model tier's mode), every decision of it is audited by
  rule (`ProseRuleOnlyAudit`: the written method read back from its text against the stored source steps
  and lines, one step per step, every ingredient, amount and cooking verb kept), and the frame qualifies it
  from shadow, pauses it on its own observed error and undoes only its writes. Otherwise the recipe keeps no
  method and its link (withheld), and is retried when the lane changes;
- the tool tagger is given no step text, the reprocess line judge no method sentences, and the AI repair
  lane does not take the recipe, while its method is not the lane's own.

## Re-check, journal and undo

The weekly re-check (`SourceAdmissionService`, `recipe-sources.md`) stores each new report and derives the
class and the flag again from it; a change is journaled (`SourceRights` on `Rights` or `AiReserved`, with the
old and new class, quote, URL and check) and the recipes' stamps follow. The source lane's tick also
re-derives every source whose class was derived under an older rule version or from an older check, and
`POST api/ScrapingSource/rights/derive?apply=` does it on demand with a dry run. Every journal row of the
rights fields can be undone from the source journal while the source still holds its new state, and the
undo can be undone. An undone class keeps the check and rule it was derived from, so the tick's re-derive
of stale sources leaves it; the next new check derives the class again, by rule (a class is an engine
property of the newest report, not an admin's choice: a disagreement is settled by a permission, a
facts-only approval, or a rule change). The one exception is a class recorded by hand (above), which only
makes a class stricter on the site's own quoted words and which no report overwrites.

An undo of a recipe step by its stamp (`rights/undo`) counts a row an earlier undo already put back as
**already undone** (`alreadyUndone`, skip reason `already undone`; staging checkpoint 5, Q26), not as a title
or credit "changed since", and an older stamp never undoes a later run of the same step.

## Recipes already taken from forbidden and permission-needed sources

Nothing is done to them by itself. `GET api/ScrapingSource/rights/taken` lists, per forbidden or
permission-needed source with no permission, the quote, the recipes still taken, how many are shown, and how
many were retired and purged (`retired`, `purged`), and whether the source's recipes may be removed
(`removable`). A site recorded under both its bare and its `www.` host is listed once, so its recipes are not
counted twice in the list or in the Pipeline total.

### Removal of recipes taken from forbidden and permission-needed sources (owner's decisions of 2026-11-24 and 2026-11-29)

The owner decided that recipes already taken from forbidden sources are removed (2026-11-24), and then that recipes
already taken from permission-needed sources are removed like them ("go ahead and remove them", 2026-11-29).
`RecipeRemovalService` does it in two stages, each an admin action with a dry run that equals its apply, per source
(`sourceId`) or for every forbidden and permission-needed source at once. No model takes part.

**Which recipes.** A host qualifies only when every web row of it (the bare and the `www.` row) has the effective
class **forbidden** or **permission-needed** (`SourceRightsService.EffectiveClass`, read for the host by
`RecipeRemovalService.RemovalClass`): a written permission (which makes the effective class clear) or a class lifted
by a later check or record on any row takes the host out, and so does an unclassed, facts-only or clear row beside
it. This is read again before every batch of an apply, so a permission recorded during a run stops it. A qualifying
host is removed under the class **forbidden** when any of its rows is forbidden, otherwise **permission-needed**;
the class is written on each removal row (`RightsClass`), and the refusal of its addresses, the journal row and the
figures per class read it. A facts-only or clear source is never touched. The recipes are those whose `SourceUrl` is
on the host, with or without `www.`, including ones their author had already deleted (their stored text is purged
too).

**Lanes that already leave these sources out.** Before the retire the recipes of a permission-needed source are
already kept out of the prose lane's queue (`ProseLaneService.KeptOutClasses`, counted in the queue's
`keptOutByClass`), out of the second diet reader's scope (`DietSecondReaderLaneService.InScope`: since wave 35 a
permission-needed recipe is left out as a forbidden one is, so the reader spends no model host time on recipes that
wait to be retired; staging, 2026-11-29: 207 approved permission-needed recipes, 9 already read) and out of the
facts-only withhold (which withholds only facts-only recipes). The retire takes a recipe out of every count of
them: a withheld recipe that is retired is no longer counted as waiting for rewording (the queue's `keptOutByClass`,
the Pipeline's prose withheld and prose queue, the rights report's per-source prose figures), because each reads
live recipes, and its undo puts the withheld state back as it was (`RecipeRemovalTests`).

**Stage 1, retire** (`POST api/ScrapingSource/rights/removal/retire?sourceId=&apply=`, body `{reason}`). Each recipe,
its live lines, its live steps and its live stored documents are soft-deleted with the run's stamp (whole
milliseconds) as `DeletedAt` and the admin as `DeletedByPersonId`, saved without touching `LastModifiedDate` or
`LastModifiedByPersonId` (`SaveKeepingModifiedAsync`, so no lane later reads the admin as the editor of a step); its stored diet-gate rows
(`plan.DietRecipeState`, `plan.DietRecipeFlag`) are dropped; one `recipe.RecipeRemoval` row (recipe id, run, source,
host, address, the address as compared `UrlKey`, title, class, whether it was already deleted, counts) and one
journal row (`RecipeRetire` on `IsDeleted`) are written per recipe. Because every read surface and lane reads live
rows, the recipe leaves search, popular, recent, random, suggestions, the detail and share pages (the anonymous pool
of `VisibleTo`), a plan's picker and shuffle, cookbooks, the curation queue, the image finder, the bulk export and
print, the reprocess, prose, wording and link lanes (they read live lines, steps and documents), the prose stock
index (live documents) and the stored diet gate (its update trigger on `IsDeleted` and the dropped rows). A
reprocess-journal undo and a rights-step undo (`rights/undo`) skip a removed recipe.
- The run works in batches (`BatchSize` 200), each committed with its journal rows in one transaction, and is
  recorded in `recipe.RecipeRemovalRun` (kind, stamp, scope, planned, done, finished). A run an API restart cut off
  has no finish time. It is resumed, under its own stamp, only by a dry run or apply of the same scope (the same
  host, or every forbidden and permission-needed source); a run of another scope is refused, naming the cut-off run, until it is resumed or
  undone, so a dry run always shows what its apply does (admin page: "Resume"). An undo by its stamp also closes it.
  A cut-off run whose source no longer qualifies (a permission or a lifted class recorded since) is closed as it
  stands by the next apply, with a warning that the dry run shows too; what it retired stays retired until undone.
  Only one removal run works at a time.
- **What a household keeps.** A meal plan entry (`GET api/MealPlan`, `/{id}`, the week view), a favourite (a rating
  of 4 or more: `GET api/User/self/favorites`, `self/ratings`), a cookbook entry and a shopping-list item of a
  retired recipe stay. They are served with the recipe's title, its source link and the plain note "This recipe is
  no longer available here." (`recipeRemoved`, `recipeSourceUrl`, `recipeRemovedNote`; in a cookbook `removed`,
  `sourceUrl`, `removedNote`; on a shopping item the note "From recipe: TITLE. This recipe is no longer available
  here. Source: URL", on the plain shopping list read `GET api/ShoppingList/{id}` (which now serves the list's items),
  in the smart list and in the grocery export). Nothing of the source's wording or images is served: no description,
  steps, lines or image, and a shopping item named from the source's line text is renamed at retire to its catalog
  food, or else to its own food words (`ProseWithholding.FoodWords`, then the looser `PlainFoodWords`: preparation
  words, a closing purpose and every alternative after the first taken off, so "Finely-grated zest of one lemon or
  orange" is "lemon zest" and "avocado and cilantro for topping" is "avocado and cilantro"; the bare word "Ingredient"
  only when neither reading finds food words), the old name journaled (`RecipeRetireItemName`) for the undo
  (`RecipeRemovalService.ItemName`; staging checkpoint 7, S18).
- **Foods left without a recipe.** A food named from the source's lines (no FDC id, not curated) that a retired line
  names, that no live line of another recipe names and that nothing a household or another food relies on holds
  (a pantry, shopping list or household shopping item, a meal plan, a household food, a goal, a restriction, a
  substitution, a variation, a component, a message thread or a live verified wording) is retired with the recipes,
  under the run's stamp, one `RecipeRetireFood` journal row each (`Foods` in the report; the dry run counts the same).
  A food shared by two batches of one run goes with the later batch, and a food shared with a recipe an earlier run
  retired goes with the run that retires its last live line. The undo puts a food back when it puts back a line naming
  it, whichever retire retired the food (so undoing an earlier run never leaves a restored line on a retired food;
  staging: about 4,826 such foods on the six forbidden hosts).
- **Undo** (`POST api/ScrapingSource/rights/removal/undo?stamp=&apply=`): every recipe of the run that is not purged
  is put back exactly (`LastModified*` included): the rows soft-deleted with the stamp are restored, a recipe that was already deleted stays
  deleted, the item names come back where they still read as the retire wrote them, and the removal row is marked
  undone (`RecipeRetireUndo`). A repeated undo counts them as already done. Each batch then stamps the recipes of its
  hosts with the class their source has now (`SourceRightsService.SyncRecipesAsync`, from the row an import of the host
  reads, saved without touching `LastModified*`): recording a permission or lifting a class restamps only live
  recipes, so a recipe retired at that time would otherwise come back as `permission-needed` or `forbidden` and stay out
  of the second diet reader's scope and the prose lane for good. Where the class has not changed nothing is written.
  The stored diet gate decides the recipe again on its next cycle. The foods the retire retired come back with their lines (`Foods` in the report, and in its
  dry run). After a purge, undo a retire only by its source's run: every retire undo then skips the purged recipes by
  name (staging checkpoint 10, operator 3's correction 6: 17 here). The alcohol retention undo of a run before the
  retire gives a retired recipe's lines their earlier retention too (`restoredOnRetired`, alcohol-retention.md), so a
  retire undo after it brings them back without the run's values (V16).
- **The holdings a household keeps:** a cookbook entry, a plan entry, a favourite and the shopping items keep the title
  and a source link. Deleting a cookbook (`DELETE api/Cookbook/{id}`) deletes its entries, and deleting a shopping list
  (`DELETE api/ShoppingList/{id}`) its items and labels, soft and in the same save (staging checkpoints 7 to 10, V15: the
  entries and items stayed live after the API delete, and a rehearsal's temporary holdings had to be marked deleted by
  SQL).

**Stage 2, purge** (`POST api/ScrapingSource/rights/removal/purge?sourceId=&apply=&backupTaken=&maxRecipes=&planSignature=`):
on retired, not undone recipes only, irreversible, refused unless `backupTaken=true` (take a database backup first). A
`sourceId` selects the recipes retired from that source's host, whichever of its rows (bare or `www.`) is named.

**In batches, each after its own dry run (staging checkpoint 11, W10 and W14).** A call purges one batch: the next
`maxRecipes` (default 200, at most 5,000) retired recipes of its scope in id order. The dry run and the apply compute
the batch's plan with one function (`PurgePlanAsync`): every target below with its rows, and the row ids of every food,
alias, deleted wording row, rejection, proposal, journal row and lane decision it clears beyond the recipes' own rows,
signed together as `planSignature`. The apply must carry the `planSignature` of the batch's own dry run; without it,
or when the plan changed since (another purge ran between them, a line was written), it is refused and nothing is
written ("take the dry run again"). So an apply always equals its dry run, and the answers count only rows that change
(a food already purged, a proposal or journal row whose values are already hashed, a value that is no text are not
counted). Checkpoint 11 found the cookieandkate apply taking 9 foods and 7 proposals fewer than its dry run, and 943
aliases deleted against 972 answered, after another purge ran between them; its one call ran 10 minutes. A batch is
written in one transaction, so a cut-off call leaves whole batches only; the answer gives `remaining`, the recipes of
the scope still to purge, and the run (one per scope, under one stamp) stays unfinished until the last batch: a dry
run of the same scope answers `resumed`, and a purge of another scope is refused until it is done ("has retired
recipes left to purge"). Every food, alias and proposal the purge rewrites gets one journal row
(`RecipePurgeFood`, `RecipePurgeAlias` with no name, `RecipePurgeProposal`, each "... | run N"), so its figures can
be proved against the journal.

A purge run whose source no longer qualifies is closed as it stands. The purge takes only recipes whose host still
qualifies, read again at every call: a retired
recipe whose source got a written permission or a lifted class since the retire is skipped and counted ("its source
no longer qualifies ...: undo the retire by its stamp to put it back"), and a `sourceId` of such a source is
refused, so the way back for it is the retire's undo, never a purge. Its dry run lists every table and column and
the rows it touches. Per recipe it:

| table | columns | action |
|---|---|---|
| `recipe.Recipe` | `Description`, `DescriptionNormalized`, `SourceImageUrl`, `SourceAttribution`, `SourceCredit`, `VettingIssues`, `RecipeYield`, `Image` and its five credit columns, `OrgUrl` | cleared; `Name`, `SourceUrl` and `SourceSite` stay |
| `recipe.RecipeStep` | `Description`, `Summary` | rows deleted (live and soft-deleted) |
| `recipe.RecipeIngredient` | `RawLine` and the line | rows deleted |
| `recipe.ScrapedDocument` | `RawJsonLd`: the stored page data, scraper records, held and reduced prose, the documents the prose stock index reads | rows deleted |
| `recipe.RecipeReprocessJournal` | `OldSteps`, `NewSteps`, line texts | rows deleted |
| `recipe.LineGuardHold` | `RawLine`, `StoredFood`, `RebuiltFood` | rows deleted |
| `recipe.ReprocessCandidate`, `recipe.RecipeImageCandidate`, `recipe.RecipeAsset` (any fetched image or file), `recipe.RecipeAugmentation`, `recipe.RecipeSubstitution` with its step effects | all | rows deleted |
| `plan.DietRecipeFlag`, `plan.DietRecipeState` | all | rows deleted |
| `audit.AuditLogEntry` | `OldValue`, `NewValue` of the recipe's rows (`Recipe`, `RecipeStep`, `RecipeIngredient`), its documents' rows (`ScrapedDocument`) and its items' renames | replaced by `(purged with the recipe, sha256:...)`; the removal's own rows stay |
| `curation.LaneDecision` (subject `recipe:ID`) | `SignalsJson`, `VerdictsJson`, `AuditJson` | cleared |
| `shopping.ShoppingListItem` | `Name` | renamed to the catalog food or its own food words where it still differs; the household's row stays |
| `recipe.Ingredient` (the foods the purged lines name, and the retired foods merged away from them: named by a free text below, under that name or under the "X (deleted #id)" name a merge gives; since staging checkpoint 11 (W11: 69473 `salt, soy sauce or other desired seasonings, to taste`, live, with no line) also a live uncurated food named by a purged line's whole wording, more than its food words, that no line of another recipe holds; in every case only when no line of any other recipe names the food, live or retired; a live food merely named like a line's food words is never taken) | `Name`, `NameNormalized`, `PluralName`, `PluralNameNormalized`, `Description` | a food a household or another food holds is renamed by its food words (with its id when another food has that name); any other gets the purged placeholder name and is retired; one `RecipePurgeFood` journal row each |
| `recipe.Ingredient` (any other food, live or deleted, whose `NameNormalized`, `PluralName` or `PluralNameNormalized` is a free text below while its name is not: W11, 13 foods deleted by the duplicate retire of 2026-11-03 kept a purged line's wording there) | `NameNormalized` (set from the food's own name), `PluralName`, `PluralNameNormalized` (cleared) | the food's name and state stay |
| `recipe.IngredientAlias`, deleted `recipe.IngredientWording` rows, `recipe.IngredientWordingRejection` of those foods; the alias a relink gave the food that took a merged food's lines (`SourceContext` `retired:ID`); and, since staging checkpoint 8 (T17), any alias, live or deleted and on any food (a catalog food too), whose name is a free text below that is a whole line wording, more than the line's food words ("For the glaze" on Glaze, "yellow pepper, chopped or sliced" on Yellow Sweet Peppers, written by the link lanes with no `retired:` context), the line's whole text or, since staging checkpoint 9 (U14: the deleted alias "yellow pepper, chopped or sliced" stayed after the purge of a line "1 yellow pepper, chopped or sliced"), its normalised form, which counts only when it names an alias and no line of another recipe holds it anywhere in its text; a line's food words ("semisweet chocolate chips" of "1 cup semisweet chocolate chips"), or a line that is only food words and no heading ("unsalted butter"), never delete another food's alias, since every other recipe linked to that food matches by it | all | rows deleted |
| `curation.FoodCatalogProposal` (on those foods, or whose `CurrentValue` or, since checkpoint 11, `ProposedValue` is a purged line's text, its normalised text or such a food's name, when no line of another recipe holds that text and no other live food is named by it) | `CurrentValue`, `ProposedValue` (unless a number or an id), `Reason` (when it quotes the text) | replaced by `(purged with the recipe, sha256:...)`; one `RecipePurgeProposal` journal row each |
| `audit.AuditLogEntry` of those foods (`Ingredient`), aliases (`IngredientAlias`: every row of a purged food, and the rows of another food whose value, plain or the name in a link journal's alias value, names an alias the purge deletes on it) and proposals (`FoodCatalogProposal`), and, since checkpoint 11 (W11: 3 `AliasTrust` rows kept a purged line's wording as `OldValue`), any food, alias or proposal row whose value is a free whole-line wording, unless it names an alias that stays on its food | `OldValue`, `NewValue` where they are text | replaced by the same hash; a value that is no text (`True`, `False`, a number) stays, since it carries no wording and the undo of the run that wrote it reads it (W12: a pick withdrawal's `True` was hashed, so the admission undo skipped the pick); the removal's own rows stay |
| `curation.LaneDecision` (subject `wording:` such a text's key, when the key is itself free: no line of another recipe holds it, no other live food is named by it and no live verified wording row has it) | `Subject`, `SignalsJson`, `VerdictsJson`, `AuditJson` | cleared, the subject replaced by the hash |

What stays is the `recipe.RecipeRemoval` row (recipe id, source, host, address, title, with `PurgedAtUtc` and a
`PurgeSummary` of what went, by table) and the recipe row's title and address, so the address is never taken again
and a household's entries keep their title and link. A purged recipe can no longer be put back: its run's undo skips
it ("purged"). `RecipeRemovalTests` proves the purge by reading every string column of every entity with a
`RecipeId`, the recipe row, its journal rows and its lane decisions, and then every string column of every row of
the model for the purged recipes' own line wordings (a wording food, a food merged away from a purged line, its
proposals, a proposal keyed by the wording alone, a wording lane's decision, a food merged away under its tombstoned
name with its relink journal row and the alias the merge left), while a wording a recipe not removed still uses stays
(its food, its proposal, and the lane's decision about a key that live recipes link to) (staging checkpoint 7, S20: 24 proposal values and 13 food names were left before). Since
checkpoint 11 the scan runs over a seeded recipe of each class, forbidden and permission-needed, with its wordings in
every place one can live (a line's food with an alias, a deleted alias and a journal row; a food merged away; a live
food with no line named by a whole line; a deleted food's stored name; a catalog food's alias with its alias-trust and
link journal rows, and a deleted one; proposals keyed by a wording, by a proposed value and by a reason; a pick
withdrawal's flags; a lane decision; another food's journal row whose value is a whole line), purged batch by batch,
and finds no fragment of either class left, while the flags stay; each batch's journal rows equal its dry run's
counts. The purge's dry run counts, per source, the same household holdings as the retire's dry run (S19). An admission
undo after a purge names the reason it leaves a pick a purge rewrote ("purged with its recipe ..."), never putting it
back (W12).

**One definition of a wording still in use, shared by the purge and its scan (staging checkpoint 13, Y7 to Y9).**
Checkpoint 13 purged three sources and its scan found purged line wordings left in the `Reason` of 283 applied staple
link proposals ("-> WORDING · used in 1 recipes"), in the example lines (`SignalsJson`) of 16 link re-check decisions,
as the `CurrentValue` of 5 proposals and in the `NameNormalized` of 2 live foods other recipes use (Y7); the purge had
also rewritten an applied link proposal and its 57 `LinkApply` journal rows although 64 live lines of 9 other sources
used its wording, so that link's undo answered "the journal header cannot be read" (Y8); and the pick-withdrawal
undo counted the picks the purge had hashed as restorable (Y9). The cause was two definitions of "a wording no other
recipe uses": the purge compared whole lines and food names for equality, and the scan read every place for any
quote. Both now read one definition, `WordingInUse` (`Nom.Orch/Services/Support/WordingInUse.cs`):

- A batch's texts are its lines' whole texts and normalised forms, the name, stored name and plurals of every food
  named from them (no FDC id, not curated) and the current values of those foods' proposals.
- A text is **in use** when it stands, as a run of whole words (lower case, each mark that is no letter or digit a word
  of its own: "mix-ins*" stands in "1/2 cup mix-ins* (such as berries)"; "red wine vinegar, to taste" does not stand in
  "red wine vinegar"), in a line of a recipe that is neither in the batch nor waiting for a later batch of the same purge
  (a live line, or a deleted line of a recipe not purged, such as a retired recipe of another source, whose retire undo
  is still offered), as the line is written or in its normalized wording (`IngredientNameNormalizer.Normalize`, from which
  food names, keys and aliases are formed: "1 cup unsalted butter (2 sticks), softened" holds "unsalted butter,
  softened"), or in the name of a catalog food. The name of a food named from lines is never a use: the purged line named it. Otherwise
  it is **free**.
- A free text more than its food words and of at least two words is a **wording**: the purge follows it into every
  place a value can quote it. A free text that is only food words is followed only where it is the whole value (an
  alias that is only food words stays, as before).
- **Places** (each read in full by the plan): food names, stored names, plurals and descriptions; aliases; proposal
  `CurrentValue`, `ProposedValue` and `Reason`; every lane decision's `Subject` and the strings of its `SignalsJson`,
  `VerdictsJson` and `AuditJson`; the journal values of foods, aliases and proposals. A food named from the purged
  lines is purged only when its name is free (C8's "baby bella mushrooms", which 64 live lines hold, stays as it was).
  Another food that holds a free text is fixed in place: an uncurated food whose name holds a wording is renamed by its
  food words, a stored name or plural that is a free text or holds a wording is set from its name or cleared, a
  description that holds a wording is cleared (a catalog food's description, USDA text, never; one `RecipePurgeFoodName`
  journal row each). A proposal value that is
  or quotes a free wording is hashed; in a `Reason` only the quote is replaced ("-> (purged with the recipe, sha256:...)
  · used in 20 recipes"). In a lane decision only the strings that hold a wording are redacted, so the JSON stays
  readable by its lane and auditor. A journal value that holds a wording is hashed.
- A purge's scope is its source (or every qualifying source when none is named). A line of a recipe waiting for a later
  batch of the same purge holds nothing, so the first batch that quotes a wording takes it. A retired recipe of another
  source is not purged by this one: its lines hold what they hold until its own purge, and an applied link that moved
  its lines is kept, so its retire undo and that link's undo both still work (review of 2026-12-01, PS-5).
- A live row of the wording table keeps its key: the wording lanes' decision about that key is not cleared, and in any
  lane decision a wording is redacted only where it does not stand within such a key; the scan reads the wording table
  and counts those values `keptWordingRow` (review PS-2).
- Every name the plan gives a food (a household-held food of the batch renamed by its food words, an uncurated food of
  another recipe renamed by its food words) is chosen at plan time against the names stored and the names already given,
  so two foods never take one name (`IX_Ingredient_Name`; review PS-1).
- **An applied link that moved a line of a recipe not purged** (its `LinkApply` `Line` rows name a recipe outside the
  batch that is neither purged nor waiting for a later batch of the same purge) is kept with its wording, its food (with
  its name, stored name and plurals), its target, the aliases its journal added and its journal, so its undo works after
  the purge; only a quote in its reason is replaced. Its wording may stay even when free: the scan counts it as kept for the
  link's undo.
- **The scan** is part of every purge answer (dry run and apply alike, so it is signed with the plan): `scan` lists per
  place the values that hold a text of the batch, `planned` (the purge changes them) or kept with why (`keptLiveLine`,
  `keptRetainedLine`, `keptCatalogName`, `keptFoodWords`, `keptAppliedLink`, `keptWordingRow`), and `unproven`; `scanUnproven` is their
  sum and must be 0. The target `kept: applied links` counts the links kept, `curation.LaneDecision (quotes)` the
  decisions redacted, `recipe.Ingredient (other names)` the foods fixed in place.
- **After a purge, the undos count the purge.** The pick-withdrawal undo (`link-recheck/undo?stamp=` of a withdrawal)
  leaves a pick whose wording, target or withdrawal journal row a purge hashed as `skippedPurged`, never putting it
  back, and no longer counts a pick as asked again because the purge rewrote another proposal on its food (only a
  proposal created since, or changed since by something other than a purge, is a new ask).

**Names, dish groups and the diet gate (staging checkpoint 14, Z4 to Z7).**

- **A purged food's placeholder is unique for good** (Z4). It is `(purged with the recipe, sha256:<hash of its name>, food
  <id>)`, so it never repeats across the batches of a run or across runs. A hash of the name alone repeated when an
  earlier batch freed a name, gave it to another food by its food words, and a later batch purged that food: the unique
  index on `recipe.Ingredient.Name` refused the batch every time. The plan picks every placeholder and every name it gives
  against the names stored and given, and signs them.
- **A batch that cannot be saved leaves no run that can never close** (Z4). The batch's run is opened inside the batch's
  transaction, so a first batch that fails leaves no run. Any failed save answers 409 with "The batch could not be saved"
  (the cause goes to the API log, not the answer), says nothing of it was applied and names the open run with how many
  of its recipes are purged. `POST api/ScrapingSource/rights/removal/purge/close?apply=` closes the open purge run as it
  stands (a dry run unless `apply=true`; no backup needed, it deletes nothing): what it purged stays purged, the rest
  stays retired, and a later purge takes them under a run of its own. A purge of another scope names it while the run is open.
- **A dish group whose every recipe is purged goes with them** (Z5, target `recipe.DishGroup`). Its name and slug came
  from a purged title. A group that any other recipe still belongs to, live or retired and not purged, stays; the
  purged recipes' `DishGroupId` is cleared.
- **A phrase no measure rule knows is a wording** (Z6). A text is "only food words" when NOM's food-words rule leaves it
  whole and it holds no word of grammar. "Generous squeeze of honey" passed as food words, because no rule knows a squeeze, so
  its alias on curated Honey was kept although only a purged line held it. It is now a wording, followed like any other,
  and the alias goes. A line's own food words ("raw clover honey", "semisweet chocolate chips") stay, as before. The
  USDA description alias (`fdc:description`) is the catalog's own text and is never taken.
- **The diet gate reads every recipe the purge does not take exactly as before** (Z7). The purge deleted aliases and
  renamed foods whose words and matches the stored gate read. On the checkpoint 14 copy, 132 recipes it did not touch
  moved, 47 (type, recipe) holds were released, and 2 of those were Pistachio misses. The released holds came from an
  untrusted alias on a curated spice matching `%pistachio%`: that made the spice "alias only" for the type, and so the
  category group "rue" unknown for it. When the alias went, the group read as clear. Now, for every alias the purge
  deletes from a food that stays and every name it replaces, it writes a `recipe.IngredientDietFreeze` row (target of
  the same name) with the gate's own readings of the text: the keys of the name-pattern rules it matched, the word
  patterns, whether it named its food and counted, the line rules, and its words one by one in alphabetical order. For
  a name it also keeps the drink and dried-fruit readings, the words an alias is compared with, and the category wording
  the name was. No row holds a run of the wording; the scan reads the rows it plans. The food decision
  (`DietFoodReader`), the vocabulary, the line reading, the group a line's food names and the words a recipe's lines
  carry all read the row where they read the text, so the gate's food facts and word classes are the same after the
  purge. `RecipeRemovalTests.The_diet_gate_reads_every_recipe_the_purge_does_not_take_exactly_as_before_the_purge`
  compares every (type, recipe) pair of the recipes left, before and after: once with the build that was running, once
  with a build from nothing. A rule a type gains after the purge never matches a frozen alias, as it never matched the
  deleted text. A frozen name reads every rule and word pattern that stood at the purge as the old name did; a rule
  added later, or a scoped type's rule under a new name, matches it when it matches the name the food now carries or
  when its pattern matched the old name for any type (the row keeps, as `NotLike` and `NotWordRaw`, the rules the new
  name would have matched at the purge and the old did not). Two readers do not read the rows, and both read on the safe side. The second reader's stored readings
  are keyed by the text it read, food names included, so a recipe on a renamed food reads as unread by it until it is
  read again; that tier is off in production. The non-store matcher (`DietCriteriaMatcher`) is used only where no store
  is in use.

**One list of places, a purge that reaches what an earlier batch left, and the sweep (staging checkpoint 15, A7 to A9).**

- **One list** (`WordingPlaces`). Every place that can hold a line's wording is named once, and the plan, the scan and
  the sweep read the same list. A *whole* place holds a wording as its whole value: the names, stored names and plurals
  of the foods named from lines (no FDC id, not curated; live or deleted; read without the " (id)" a purge added and the
  " (deleted #id)" or " (merged into #id)" a merge added), every alias but the USDA description, the wording a link
  proposal is keyed by (live or deleted), the key of a wording lane's subject, the wording and example lines of a link
  re-check decision, and the name a purge gave a food (`recipe.IngredientDietFreeze.AsName`). A *quoting* place holds one
  anywhere: a description, a proposed value, a reason, a lane decision's other JSON, a frozen reading, the wording table
  and the food, alias and proposal journal. A scan place that is not on the list fails
  `RecipeRemovalTests.Every_place_the_purge_scans_is_on_the_one_list_and_every_whole_place_gives_its_texts`.
- **A later purge takes what an earlier batch left** (A7). A batch kept a wording that a line of a recipe it did not
  take still held, such as another source's retired recipe purged later. That later purge read only its own lines' whole
  texts, so when its line was longer ("water to thin the glaze" against "water to thin") the shorter wording stayed: on
  the checkpoint 15 copy in 357 deleted foods' names, about 250 proposal values, aliases with a word of grammar and
  lane decisions. A batch's texts now also hold every text of a whole place that is a wording and stands, as a run of
  whole words, in one of the batch's lines as written or normalized. The one definition of a wording in use decides it
  as before.
- **A word of measure makes a wording too** (A7). "Only food words" now also means no measure word of the line parser
  ("healthy pinch sea salt" is a wording). A measure that also names a food (cup, pint, pound, dash, splash, squeeze,
  sprinkle, shake) counts as one only after a word of size or care and before a food word ("generous squeeze honey");
  elsewhere it is the food ("chocolate sprinkles", "peanut butter cups", "milk shakes" stay food words). A name a purge gives by food words leaves out every word of grammar and
  measure ("coconut or avocado oil" becomes "coconut avocado oil"), so a purge never names a food by a wording. When a
  purge renames a food it renamed before, the name row of `recipe.IngredientDietFreeze` it replaces is deleted (target
  `recipe.IngredientDietFreeze (replaced names)`): the row written for the new name carries its reading forward, so the
  gate reads as before and no old name stays in `AsName`. A name row the gate no longer reads, because the food was
  renamed since, is deleted under the same target when its `AsName` holds a free wording. The scan reads `AsName` (place
  `recipe.IngredientDietFreeze.AsName`).
- **The sweep** (`POST api/ScrapingSource/rights/removal/purge/sweep?apply=&backupTaken=&maxTexts=&after=&planSignature=`)
  cleans a database an earlier build purged, whose purged lines are gone. Its texts are the texts of the whole places
  that are wordings and that no line of a recipe not purged holds, and no catalog name (the one definition with nothing
  taken: a retired recipe waiting for its purge still holds its lines' wordings). It follows them exactly as a purge
  follows a batch's free wordings, with the same plan, targets, scan and journal (`RecipePurgeFood`,
  `RecipePurgeFoodName`, `RecipePurgeAlias`, `RecipePurgeProposal`, under a run of kind `sweep`), keeps an applied link
  that moved a line of a recipe not purged, and freezes what the diet gate read in every alias it deletes and every name it
  replaces. It takes `maxTexts` wordings a call (default 2,000) in key order after the cursor `after`; the answer gives
  `texts`, `remaining` and `next` (null on the last batch). It cannot be undone: the apply needs `backupTaken=true` and
  the `planSignature` of the batch's own dry run with the same `after`. Food words stay ("dairy-free milk", "vegan
  pesto": the scan counts them `keptFoodWords`), as does a reason that quotes a catalog food's name. Its reach was
  restricted at checkpoint 16 to the wordings of purged recipes: see the next paragraph.
- **An applied link's undo after a purge** (A8): see `food-catalog-ingestion.md`; a purged line counts as purged
  (`skippedPurged`), never as moved, and the rest of the link is taken back by default.
- **Vacuum after a purge or a sweep** (A9). Vacuum the touched tables one at a time, and `plan."DietRecipeFlag"` with
  `VACUUM (ANALYZE, PARALLEL 0)`: a plain `VACUUM (ANALYZE)` of that table starts a parallel index vacuum
  (`max_parallel_maintenance_workers` 2) that fails in the database container's 64 MB `/dev/shm` with "could not resize
  shared memory segment ... No space left on device". The other tables take `VACUUM (ANALYZE)`. The purge's food
  renames go through the diet store's write log: on the checkpoint 15 copy `plan."DietGateWrite"` grew from under 40 MB
  to 507 MB with 0 live rows after the 8,990 recipes; it is dead space the next vacuum of that table returns to its free
  map (check `SELECT count(*) FROM plan."DietGateWrite"` is 0 after the next changes cycle). Checkpoint 16 found it is a
  backlog too: see "The write log after a purge" below. The full list
  for after a purge: the 15 tables of checkpoint 14 plus `recipe."DishGroup"`, `recipe."IngredientDietFreeze"`,
  `recipe."RecipePurgeWording"`, `plan."DietFoodFact"`, `plan."DietRecipeFlag"` (with `PARALLEL 0`) and
  `plan."DietGateWrite"`.

**The sweep's reach: only the wordings of purged recipes (staging checkpoint 16, B7, B8, B9; lead decision 2 of 2026-12-02).**

Checkpoint 16 broke the sweep's plan down by origin on a copy of production purged by v0.3.143: of 2,050 free wordings,
234 were earlier versions of the purged recipes' lines and 4 were left by the purge itself; 1,751 never belonged to a
purged recipe (1,106 earlier versions of live recipes' lines, 637 fragments no line, document or journal held, 8 found
only in a live recipe's source document); 61 were USDA descriptions (B7). Deleting the 1,751 goes beyond what the owner
approved (the recipes of forbidden and permission-needed sources), so the lead restricted the sweep.

- **The purge records its recipes' wordings** (`recipe."RecipePurgeWording"`, target of the same name). Before it deletes a
  batch, the purge records the key (`WordingFinder.Key`: the words, lower case, one space between) of every line of the
  batch's recipes, as written and normalized (kind `line`), and of every earlier version of a line their journals hold,
  read before the journals go (kind `earlier`): a rebuild's old and new rows (`recipe."RecipeReprocessJournal"`), a split's
  or an unfold's line journal (`audit."AuditLogEntry"`, entity `RecipeIngredient`) and a line guard hold's line. A row keeps
  the SHA-256 of the key, the kind, the first recipe and the purge run; never the text. One row per key (unique index on
  `KeyHash`). The rows count in the batch's targets and its `planSignature`, so the dry run equals the apply.
- **The sweep takes a free wording only when it can prove its origin**: its key is recorded by a purge (`a purged
  recipe's line`, `an earlier version of a purged recipe's line`), it is a name a purge gave a food (a frozen name's
  `AsName`, or the name of a food with a `RecipePurgeFood` or `RecipePurgeFoodName` "renamed" journal row: `a name a purge
  gave`), or it holds a purge's own placeholder (`a remnant of a purged quote`). The answer gives `byOrigin` for the batch
  and `leftUnrecorded`: the free wordings it leaves because nothing proves they came from a purged recipe. Earlier
  versions of live recipes' lines, fragments no recipe held, text found only in live recipes' source documents and
  catalog names are never swept. Everything else is as before: the same plan, targets, scan and journal under a run of
  kind `sweep`, a batch a call, the apply only with `backupTaken=true` and its own dry run's `planSignature`.
- **On a database a previous build already purged** (staging copies purged by v0.3.142 or v0.3.143; production has not
  been purged) no wording was recorded and the journals that held earlier versions are deleted: a purge hashed every
  journal value of its recipes whole, and a split's or an unfold's value is JSON, so its hash proves no single line. There
  the sweep can still prove and take only what the purge itself left: the names it gave by food words (with
  "four-ounce bittersweet chocolate bars", B8) and the quotes around its placeholders (the re-check example of B8). The
  earlier versions of the purged recipes' lines (234 on checkpoint 16's copy) it cannot tell from the 1,751 of other
  origin, so it leaves all of them, counted in `leftUnrecorded`. Only the pre-purge backup tells them apart; rather than
  carry that source wording around in a file, those rows stay (they are dead rows: deleted foods with no line, deleted or
  applied proposals' keys, aliases no line uses; the diet gate's readings of them stand).
- **Catalog text is never a wording (B7).** The catalog merges of 2026-11-13 and 11-17 kept a merged-away USDA food's
  description as an alias of the food kept, with source context `retired:<old id>`, and named the deleted food
  `<description> (deleted #<id>)`. A deleted catalog food's name (a USDA food or a curated one) is now a catalog name in
  the one definition (`WordingInUse.CatalogNamesOf`, deleted foods included), and an alias whose context is `retired:` and
  the id of a catalog food is catalog text like the USDA description: no whole place yields it
  (`WordingPlaces.AliasNamesOf`, `CatalogRetiredContextsOf`), and neither a purge nor a sweep deletes it (the scan counts
  it `keptCatalogName`). A `retired:` alias of a food named from a line stays a wording's place, as before.
- **What a purge leaves of an amount (B8).** A name a purge gives by food words leaves out a measure joined to its number
  by a hyphen ("four-ounce", "1-pound") and the words of size or care that stood right before a measure it leaves out
  ("healthy pinch sea salt" becomes "sea salt", no longer "healthy sea salt"); words joined by a hyphen are one word when
  the purge reads grammar, so "half-and-half" is food words. A link re-check decision's example lines are whole lines: an
  example a purged wording stands in is replaced whole by the placeholder, so no amount or price of the purged line stays
  around it (`19 oz. frozen (purged ...)* ($2.98)` on checkpoint 16's copy).
- **No undo.** Neither the purge nor the sweep has an undo. Both journal every food, alias and proposal they rewrite, but
  the journal keeps hashes, not the text, and nothing puts the text back: the only way back is the database backup taken
  before the apply. That is why each apply needs `backupTaken=true` and its own dry run's `planSignature`.

**The write log after a purge (staging checkpoint 16, B9).** The purge's food renames and alias deletions are written to
the diet store's write log by the store's triggers. After the purge of the 8,990 retired recipes on checkpoint 16's copy,
`plan."DietGateWrite"` held 7.2 million rows (about 2 GB). The store consumes the log `DietGateStoreBuilder.WriteBatch`
(500,000) rows a cycle; the first cycles ran about 15 minutes without consuming ("0 decided", rows held by a food write
released unread), then the log drained in about 12 minutes; no diet row moved. Before the vacuum and before any size
figure, the operator waits until `SELECT count(*) FROM plan."DietGateWrite"` answers 0, then vacuums one table at a time,
`plan."DietRecipeFlag"` and `plan."DietGateWrite"` with `VACUUM (ANALYZE, PARALLEL 0)`.

Cost: the plan reads every line, catalog name, food, alias, proposal, lane decision and food, alias or proposal journal
row once per call (on the checkpoint 13 copy 837,375 lines, 288,842 foods, 240,724 proposals, 121,651 journal rows and
1,025 decisions; the reads take under a second on the database), and matches them in memory: a few seconds a call
beside the 50 to 80 seconds a batch of 200 took at checkpoint 13. Normalizing every line costs about 14 seconds of one
core for 840,000 lines and runs in parallel chunks of 20,000.

**Never taken again.** URL import, the test scrape, a data import naming the address and the staged import the
harvester uses refuse an address with a removal that is not undone ("This address was removed: its source HOST
forbids taking its recipes ...", or for a permission-needed source "... its source HOST needs a written permission
to take its recipes and none was recorded ..."), compared by `UrlKey` (host without `www.`, path without a trailing
slash, any case, no query or fragment), even after the source's class is lifted or a permission is recorded. The
source keeps its class, so nothing is fetched from it either.

**Every undo after a purge.** `UndoAfterPurgeTests` runs every undo handle of the data order, as a dry run and as an
apply, after the purge of a forbidden source's recipe and again after the purge of a permission-needed source's
recipe: none fails, none puts anything of the purged recipe back, and the retention undo names the purged recipe and
takes back the other.

**Where it shows.** Admin → Scraping Sources, beside the rights report: per removable source "Retire (dry run)",
"Retire", "Purge (dry run)" and "Purge" (`scraping-sources-taken-*-btn`), "Retire all forbidden and
permission-needed" and "Purge all retired" with their dry runs, the figures per class (sources, taken, retired,
purged: `scraping-sources-removal-classes`, `-class-item`, from `byClass` of `GET rights/removal`), the backup
confirmation (`scraping-sources-removal-backup-check`, which the purge
buttons need), the result with its per-source figures (recipes, approved, approved by a person: a recipe `Approval`
feedback row by a person other than the system; approver not recorded: curated with no recipe approval row at all,
such as a curated import or an approval given without notes; edited by a person, in meal plans, favourites, cookbooks and shopping lists) and the purge's tables, the runs with an undo per
retire run, and an unfinished run (`GET api/ScrapingSource/rights/removal`). A purge applies only after its own dry
run, with that dry run's `planSignature`; the result shows how many are left (`scraping-sources-removal-remaining`), and
an unfinished purge run offers "Next batch (dry run)". Admin → Pipeline, "Source rights":
retired and purged totals, per class (`removalByClass` of `GET rights/status`: forbidden and permission-needed, each
with its qualifying sources, the recipes still taken from them, and the recipes retired and purged under that class;
`pipeline-rights-removal-class-list`) and, per barred source, taken, retired and purged with the class it is removed
under (`removalClass`). `ops/forbidden-recipe-holdings.sql` counts, per class and host, the same household holdings
for an operator with full read (its read-only role cannot read meal plans, cookbooks or shopping lists).

## Every surface that could show a facts-only recipe's text

Walked by tests with a facts-only recipe beside one of another class (`SourceRightsServiceTests`,
`FactsOnlySurfaceTests`, `ProseWithheldEndpointTests`):

| surface | what could leak | how it is closed |
|---|---|---|
| `GET api/Recipe/{id}` (line notes, food names) | line wording; a food named from the line | `LineWording`; `FoodName` |
| `GET api/Recipe/{id}` (`alcoholNote`), `GET api/Recipe/{id}/diet`, meal plan severe-diet conflicts | line wording in a warning; a food named from the line | `LineName`; `FoodName` |
| search, popular, recent, random, suggestions | line wording, description; a food named from the line | `LineWording`; withheld prose; `FoodName` |
| smart shopping list (generate, optimize), grocery export, a list a recipe is added to, the pantry's needed list | line wording; a stored distinctive title in an item note; a food named from the line | `LineWording`; `ShoppingItemNote`; `FoodName` (items named "Ingredient" are never merged) |
| `GET api/Recipe/dashboard/analytics` (`mostUsedIngredients`) | a food named from the line | `FoodName` |
| `GET api/Recipe/{id}/learning` (the learning mode) | line wording, step text | terms and texts are the glossary's own, never the recipe's; a withheld or facts-only recipe's step notes carry no offsets (`RecipeLearning`, `RecipeLearningServiceTests`) |
| bulk export (JSON, CSV) and print (PDF) | line wording, description, steps; a food named from the line | `LineWording`; withheld prose; `FoodName` |
| meal plans, plan week view, dashboard | a stored distinctive title | `EntryTitle` |
| plans, cookbooks, curation queue, image finder | description, steps | withheld prose |
| test scrape (both routes) | the publisher's page as scraped, the scraper's food name | facts-only preview; `FoodWords` |
| admin pages that show line text (curation queue, reprocess, compound and unfold lines, line labels, the source pages) | line text | `CanManageCuration` only |
| every surface above, for a recipe **retired** from a forbidden source (`RecipeRemovalTests`) | the whole recipe | soft-deleted recipe, lines, steps and documents; dropped diet-gate rows |
| meal plan entries, favourites, cookbook entries, shopping items of a retired recipe | the source's wording, a line-named food | title, source link and the removed note only; items renamed at retire |

Search still matches a query against a withheld description or steps (it shows the title only), as the
withhold design chose; a person's own shopping note and a title a household typed for an entry of a recipe that
is not facts-only are served as written.

## Golden sets

- `source-rights.tsv`: the class and flag of the 22 hosts judged in the research, built from the facts and
  quoted sentences of source-rejudge.md as a check with defects D1 to D7 fixed reports them (rule-given,
  `rule:source-rejudge-2026-11-20`); the same hosts again under `source-check/4` where its facts change the
  report (`*-4` rows: skinnytaste's footer on the homepage and recipe pages and /legal/ linked as Privacy,
  budgetbytes' 4.3.3 item under its lead-in and its 2.2 consent clause, Sally's disclosure policy, eatingwell's
  refused child sitemap and off-domain terms, myplate's missing address, culiplan's and frije's script-built
  homepages); and constructed cases for every branch (`rule:construction`).
  Under `source-check/5` (`cleanup2/ck7-source-lane`): `*-5t` rows, the terms-only check the lane now makes
  first, for the hosts the research found barred (forbidden on their own words for eatingwell, seriouseats,
  pinchofyum, skinnytaste, both budgetbytes rows, Sally's and David Lebovitz; permission-needed for
  minimalistbaker's refused terms page and cookieandkate's refused homepage) and acozykitchen (facts-only, so a
  full check may follow); and constructed rows for a newer rule version (classed), a version that is not
  `source-check/N` (not read), unknown terms, robots.txt and TDM values (never a pass), and a refusal before
  fetch marked incomplete (permission-needed).
- `source-check-5.tsv` with `source-check-5-reports.json`: the 23 `source-check/5` reports the staging scraper
  stored on 2026-11-21 (checkpoint 3: the 22 current sources and the myplate.gov request), trimmed to what NOM
  reads (no parsed recipe, credit line or reason detail), replayed whole: class, AI flag and deciding quote,
  whether the policy reads them, whether the same report as a terms-only check allows a full check, and, in the
  test, the same class read under `source-check/6` (now current, conclusive) and with the newer flag under
  `source-check/7`. Nine hosts were refused by the staging
  scraper's denylist, so their stored report is a refusal (permission-needed, no full check). The
  ambitiouskitchen row is `agent`: its class rests on the quoted sentence, not re-read by a person.
- Under `source-check/6` (`cleanup2/ck8-source-exclude`, `source-rights/4`): `source-rights.tsv` gains a CC0
  report under `/6` (clear: while `/6` was newer than NOM read it was facts-only, so a class can change, hence the
  version) and the newer-version rows under `/7`; `source-check-6.tsv` replays what `/6` changes on the stored
  reports of chocolatecoveredkatie (S4: a credit line naming only the site's own linked titles is no credit) and
  101cookbooks (S5: an index page is never sampled), each beside its stored `/5` reading. No `/6` report of a
  current source has been made yet; the rows apply the change the scraper's contract describes, and neither class
  changes.
- `rights-sentences.tsv`: NOM's reading of each quoted sentence, the decoys of D3 among them.
- `recipe-titles.tsv`: the title rule, on titles written for the rule.

On the 22 stored `source-check/2` reports of the research (not in the repository) the rule gives the
research's resolution for 19 hosts. The three others (skinnytaste, budgetbytes, sallysbakingaddiction) read
facts-only because those reports miss their forbidding sentences (defects D1 to D3 of the scraper's check).
With the facts a `source-check/4` check reports for them (the replay of the saved results in the scraper's
build report) they read forbidden, which the `*-4` golden rows hold. No facts-only source should be approved for
facts-only use before its `source-check/4` re-check.

## Settings (`SourceRights`)

| Setting | Default | Meaning |
|---|---|---|
| `Enforce` | false (true in `appsettings.json`) | the fetch gate above |
| `ProseRetentionDays` | 30 | how long a rewrite stands (or a give-up rests) before the source prose is reduced |
| `RetentionUndoDays` | 30 | how long reduced documents are held for undo before the purge |
| `RetentionAuto` | false | run reduction and purge with the source lane's tick |
| `RetentionBatch` | 500 | recipes one reduction run takes |

## Where it shows

- Admin → Scraping Sources: each approved source with its class, the deciding quote and link, the AI
  reservation and its quote, a recorded permission, facts-only approval and why it is not fetched, why the
  weekly re-check skips it (`scraping-source-recheck-skipped`), its last terms-only check
  (`scraping-source-terms-check`) and the "Start terms-only check" button (`scraping-source-terms-check-btn`),
  and what refused NomBot (`scraping-source-access`: refused pages, refused samples, a script-built homepage, a
  host with no address); the
  "Record permission" form and the facts-only approve and withdraw buttons; the "Source rights" section
  with the derive dry run and apply, the titles, credit and retention steps with their dry runs and an
  undo of the last run, and the recipes taken from barred sources with their retire and purge actions and runs.
- Admin → Pipeline, "Source rights": sources by class, unclassed and stale ones (a class derived under an older rule
  version; a class recorded by hand is never stale, since no rule derived it: staging checkpoint 6, R21 counted all
  ten hand records as stale), AI-reserved sources,
  permissions, facts-only approvals, fetchable sources, facts-only recipes withheld and in NOM's words,
  AI-reserved recipes, prose due for reduction and held, recipes with a credit line, recipes taken from
  barred sources, retired and purged (in total, per class and per barred source), and the last class change. "Recipe sources" also counts the sources the weekly re-check skips
  and the terms-only checks waiting.
