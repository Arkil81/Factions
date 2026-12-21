#!/usr/bin/env python3
"""Reads Factions DecisionLogs (Factions-YYYY-MM-DD.log, the files under the shared data directory's logs/) and
prints the state of every player-dependent check of v0.738.0 to v0.749.0, of the fog-of-war rule for NPC raid
decisions, of the nest-guard floor of v0.753.0 and of the raid roster sized from its refusals (v0.759.0): PASS,
FAIL or NOT OBSERVED.

    python3 -I scripts/production-checks.py <log file or directory> [...] [--players TAG,TAG] [--verbose]

Exit status 1 when any check reads FAIL. Patterns per check: docs/live-state.md, "Production telemetry".
Every line read here is on by default; nothing depends on a debug toggle.
"""
import os
import re
import sys
from collections import defaultdict
from datetime import datetime, timedelta

VERBS = (
    "WAR_RESPONSE_OPEN", "WAR_RESPONSE_ENDED", "WAR_RESPONSE", "NODE_RAID_HELD", "RAID_REFUSED",
    "MUSTER_THREAT", "MUSTER_ROSTER", "MUNITIONS_DRAWN", "MUNITIONS_SHORT",
    "STATION_DEVELOP_STARTED_BY_PLAYER", "STATION_DEVELOPED_BY_PLAYER", "STATION_DEVELOP_LOST",
    "STATION_DEVELOP_PENDING_LOADED", "DEFENCE_LOST", "SHIP_LOSS_CLOCK", "TRADE_WARMTH_HELD", "ALLIANCE_BARRED",
    "PACT", "STATION_TAKE", "CAPTURE_HELD", "SIEGE_BEGAN", "SIEGE_BREACHED_BY_RAID", "SIEGE_BREACHED",
    "SIEGE_LAPSED", "SIEGE_ENDED", "SIEGE_STATE_LOADED", "SIGHTING_FOUGHT", "FLEET_DISPATCH",
    "PARTNER_GUARD_NOTED", "PLAYER_RAID_COMMIT", "RAID", "CONQUER", "COMBAT_OUTCOME", "ROSTER_SPLIT", "runtime loaded:",
    "RAID_ROSTER_RESIZED", "HUNT_REFUSED", "HUNT_COMMITTED",
)
VERB_RE = re.compile(r"(?:^|\s)(" + "|".join(re.escape(v) for v in VERBS) + r")(?=\s|$)")
KV_RE = re.compile(r"(\w+)=(\S+)")
TIME_RE = re.compile(r"^(\d\d):(\d\d):(\d\d)\s")
DATE_RE = re.compile(r"Factions-(\d{4}-\d{2}-\d{2})\.log$")
PREFILTER = tuple(v.rstrip(":") for v in VERBS)
# Verbs that name their faction after themselves rather than before.
VERB_FIRST = ("SHIP_LOSS_CLOCK", "TRADE_WARMTH_HELD", "ALLIANCE_BARRED", "SIGHTING_FOUGHT",
              "STATION_TAKE", "FLEET_DISPATCH", "HUNT_REFUSED", "HUNT_COMMITTED")


class Ev(object):
    __slots__ = ("t", "verb", "actor", "kv", "rest", "line", "src")

    def __init__(self, t, verb, actor, kv, rest, line, src):
        self.t, self.verb, self.actor, self.kv, self.rest, self.line, self.src = t, verb, actor, kv, rest, line, src

    def f(self, key, default=None):
        return self.kv.get(key, default)

    def num(self, key, default=0.0):
        try:
            return float(self.kv.get(key, default))
        except ValueError:
            return default


def files_of(args):
    out = []
    for a in args:
        if os.path.isdir(a):
            out += [os.path.join(a, n) for n in sorted(os.listdir(a)) if DATE_RE.search(n)]
        else:
            out.append(a)
    return out


