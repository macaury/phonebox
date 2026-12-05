#!/usr/bin/env python3
"""A/B harness for the local settings page: snapshot one build, then compare two snapshots.

"A/B" here means version A against version B of the page (for example upstream/main against a branch). It is a
comparative test, not a traffic-split experiment; PhoneBox has no telemetry.

  settings_ab.py snapshot --base http://127.0.0.1:8801 --out snap-A [--probe-from other-snapshot-dir]
  settings_ab.py compare snap-A snap-B [--report report.md]

The snapshot drives the web demo (python3 tools/pages/build.py <dir>; python3 tools/ui-tests/serve.py <dir> <port>)
with headless Chromium and records what a reader of the settings page can reach. See README.md next to this file.
Requires: pip install playwright && playwright install chromium.
"""
import argparse
import json
import os
import sys

SETTINGS = '/settings/'
VIEWPORT = {'width': 1280, 'height': 900}
# The four cards the General area holds after the change (contract item 2), and the links that used to lead to them.
VISUAL = ['appearance', 'display', 'night', 'oled']
LEAD_B = ('How the panel looks on the phone: appearance, display, night mode and burn-in protection. '
          'Everything else is in the menu on the left.')
OLD_LINKS = ['#s/device/night', '#s/device/display', '#s/device/oled', '#s/system/appearance']
# Harmless edits for the save round trip: path -> value ('toggle' flips a checkbox, 'other' picks another option).
EDITS = [
    ('weather.city', 'ABTestCity'),
    ('ping.host', 'ab-test.example'),
    ('mqtt.host', 'ab-mqtt.local'),
    ('night.start', '23:17'),
    ('night.enabled', 'toggle'),
    ('display.theme', 'other'),
    ('display.idleDimMin', '7'),
    ('updates.auto', 'toggle'),
    ('cursor.watchWsl', 'toggle'),
]

JS_CARDS = r'''() => [...document.querySelectorAll('#general .card')].map((c) => ({
  id: c.id || '', slug: c.dataset.slug || '', area: c.dataset.area || '',
  title: (c.querySelector('h3')?.textContent || '').trim(),
  binds: [...c.querySelectorAll('[data-bind]')].map((e) => e.dataset.bind),
  controls: [...c.querySelectorAll('input, select, textarea, button')].filter((e) => e.id).map((e) => e.id),
}))'''

JS_NAV = r'''() => [...document.querySelectorAll('#nav .idx-group, #nav .idx-rest')].map((g) => ({
  area: g.dataset.area, title: (g.firstElementChild?.textContent || '').trim(),
  rows: [...g.querySelectorAll('a')].map((a) => ({
    href: a.getAttribute('href'), text: (a.querySelector('.nm')?.textContent || a.textContent || '').trim(),
    slug: a.dataset.slug || '', section: a.dataset.section || '', off: a.classList.contains('idx-off') })),
}))'''

JS_VISIBLE = r'''() => {
  const shown = (e) => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(e).visibility !== 'hidden'; };
  const section = [...document.querySelectorAll('main section, section')].filter((s) => s.classList.contains('on') && shown(s)).map((s) => s.id);
  return {
    sections: section,
    cards: [...document.querySelectorAll('#general .card')].filter(shown).map((c) => c.dataset.slug),
    hash: location.hash, history: history.length,
    crumb: (() => { const c = document.getElementById('crumb'); return c && !c.hidden ? c.textContent.trim() : ''; })(),
    h2: (document.querySelector('section.on > h2')?.textContent || '').trim(),
  };
}'''


def wait_ready(page):
    page.wait_for_function("document.querySelectorAll('#general .card[data-slug]').length >= 30 && document.querySelectorAll('#nav a').length >= 30")
    page.wait_for_timeout(700)


def open_page(browser, base, hash_='', errors=None, ctx=None):
    ctx = ctx or browser.new_context(viewport=VIEWPORT)
    page = ctx.new_page()
    if errors is not None:
        page.on('console', lambda m: errors.append(m.text) if m.type == 'error' else None)
        page.on('pageerror', lambda e: errors.append('pageerror: ' + str(e)))
    page.goto(base.rstrip('/') + SETTINGS + hash_)
    wait_ready(page)
    return page


def visible(page):
    return page.evaluate(JS_VISIBLE)


def goto_hash(page, href):
    """Navigates the way a click on a link does: the hash changes inside the loaded page."""
    page.evaluate("(h) => { location.hash = h; }", href)
    page.wait_for_timeout(350)
    return visible(page)


