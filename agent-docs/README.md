# agent-docs

classification: [ATTN-PUBLIC]

- **Scope:** What does the work-lifecycle tree hold, and how does an agent move through it?
- **Keywords:** agent-docs, lore, forge, horizon, chronicle, lifecycle, work tracking, progress, index, sign-off, transitions
- **Status:** current
- **Updated:** 2026-12-22
- **Sources:** [`../docs/README.md`](../docs/README.md), section "Documentation conventions"

This tree holds the work lifecycle of this project: what is in progress, what may come later, and the lessons learned along the way. Settled facts live in [`../docs/README.md`](../docs/README.md). `agent-docs/` may link into `docs/`; `docs/` never links back.

## Stages

| Folder | What it holds |
| --- | --- |
| [`01-lore/`](01-lore/00-lore-index.md) | Lessons, rationale and pitfalls from finished or cancelled work, by subject. |
| [`02-forge/`](02-forge/00-forge-index.md) | Active work, one topic folder per workstream. |
| [`03-horizon/`](03-horizon/00-horizon-index.md) | Future work the owner has not committed to yet. |
| [`04-chronicle/`](04-chronicle/00-chronicle-index.md) | Thin register: one page per closed forge topic. |

## Rules

- Before a task, check `02-forge/00-forge-index.md`. If an active topic covers it, continue that topic.
- A topic moves only after the owner signs off. Record the sign-off in the topic index or register entry: the date and any neutral qualifier.
- Status lives only in a topic's progress file. Keep it to current state and next actions.
- Lessons learned while a topic runs go to its active-lore file, `NN-<slug>-active-lore.md`, in the same session.
- A proposal stays in the topic and is marked as proposed until the owner accepts it. Only then does it enter `docs/`.
- No runnable code or generated files in this tree.
- Names, numbers, indexes, headers and citations follow the conventions in [`../docs/README.md`](../docs/README.md).

## Transitions

| Owner sign-off | Transition |
| --- | --- |
| Commencement | Create the forge topic with its index, or move it in from `03-horizon/`. |
| Acceptance | Facts to `docs/`, lessons to `01-lore/`, deferred work to `03-horizon/`. Write the chronicle entry, then delete the forge topic. |
| Partial acceptance | Move only the accepted part. The rest stays in forge or goes to `03-horizon/`. |
| Deferral | Move the topic to `03-horizon/` with its state summarised, and its lessons to `01-lore/`. |
| Cancellation | Lessons to `01-lore/`, write the chronicle entry, drop the rest. |

Each transition happens in the same session as its sign-off. Passing tests and an agent's own judgement are not sign-off.