def read(paths):
    evs = []
    for order, path in enumerate(paths):
        m = DATE_RE.search(os.path.basename(path))
        day = datetime.strptime(m.group(1), "%Y-%m-%d") if m else datetime(1970, 1, 1)
        with open(path, "r", encoding="utf-8", errors="replace") as fh:
            for raw in fh:
                if not any(p in raw for p in PREFILTER):
                    continue
                line = raw.rstrip("\r\n")
                tm = TIME_RE.match(line)
                vm = VERB_RE.search(line)
                if not tm or not vm:
                    continue
                t = day + timedelta(hours=int(tm.group(1)), minutes=int(tm.group(2)), seconds=int(tm.group(3)))
                verb = vm.group(1)
                head = line[tm.end():vm.start(1)].split()
                actor = head[-1] if head else None
                if actor in ("mgr",) or (actor and re.match(r"^t\d+$", actor)):
                    actor = None
                rest = line[vm.end(1):]
                if verb in VERB_FIRST:
                    toks = rest.split()
                    actor = toks[0] if toks else None
                evs.append(Ev(t, verb, actor, dict(KV_RE.findall(rest)), rest, line, (order, path)))
    evs.sort(key=lambda e: (e.t, e.src[0]))
    return evs


def first_token(e):
    toks = e.rest.split()
    return toks[0] if toks else None


def players_of(evs, extra):
    p = set(extra)
    for e in evs:
        if e.verb in ("STATION_DEVELOP_STARTED_BY_PLAYER", "STATION_DEVELOPED_BY_PLAYER", "STATION_DEVELOP_LOST",
                      "STATION_DEVELOP_PENDING_LOADED", "STATION_TAKE"):
            tok = first_token(e)
            if tok:
                p.add(tok)
        elif e.verb in ("WAR_RESPONSE_OPEN", "WAR_RESPONSE_ENDED", "WAR_RESPONSE", "MUSTER_THREAT", "MUSTER_ROSTER"):
            if e.f("target") not in (None, "none"):
                p.add(e.f("target"))
        elif e.verb == "SIGHTING_FOUGHT":
            p.add(e.f("player"))
        elif e.verb == "PLAYER_RAID_COMMIT" and e.actor:
            p.add(e.actor)
    p.discard(None)
    return p


PASS, FAIL, NONE = "PASS", "FAIL", "NOT OBSERVED"


def result(state, summary, bad=None):
    return state, summary, bad or []


def check_war(evs, P):
    opens = [e for e in evs if e.verb == "WAR_RESPONSE_OPEN"]
    answers = [e for e in evs if e.verb == "WAR_RESPONSE"]
    held = [e for e in evs if e.verb == "NODE_RAID_HELD" and e.f("why") == "war_allowance"]
    sized = [e for e in evs if e.verb == "RAID_REFUSED" and e.f("why") == "war_size"]
    bad = [e for e in answers if e.num("sent") >= e.num("allowance") or e.num("gotDps") > e.num("limitDps") + 0.5]
    s = "opened=%d answers=%d held_allowance=%d refused_size=%d" % (len(opens), len(answers), len(held), len(sized))
    if bad:
        return result(FAIL, s + " over_allowance_or_size=%d" % len(bad), bad)
    if answers:
        return result(PASS, s)
    return result(NONE, s + (" (a war opened, no answer sent)" if opens else ""))


def check_muster(evs, P):
    threats = [e for e in evs if e.verb == "MUSTER_THREAT" and e.f("target") != "none"]
    rosters = [e for e in evs if e.verb == "MUSTER_ROSTER" and e.f("target") != "none"]
    bad = [e for e in threats if e.f("source") not in ("war", "fight", "sighting", "ally_sighting")]
    bad += [e for e in rosters if e.f("raid_roster") == "1" and e.num("goal") > e.num("planned") and e.num("added") <= 0]
    raised = [e for e in rosters if e.num("added") > 0 or (e.f("raid_roster") == "1" and e.num("planned") >= e.num("goal"))]
    s = "threats=%d roster_lines=%d raised_or_met=%d no_raid_roster=%d" % (
        len(threats), len(rosters), len(raised), sum(1 for e in rosters if e.f("raid_roster") == "0"))
    if bad:
        return result(FAIL, s, bad)
    if raised:
        return result(PASS, s)
    return result(NONE, s)


def load_lines(evs):
    # Lines before v0.749.0 carry no full= and are not judged.
    return [e for e in evs if e.verb in ("MUNITIONS_DRAWN", "MUNITIONS_SHORT") and "expected_dps" in e.kv and "full" in e.kv]


