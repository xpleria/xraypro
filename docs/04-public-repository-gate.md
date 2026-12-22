# Public repository gate

classification: [ATTN-PUBLIC]

- **Scope:** How is private material kept out of this public repository?
- **Keywords:** public gate, check_public.py, pre-push hook, denylist, sanitize-map, secrets, history scan, CI, geodata
- **Status:** current
- **Updated:** 2026-12-22
- **Sources:** `tools/sanitize/check_public.py`, `tools/sanitize/install_hook.py`, `tools/hooks/pre-push`, `.github/workflows/public-gate.yml`

## What the gate checks

`tools/sanitize/check_public.py` reads every file Git would publish and fails on:

- 17 to 20 digit identifiers, token shapes, keyed URL queries, e-mail addresses other than GitHub noreply addresses, and local user paths;
- forbidden file names, such as environment files, private keys and `auth.json`;
- a Markdown page without exactly one `classification: [ATTN-PUBLIC]` line near its top;
- any private word in the `[deny]` table of `.local/sanitize-map.toml` (ignored by Git), or in the `XRAYPRO_DENYLIST` environment variable, one value per line.

`--history` applies the same content rules, except classification, to every commit on every ref and checks the author addresses. Findings are printed masked.

## Commands

Needs Python 3.11 or later. Run from the repository root.

- Install the pre-push hook, once per clone: `python tools/sanitize/install_hook.py`
- Check the working tree: `python tools/sanitize/check_public.py`
- Check the history: `python tools/sanitize/check_public.py --history`
- Run the gate's tests: `python -m unittest discover -s tools/sanitize/tests`

The hook runs the tree and history checks before each push. The workflow runs the tests and both checks on every push and pull request. Without an `XRAYPRO_DENYLIST` repository secret, the workflow applies the general rules only.

## False positives

Add a line `path:regex  # reason` to `tools/sanitize/allowlist.txt`. Never bypass the hook.

## Map and elevation data

Raw OSM and elevation extracts are not committed. Local copies go in `data/`, which Git ignores.