def card_route(page, bind):
    """The route of the card that holds a data-bind, read from the live DOM so it holds for either layout."""
    return page.evaluate("""(b) => { const c = document.querySelector('#general [data-bind="' + b + '"]')?.closest('.card');
      return c ? '#s/' + c.dataset.area + '/' + c.dataset.slug : null; }""", bind)


def apply_edit(page, bind, how):
    return page.evaluate("""([b, how]) => {
      const e = document.querySelector('#general [data-bind="' + b + '"]');
      if (!e) return null;
      if (how === 'toggle') e.checked = !e.checked;
      else if (how === 'other') e.value = [...e.options].map((o) => o.value).find((v) => v !== e.value);
      else e.value = how;
      e.dispatchEvent(new Event('input', { bubbles: true })); e.dispatchEvent(new Event('change', { bubbles: true }));
      return e.type === 'checkbox' ? e.checked : e.value;
    }""", [bind, how])


def read_values(page):
    return page.evaluate("""(binds) => Object.fromEntries(binds.map((b) => { const e = document.querySelector('#general [data-bind="' + b + '"]');
      return [b, e ? (e.type === 'checkbox' ? e.checked : e.value) : null]; }))""", [b for b, _ in EDITS])


def save_round_trip(browser, base, errors):
    page = open_page(browser, base, '#pages', errors)
    page.evaluate("""() => { window.__puts = []; const orig = window.fetch;
      window.fetch = (url, o) => { if (String(url).includes('/api/settings') && o && o.method === 'PUT') window.__puts.push(String(o.body)); return orig(url, o); }; }""")
    applied = {}
    for bind, how in EDITS:
        route = card_route(page, bind)
        if route:
            goto_hash(page, route)
        applied[bind] = {'route': route, 'value': apply_edit(page, bind, how)}
    page.click('#save') if page.is_enabled('#save') else None
    page.wait_for_function("window.__puts.length > 0 && document.getElementById('save').disabled", timeout=8000)
    puts = page.evaluate('window.__puts')
    body = json.loads(puts[-1])
    page.reload()
    wait_ready(page)
    return {'applied': applied, 'puts': len(puts), 'payload': body, 'after_reload': read_values(page)}


def snapshot(base, out, probe_from=None, label=''):
    from playwright.sync_api import sync_playwright
    os.makedirs(out, exist_ok=True)
    errors = []
    snap = {'label': label or os.path.basename(out.rstrip('/')), 'base': base}
    with sync_playwright() as p:
        browser = p.chromium.launch()
        page = open_page(browser, base, '#general', errors)
        snap['groups'] = page.evaluate(JS_NAV)
        snap['cards'] = page.evaluate(JS_CARDS)
        snap['lead'] = page.evaluate("document.querySelector('#general > .lead')?.textContent.trim() || ''")
        snap['general_h2'] = page.evaluate("document.querySelector('#general > h2')?.textContent.trim() || ''")
        snap['page_binds'] = sorted(page.evaluate("[...document.querySelectorAll('[data-bind]')].map((e) => e.dataset.bind)"))

        # every index row, opened by clicking it
        rows = [r for g in snap['groups'] for r in g['rows']]
        nav = {}
        for g in snap['groups']:
            for r in g['rows']:
                page.evaluate("(h) => { location.hash = '#pages'; }", r['href'])
                page.wait_for_timeout(150)
                page.evaluate("(h) => document.querySelector('#nav a[href=\"' + h + '\"]').click()", r['href'])
                page.wait_for_timeout(350)
                v = visible(page)
                v['group'] = g['title']
                nav[r['href']] = v
        snap['row_nav'] = nav

        # direct links, loaded cold and followed inside the page; A's own rows are probed too when given
        probes = ['#general', '#s/general', '#s/general/mqtt', '#s/general/not-a-setting'] + ['#s/general/' + s for s in VISUAL] + OLD_LINKS
        for h in [r['href'] for r in rows]:
            if h not in probes:
                probes.append(h)
        if probe_from:
            with open(os.path.join(probe_from, 'snapshot.json')) as f:
                for g in json.load(f)['groups']:
                    for r in g['rows']:
                        if r['href'] not in probes:
                            probes.append(r['href'])
        snap['probe'] = {}
        for h in probes:
            cold = open_page(browser, base, h, errors, ctx=browser.new_context(viewport=VIEWPORT))
            c = visible(cold)
            cold.context.close()
            # the history is measured on a fresh page (a long-lived one hits the browser's cap of 50 entries)
            fresh = open_page(browser, base, '#pages', errors, ctx=browser.new_context(viewport=VIEWPORT))
            before = visible(fresh)['history']
            w = goto_hash(fresh, h)
            w['history_delta'] = w['history'] - before
            fresh.context.close()
            snap['probe'][h] = {'cold': c, 'warm': w}

        # screenshots
        shots = {}
        goto_hash(page, '#general')
        page.wait_for_timeout(400)
        page.screenshot(path=os.path.join(out, 'general.png'), full_page=True)
        shots['general'] = 'general.png'
        for slug in ('night', 'weather'):
            card = next((c for c in snap['cards'] if c['slug'] == slug), None)
            if card:
                goto_hash(page, '#s/%s/%s' % (card['area'], slug))
                page.wait_for_timeout(300)
                page.screenshot(path=os.path.join(out, 'solo-%s.png' % slug), full_page=True)
                shots['solo-' + slug] = 'solo-%s.png' % slug
        snap['screenshots'] = shots
        page.context.close()

        snap['save'] = save_round_trip(browser, base, errors)
        browser.close()
    snap['console_errors'] = errors
    with open(os.path.join(out, 'snapshot.json'), 'w') as f:
        json.dump(snap, f, indent=2, sort_keys=True)
    rowc = sum(len(g['rows']) for g in snap['groups'])
    print('%s: %d cards, %d binds (%d unique), %d groups, %d rows, %d probes, %d console errors -> %s' % (
        snap['label'], len(snap['cards']), sum(len(c['binds']) for c in snap['cards']),
        len({b for c in snap['cards'] for b in c['binds']}), len(snap['groups']), rowc, len(snap['probe']), len(errors), out))
    return snap