def need_of(e):
    m = re.match(r"(\d+)/(\d+)", e.f("loaded", ""))
    return (int(m.group(1)), int(m.group(2))) if m else (0, 0)


def npcs_of(evs, P):
    return set(e.actor for e in evs if e.verb in ("FLEET_DISPATCH", "RAID_REFUSED", "MUSTER_THREAT") and e.actor) - P


def check_full_guns(evs, P):
    lines = [e for e in load_lines(evs) if e.f("target") in P]
    npcs = npcs_of(evs, P)
    bad = [e for e in lines if " full_guns" not in e.rest]
    bad += [e for e in load_lines(evs) if " full_guns" in e.rest and e.f("target") in npcs]
    s = "attack_loads_at_players=%d" % len(lines)
    if bad:
        return result(FAIL, s, bad)
    if lines:
        return result(PASS, s)
    return result(NONE, s)


def check_sized(evs, P):
    lines = [e for e in load_lines(evs) if e.f("target") not in P and " full_guns" not in e.rest]
    bad = [e for e in lines if need_of(e)[1] > e.num("full") or need_of(e)[1] <= 0]
    under = [e for e in lines if need_of(e)[1] < e.num("full")]
    s = "sized_loads=%d below_full=%d" % (len(lines), len(under))
    if bad:
        return result(FAIL, s, bad)
    if lines:
        return result(PASS, s)
    return result(NONE, s)


def upgrade_key(e):
    toks = e.rest.split()
    return (toks[0] if toks else None, toks[1] if len(toks) > 1 else None, e.f("cap"), e.f("level"))


def check_upgrades(evs, P):
    loads = [e.t for e in evs if e.verb == "runtime loaded:"]
    last = evs[-1].t if evs else None
    started = [e for e in evs if e.verb == "STATION_DEVELOP_STARTED_BY_PLAYER"]
    bad, landed, across, open_ = [], 0, 0, 0
    for s in started:
        k = upgrade_key(s)
        minutes = s.num("minutes")
        end = None
        for e in evs:
            if e.t < s.t or upgrade_key(e) != k:
                continue
            if e.verb in ("STATION_DEVELOPED_BY_PLAYER", "STATION_DEVELOP_LOST"):
                end = e
                break
        restarts = [t for t in loads if s.t < t and (end is None or t < end.t)]
        if end is None:
            if last and last > s.t + timedelta(minutes=minutes + 15):
                bad.append(s)          # due long ago, the log runs on, and it neither landed nor was lost
            else:
                open_ += 1
            continue
        if restarts:
            carried = [e for e in evs if e.verb == "STATION_DEVELOP_PENDING_LOADED" and upgrade_key(e) == k
                       and restarts[0] <= e.t]
            if not carried:
                bad.append(s)
                continue
        if end.verb == "STATION_DEVELOPED_BY_PLAYER":
            if (end.t - s.t).total_seconds() < minutes * 60 - 10:
                bad.append(end)
                continue
            landed += 1
            if restarts:
                across += 1
    s = "started=%d landed_on_time=%d across_restart=%d still_due=%d" % (len(started), landed, across, open_)
    if bad:
        return result(FAIL, s, bad)
    if landed:
        return result(PASS, s + ("" if across else " (no restart in between observed)"))
    return result(NONE, s)


def check_defence_lost(evs, P):
    lines = [e for e in evs if e.verb == "DEFENCE_LOST" and "rel" in e.kv]   # v0.749.0 and later
    mine = [e for e in lines if first_token(e) in P]
    bad = [e for e in lines if not (0 < e.num("share") <= 1)]
    s = "defence_lost=%d by_players=%d" % (len(lines), len(mine))
    if bad:
        return result(FAIL, s, bad)
    if mine:
        return result(PASS, s)
    return result(NONE, s)


