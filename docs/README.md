# Xraypro documentation

classification: [ATTN-PUBLIC]

- **Scope:** What does the `docs/` tree hold, in what authority order, and which documentation conventions does the project follow?
- **Keywords:** docs, documentation map, tiers, authority order, conventions, naming, headers, indexes, overrides
- **Status:** current
- **Updated:** 2026-12-23
- **Sources:** the project-setup pages of the public [agent-knowledge-hub](https://github.com/xpleria/agent-knowledge-hub)

Xraypro is a modular C# library that generates radar products from map data, terrain data and a simulated world around radar aircraft.

This tree holds settled facts only. Requirements and accepted decisions are normative and change only by owner decision. Pages that describe the code or tooling are descriptive and are corrected when the code moves. Status, plans and proposals live in the work-lifecycle tree, `agent-docs/`.

## Map

| Entry | What question it answers |
| --- | --- |
| [02-requirements.md](02-requirements.md) | What must the library do, and within which constraints? |
| [03-architecture.md](03-architecture.md) | How are map data represented and read? |
| [04-public-repository-gate.md](04-public-repository-gate.md) | How is private material kept out of this public repository? |
| [06-user-guide/](06-user-guide/00-user-guide-index.md) | How does an application use the library? |

## Tiers in authority order

| Tier | Holds | Exists |
| --- | --- | --- |
| `02-requirements` | What the library must do, and the owner's accepted constraints | yes |
| `03-architecture` | How the library is built | yes, one page |
| `04-development` | How code is written, built, checked and released | yes, one page |
| `05-testing` | How correctness is shown | planned |
| `06-user-guide` | How an application uses the library | yes; the page on `Ppi` is missing |

## Documentation conventions

- **Boundary:** `docs/` never links into `agent-docs/`. `agent-docs/` may link here.
- **Names:** `NN-topic-slug.md` and `NN-topic-slug/`. Numbers give the reading order. No version or date suffixes. A tier with one page is a file; it becomes a folder at the second page.
- **Indexes:** every folder has `00-<folder-slug>-index.md`; a tree root has `README.md`. An index holds a summary, a reading guide and one row per child, and is updated in the same change as its children.
- **Headers:** a title, the classification line, then Scope (one question), Keywords, Status, Updated and Sources. Indexes, horizon items and register entries in `agent-docs/` add Sign-off. `AGENTS.md` is exempt from the header but keeps the classification line.
- **Status values:** `current` for docs pages and tree roots; `lore`; `forge: active`, `forge: paused`, `forge: blocked`; `horizon: deferred`, `horizon: idea`; `chronicle`.
- **Classification:** every Markdown page is `[ATTN-PUBLIC]`. Anything that cannot carry that label does not belong in this repository.
- **Citations:** cite code by path and symbol. Cite external facts with the publisher, the document title and version, the link and the date read.
- **Owner references:** give the date and "owner decision". Message IDs, thread links and personal names stay out.
- **Evidence:** in `99-<slug>-evidence/` inside the topic that cites it.
- **No runnable code** or generated files in either documentation tree.
- **Overrides of the hub's conventions:** none.