# ---------------------------------------------------------------- compare

def load(d):
    with open(os.path.join(d, 'snapshot.json')) as f:
        return json.load(f)


def diff_json(a, b, path=''):
    if isinstance(a, dict) and isinstance(b, dict):
        out = []
        for k in sorted(set(a) | set(b)):
            if k not in a: out.append('%s.%s only in B' % (path, k))
            elif k not in b: out.append('%s.%s only in A' % (path, k))
            else: out += diff_json(a[k], b[k], path + '.' + k)
        return out
    return [] if a == b else ['%s: A=%r B=%r' % (path, a, b)]


def compare(A, B):
    results = []  # (id, title, ok, detail)

    def check(cid, title, ok, detail=''):
        results.append((cid, title, bool(ok), detail))

    ca = {c['slug']: c for c in A['cards']}
    cb = {c['slug']: c for c in B['cards']}
    bound_a = sorted(b for c in A['cards'] for b in c['binds'])
    bound_b = sorted(b for c in B['cards'] for b in c['binds'])
    dup_b = sorted({s for s in cb if [c['slug'] for c in B['cards']].count(s) > 1})
    check('a1', 'same set of cards (slugs)', set(ca) == set(cb) and not dup_b,
          'only in A: %s; only in B: %s; duplicated in B: %s' % (sorted(set(ca) - set(cb)), sorted(set(cb) - set(ca)), dup_b))
    check('a2', 'same data-bind paths, none lost or duplicated (%d in A, %d in B)' % (len(bound_a), len(bound_b)), bound_a == bound_b,
          'lost: %s; added: %s' % (sorted(set(bound_a) - set(bound_b)), sorted(set(bound_b) - set(bound_a))))
    check('a3', 'page-wide data-bind paths identical', A['page_binds'] == B['page_binds'])
    per_card = [s for s in ca if s in cb and sorted(ca[s]['binds']) != sorted(cb[s]['binds'])]
    check('a4', 'each card keeps its own controls (binds)', not per_card, 'changed: %s' % per_card)
    ctl = [s for s in ca if s in cb and sorted(ca[s]['controls']) != sorted(cb[s]['controls'])]
    check('a5', 'each card keeps its element ids', not ctl, 'changed: %s' % ctl)
    titles = [s for s in ca if s in cb and ca[s]['title'] != cb[s]['title']]
    check('a6', 'card titles unchanged', not titles, 'changed: %s' % titles)

    # (b) every A row is still reachable in B, old hrefs included
    bad = []
    for g in A['groups']:
        for r in g['rows']:
            p = B['probe'].get(r['href'])
            if r['href'] == '#general' or r.get('off'):
                continue  # a row the page keeps off this system (idx-off) matches nothing; contract item 7: the "All sections" row is gone; #general itself is checked in (c)
            if not p:
                bad.append('%s: not probed in B (run B with --probe-from the A snapshot)' % r['href']); continue
            for mode in ('cold', 'warm'):
                v = p[mode]
                if r['slug']:
                    if v['cards'] != [r['slug']]:
                        bad.append('%s (%s): shows %s, wanted [%s]' % (r['href'], mode, v['cards'], r['slug']))
                elif v['sections'] != [r['section']]:
                    bad.append('%s (%s): shows section %s' % (r['href'], mode, v['sections']))
    check('b1', "every A index row's card or section is reachable in B by the same link", not bad, '; '.join(bad))
    bad = []
    for h in OLD_LINKS:
        slug = h.rsplit('/', 1)[1]
        p = B['probe'].get(h)
        want = '#s/general/' + slug
        for mode in ('cold', 'warm'):
            v = p[mode] if p else {}
            if not p or v['cards'] != [slug] or v['hash'] != want:
                bad.append('%s (%s): cards=%s hash=%s, wanted [%s] %s' % (h, mode, v.get('cards'), v.get('hash'), slug, want))
        if p and p['warm'].get('history_delta', 1) > 1:
            bad.append('%s: history grew by %s (replaceState expected)' % (h, p['warm']['history_delta']))
        if p and p['cold']['history'] != B['probe']['#s/general/' + slug]['cold']['history']:
            bad.append('%s: cold history length differs from the canonical link (pushState instead of replaceState?)' % h)
    check('b2', 'old links open the same card and the address is rewritten to #s/general/<slug>', not bad, '; '.join(bad))

    # (c) the General page
    want = sorted(VISUAL)
    for h in ('#general', '#s/general'):
        p = B['probe'].get(h)
        got = {m: sorted(p[m]['cards']) for m in ('cold', 'warm')} if p else None
        check('c-' + h, 'B %s shows exactly %s' % (h, want), got and all(v == want for v in got.values()), 'got %s' % got)
    solo = []
    for s in VISUAL:
        p = B['probe'].get('#s/general/' + s)
        if not p or any(p[m]['cards'] != [s] for m in ('cold', 'warm')):
            solo.append(s)
    check('c-solo', '#s/general/<slug> shows one card solo for each of the four', not solo, 'not solo: %s' % solo)
    areas_b = {s: c['area'] for s, c in cb.items()}
    check('c-areas', 'the four cards have data-area="general"; no other card does',
          sorted(s for s, a in areas_b.items() if a == 'general') == want,
          'general area holds %s' % sorted(s for s, a in areas_b.items() if a == 'general'))
    gb = B['groups'][0] if B['groups'] else {}
    check('c-first', 'the General area is first in the index and is titled General',
          gb.get('area') == 'general' and gb.get('title') == B.get('general_h2'), 'first group: %s %r, section title %r' % (gb.get('area'), gb.get('title'), B.get('general_h2')))
    check('c-rows', "General's index rows are those four", sorted(r['slug'] for r in gb.get('rows', [])) == want,
          'rows: %s' % [r['slug'] for r in gb.get('rows', [])])
    more = next((g for g in B['groups'] if g['area'] == 'more'), {'rows': []})
    check('c-more', '"All sections" has no #general row; Webhooks and Advanced remain',
          sorted(r['href'] for r in more['rows']) == ['#advanced', '#webhooks'], 'rows: %s' % [r['href'] for r in more['rows']])
    check('c-lead', 's.general.lead is the new text', B['lead'] == LEAD_B, 'A=%r B=%r' % (A['lead'], B['lead']))
    # the generalized redirect: a slug that lives in another area opens there and the address says so; an unknown one
    # shows the four-card overview and leaves the address alone
    p = B['probe'].get('#s/general/mqtt')
    bad = [m for m in ('cold', 'warm') if not p or p[m]['cards'] != ['mqtt'] or p[m]['hash'] != '#s/connections/mqtt']
    check('c-redirect', '#s/general/mqtt opens MQTT and is rewritten to #s/connections/mqtt', not bad, 'probe: %s' % p)
    p = B['probe'].get('#s/general/not-a-setting')
    bad = [m for m in ('cold', 'warm') if not p or sorted(p[m]['cards']) != want or p[m]['hash'] != '#s/general/not-a-setting']
    check('c-unknown', '#s/general/<unknown> shows the four-card overview, address unchanged', not bad, 'probe: %s' % p)

    # (d) every other card, through its area row
    bad = []
    for s, c in cb.items():
        if s in VISUAL:
            continue
        if c['area'] != ca.get(s, {}).get('area'):
            bad.append('%s moved from %s to %s' % (s, ca.get(s, {}).get('area'), c['area'])); continue
        grp = next((g for g in B['groups'] if g['area'] == c['area']), None)
        row = next((r for r in (grp or {'rows': []})['rows'] if r['slug'] == s), None)
        if row and row.get('off'):
            continue
        if not row:
            # a card the page keeps off this system has no row: A must have the same gap
            if any(r['slug'] == s and not r.get('off') for g in A['groups'] for r in g['rows']):
                bad.append('%s: no row under %s in B' % (s, c['area']))
            continue
        if row['href'] != '#s/%s/%s' % (c['area'], s):
            bad.append('%s: row href %s' % (s, row['href']))
        v = B['row_nav'].get(row['href'])
        if not v or v['cards'] != [s]:
            bad.append('%s: row opens %s' % (s, v and v['cards']))
    check('d1', 'every non-visual card keeps its area and is reachable alone through its area row', not bad, '; '.join(bad))
    rows_b = {r['href'] for g in B['groups'] for r in g['rows']}
    miss = sorted({r['href'] for g in A['groups'] for r in g['rows'] if r['slug'] and r['slug'] not in VISUAL} - rows_b)
    check('d2', 'no A row for a non-visual card disappeared from the index', not miss, 'missing: %s' % miss)
    bad = []
    for href, v in B['row_nav'].items():
        if not v['crumb']:
            continue
        parts = v['crumb'].split(' › ')
        if len(parts) != 2 or parts[0] != v['group']:
            bad.append('%s: crumb %r under group %r' % (href, v['crumb'], v['group']))
    check('d3', 'the breadcrumb names the row\'s own area ("<Area> › <Card>")', not bad, '; '.join(bad))

    # (e) saves
    check('e1', 'save payloads are identical for the same edits', A['save']['payload'] == B['save']['payload'],
          '; '.join(diff_json(A['save']['payload'], B['save']['payload'])[:12]))
    check('e2', 'every edit reached the payload through its card and reads back after a reload (both builds)',
          A['save']['after_reload'] == B['save']['after_reload'] and
          all(v['value'] is not None for v in B['save']['applied'].values()) and B['save']['puts'] == 1,
          'applied B: %s; after reload A=%s B=%s' % (B['save']['applied'], A['save']['after_reload'], B['save']['after_reload']))

    # (f) console
    check('f1', 'no console errors in B', not B['console_errors'], '; '.join(B['console_errors'][:5]))
    check('f2', 'console errors in A (info)', not A['console_errors'], '; '.join(A['console_errors'][:5]))
    return results