def check_loss_block(evs, P):
    clocks = [e for e in evs if e.verb == "SHIP_LOSS_CLOCK"]
    trades = [e for e in evs if e.verb == "TRADE_WARMTH_HELD"]
    bars = [e for e in evs if e.verb == "ALLIANCE_BARRED"]
    pacts = [e for e in evs if e.verb == "PACT"]
    bad = [e for e in trades if e.num("lost_ago_s") > e.num("window_s")]
    bad += [e for e in bars if "blow_ago_s" not in e.kv and e.num("lost_ago_s") > e.num("window_s")]
    for p in pacts:
        toks = p.rest.split()
        if len(toks) < 3:
            continue
        a, b = toks[0], toks[2]
        for c in clocks:
            pair = (c.actor, c.f("by"))
            if c.actor in P:
                continue          # a player's alliance is its leader's
            if pair in ((a, b), (b, a)) and c.t <= p.t <= c.t + timedelta(seconds=c.num("pact_window_s")):
                bad.append(p)
    involved = [e for e in trades + bars if e.actor in P or e.f("partner") in P]
    s = "loss_clocks=%d trade_held=%d alliance_barred=%d pacts=%d involving_players=%d" % (
        len(clocks), len(trades), len(bars), len(pacts), len(involved))
    if bad:
        return result(FAIL, s, bad)
    if involved:
        return result(PASS, s)
    return result(NONE, s)


def check_take_limit(evs, P):
    takes = [e for e in evs if e.verb == "STATION_TAKE" and "by" in e.kv]
    held = [e for e in evs if (e.verb == "NODE_RAID_HELD" and e.f("why") == "capture_limit") or e.verb == "CAPTURE_HELD"]
    bad = [e for e in takes if e.num("taken") > e.num("allowance")]
    bad += [e for e in evs if e.verb == "NODE_RAID_HELD" and e.f("why") == "capture_limit" and "allowance" in e.kv
            and e.num("taken") + e.num("inflight") < e.num("allowance")]
    s = "npc_takes=%d held_at_limit=%d" % (len(takes), len(held))
    if bad:
        return result(FAIL, s, bad)
    if takes or held:
        return result(PASS, s)
    return result(NONE, s)


def open_retakes(evs):
    return [e for e in evs if e.verb == "STATION_TAKE" and "from" in e.kv and e.f("retake_by") not in (None, "none")]


def check_retake(evs, P):
    opened = open_retakes(evs)
    bad, taken = [], 0
    for o in opened:
        node, by = o.f("node"), o.f("retake_by")
        for e in evs:
            if e.t < o.t:
                continue
            if e.verb == "STATION_TAKE" and e.f("node") == node and e.f("by") == by:
                taken += 1
                break
            if e.verb == "NODE_RAID_HELD" and e.actor == by and first_token(e) == node and e.f("why") == "grace":
                bad.append(e)
                break
            if e.verb == "STATION_TAKE" and e.f("node") == node and e != o:
                break             # changed hands some other way: the grievance is over
    s = "player_takes_from_npcs=%d retaken=%d" % (len(opened), taken)
    if bad:
        return result(FAIL, s, bad)
    if taken:
        return result(PASS, s)
    return result(NONE, s)


def check_siege(evs, P):
    open_ = {}
    bad, carried, crossings = [], 0, 0
    for i, e in enumerate(evs):
        if e.verb == "SIEGE_BEGAN":
            open_[e.f("node")] = e
        elif e.verb in ("SIEGE_ENDED", "SIEGE_LAPSED"):
            open_.pop(e.f("node"), None)
        elif e.verb == "runtime loaded:" and open_:
            window = [x for x in evs[i + 1:i + 5000] if x.t <= e.t + timedelta(seconds=5)]
            loaded = set(x.f("node") for x in window if x.verb == "SIEGE_STATE_LOADED" and x.num("pool", -1) >= 0)
            for node, began in list(open_.items()):
                crossings += 1
                if node in loaded:
                    carried += 1
                else:
                    bad.append(began)
    s = "sieges_open_at_a_restart=%d carried=%d" % (crossings, carried)
    if bad:
        return result(FAIL, s, bad)
    if carried:
        return result(PASS, s)
    return result(NONE, s)


