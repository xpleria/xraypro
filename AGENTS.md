# Xraypro agent instructions

classification: [ATTN-PUBLIC]

## Project

Xraypro is a modular C# library that generates radar products (SAR images, MTI plots and tracks, weather, PPI) from OpenStreetMap data, elevation data and a simulated world around radar aircraft. The first user is a C# backend with an Angular frontend. It runs on Windows and Linux. What it must do is in `docs/02-requirements.md`.

Never break these:

- Each module is usable on its own. SAR works without a graphics card.
- Elevation data must be free for commercial use. Keep every data source's attribution with the data and with what is made from it.
- No module code is written before the owner has approved the design in `agent-docs/02-forge/10-radar-products/`.

## Public repository rules

- Never commit secrets, private paths, personal data, message IDs, agent or person names, or the names of the owner's other projects. Refer to roles.
- Never commit raw map or elevation extracts. Keep them in `data/`, which Git ignores. Tests use small synthetic data.
- Run the gate before each commit and push: `python tools/sanitize/check_public.py`. Install the hook once per clone: `python tools/sanitize/install_hook.py`. Never bypass a failure.
- Commit only with a GitHub noreply address.

## Working practices

- Inspect existing work first and match its structure. Make the smallest change that solves the task.
- Every behaviour change ships with a test in the same change.
- Work on your own branch in your own worktree; one writer per tree. Commit there, one logical change per commit. Push your own branch. Only the Orchestrator merges into `main` and pushes it.
- Never discard work with `git checkout`, `git restore` or `git reset`. Use `git stash push -u -m <name>`.
- Ask the Orchestrator before a consequential choice or when a rule is ambiguous. Owner choices go to the owner with options and a recommendation.
- Agree long or heavy runs with the Orchestrator first.
- Name the source, version and licence of every external fact, dataset and package. Do not copy code whose licence does not fit MIT.

## Documentation and work tracking

<!-- Canonical section: found by this heading, updated in place, never duplicated. Full rules: docs/README.md ("Documentation conventions") and agent-docs/README.md. -->

- **`docs/` holds settled facts:** normative (requirements, accepted decisions) and descriptive (what the code, tests and tooling do now). Never status, plans or proposals. Tiers in authority order: `02-requirements`, `03-architecture`, `04-development`, `05-testing`, `06-user-guide`; a tier appears when it has content. A higher tier governs a lower one.
- **`agent-docs/` holds the work lifecycle:** `01-lore/` lessons, `02-forge/` active topics (status only in each progress file; lessons in each topic's active-lore file), `03-horizon/` future work, `04-chronicle/` a thin register of closed topics.

Before a task: read `docs/README.md` and the pages the task touches; check `agent-docs/02-forge/00-forge-index.md` for an active topic covering it, and continue that topic; check `agent-docs/01-lore/00-lore-index.md` for lessons in the subject area.

During and after a task: a behaviour change updates the matching `docs/` fact in the same change, unless it sits inside an open forge topic. Then the update waits for acceptance, under "Pending docs update" in the progress file. Work on a forge topic updates its progress file in the same session. Topics move only on the owner's sign-off, by the transitions in `agent-docs/README.md`. Passing tests and your own judgement are not sign-off. Verify a claim against code, tests or its source before it enters `docs/`; otherwise record it as "to verify".

Naming: `NN-topic-slug.md` and `NN-topic-slug/`; numbers are reading order; every folder has `00-<slug>-index.md`; evidence sits in `99-<slug>-evidence/`; no version or date suffixes. Every page opens with the classification line and the Scope, Keywords, Status, Updated and Sources header. Neither tree holds runnable code or generated files.

## Cross-project knowledge hub

A project-invariant knowledge hub lives in [agent-knowledge-hub](https://github.com/xpleria/agent-knowledge-hub). Recall past scenarios by keyword from `recall/`, read the page in `roles/` for each role you hold, `practices/` before delegating or committing, and `project-setup/` for docs and repository setup.

## Definition of done

The solution builds and its tests pass, the change is covered by a test that failed before it, the documentation matches the code, and the public gate passes. For documentation-only work: links resolve, indexes are updated, every external claim cites its source, and the public gate passes.
