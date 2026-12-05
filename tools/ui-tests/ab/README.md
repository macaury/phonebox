# Settings page A/B harness

Compares two builds of the local settings page: version A (for example `upstream/main`) against version B (a branch).
This is a comparative test of two builds, not a traffic-split experiment; PhoneBox has no telemetry. It runs
alongside the Playwright suite and does not need Node: only Python 3 with `playwright` (`pip install playwright`,
`playwright install chromium`).

## Run

```sh
# build and serve each version's web demo (a git worktree gives you A: git worktree add --detach /tmp/A <commit>)
python3 tools/pages/build.py /tmp/site-A   # run from the A checkout
python3 tools/ui-tests/serve.py /tmp/site-A 8801 &
python3 tools/pages/build.py /tmp/site-B   # run from the B checkout
python3 tools/ui-tests/serve.py /tmp/site-B 8802 &

python3 tools/ui-tests/ab/settings_ab.py snapshot --base http://127.0.0.1:8801 --out snap-A --label A
python3 tools/ui-tests/ab/settings_ab.py snapshot --base http://127.0.0.1:8802 --out snap-B --label B --probe-from snap-A
python3 tools/ui-tests/ab/settings_ab.py compare snap-A snap-B --report report.md
```

`--probe-from snap-A` makes B open every link A's index had, so the compare can tell whether each old link still
works. A snapshot takes a few minutes (it loads the page cold for each link). `compare` exits 1 on a FAIL.

## What a snapshot holds

`snapshot.json` and PNGs (`general.png`, `solo-night.png`, `solo-weather.png`, full page at 1280x900):

- the index groups and rows (area, title, href, slug, whether the row is off on this system);
- every card under `#general`: slug, area, title, `[data-bind]` paths and the ids of its form controls;
- for each index row and each probed link, which cards and section show (clicked in the page, and loaded cold), the
  address afterwards, the breadcrumb and how much history the visit added;
- a save round trip: nine harmless edits in nine cards (each card opened through the route read from the live page),
  Save, the JSON the page PUTs to `/api/settings` (the demo answers in the page, so the request is recorded by wrapping
  `fetch`), and the values read back after a reload;
- console errors.

## What compare checks

- a: same cards, same `data-bind` paths (none lost or duplicated), same controls, ids and titles per card;
- b: every A index row is reachable in B by the same link; the four old links open the same card and the address is
  rewritten to `#s/general/<slug>` without a history entry of its own;
- c: `#general` and `#s/general` show exactly appearance, display, night and oled; each solo; General is the first area;
  "All sections" has only Webhooks and Advanced;
- d: every other card keeps its area and opens alone from its row; the breadcrumb is `<Area> › <Card>`;
- e: the save payloads for the same edits are identical, and the edits read back;
- f: no console errors in B.

The checks for the contract of the General-visual change are in the `c` group and the second half of `b`. Comparing a
snapshot with itself passes `a`, `b1`, `d`, `e` and `f` and fails `b2` and `c`, which is the intended baseline.