def check_ally_sighting(evs, P):
    shared = [e for e in evs if e.verb == "MUSTER_THREAT" and e.f("source") == "ally_sighting"]
    bad = [e for e in shared if e.f("pact") != "1"]
    bad += [e for e in evs if e.verb == "MUSTER_THREAT" and e.f("source") == "sighting"
            and e.f("seen_by") not in (None, e.actor)]
    s = "ally_sightings=%d" % len(shared)
    if bad:
        return result(FAIL, s, bad)
    if shared:
        return result(PASS, s)
    return result(NONE, s)


def check_defender_record(evs, P):
    fought = [e for e in evs if e.verb == "SIGHTING_FOUGHT" and e.f("player") in P]
    attacks = [e for e in evs if e.verb in ("RAID", "CONQUER") and first_token(e) in P]
    bad = []
    for a in attacks:
        toks = a.rest.split()
        victim = toks[2] if len(toks) > 2 else None
        if victim in P:
            continue
        if not any(f.actor == victim and f.f("player") == toks[0] and abs((f.t - a.t).total_seconds()) <= 300
                   for f in fought):
            bad.append(a)
    s = "recorded=%d player_attacks_landed_on_npcs=%d" % (len(fought), len(attacks))
    if bad:
        return result(FAIL, s, bad)
    if fought:
        return result(PASS, s)
    return result(NONE, s)


def check_revanchism(evs, P):
    opened = open_retakes(evs)
    weighted = [e for e in evs if e.verb == "FLEET_DISPATCH" and "retake_by" in e.kv]
    bad = [e for e in weighted if e.actor == e.f("retake_by") and e.num("revanche") <= 0]
    nodes = dict((o.f("node"), o) for o in opened)
    bad += [e for e in evs if e.verb == "FLEET_DISPATCH" and e.f("targetNode") in nodes
            and e.actor == nodes[e.f("targetNode")].f("retake_by") and e.t > nodes[e.f("targetNode")].t
            and "revanche" not in e.kv]
    own = [e for e in weighted if e.actor == e.f("retake_by") and e.num("revanche") > 0]
    s = "player_takes_from_npcs=%d weighted_dispatches=%d by_the_loser=%d" % (len(opened), len(weighted), len(own))
    if bad:
        return result(FAIL, s, bad)
    if weighted:
        return result(PASS, s)
    return result(NONE, s)


def check_partner_guard(evs, P):
    noted = [e for e in evs if e.verb == "PARTNER_GUARD_NOTED" and e.f("for") in P]
    bad, priced = [], 0
    for n in noted:
        # age_s dates the meeting itself: a line written again after a restart keeps the 72 h of the meeting.
        until = n.t - timedelta(seconds=n.num("age_s")) + timedelta(hours=72)
        for e in evs:
            if e.t <= n.t or e.t > until or e.actor != n.actor or e.f("targetTag") != n.f("for"):
                continue
            if e.verb == "RAID_REFUSED" and "defenceDps" in e.kv and "why" not in e.kv:
                if e.num("defenceDps") >= n.num("dps"):
                    priced += 1
                else:
                    bad.append(e)
                break
            if e.verb == "FLEET_DISPATCH" and "wantDps" in e.kv:
                if e.num("wantDps") >= n.num("dps"):
                    priced += 1
                else:
                    bad.append(e)
                break
    s = "partner_guards_met_at_players=%d next_decision_priced=%d" % (len(noted), priced)
    if bad:
        return result(FAIL, s, bad)
    if priced:
        return result(PASS, s)
    return result(NONE, s)


# PartnerGuardMemoryHours: how long a met Guard response is remembered, and so priced.
FOG_MEMORY_H = 72.0