def render(results, A, B):
    ok = all(r[2] for r in results if r[0] != 'f2')
    lines = ['# Settings page A/B: %s (A) vs %s (B)' % (A['label'], B['label']), '',
             '**%s**' % ('PASS' if ok else 'FAIL'), '',
             'A: %d cards, %d binds, %d rows. B: %d cards, %d binds, %d rows.' % (
                 len(A['cards']), sum(len(c['binds']) for c in A['cards']), sum(len(g['rows']) for g in A['groups']),
                 len(B['cards']), sum(len(c['binds']) for c in B['cards']), sum(len(g['rows']) for g in B['groups'])), '',
             '| | check | result |', '|---|---|---|']
    for cid, title, good, detail in results:
        lines.append('| %s | %s | %s |' % (cid, title, 'PASS' if good else 'FAIL'))
    lines.append('')
    for cid, title, good, detail in results:
        if not good and detail:
            lines.append('- **%s** %s: %s' % (cid, title, detail))
    return ok, '\n'.join(lines) + '\n'


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest='cmd', required=True)
    s = sub.add_parser('snapshot')
    s.add_argument('--base', required=True, help='for example http://127.0.0.1:8801 (the demo serves /settings/)')
    s.add_argument('--out', required=True)
    s.add_argument('--label', default='')
    s.add_argument('--probe-from', help="another snapshot directory: its index links are opened here too (give A's when snapshotting B)")
    c = sub.add_parser('compare')
    c.add_argument('a'); c.add_argument('b')
    c.add_argument('--report', help='also write the markdown report here')
    args = ap.parse_args()
    if args.cmd == 'snapshot':
        snapshot(args.base, args.out, args.probe_from, args.label)
        return 0
    A, B = load(args.a), load(args.b)
    ok, md = render(compare(A, B), A, B)
    print(md)
    if args.report:
        with open(args.report, 'w') as f:
            f.write(md)
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
