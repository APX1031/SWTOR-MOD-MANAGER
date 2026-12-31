"""The ENVIRONMENT tab of the SWTOR Mod Manager: runs the Day/Night & Weather generator for it.

  python environment_bridge.py <DayNightWeather folder>

The mod manager writes this file to its data folder and starts it. It does what the mod's own panel.py does, without
the window: same make_sky.py, same panel_settings.json, same Packs. So the tab and the panel always show the same.
Nothing of the mod is changed except those two, and only when the user asks for it.

One JSON object per line. Commands come in on stdin, events go out on stdout. When stdin closes (the mod manager is
gone) the planet that is being made is finished and the program ends.
"""
import importlib
import json
import os
import queue
import random
import socket
import sys
import threading
import time
import traceback
from pathlib import Path

sys.dont_write_bytecode = True              # leave no files of our own in the mod's folder
OUT = sys.stdout
OUT.reconfigure(encoding="utf-8", newline="\n")
sys.stdin.reconfigure(encoding="utf-8")
sys.stdout = sys.stderr                     # the generator prints; stdout is for events only
OUT_LOCK = threading.Lock()

PANEL_PORT = int(os.environ.get("ENVIRONMENT_TEST_PORT", 47213))   # panel.py holds 47213 while its window is open
FIXED_CODE = "ENVIRONMENT_FIXED_CODE" in os.environ   # the public mod manager: only the scripts that the user has allowed
STATUSES = ["untested", "wip", "testing", "completed"]
SLOT_ORDER = ["dawn", "early_morning", "morning", "noon", "afternoon", "evening", "dusk", "early_night", "night", "midnight"]
LOOK_SECONDS = 2                            # how often edited code, configs and settings are looked for
PREVIEW_SECONDS = 5                         # how often "showing now" is worked out again
PANEL_OPEN = "The Day/Night panel is open in its own window. Close it first, so that not both write the same files."


def send(event, **data):
    with OUT_LOCK:
        try:
            OUT.write(json.dumps({"event": event, **data}) + "\n")
            OUT.flush()
        except (OSError, ValueError):
            pass                            # the mod manager is gone


def log(text, level="info"):
    send("log", text=text, level=level)


def to_percent(weights, total=100):
    """Whole numbers in proportion to `weights` that add up to exactly `total` (as in panel.py)."""
    if not weights:
        return {}
    tot = sum(max(0.0, v) for v in weights.values())
    exact = {k: (max(0.0, v) / tot * total if tot else total / len(weights)) for k, v in weights.items()}
    out = {k: int(v) for k, v in exact.items()}
    for k in sorted(exact, key=lambda k: exact[k] - out[k], reverse=True)[:int(round(total - sum(out.values())))]:
        out[k] += 1
    return out


