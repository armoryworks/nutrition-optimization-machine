# Learning mode on the recipe page

Learning mode is a reading aid: with it on, a recipe page explains what its ingredients do, the
techniques and heats its steps name, and the tools it uses. The content and the endpoint are
described in `cooking-theory.md`; this page covers the setting and what the page does with the
answer. The owner's words (2026-12-10): "a toggle can be turned on that allows a user to view
ingredients and what they do in context with definition and purpose. It can also explain the tools
being used, temperature changes... etc".

## The setting

- A person attribute, `Learning Mode` (reference 11079 in group 6011, Person Attribute Types),
  valued `on` or `off`; absent means off. It is handled like `Unit System` (11078): read from
  `GET api/Person/me`, written through `PUT api/Person/{id}/profile`, and kept by the server when a
  profile save leaves it out (`PersonOrchestrationService.LearningModeAttributeType`), so onboarding
  and household edits never turn it off.
- `LearningModeService` (nom-ui) holds it as a signal. It is off while signed out. For a signed-in
  person it starts from that person's last value on this device (`localStorage`,
  `nom-learning-mode:{personId}`) so the first paint does not flip, then reads the profile once; a
  value on the profile wins, and with none there the device value stands. One person's value never
  carries to the next person who signs in on the same device.
- Two places set it: the profile page, beside the unit system (`profile-learning-mode-toggle`, saved
  with the profile), and the recipe page's "Learning mode" button (`recipe-learning-toggle-btn`,
  `aria-pressed`). The recipe page saves at once: it reads the person and sends every attribute
  they already have with the new value, so nothing else on the profile changes. Saves go out one at
  a time, and a click made while one is in flight sends only the reader's last choice after it, so
  the profile ends on what the page shows. If a save fails the mode goes back to what it was and a
  short message asks the reader to try again.
- Existing databases need the reference row: `db/fix-learning-mode-attribute.sql`. Until it is run
  the profile shows no learning setting, the recipe page's button sends no save, and the mode is kept
  for that person on that device only (the profile has no value to override it).
- Signed-out readers see no button: the setting belongs to a person.

## The page

Nothing changes and no request is made while learning mode is off. When it is on, the page asks
`GET api/Recipe/{id}/learning` once per recipe shown (the contract is in `cooking-theory.md` and
`nom-ui/src/app/core/models/recipe-learning.model.ts`) and shows, quietly and in place:

| Part of the answer | Where it shows | Test IDs |
|---|---|---|
| `ingredients[]` | a small button after the line's name opens the entry under the line: title, definition, purpose, "In this recipe:" before the purpose when `inContext`, and the source as the API gives it (the works cited and "Common knowledge", never a code) | `ingredient-learn-btn`, `ingredient-learn-note`, `ingredient-learning-note-*` |
| an ingredient entry whose `lineId` matches no line on the page | listed under the ingredients, "More about the ingredients" | `recipe-learning-more-ingredients`, `recipe-learning-more-btn` |
| `steps[].notes[]` with offsets | the term in the step's text becomes a button (dotted underline); the note opens under the step | `step-learn-term`, `step-learning-note` |
| a step note with null offsets, or offsets that do not fit | listed under its step by title | `step-learn-unplaced`, `step-learn-unplaced-btn` |
| `tools[]` | a "Tools" list under the method | `recipe-learning-tools`, `recipe-learning-tool-btn` |
| a recipe whose method is withheld | the step notes listed by step number under the key facts, "About the method"; no step text is shown or quoted | `recipe-learning-method-notes`, `recipe-learning-method-step` |
| loading, an error, an answer with nothing to say | one quiet line under the page's buttons | `recipe-learning-status`, `recipe-learning-loading`, `recipe-learning-error`, `recipe-learning-empty` |

Matching lines: an entry names its line by `lineId`, and the page matches it only against the
line's own `lineId` in the recipe answer, never against the line's `ingredientId` (a food id, another
id space). A line without a `lineId` gets no entry. An entry that matches no line is never dropped;
it is listed under the ingredients.

Marking terms: a note is marked in the text only when its offsets lie inside the step text and do not
overlap an earlier mark. The text there is the step's own words, which the API reads as the note's
term: a form of a verb ("folded" for `fold`) or a stated oven heat ("350°F" for `moderate oven`), so
it is not compared with `term`. When a swap or an
add-in changed the step text the offsets were given for, every note of that step is listed under
it instead. Add-in pseudo-steps carry no notes.

Every explanation opens and closes in place (a disclosure: a button with `aria-expanded` and
`aria-controls` pointing at the note, a `role="group"` labelled by the title), so it works by
keyboard and with a screen reader, and it needs no popover on a phone. Buttons outside running text
are at least 32 px high; the toggle wraps with the page's other buttons at 412 px wide. Nothing of
learning mode is printed.
