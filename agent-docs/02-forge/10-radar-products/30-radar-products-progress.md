# Forge progress: radar products

classification: [ATTN-PUBLIC]

- **Scope:** What is the current state of this workstream, and what are the next actions?
- **Keywords:** radar products, progress, status, verified, blockers, next actions, awaiting owner check
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [plan](20-radar-products-plan.md)

This file is the single source of status for the topic.

## Verified done

- Documentation trees and the public repository gate are set up.

## Built but unverified

- None.

## Broken

- None.

## Blockers

- None. Module code waits for the owner's approval of the design, as planned.

## Standing list

- **Accepted:** none yet
- **Implemented, awaiting owner check:** none yet
- **Blocked on an owner answer:** none yet
- **Queued:** steps 3 and 4 of the plan

## To verify

- Copernicus GLO-30 is a surface model, so part of the building heights is already in it. Placing OSM buildings on it would count them twice. A ground model (LGL DGM1) avoids this at the test place. Belongs to `41-radar-products-data-sources.md`.

## Findings that shape the design

- **OSM has almost no building heights at the test place.** In the box 47.645 to 47.665 north, 9.460 to 9.500 east, 4942 buildings are mapped: 2 have `height`, 769 have only `building:levels`, 4171 have neither. Source: Overpass API, data of 2026-12-22 03:47 UTC, ways and relations tagged `building`. So most heights there would be estimates unless a second source such as LGL LoD2 supplies them.

## Pending docs update

None.

## Next actions

1. Researcher: note 41, then 42, then 43.
2. Lead Engineer: the parts of the design that research does not decide, then the rest as the notes arrive.
3. Orchestrator: propose the test block to the owner. Candidate: the lakefront block around the town hall and the K42 media centre, near 47.651 north, 9.481 east. It has large and small buildings, open squares and water, and half of its buildings have a level count.