class Bridge:
    def __init__(self, root):
        self.root = root
        self.settings = ms.load_settings()
        self.cfgs = {}
        self.odds_default = {}
        self.load_configs()
        self.code_files = [root / n for n in ("make_sky.py", "make_night.py", "generic_sky.py", "deband_sky.py", "weather_layout.py")]
        self.code_times = self.times(self.code_files)
        self.cfg_times = self.times(self.config_files())
        self.settings_time = self.times([ms.SETTINGS_PATH])
        self.tried = {}                     # what each planet was last made as: "auto-generate" doesn't try a failed one over and over
        self.redo = set()                   # planets to make again although nothing about them looks different
        self.redo_later = set()             # the same, asked for while they were being made
        self.aurora = self.aurora_failed = False   # the look of the aurora has to be made again
        self.worker = None
        self.stop = threading.Event()
        self.finished = queue.Queue()
        self.watching = True                # the tab is in view (or "auto-generate" is on)
        self.sent = None
        self.seq = 0                        # the last command that is in what the tab is told

    # ---- files -------------------------------------------------------------------------------------------

    @staticmethod
    def times(paths):
        out = {}
        for p in paths:
            try:
                out[p] = p.stat().st_mtime_ns
            except OSError:
                out[p] = None
        return out

    def config_files(self):
        return sorted((self.root / "configs").glob("*.json")) + sorted((self.root / "configs" / "templates").glob("*.json"))

    def load_configs(self):
        cfgs = {p: ms.load_cfg(p) for p in ms.planets()}
        self.odds_default = {p: self.default_odds(p, c) for p, c in cfgs.items()}
        self.cfgs = cfgs

    def default_odds(self, planet, cfg):
        """The config's own odds in percent: each weather's mean share over the times of day that allow it."""
        raw_cfg = json.loads((self.root / "configs" / f"{planet}.json").read_text())
        if "template" in raw_cfg:
            raw_cfg = ms.deep_merge(json.loads((self.root / "configs" / "templates" / f"{raw_cfg['template']}.json").read_text()), raw_cfg)
        tables = [t for s, t in raw_cfg["weather"]["table"].items() if s not in raw_cfg.get("drop_slots", [])]
        raw = {}
        for w in sorted({w for t in cfg["weather"]["table"].values() for w in t}):
            vals = [t[w] / max(sum(v for v in t.values() if isinstance(v, (int, float))), 1e-9)
                    for t in tables if isinstance(t.get(w), (int, float))]
            raw[w] = sum(vals) / max(len(vals), 1)
        return to_percent(raw)

    def edit(self, change):
        """Read the settings again, change them and save: an edit made in the panel's window meanwhile is kept."""
        end = time.monotonic() + 3
        while True:
            try:
                disk = ms.load_settings()
                if change(disk) is False:
                    return
                # like ms.save_settings, but whole or not at all: the panel or the generator can be reading it right now
                part = ms.SETTINGS_PATH.with_name(ms.SETTINGS_PATH.name + ".part")
                part.write_text(json.dumps(disk, indent=2))
                os.replace(part, ms.SETTINGS_PATH)
                break
            except (OSError, ValueError):            # the panel is just saving it, or a virus scanner reads it
                if time.monotonic() > end:
                    raise
                time.sleep(0.1)
        self.settings = disk
        self.settings_time = self.times([ms.SETTINGS_PATH])

    @staticmethod
    def planet(settings, name):
        return settings.setdefault("planets", {}).setdefault(name, {})

    # ---- what the tab shows ------------------------------------------------------------------------------

    def weathers(self, planet, slot):
        """The weathers a planet can have: at a pinned time of day only the ones that its climate allows there."""
        cfg = self.cfgs[planet]
        if slot:
            return ms.allowed_weather(cfg, slot)
        return sorted({w for t in cfg["weather"]["table"].values() for w in t})

    def combos(self, planet):
        cfg = self.cfgs[planet]
        return [(s["name"], w) for s in cfg["slots"] for w in cfg["weather"]["table"].get(s["name"], {})]

    def on_disk(self, planet):
        """What the planet's files hold: None = the game's own sky, "" = nothing made yet."""
        try:
            st = json.loads((self.root / "Packs" / planet / "current" / "state.json").read_text(encoding="utf-8"))
            return None if st.get("vanilla") else [st.get("slot"), st.get("weather")]
        except (OSError, ValueError):
            return ""

    def wanted(self, planet):
        """What the settings ask for right now: (None or [slot, weather], sky clock, error)."""
        if not ms.planet_settings(self.settings, planet)["enabled"]:
            return None, "", ""
        try:
            t, slot, weather = ms.resolve(planet, self.settings)
            return [slot["name"], weather], f"{t:%H:%M}", ""
        except Exception as e:                       # noqa: BLE001 - a broken config shows up in its own row
            return ["?", "?"], "", f"{type(e).__name__}: {e}"

    def state(self):
        rows = []
        for planet, cfg in self.cfgs.items():
            ps = ms.planet_settings(self.settings, planet)
            slots = [s["name"] for s in cfg["slots"]]
            slot = ps["slot"] if ps["slot"] in slots else None       # a pinned time of day may be gone by now
            weathers = self.weathers(planet, slot)
            now, clock, error = self.wanted(planet)
            days = 1
            for s in cfg["slots"]:
                days *= max(1, len(cfg["weather"]["table"].get(s["name"], {})))
            rows.append({
                "key": planet, "status": ps.get("status") or "untested", "on": bool(ps["enabled"]), "locked": bool(ps.get("locked")),
                "slot": slot, "weather": ps["weather"] if ps["weather"] in weathers else None, "slots": slots, "weathers": weathers,
                "odds": ps.get("weather_odds") or None, "odds_default": self.odds_default.get(planet, {}),
                "combos": len(self.combos(planet)), "days": days,
                "now": now, "clock": clock, "error": error,
                "stale": planet in self.redo or not error and now != self.on_disk(planet),
            })
        s = self.settings
        names = {n["name"] for c in self.cfgs.values() for n in c["slots"]}
        first = self.cfgs.get("tatooine") or next(iter(self.cfgs.values()), {})
        aurora = s.get("aurora") or {}
        return {
            "seq": self.seq,
            "modes": [{"key": k, "name": v} for k, v in ms.MODES.items()], "mode": s.get("mode", "randomized"),
            "speed": int(s.get("speed", 5)), "day_hours": first.get("rotation_hours", 24),
            "auto_generate": bool(s.get("auto_generate", False)), "rng_on_exit": bool(s.get("rng_on_exit", False)),
            "star_fortress": s.get("star_fortress", True) is not False,
            "brightness": float(aurora.get("brightness", 1.0)), "saturation": float(aurora.get("saturation", 1.0)),
            "aurora_stale": self.aurora, "statuses": STATUSES, "planets": rows,
            "all_slots": sorted(names, key=lambda n: (SLOT_ORDER.index(n) if n in SLOT_ORDER else 99, n)),
            "all_weathers": sorted({w for c in self.cfgs.values() for t in c["weather"]["table"].values() for w in t if not ms.is_test(w)}),
        }

    def send_state(self, always=False):
        st = self.state()
        if always or st != self.sent:
            self.sent = st
            send("state", **st)
        return st

    # ---- edits -------------------------------------------------------------------------------------------

    def set_planet(self, planet, field, value):
        if planet not in self.cfgs:
            return
        now = self.wanted(planet)[0]

        def change(s):
            p = self.planet(s, planet)
            if field == "status":
                p["status"] = value if value in STATUSES else "untested"
            elif field == "on":
                p["enabled"] = bool(value)
            elif field == "locked":
                p["locked"] = bool(value)
                if value and not (p.get("slot") and p.get("weather")):
                    # locked = keep this sky: what Auto shows right now is pinned
                    if now and now[0] != "?":
                        p["slot"], p["weather"] = now
            elif p.get("locked"):
                return False                         # a locked planet keeps its time of day and weather
            elif field == "slot":
                p["slot"] = value or None
                if p.get("weather") not in self.weathers(planet, p["slot"]):
                    p["weather"] = None
            elif field == "weather":
                p["weather"] = value or None
            elif field == "odds":
                if value:
                    p["weather_odds"] = to_percent({w: float(v) for w, v in value.items()})
                else:
                    p.pop("weather_odds", None)
        self.edit(change)
        if field == "odds":
            self.cfgs[planet] = ms.load_cfg(planet)
            log(f"{planet}: weather odds {'back to the default' if not value else ', '.join(f'{w} {v}%' for w, v in self.settings['planets'][planet]['weather_odds'].items())}")

    def set_all(self, field, value):
        """Every planet that isn't locked and has this time of day / weather gets it."""
        done, kept = [], []

        def change(s):
            for planet, cfg in self.cfgs.items():
                p = self.planet(s, planet)
                if p.get("locked"):
                    kept.append(planet)
                    continue
                if field == "slot":
                    if value and value not in [x["name"] for x in cfg["slots"]]:
                        continue
                    p["slot"] = value or None
                    if p.get("weather") not in self.weathers(planet, p["slot"]):
                        p["weather"] = None
                else:
                    if value and value not in self.weathers(planet, p.get("slot")):
                        continue
                    p["weather"] = value or None
                done.append(planet)
        self.edit(change)
        log(f"{'time of day' if field == 'slot' else 'weather'} set to {value or 'auto'} on {len(done)} planet(s)"
            + (f", {len(kept)} locked one(s) kept" if kept else ""))

    def set_option(self, name, value):
        def change(s):
            if name in ("brightness", "saturation"):
                s["aurora"] = {**(s.get("aurora") or {}), name: round(float(value), 2)}
            elif name == "speed":
                s["speed"] = max(1, min(24, int(value)))
            elif name == "mode":
                s["mode"] = value if value in ms.MODES else "randomized"
            elif name in ("auto_generate", "rng_on_exit", "star_fortress"):
                s[name] = bool(value)
        self.edit(change)
        if name in ("brightness", "saturation") and hasattr(ms, "write_global"):
            self.aurora, self.aurora_failed = True, False   # one file that all planets share
        elif name in ("star_fortress", "brightness", "saturation"):
            self.redo |= set(self.cfgs)              # it is in the files of every planet
            if self.worker:
                self.redo_later |= set(self.cfgs)    # the ones that are being made still get the old one
            self.tried = {}

    # ---- making skies ------------------------------------------------------------------------------------

    def roll(self):
        """Pin every planet that is on and not locked to a random sky. Test skies never come up."""
        picks = {}
        for planet in self.cfgs:
            ps = ms.planet_settings(self.settings, planet)
            combos = self.combos(planet)
            combos = [c for c in combos if not ms.is_test(c[1])] or combos
            if not ps["enabled"] or ps.get("locked") or not combos:
                continue
            if self.settings.get("mode") == "equal":
                picks[planet] = random.choice(combos)
                continue
            slot = random.choice(sorted({s for s, _ in combos}))
            table = {w: p for w, p in self.cfgs[planet]["weather"]["table"].get(slot, {}).items()
                     if not ms.is_test(w) and isinstance(p, (int, float))}
            picks[planet] = (slot, random.choices(list(table), weights=list(table.values()))[0]
                             if table and sum(table.values()) > 0 else random.choice([w for s, w in combos if s == slot]))

        def change(s):
            for planet, (slot, weather) in picks.items():
                p = self.planet(s, planet)
                p["slot"], p["weather"] = slot, weather
        self.edit(change)
        log(f"RNG: a new sky for {len(picks)} planet(s)")

    def back_to_auto(self):
        def change(s):
            for planet in self.cfgs:
                p = self.planet(s, planet)
                if not p.get("locked"):
                    p["slot"] = p["weather"] = None
        self.edit(change)

    def start(self, what, reason):
        """what: generate (as set), rng (roll first), reset (every planet that isn't locked back to auto first)."""
        if self.worker:
            return
        port = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        try:
            port.bind(("127.0.0.1", PANEL_PORT))     # held until it is done: the panel can't start in between either
        except OSError:
            port.close()
            send("done", refused=PANEL_OPEN, reason=reason)
            return
        try:
            if what == "rng":
                self.roll()
            elif what == "reset":
                self.back_to_auto()
            rows = self.send_state()["planets"]
        except Exception as e:                       # noqa: BLE001
            port.close()
            traceback.print_exc()
            send("done", refused=f"The settings of the skies can't be changed: {e}", reason=reason)
            return
        todo = [r["key"] for r in rows if r["stale"] or r["error"]]
        aurora, self.aurora = self.aurora, False
        if not todo and not aurora and what == "generate" and not reason:
            todo = [r["key"] for r in rows]          # GENERATE was pressed with nothing new: all of them again
        settings = json.loads(json.dumps(self.settings))
        self.tried.update({r["key"]: r["now"] for r in rows if r["key"] in todo})
        self.stop.clear()
        send("start", total=len(todo), all=len(rows), reason=reason)
        self.worker = threading.Thread(target=self.make, args=(todo, aurora, settings, reason, port), daemon=False)
        self.worker.start()

    @staticmethod
    def make_aurora(settings):
        """The aurora look alone. A file that comes out the same keeps its date, so that no archive is built again for it."""
        folder = ms.ROOT / "Packs" / "_global"
        before = ms._snapshot(folder) if hasattr(ms, "_snapshot") else {}
        ms.write_global(settings)
        if before:
            ms._keep_stamps(before)

    def make(self, todo, aurora, settings, reason, port):
        failed, made, began = [], [], time.time()
        try:
            if aurora:
                try:
                    self.make_aurora(settings)
                    log("the aurora look is made")
                except Exception as e:               # noqa: BLE001
                    traceback.print_exc()
                    failed.append("aurora")
                    log(f"the aurora look: FAILED - {type(e).__name__}: {e}", "error")
            for i, planet in enumerate(todo):
                if self.stop.is_set():
                    break
                send("progress", done=i, total=len(todo), planet=planet)
                try:
                    if not ms.planet_settings(settings, planet)["enabled"]:
                        ms.write_vanilla(planet)
                        log(f"{planet}: off, the game's own sky")
                    else:
                        log(ms.summary(ms.generate(planet, settings), ms.planet_settings(settings, planet)["weather"]))
                    made.append(planet)
                except Exception as e:               # noqa: BLE001 - the others are still made
                    traceback.print_exc()
                    failed.append(planet)
                    log(f"{planet}: FAILED - {type(e).__name__}: {e}", "error")
        finally:
            port.close()
            self.finished.put((todo, made, failed, reason, time.time() - began, aurora))

    def finish(self):
        try:
            todo, made, failed, reason, seconds, aurora = self.finished.get_nowait()
        except queue.Empty:
            return
        self.worker.join()
        self.worker = None
        self.redo = (self.redo - set(made)) | (set(failed) & set(todo)) | self.redo_later
        self.redo_later = set()
        if "aurora" in failed:
            self.aurora = self.aurora_failed = True
        self.send_state()
        send("done", total=len(todo), made=len(made), failed=failed, stopped=len(made) + len(set(failed) & set(todo)) < len(todo),
             seconds=round(seconds, 1), reason=reason, aurora=aurora)

    # ---- the loop ----------------------------------------------------------------------------------------

    def look(self):
        """Edited code, configs or settings (the panel's window, an editor) count at once, as in the panel."""
        what = []
        now = self.times(self.code_files)
        if now != self.code_times and not FIXED_CODE:
            self.code_times = now
            try:
                for name in ("make_night", "weather_layout", "make_sky", "deband_sky", "generic_sky"):
                    if name in sys.modules:
                        importlib.reload(sys.modules[name])
                what.append("code")
            except Exception as e:                   # noqa: BLE001 - saved in the middle of an edit: the next save loads it
                log(f"the generator's code can't be loaded: {type(e).__name__}: {e}", "warning")
        now = self.times(self.config_files())
        if now != self.cfg_times or "code" in what:
            try:
                self.load_configs()
                self.cfg_times = now
                what.append("configs")
            except Exception as e:                   # noqa: BLE001
                if now != self.cfg_times:
                    log(f"a planet's config can't be read, the old one stays: {type(e).__name__}: {e}", "warning")
                self.cfg_times = now
        now = self.times([ms.SETTINGS_PATH])
        if now != self.settings_time:
            try:
                self.settings = ms.load_settings()
                self.settings_time = now
                self.load_configs()                  # the odds are in there
                what.append("settings")
            except Exception:                        # noqa: BLE001 - half saved: the next look reads it
                pass
        if "code" in what or "configs" in what:
            self.redo |= set(self.cfgs)
            self.tried = {}
            log("changed: " + " and ".join(w for w in what if w != "settings") + ". The next GENERATE makes every planet again.")
        return bool(what)

    def command(self, c):
        cmd = c.get("cmd")
        self.seq = c.get("seq", self.seq)
        if cmd == "set":
            self.set_planet(c.get("planet"), c.get("field"), c.get("value"))
        elif cmd == "all":
            self.set_all(c.get("field"), c.get("value"))
        elif cmd == "option":
            self.set_option(c.get("name"), c.get("value"))
        elif cmd == "watch":
            self.watching = bool(c.get("value"))
        elif cmd == "start":
            self.start(c.get("what", "generate"), c.get("reason"))
            return
        elif cmd == "stop":
            self.stop.set()
            return
        self.send_state(always=cmd == "state")

    def run(self, commands):
        self.send_state(always=True)
        looked = shown = time.monotonic()
        while True:
            try:
                c = commands.get(timeout=0.25 if self.worker or self.watching else 1.0)
                if c is None:
                    self.stop.set()                  # the mod manager is gone: finish this planet, then end
                    if self.worker:
                        self.worker.join()
                    return
                self.command(c)
            except queue.Empty:
                pass
            except Exception as e:                   # noqa: BLE001 - one command that fails must not end the tab
                traceback.print_exc()
                log(f"that didn't work: {type(e).__name__}: {e}", "error")
                self.send_state(always=True)
            self.finish()
            now = time.monotonic()
            try:
                if self.watching and not self.worker and now - looked >= LOOK_SECONDS:
                    looked = now
                    if self.look():
                        self.send_state()
                if self.watching and now - shown >= PREVIEW_SECONDS:
                    shown = now
                    rows = self.send_state()["planets"]
                    if self.settings.get("auto_generate") and not self.worker and (self.aurora and not self.aurora_failed or any(
                            r["stale"] and self.tried.get(r["key"], "") != r["now"] for r in rows)):
                        send("due")                  # the mod manager starts it when nothing else is going on
            except Exception:                        # noqa: BLE001
                traceback.print_exc()


def main():
    global ms
    root = Path(sys.argv[1])
    try:
        import numpy                                 # noqa: F401
        import PIL                                   # noqa: F401
    except ImportError as e:
        send("missing", module=e.name, python=sys.executable)
        return 3
    sys.pycache_prefix = str(Path(__file__).resolve().parent / "no_pycache")   # the mod's scripts, never an old compiled copy of them
    sys.path.insert(0, str(root))
    try:
        import make_sky
        ms = make_sky
        bridge = Bridge(root)
        if not bridge.cfgs:
            raise FileNotFoundError(f"no planets in {root / 'configs'}")
    except Exception as e:                           # noqa: BLE001
        traceback.print_exc()
        send("fatal", text=f"{type(e).__name__}: {e}", python=sys.executable)
        return 4
    send("ready", python=sys.version.split()[0], exe=sys.executable)
    commands = queue.Queue()

    def read():
        for line in sys.stdin:
            try:
                commands.put(json.loads(line))
            except ValueError:
                pass
        commands.put(None)
    threading.Thread(target=read, daemon=True).start()
    bridge.run(commands)
    return 0


if __name__ == "__main__":
    code = main()
    sys.stderr.flush()
    os._exit(code)                                   # the reader thread may still wait for a line