def check_fog_intel(evs, P):
    """An NPC raid decision prices only what the NPC, or an active pact partner, met or sensed. The tokens
    intel=<own|ally:TAG|sensed|none> age_h= resp_dps= on FLEET_DISPATCH and RAID_REFUSED say what it believed;
    COMBAT_OUTCOME ... opposed_dps= of the same fleet is what it then met (reported, not judged: under fog an
    owner can answer above what was known)."""
    decisions = [e for e in evs if e.verb in ("FLEET_DISPATCH", "RAID_REFUSED") and "intel" in e.kv
                 and e.actor not in P]
    by_src = defaultdict(int)
    bad, probes, seen_tactic, expected = [], 0, 0, {}
    noted = [e for e in evs if e.verb == "PARTNER_GUARD_NOTED"]
    for e in decisions:
        src = e.f("intel")
        by_src[src.split(":")[0]] += 1
        # response=stale: a probe sent because the newest look at the owner was too old to commit on.
        probe = e.line.rstrip().endswith(("response=unknown", "response=stale"))
        probes += 1 if probe else 0
        seen_tactic += 1 if e.f("tactic") == "seen" else 0
        if src == "own" or src.startswith("ally:"):
            # A meeting older than the memory window is not knowledge.
            if e.f("age_h") == "na" or e.num("age_h") > FOG_MEMORY_H + 0.05:
                bad.append(e)
            if src.startswith("ally:") and src[5:] in (e.actor, e.f("targetTag")):
                bad.append(e)
        elif src == "none":
            # Knowing nothing, it prices nothing and what it sends is a probe.
            if e.f("resp_dps") != "unknown" or (e.verb == "FLEET_DISPATCH" and not probe):
                bad.append(e)
            # Forgotten: the same NPC noted that owner's Guards inside the window.
            for n in noted:
                met = n.t - timedelta(seconds=n.num("age_s"))
                if n.actor == e.actor and n.f("for") == e.f("targetTag") and met <= e.t <= met + timedelta(hours=FOG_MEMORY_H):
                    bad.append(e)
                    break
        elif src != "sensed":
            bad.append(e)
        if e.verb == "FLEET_DISPATCH" and e.f("fleetId"):
            expected["[" + e.f("fleetId") + "]"] = e
    met, above = 0, 0
    for e in evs:
        if e.verb != "COMBAT_OUTCOME" or "opposed_dps" not in e.kv:
            continue
        d = expected.get(first_token(e))
        if d is None or "meeting=Guard" not in e.rest:
            continue
        met += 1
        if d.f("resp_dps") == "unknown" or e.num("opposed_dps") > d.num("resp_dps"):
            above += 1
    s = "npc_raid_decisions=%d (%s) probes=%d tactic_seen=%d guard_met=%d met_above_expected=%d" % (
        len(decisions), " ".join("%s=%d" % kv for kv in sorted(by_src.items())) or "-", probes, seen_tactic, met, above)
    if bad:
        return result(FAIL, s, bad)
    if decisions:
        return result(PASS, s)
    return result(NONE, s)


# The estate floor of a nest's guard since v0.753.0: one squadron per this many of the faction's nodes there.
NODES_PER_GUARD_SQUADRON = 50


def nests_of(e):
    out = []
    for part in e.f("nests", "").split(","):
        bits = part.split(":")
        if len(bits) == 5:
            try:
                out.append((bits[0], int(bits[1]), int(bits[2]), int(bits[3]), float(bits[4])))
            except ValueError:
                pass
    return out


