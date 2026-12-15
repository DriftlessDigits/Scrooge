# Domain Docs

How the engineering skills should consume this project's domain documentation when exploring the codebase. Single-context: one glossary, one ruling stream.

## Before exploring, read these

- **`GLOSSARY.md`** at the repo root: the project's vocabulary, one word per idea, with the synonyms to avoid.
- **ADRs = rulings**: kept in the maintainer's private notes as numbered, attributed rulings in the design doc on that topic, or as standalone ruling notes when no design doc covers it. Their household reasoning is private; the mechanism each ruling produced is recorded in `CLAUDE.md` and the `docs/machine/` files it points at, which are the files to read for what the code must honour.

If the glossary does not exist, **proceed silently**. Don't flag its absence; don't suggest creating it upfront. The `/domain-modeling` skill (reached via `/grill-with-docs` and `/improve-codebase-architecture`) creates it lazily when terms actually get resolved.

## Use the glossary's vocabulary

When your output names a domain concept (in an issue title, a refactor proposal, a hypothesis, a test name), use the term as defined in `GLOSSARY.md`. Don't drift to synonyms the glossary explicitly avoids.

If the concept you need isn't in the glossary yet, that's a signal: either you're inventing language the project doesn't use (reconsider) or there's a real gap (note it for `/domain-modeling`).

## Flag ruling conflicts

If your output contradicts a ruling recorded in `CLAUDE.md` or the `docs/machine/` files it points at, surface it explicitly rather than silently overriding:

> _Contradicts the one-floor law in docs/machine/pricing.md, but worth reopening because…_