def check_guard_split(evs, P):
    """ROSTER_SPLIT, hourly per NPC with nest guards: armed hulls held by the guards against those a raid can
    draw. FAIL when a nest's floor is still sized at more than one squadron per NODES_PER_GUARD_SQUADRON nodes
    (the halved default did not reach the host). Guard DPS per nest and the drawable count are reported."""
    lines = [e for e in evs if e.verb == "ROSTER_SPLIT"]
    if not lines:
        return result(NONE, "no ROSTER_SPLIT line")
    bad = []
    for e in lines:
        for name, nodes, sq, floor, dps in nests_of(e):
            if floor > max(1, -(-nodes // NODES_PER_GUARD_SQUADRON)):
                bad.append(e)
                break
    last = {}
    for e in lines:
        last[e.actor] = e
    parts = []
    for tag in sorted(last, key=lambda x: x or ""):
        e = last[tag]
        nd = [n[4] for n in nests_of(e)]
        threat = sum(1 for n in nests_of(e) if n[2] > n[3])
        parts.append("%s armed=%s guard=%s drawable=%s guard_nest_dps=%s-%s threat_sized=%d" % (
            tag, e.f("armed"), e.f("guard"), e.f("drawable"),
            "%.0fk" % (min(nd) / 1000) if nd else "-", "%.0fk" % (max(nd) / 1000) if nd else "-", threat))
    s = "lines=%d latest: %s" % (len(lines), "; ".join(parts))
    raid_state, raid_summary, raid_bad = raid_roster_growth(evs, P)
    s += " | raid: " + raid_summary
    if bad:
        return result(FAIL, s + " floor_above_1_per_%d=%d" % (NODES_PER_GUARD_SQUADRON, len(bad)), bad + raid_bad)
    if raid_state == FAIL:
        return result(FAIL, s, raid_bad)
    return result(PASS, s)


RAID_MEMORY = timedelta(hours=24)   # DefenceMemoryWindow's default


def strength_refusal(e, P):
    """(target, need) for a refusal on strength that carries the need (v0.759.0 and later); None otherwise. The need
    is the strength the roster is sized to: leastLossDps when finite (v0.761.0 and later), else needDps."""
    if e.actor in P or e.f("needDps") in (None, "inf"):
        return None
    # The raid roster already holds the need; it is not remembered and sizes nothing (v0.763.0 and later).
    if e.f("short") == "placement":
        return None
    need = e.num("leastLossDps") if e.f("leastLossDps") not in (None, "inf") else e.num("needDps")
    if e.verb == "RAID_REFUSED" and "why" not in e.kv:
        target = e.f("target") or ("node:" + e.f("targetNode") if e.f("targetNode") else None)
    elif e.verb == "HUNT_REFUSED" and e.f("reason") == "outgunned":
        target = e.f("prey")
    else:
        return None
    return (target, need) if target else None


def raid_roster_growth(evs, P):
    """The raid roster against the refusals that should size it. FAIL when strength refusals the template's
    squadrons could not field went on, before and after an hourly ROSTER_SPLIT, while that split still had the
    raid roster at its template count: a refusal remembered for DefenceMemoryWindow sizes the roster at once.
    A raid flown at the same target between the refusal and the split clears it, so it is not counted."""
    splits = [e for e in evs if e.verb == "ROSTER_SPLIT" and e.f("raid_wanted") is not None]
    refusals = []
    for e in evs:
        sr = strength_refusal(e, P)
        if sr:
            refusals.append((e, sr[0], sr[1]))
    flown = defaultdict(list)
    for e in evs:
        if e.verb == "FLEET_DISPATCH" and e.f("targetNode"):
            flown[(e.actor, "node:" + e.f("targetNode"))].append(e.t)
        elif e.verb == "HUNT_COMMITTED" and e.f("prey"):
            flown[(e.actor, e.f("prey"))].append(e.t)
    resized = [e for e in evs if e.verb == "RAID_ROSTER_RESIZED"]
    busy = sum(1 for r in refusals if r[0].f("short") == "busy")
    weak = sum(1 for r in refusals if r[0].f("short") == "weak")
    placement = sum(1 for e in evs if e.verb in ("RAID_REFUSED", "HUNT_REFUSED") and e.actor not in P
                    and e.f("short") == "placement")
    if not splits:
        return NONE, "no ROSTER_SPLIT with raid_wanted", []
    bad = []
    for s in splits:
        floor, wanted = int(s.num("raid_floor")), int(s.num("raid_wanted"))
        cap = floor * s.num("raid_sq_dps")
        if wanted != floor or cap <= 0:
            continue
        # Every refusal remembered was one the attack reserve would refuse even at its size: nothing to grow for.
        if (s.num("raid_reserve_bound") or 0) > 0 and (s.num("raid_need_dps") or 0) == 0:
            continue
        before = [r for r in refusals if r[0].actor == s.actor and s.t - RAID_MEMORY <= r[0].t < s.t and r[2] > cap
                  and not any(r[0].t < t <= s.t for t in flown[(s.actor, r[1])])]
        after = [r for r in refusals if r[0].actor == s.actor and r[0].t > s.t and r[2] > cap]
        if before and after:
            bad.append(s)
            bad.append(before[-1][0])
    last = {}
    for s in splits:
        last[s.actor] = s
    parts = ["%s wanted=%s floor=%s hulls=%s need=%s" % (tag, e.f("raid_wanted"), e.f("raid_floor"), e.f("raid_hulls"),
                                                          e.f("raid_need_dps")) for tag, e in sorted(last.items(), key=lambda kv: kv[0] or "")]
    summary = "%s resized=%d strength_refusals=%d weak=%d busy=%d placement=%d" % (
        "; ".join(parts), len(resized), len(refusals), weak, busy, placement)
    # A committed NPC raid expects to keep at least the share the boldest stance stays in a fight to
    # (TacticChoice.BreakOffLowFraction, 0.2): expLost above 80 per cent of its hulls is a raid the gate let through.
    costly = []
    for e in evs:
        if e.verb != "FLEET_DISPATCH" or e.actor in P or e.f("kind") != "Raid" or not e.f("expLost"):
            continue
        lost, _, of = e.f("expLost").partition("/")
        if lost.isdigit() and of.isdigit() and int(of) > 0 and int(lost) > 0.8 * int(of):
            costly.append(e)
    summary += " raids_priced=%d over_accepted_loss=%d" % (
        sum(1 for e in evs if e.verb == "FLEET_DISPATCH" and e.f("expLost")), len(costly))
    if bad or costly:
        return FAIL, summary + " refused_while_at_template=%d" % (len(bad) // 2), bad + costly
    return PASS, summary, []


def check_player_commit(evs, P):
    commits = [e for e in evs if e.verb == "PLAYER_RAID_COMMIT"]
    # Under the survival rule a player's order is refused only when the defence is expected to destroy it.
    bad = [e for e in evs if e.verb == "RAID_REFUSED" and e.actor in P and "why" not in e.kv
           and e.f("expected") not in (None, "destroyed")]
    sent = [e for e in evs if e.verb == "FLEET_DISPATCH" and e.actor in P and e.f("kind") in ("Raid", "Conquer")]
    s = "player_raids_sent=%d sent_under_survival_rule_only=%d" % (len(sent), len(commits))
    if bad:
        return result(FAIL, s, bad)
    if commits:
        return result(PASS, s)
    return result(NONE, s + (" (no player raid the NPC rule would refuse)" if sent else ""))


CHECKS = (
    ("active-war answers within the allowance", check_war),
    ("muster against a player fleet", check_muster),
    ("full guns at player stations", check_full_guns),
    ("sized ammunition loads", check_sized),
    ("timed player upgrades, across a restart", check_upgrades),
    ("standing lost for a defending ally's guard", check_defence_lost),
    ("48 h trade-standing and pact block after losses", check_loss_block),
    ("station take limit", check_take_limit),
    ("retake of a station a player took", check_retake),
    ("siege state across a restart", check_siege),
    ("sightings shared with allies only", check_ally_sighting),
    ("defender records the attacking player fleet", check_defender_record),
    ("revanchism weight on lost stations", check_revanchism),
    ("partner-guard pricing at a player faction", check_partner_guard),
    ("player-ordered raids keep the survival rule", check_player_commit),
    ("NPC raids price only what they met or sensed", check_fog_intel),
    ("guards at 1 squadron/50 nodes; raid roster sized", check_guard_split),
)


def main(argv):
    extra, verbose, args = [], False, []
    i = 0
    while i < len(argv):
        if argv[i] == "--players":
            extra = [t for t in argv[i + 1].split(",") if t]
            i += 2
            continue
        if argv[i] == "--verbose":
            verbose = True
        else:
            args.append(argv[i])
        i += 1
    paths = files_of(args)
    if not paths:
        print(__doc__.strip())
        return 2
    evs = read(paths)
    P = players_of(evs, extra)
    span = "%s .. %s" % (evs[0].t, evs[-1].t) if evs else "no matching lines"
    print("files=%d lines_read=%d span=%s players=%s" % (len(paths), len(evs), span, ",".join(sorted(P)) or "none"))
    failed = 0
    for n, (name, fn) in enumerate(CHECKS, 1):
        state, summary, bad = fn(evs, P)
        print("%2d %-13s %-48s %s" % (n, state, name, summary))
        if state == FAIL:
            failed += 1
            for e in bad[:3 if not verbose else len(bad)]:
                print("     %s %s" % (os.path.basename(e.src[1]), e.line.strip()))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
