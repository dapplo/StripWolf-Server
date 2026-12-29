#!/usr/bin/env python3
"""Measures one server (StripWolf Server or Komga) on a generated library: startup, first scan, rescans, request latency.

    python3 bench.py --server stripwolf --bin /tmp/pub/StripWolf.Server --lib /var/tmp/bench-lib-small --label sw-small
    python3 bench.py --server komga --jar /opt/komga/komga-1.30.2.jar --lib /var/tmp/bench-lib-small --label komga-small
    options: --taskset 0,1  --xmx 512m (Komga)  --env StripWolf__ConvertOnScan=false  --phases first,rescan,mutate,latency
    memory:  --mem (a settled memory snapshot after every phase)  --phases ...,reading,restart  --idle-minutes 10
    reading while a scan runs: --phases scanlat --reader-lib /var/tmp/bench-lib-small [--conv-lib DIR] (instead of "first")

Each run starts the server from an empty data directory (/var/tmp/bench-data/<label>), drops the page cache before every
scan phase (needs root; otherwise it says so and reads the library once instead), samples /proc/<pid> every 0.25 s and
writes results/<label>.json. See README.md for what "done" means for each server.
"""

import argparse
import glob
import json
import os
import random
import shutil
import signal
import sqlite3
import statistics
import subprocess
import sys
import threading
import time

import requests

import memmap

HERE = os.path.dirname(os.path.abspath(__file__))
CLK_TCK = os.sysconf("SC_CLK_TCK")
EMAIL, PASSWORD = "bench@example.org", "bench-password-1"


# ---------------------------------------------------------------- /proc sampling

def proc_cpu(pid):
    with open(f"/proc/{pid}/stat") as f:
        fields = f.read().rsplit(")", 1)[1].split()
    # fields[0] is the state (field 3); utime, stime, cutime, cstime are fields 14-17
    return sum(int(v) for v in fields[11:15]) / CLK_TCK


def proc_status(pid):
    values = {}
    with open(f"/proc/{pid}/status") as f:
        for line in f:
            key, _, rest = line.partition(":")
            if key in ("VmRSS", "VmHWM", "Threads"):
                values[key] = int(rest.split()[0])
    return values


def proc_io(pid):
    try:
        with open(f"/proc/{pid}/io") as f:
            return {k: int(v) for k, v in (line.split(": ") for line in f)}
    except OSError:
        return None


def mem_snapshot(pid):
    """RSS, PSS and private dirty memory (smaps_rollup) and the breakdown by mapping (memmap.py), in MiB"""
    rollup = {}
    with open(f"/proc/{pid}/smaps_rollup") as f:
        for line in f:
            key, _, rest = line.partition(":")
            if key in ("Rss", "Pss", "Private_Dirty", "Private_Clean", "Shared_Clean", "Anonymous"):
                rollup[key] = round(int(rest.split()[0]) / 1024, 1)
    summary = memmap.summarize(pid)
    groups = {name: {"rss": round(g["Rss"] / 1024, 1), "pss": round(g["Pss"] / 1024, 1), "private_dirty": round(g["Private_Dirty"] / 1024, 1)}
              for name, g in summary["groups"].items()}
    return {"rss_mib": rollup.get("Rss"), "pss_mib": rollup.get("Pss"), "private_dirty_mib": rollup.get("Private_Dirty"),
            "anonymous_mib": rollup.get("Anonymous"), "file_mib": round(rollup.get("Rss", 0) - rollup.get("Anonymous", 0), 1),
            "threads": summary["threads"], "groups": groups}


class Sampler(threading.Thread):
    def __init__(self, pid, interval=0.25):
        super().__init__(daemon=True)
        self.pid, self.interval = pid, interval
        self.samples = []  # (t, rss_kib, cpu_s)
        self.start_time = time.time()
        self.stop_flag = False

    def run(self):
        while not self.stop_flag:
            try:
                self.samples.append((time.time() - self.start_time, proc_status(self.pid)["VmRSS"], proc_cpu(self.pid)))
            except (OSError, KeyError):
                return
            time.sleep(self.interval)

    def peak_rss_mib(self, since, until=None):
        until = until or 1e18
        values = [s[1] for s in self.samples if since - self.start_time <= s[0] <= until - self.start_time]
        return round(max(values) / 1024, 1) if values else None


class Phase:
    """CPU, I/O and RSS of the server process between start() and stop()"""

    def __init__(self, bench, name):
        self.bench, self.name = bench, name

    def __enter__(self):
        pid = self.bench.proc.pid
        self.t0, self.cpu0, self.io0 = time.time(), proc_cpu(pid), proc_io(pid)
        return self

    def __exit__(self, *exc):
        if exc[0] is not None:
            return False
        pid = self.bench.proc.pid
        t1, cpu1, io1 = time.time(), proc_cpu(pid), proc_io(pid)
        status = proc_status(pid)
        result = {
            "wall_s": round(t1 - self.t0, 2),
            "cpu_s": round(cpu1 - self.cpu0, 2),
            "peak_rss_mib": self.bench.sampler.peak_rss_mib(self.t0, t1),
            "rss_end_mib": round(status["VmRSS"] / 1024, 1),
            "vmhwm_mib": round(status["VmHWM"] / 1024, 1),
            "threads": status.get("Threads"),
        }
        if self.io0 and io1:
            result["read_mib"] = round((io1["read_bytes"] - self.io0["read_bytes"]) / 2**20, 1)
            result["rchar_mib"] = round((io1["rchar"] - self.io0["rchar"]) / 2**20, 1)
            result["write_mib"] = round((io1["write_bytes"] - self.io0["write_bytes"]) / 2**20, 1)
        result.update(getattr(self, "extra", {}))
        self.bench.results["phases"][self.name] = result
        print(f"  {self.name}: {json.dumps(result)}", flush=True)
        return False


# ---------------------------------------------------------------- a reader

class ReaderLoad(threading.Thread):
    """One browser reader, request after request: book details, its pages list, a page of the series list, a cover, then pages one
    after the other (a page thumbnail every 4th, the read progress every 3rd page), with a short pause between pages"""

    def __init__(self, base, auth, plan, others, think=0.1):
        super().__init__(daemon=True)
        self.base, self.plan, self.others, self.think = base, plan, others, think
        self.session = requests.Session()
        self.session.auth = auth
        self.samples = []  # (time, kind, ms)
        self.errors = 0
        self.stop_flag = False

    def timed(self, kind, method, url, **kwargs):
        t = time.perf_counter()
        r = self.session.request(method, url, timeout=120, **kwargs)
        _ = r.content
        ms = (time.perf_counter() - t) * 1000
        if r.status_code >= 400:
            self.errors += 1
        self.samples.append((time.time(), kind, ms))

    def run(self):
        base, accept = self.base, {"Accept": "image/avif,image/webp,image/apng,image/*,*/*;q=0.8"}
        i = 0
        while not self.stop_flag:
            book, series, pages = self.plan[i % len(self.plan)]
            i += 1
            self.timed("book_detail", "GET", f"{base}/api/v1/books/{book}")
            self.timed("pages_list", "GET", f"{base}/api/v1/books/{book}/pages")
            self.timed("series_list", "GET", f"{base}/api/v1/series?page={i % 10}&size=20")
            self.timed("cover", "GET", f"{base}/api/v1/books/{self.others[(i * 7) % len(self.others)]}/thumbnail", headers=accept)
            for n in range(1, min(pages, 12) + 1):
                if self.stop_flag:
                    break
                self.timed("page_image", "GET", f"{base}/api/v1/books/{book}/pages/{n}", headers=accept)
                if n % 4 == 0:
                    self.timed("page_thumbnail", "GET", f"{base}/api/v1/books/{book}/pages/{min(pages, n + 2)}/thumbnail", headers=accept)
                if n % 3 == 0:
                    self.timed("read_progress", "PATCH", f"{base}/api/v1/books/{book}/read-progress", json={"page": n, "completed": False},
                               headers={"X-Requested-With": "XMLHttpRequest"})
                time.sleep(self.think)

    def summary(self, since):
        result = {"errors": self.errors}
        kinds = sorted({kind for _, kind, _ in self.samples})
        for kind in kinds:
            times = sorted(ms for t, k, ms in self.samples if k == kind and t >= since)
            if not times:
                continue
            pick = lambda q: round(times[min(len(times) - 1, int(len(times) * q))], 1)
            result[kind] = {"n": len(times), "p50": pick(0.5), "p95": pick(0.95), "p99": pick(0.99), "max": round(times[-1], 1)}
        # the slow requests with their time since the start of the situation, to line them up with the server's log
        result["slow"] = [(round(t - since, 2), kind, round(ms)) for t, kind, ms in self.samples if t >= since and ms >= 50]
        return result


# ---------------------------------------------------------------- servers

class Server:
    marker = ""

    def __init__(self, args, data):
        self.args, self.data = args, data
        self.base = f"http://127.0.0.1:{args.port}"

    def log_count(self, log_path):
        with open(log_path, errors="replace") as f:
            return f.read().count(self.marker)


class StripWolf(Server):
    claim = "/api/stripwolf/v1/claim"
    libraries = "/api/stripwolf/v1/admin/libraries"  # where an admin creates and scans libraries

    marker = "Scanned library"

    def command(self):
        return [self.args.bin]

    def environment(self):
        env = dict(os.environ)
        env.update({
            "StripWolf__DataPath": self.data,
            "ASPNETCORE_URLS": self.base,
            "DOTNET_gcServer": env.get("DOTNET_gcServer", "0"),
        })
        return env

    def db(self):
        return sqlite3.connect(f"file:{self.data}/stripwolf.db?mode=ro", uri=True, timeout=5)

    def state(self, expected, convertible, session):
        with self.db() as db:
            books = db.execute("SELECT count(*) FROM book WHERE deleted_date IS NULL").fetchone()[0]
            pending = db.execute("SELECT count(*) FROM book b LEFT JOIN media m ON m.book_id = b.id WHERE b.deleted_date IS NULL AND (m.status IS NULL OR m.status IN ('UNKNOWN', 'OUTDATED'))").fetchone()[0]
            unhashed = db.execute("SELECT count(*) FROM book WHERE deleted_date IS NULL AND file_hash = ''").fetchone()[0]
            ready = db.execute("SELECT count(*) FROM book b JOIN media m ON m.book_id = b.id WHERE b.deleted_date IS NULL AND m.status = 'READY'").fetchone()[0]
            thumbs = db.execute("SELECT count(DISTINCT t.owner_id) FROM thumbnail t JOIN book b ON b.id = t.owner_id JOIN media m ON m.book_id = b.id WHERE t.owner_kind = 'book' AND b.deleted_date IS NULL AND m.status = 'READY'").fetchone()[0]
        state = {"books": books, "pending": pending, "unhashed": unhashed, "ready": ready, "thumbs": thumbs}
        # with hashFiles=false no hash is expected
        hashed = unhashed == 0 or "hashFiles=false" in self.args.library_option
        done = books == expected and pending == 0 and hashed and thumbs == ready and ready >= expected - self.args.text_books
        # the conversion state is a request: asked only once the database says the scan is done, so the polling does not count as
        # someone using the server (which slows a scan down, see "Readers before background work" in docs/architecture.md)
        if self.args.convert and convertible and done:
            overview = session.get(self.base + "/api/stripwolf/v1/admin/conversions", timeout=30).json()
            pinned = len(glob.glob(f"{self.data}/cache/converted/*.pinned.cbz"))
            state.update({"conv_waiting": overview["waiting"], "conv_running": overview["current"] is not None, "pinned": pinned})
            done = done and overview["waiting"] == 0 and overview["current"] is None and pinned >= convertible
        return done, state

    def data_sizes(self):
        sizes = {"total_mib": du(self.data)}
        sizes["db_mib"] = round(sum(os.path.getsize(p) for p in glob.glob(f"{self.data}/stripwolf.db*")) / 2**20, 1)
        sizes["thumbnails_mib"] = du(f"{self.data}/thumbnails")
        sizes["converted_cache_mib"] = du(f"{self.data}/cache")
        return sizes


class Komga(Server):
    claim = "/api/v1/claim"
    libraries = "/api/v1/libraries"  # where an admin creates and scans libraries

    marker = "Library updated in"

    def command(self):
        cmd = ["java"]
        if self.args.xmx:
            cmd.append(f"-Xmx{self.args.xmx}")
        return cmd + ["--enable-native-access=ALL-UNNAMED", "-jar", self.args.jar]

    def environment(self):
        env = {k: v for k, v in os.environ.items() if k not in ("_JAVA_OPTIONS", "JAVA_TOOL_OPTIONS")}
        env.update({"KOMGA_CONFIGDIR": self.data, "SERVER_PORT": str(self.args.port), "SERVER_ADDRESS": "127.0.0.1"})
        return env

    def state(self, expected, convertible, session):
        with sqlite3.connect(f"file:{self.data}/tasks.sqlite?mode=ro", uri=True, timeout=5) as db:
            tasks = db.execute("SELECT count(*) FROM TASK").fetchone()[0]
        with sqlite3.connect(f"file:{self.data}/database.sqlite?mode=ro", uri=True, timeout=5) as db:
            books = db.execute("SELECT count(*) FROM BOOK WHERE DELETED_DATE IS NULL").fetchone()[0]
            pending = db.execute("SELECT count(*) FROM BOOK b LEFT JOIN MEDIA m ON m.BOOK_ID = b.ID WHERE b.DELETED_DATE IS NULL AND (m.STATUS IS NULL OR m.STATUS IN ('UNKNOWN', 'OUTDATED'))").fetchone()[0]
            unhashed = db.execute("SELECT count(*) FROM BOOK WHERE DELETED_DATE IS NULL AND FILE_HASH = ''").fetchone()[0]
            ready = db.execute("SELECT count(*) FROM BOOK b JOIN MEDIA m ON m.BOOK_ID = b.ID WHERE b.DELETED_DATE IS NULL AND m.STATUS = 'READY'").fetchone()[0]
            thumbs = db.execute("SELECT count(DISTINCT t.BOOK_ID) FROM THUMBNAIL_BOOK t JOIN BOOK b ON b.ID = t.BOOK_ID JOIN MEDIA m ON m.BOOK_ID = b.ID WHERE b.DELETED_DATE IS NULL AND m.STATUS = 'READY'").fetchone()[0]
        state = {"tasks": tasks, "books": books, "pending": pending, "unhashed": unhashed, "ready": ready, "thumbs": thumbs}
        # Komga reads text EPUBs too (READY); a text EPUB without a cover image may get no thumbnail, hence the allowance
        done = tasks == 0 and books == expected and pending == 0 and unhashed == 0 and thumbs >= ready - self.args.text_books
        return done, state

    def data_sizes(self):
        sizes = {"total_mib": du(self.data)}
        sizes["db_mib"] = round(sum(os.path.getsize(p) for p in glob.glob(f"{self.data}/database.sqlite*")) / 2**20, 1)
        sizes["lucene_mib"] = du(f"{self.data}/lucene")
        sizes["logs_mib"] = du(f"{self.data}/logs")
        return sizes


def calibrate():
    """A fixed CPU workload (zlib, one core) to spot a slower or busier machine between runs"""
    import zlib
    data = bytes(range(256)) * 4096 * 8
    t = time.perf_counter()
    for _ in range(20):
        zlib.compress(data, 6)
    return round(time.perf_counter() - t, 3)


def du(path):
    total = 0
    for root, _, files in os.walk(path):
        for f in files:
            try:
                total += os.lstat(os.path.join(root, f)).st_blocks * 512
            except OSError:
                pass
    return round(total / 2**20, 1)


# ---------------------------------------------------------------- the run

class Bench:
    def __init__(self, args):
        self.args = args
        self.data = f"/var/tmp/bench-data/{args.label}"
        self.server = (StripWolf if args.server == "stripwolf" else Komga)(args, self.data)
        with open(args.lib.rstrip("/") + ".json") as f:
            self.libinfo = json.load(f)
        self.expected = self.libinfo["cbz"] + self.libinfo["pdf"] + self.libinfo["epub_comic"] + self.libinfo["epub_text"]
        args.text_books = self.libinfo["epub_text"]
        self.convertible = self.libinfo["pdf"] + self.libinfo["epub_comic"]
        self.results = {"label": args.label, "server": args.server, "library": args.lib, "libinfo": self.libinfo,
                        "taskset": args.taskset, "xmx": args.xmx, "env": args.env, "phases": {}, "states": {}}
        self.session = requests.Session()
        self.session.auth = (EMAIL, PASSWORD)
        self.dropped = None

    def drop_caches(self):
        try:
            subprocess.run(["sync"], check=True)
            with open("/proc/sys/vm/drop_caches", "w") as f:
                f.write("3\n")
            self.dropped = True
        except OSError:
            if self.dropped is None:
                print("  cannot drop the page cache: reading the library once instead (warm cache)", flush=True)
            self.dropped = False
            subprocess.run(f"find '{self.args.lib}' -type f -exec cat {{}} + > /dev/null", shell=True)
        self.results["page_cache_dropped"] = self.dropped

    def genlib(self, command):
        subprocess.run([sys.executable, os.path.join(HERE, "genlib.py"), command, "--out", self.args.lib], check=True,
                       stdout=subprocess.DEVNULL)

    def start(self, keep_data=False):
        if not keep_data:
            shutil.rmtree(self.data, ignore_errors=True)
            os.makedirs(self.data)
        self.log_path = f"{self.data}.log"
        cmd = self.server.command()
        if self.args.taskset:
            cmd = ["taskset", "-c", self.args.taskset] + cmd
        env = self.server.environment()
        for item in self.args.env:
            key, _, value = item.partition("=")
            env[key] = value
        self.log = open(self.log_path, "a" if keep_data else "w")
        t0 = time.time()
        self.proc = subprocess.Popen(cmd, env=env, stdout=self.log, stderr=subprocess.STDOUT, cwd=self.data)
        self.sampler = Sampler(self.proc.pid)
        self.sampler.start()
        while True:
            if self.proc.poll() is not None:
                sys.exit(f"server exited with {self.proc.returncode}, see {self.log_path}")
            try:
                if requests.get(self.server.base + self.server.claim, timeout=2).status_code == 200:
                    break
            except requests.RequestException:
                pass
            time.sleep(0.05)
        startup = time.time() - t0
        cpu = proc_cpu(self.proc.pid)
        time.sleep(10)
        status = proc_status(self.proc.pid)
        self.results["phases"]["restart" if keep_data else "startup"] = {"wall_s": round(startup, 2), "cpu_s": round(cpu, 2),
                                             "idle_rss_mib": round(status["VmRSS"] / 1024, 1), "threads": status.get("Threads")}
        print(f"  startup: {json.dumps(self.results['phases']['restart' if keep_data else 'startup'])}", flush=True)
        self.snapshot("restart_10s" if keep_data else "startup_10s", settle=0)
        if keep_data:
            return
        r = requests.post(self.server.base + self.server.claim, headers={"X-Komga-Email": EMAIL, "X-Komga-Password": PASSWORD}, timeout=60)
        r.raise_for_status()
        if self.args.komga_task_pool:
            requests.patch(self.server.base + "/api/v1/settings", json={"taskPoolSize": self.args.komga_task_pool},
                           auth=(EMAIL, PASSWORD), timeout=60).raise_for_status()

    def snapshot(self, name, settle=20):
        """With --mem: waits until the server has been left alone for <settle> seconds and records its memory"""
        if not self.args.mem:
            return
        time.sleep(settle)
        snap = mem_snapshot(self.proc.pid)
        self.results.setdefault("memory", {})[name] = snap
        print(f"  memory {name}: RSS {snap['rss_mib']}, PSS {snap['pss_mib']}, private dirty {snap['private_dirty_mib']} MiB, "
              f"{snap['threads']} threads; " + ", ".join(f"{k} {v['rss']}" for k, v in sorted(snap["groups"].items(), key=lambda kv: -kv[1]["rss"])),
              flush=True)

    def wait_done(self, phase, expected, marker_before=None, timeout=4 * 3600):
        """Polls until the server's done condition holds; with marker_before, first waits for a new scan log line"""
        deadline = time.time() + timeout
        started = time.time()
        if marker_before is not None:
            while self.server.log_count(self.log_path) <= marker_before:
                if time.time() > deadline or self.proc.poll() is not None:
                    raise RuntimeError("no scan log line")
                time.sleep(0.1)
        last = None
        readable = None
        while time.time() < deadline:
            if self.proc.poll() is not None:
                raise RuntimeError(f"server exited, see {self.log_path}")
            try:
                done, state = self.server.state(expected, self.convertible, self.session)
            except (sqlite3.Error, requests.RequestException) as error:
                done, state = False, {"error": str(error)}
            if state != last:
                print(f"    {time.strftime('%H:%M:%S')} {state}", flush=True)
                last = state
            if readable is None and state.get("books") == expected and state.get("pending") == 0 \
                    and state.get("thumbs", -1) >= state.get("ready", 0) > 0:
                # every book is in, analyzed and has its cover: what a reader sees; hashing and the rest may still run
                readable = round(time.time() - started, 2)
                print(f"    readable after {readable} s", flush=True)
            if done:
                self.results["states"][phase] = state
                self.results.setdefault("readable_s", {})[phase] = readable
                return
            time.sleep(0.5)
        raise RuntimeError("timeout")

    def cpu_tail(self, seconds=10):
        cpu0 = proc_cpu(self.proc.pid)
        time.sleep(seconds)
        return round(proc_cpu(self.proc.pid) - cpu0, 2)

    def run(self):
        args = self.args
        self.genlib("restore")
        self.results["calibration_s"] = calibrate()
        print(f"[{args.label}] {args.server}, library {args.lib} ({self.expected} books), calibration {self.results['calibration_s']} s", flush=True)
        self.drop_caches()
        self.start()

        phases = args.phases.split(",")
        body = {"name": "bench", "root": args.lib}
        for option in args.library_option:
            key, _, value = option.partition("=")
            body[key] = json.loads(value)
        if "scanlat" in phases:
            self.scan_latency()
        else:
            with Phase(self, "first_scan"):
                marker = self.server.log_count(self.log_path)
                r = self.session.post(self.server.base + self.server.libraries, json=body, timeout=60)
                r.raise_for_status()
                self.library_id = r.json()["id"]
                self.wait_done("first_scan", self.expected, marker)
        self.results["phases"]["first_scan"]["cpu_tail_10s"] = self.cpu_tail()
        time.sleep(20)
        self.results["phases"]["first_scan"]["rss_settled_mib"] = round(proc_status(self.proc.pid)["VmRSS"] / 1024, 1)
        self.results["data_after_first_scan"] = self.server.data_sizes()
        print(f"  settled: {self.results['phases']['first_scan']['rss_settled_mib']} MiB, data {self.results['data_after_first_scan']}", flush=True)
        self.snapshot("first_scan_settled", settle=0)

        if "rescan" in phases:
            self.drop_caches()
            with Phase(self, "rescan_unchanged"):
                marker = self.server.log_count(self.log_path)
                self.session.post(f"{self.server.base}{self.server.libraries}/{self.library_id}/scan", timeout=60).raise_for_status()
                self.wait_done("rescan_unchanged", self.expected, marker)
            self.results["phases"]["rescan_unchanged"]["cpu_tail_10s"] = self.cpu_tail()
            self.snapshot("rescan_settled")

        if "latency" in phases:
            self.latency()
            self.snapshot("latency_settled")

        if "mutate" in phases:
            self.genlib("mutate")
            with open(args.lib.rstrip("/") + ".mutate.json") as f:
                mutation = json.load(f)
            self.results["mutation"] = {"touched": len(mutation["touched"]), "added": len(mutation["added"])}
            self.drop_caches()
            try:
                with Phase(self, "rescan_changed"):
                    marker = self.server.log_count(self.log_path)
                    self.session.post(f"{self.server.base}{self.server.libraries}/{self.library_id}/scan", timeout=60).raise_for_status()
                    self.wait_done("rescan_changed", self.expected + len(mutation["added"]), marker)
                self.results["phases"]["rescan_changed"]["cpu_tail_10s"] = self.cpu_tail()
            finally:
                self.genlib("restore")
            self.snapshot("rescan_changed_settled")

        if "reading" in phases:
            with Phase(self, "reading"):
                self.reading()
            self.snapshot("reading_settled")

        for minutes in range(1, self.args.idle_minutes + 1):
            # time since the last snapshot (which itself waited 20 s after the last request)
            time.sleep(60 if minutes > 1 else 40)
            if minutes in (1, 2, 5, 10, self.args.idle_minutes):
                self.snapshot(f"idle_{minutes}m", settle=0)

        if "restart" in phases:
            # the server again on the same data: claimed, with the scanned library (the startup scan finds nothing new)
            self.stop()
            marker = self.server.log_count(self.log_path)
            self.start(keep_data=True)
            # the reading phase converted one PDF on demand (not pinned), so "done" is the startup scan's log line
            deadline = time.time() + 600
            while self.server.log_count(self.log_path) <= marker and time.time() < deadline:
                time.sleep(0.2)
            self.snapshot("restart_scanned", settle=0)
            self.snapshot("restart_settled")
            # long enough for the idle trimmer (StripWolf:IdleTrimSeconds, 60 s, checked every 30 s)
            self.snapshot("restart_idle_2m", settle=100)

        self.results["log_errors"] = sum(1 for line in open(self.log_path, errors="replace") if " ERROR " in line or "fail:" in line)
        self.stop()
        self.results["data_final"] = self.server.data_sizes()
        self.results["samples"] = [(round(t, 2), round(rss / 1024, 1), round(cpu, 2)) for t, rss, cpu in self.sampler.samples[::4]]
        os.makedirs(os.path.join(HERE, "results"), exist_ok=True)
        with open(os.path.join(HERE, "results", f"{args.label}.json"), "w") as f:
            json.dump(self.results, f, indent=1)
        print(f"[{args.label}] written results/{args.label}.json", flush=True)

    def latency(self, n=500):
        base = self.server.base
        books = self.session.get(f"{base}/api/v1/books?size=5000&media_status=READY", timeout=120).json()["content"]
        ids = sorted(book["id"] for book in books if book["media"]["mediaType"] == "application/zip")
        rnd = random.Random(7)
        sequence = [rnd.choice(ids) for _ in range(n)]
        targets = {
            "series_list_page": lambda i: f"{base}/api/v1/series?page={i % 10}&size=20",
            "book_page_image": lambda i: f"{base}/api/v1/books/{sequence[i]}/pages/{1 + i % 15}",
            "book_thumbnail": lambda i: f"{base}/api/v1/books/{sequence[i]}/thumbnail",
        }
        self.drop_caches()
        result = {}
        for name, url in targets.items():
            # one warm-up request, then n timed ones (keep-alive session, Basic auth with the server's session cookie)
            self.session.get(url(0), headers={"Accept": "image/jpeg,image/*,*/*"}, timeout=60)
            times, sizes = [], 0
            for i in range(n):
                t = time.perf_counter()
                r = self.session.get(url(i), headers={"Accept": "image/jpeg,image/*,*/*"}, timeout=60)
                times.append((time.perf_counter() - t) * 1000)
                if r.status_code != 200:
                    raise RuntimeError(f"{url(i)}: {r.status_code}")
                sizes += len(r.content)
            times.sort()
            result[name] = {"p50_ms": round(statistics.median(times), 2), "p95_ms": round(times[int(n * 0.95) - 1], 2),
                            "max_ms": round(times[-1], 2), "avg_bytes": sizes // n}
            print(f"  latency {name}: {result[name]}", flush=True)
        self.results["latency"] = result

    def reading(self):
        """A reader's work: pages and page thumbnails of CBZs, a page converted to PNG, and the pages of a PDF whose converted CBZ is
        removed first, so PDFium renders them and the reader's visit converts it again (waits for the new CBZ)"""
        base = self.server.base
        books = self.session.get(f"{base}/api/v1/books?size=5000&media_status=READY", timeout=120).json()["content"]
        cbz = sorted(book["id"] for book in books if book["media"]["mediaType"] == "application/zip")
        pdfs = sorted(book["id"] for book in books if book["media"]["mediaType"] == "application/pdf")
        accept = {"Accept": "image/jpeg,image/*,*/*"}
        for i, book in enumerate(cbz[:20]):
            for n in range(1, 6):
                self.session.get(f"{base}/api/v1/books/{book}/pages/{n}", headers=accept, timeout=60).raise_for_status()
            self.session.get(f"{base}/api/v1/books/{book}/pages/{1 + i % 5}/thumbnail", headers=accept, timeout=60).raise_for_status()
        self.session.get(f"{base}/api/v1/books/{cbz[0]}/pages/2?convert=png", timeout=60).raise_for_status()
        if not pdfs:
            return
        pdf = pdfs[0]
        for path in glob.glob(f"{self.data}/cache/converted/{pdf}-*.cbz"):
            os.remove(path)
        pages = self.session.get(f"{base}/api/v1/books/{pdf}", timeout=60).json()["media"]["pagesCount"]
        for n in range(1, min(pages, 5) + 1):
            self.session.get(f"{base}/api/v1/books/{pdf}/pages/{n}", headers=accept, timeout=120).raise_for_status()
        deadline = time.time() + 600
        while time.time() < deadline:
            r = self.session.get(f"{base}/api/v1/books/{pdf}/file?format=cbz", timeout=120, stream=True)
            r.close()
            if r.status_code == 200:
                return
            r.raise_for_status()
            time.sleep(0.5)
        raise RuntimeError("the PDF was not converted")

    # ------------------------------------------------------------ reading while a scan or conversion runs

    def create_library(self, name, root):
        r = self.session.post(self.server.base + self.server.libraries, json={"name": name, "root": root}, timeout=60)
        r.raise_for_status()
        return r.json()["id"]

    def scan_latency(self):
        """--phases scanlat: a reader reads books of --reader-lib (scanned first) while nothing runs, during the first scan of --lib,
        and (with --conv-lib) while the PDFs of that library are converted to CBZ; latency of every request type per situation"""
        args = self.args
        with open(args.reader_lib.rstrip("/") + ".json") as f:
            reader_info = json.load(f)
        reader_books = reader_info["cbz"] + reader_info["pdf"] + reader_info["epub_comic"] + reader_info["epub_text"]
        convertible = self.convertible
        text_books = args.text_books
        self.convertible = reader_info["pdf"] + reader_info["epub_comic"]
        args.text_books = reader_info["epub_text"]
        marker = self.server.log_count(self.log_path)
        self.reader_library = self.create_library("reader", args.reader_lib)
        self.wait_done("reader_scan", reader_books, marker)
        books = self.session.get(f"{self.server.base}/api/v1/books?size=5000&media_status=READY&library_id={self.reader_library}", timeout=120).json()["content"]
        books = sorted((b for b in books if b["media"]["mediaType"] == "application/zip"), key=lambda b: b["id"])
        random.Random(3).shuffle(books)
        others = [b["id"] for b in books]
        plan = [(b["id"], b["seriesId"], b["media"]["pagesCount"]) for b in books]
        time.sleep(5)

        def measure(name, until):
            if args.browser:
                return measure_browser(name, until)
            reader = ReaderLoad(self.server.base, (EMAIL, PASSWORD), plan, others, think=args.reader_think)
            reader.start()
            t0 = time.time()
            try:
                until()
            finally:
                reader.stop_flag = True
                reader.join()
            self.results.setdefault("reading_latency", {})[name] = reader.summary(t0)
            print(f"  reading {name}: " + json.dumps({k: v for k, v in self.results["reading_latency"][name].items() if k != "slow"}), flush=True)

        def measure_browser(name, until):
            """--browser: a Chromium reads (browser-reading.js) until the situation ends; "Read" to first page, key press to next page"""
            samples = []

            def browse():
                while not done.is_set():
                    process = subprocess.run(["node", os.path.join(HERE, "browser-reading.js"), self.server.base, EMAIL, PASSWORD,
                                              self.reader_library, "600"], capture_output=True, text=True, timeout=3600,
                                             env=dict(os.environ, BROWSER_STOP_FILE=stop_file))
                    for line in process.stdout.splitlines():
                        samples.append(json.loads(line))
                    if process.returncode != 0:
                        print(process.stderr[-2000:], flush=True)
                        return
            stop_file = f"{self.data}.browser-stop"
            if os.path.exists(stop_file):
                os.remove(stop_file)
            done = threading.Event()
            thread = threading.Thread(target=browse, daemon=True)
            thread.start()
            try:
                until()
            finally:
                done.set()
                open(stop_file, "w").close()
                thread.join()
            result = {}
            for kind in ("open", "turn"):
                times = sorted(sample["ms"] for sample in samples if sample["kind"] == kind and "ms" in sample)
                timeouts = sum(1 for sample in samples if sample["kind"] == kind and sample.get("timeout"))
                if times or timeouts:
                    pick = lambda q: times[min(len(times) - 1, int(len(times) * q))] if times else None
                    result[kind] = {"n": len(times), "p50": pick(0.5), "p95": pick(0.95), "max": pick(1.0), "timeouts": timeouts}
            self.results.setdefault("browser_latency", {})[name] = result
            print(f"  browser {name}: " + json.dumps(result), flush=True)

        self.drop_caches()
        measure("idle", lambda: time.sleep(args.latency_seconds))

        self.convertible = convertible + reader_info["pdf"] + reader_info["epub_comic"]
        args.text_books = text_books + reader_info["epub_text"]
        self.drop_caches()
        with Phase(self, "first_scan"):
            marker = self.server.log_count(self.log_path)

            def scan():
                self.library_id = self.create_library("bench", args.lib)
                self.wait_done("first_scan", self.expected + reader_books, marker)
            measure("scan", scan)

        if args.conv_lib:
            pdfs = sum(1 for _, _, files in os.walk(args.conv_lib) for f in files if f.endswith(".pdf"))
            self.convertible += pdfs

            def convert():
                self.create_library("conv", args.conv_lib)
                deadline = time.time() + 3600
                seen = False
                while time.time() < deadline:
                    overview = self.session.get(self.server.base + "/api/stripwolf/v1/admin/conversions", timeout=30).json()
                    busy = overview["waiting"] > 0 or overview["current"] is not None
                    seen = seen or busy
                    pinned = len(glob.glob(f"{self.data}/cache/converted/*.pinned.cbz"))
                    if seen and not busy and pinned >= self.convertible:
                        return
                    time.sleep(0.5)
                raise RuntimeError("conversions did not finish")
            with Phase(self, "conversions"):
                measure("conversion", convert)

    def stop(self):
        self.sampler.stop_flag = True
        self.proc.send_signal(signal.SIGTERM)
        try:
            self.proc.wait(60)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait()
        self.log.close()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--server", choices=["stripwolf", "komga"], required=True)
    parser.add_argument("--bin", help="StripWolf.Server binary")
    parser.add_argument("--jar", default="/opt/komga/komga-1.30.2.jar")
    parser.add_argument("--komga-task-pool", type=int, help="Komga's task threads (its default is 1)")
    parser.add_argument("--library-option", action="append", default=[], help="extra library field KEY=JSON, e.g. importBarcodeIsbn=false")
    parser.add_argument("--xmx", help="Komga max heap, e.g. 512m (default: the JVM's default sizing)")
    parser.add_argument("--lib", required=True)
    parser.add_argument("--label", required=True)
    parser.add_argument("--port", type=int, default=25601)
    parser.add_argument("--taskset", help="CPU list, e.g. 0,1")
    parser.add_argument("--env", action="append", default=[], help="extra environment KEY=VALUE")
    parser.add_argument("--phases", default="first,rescan,mutate,latency", help="also: reading, restart (memory runs)")
    parser.add_argument("--mem", action="store_true", help="record a memory snapshot (smaps) 20 s after every phase")
    parser.add_argument("--reader-lib", help="scanlat: the library a reader reads from (scanned before --lib)")
    parser.add_argument("--conv-lib", help="scanlat: a library of PDFs whose conversion is measured after the scan")
    parser.add_argument("--latency-seconds", type=int, default=30, help="scanlat: how long the reader reads while nothing else runs")
    parser.add_argument("--browser", action="store_true", help="scanlat: read with Chromium (browser-reading.js) instead of plain requests")
    parser.add_argument("--reader-think", type=float, default=0.1, help="scanlat: the reader's pause between pages in seconds")
    parser.add_argument("--idle-minutes", type=int, default=0, help="with --mem: stay idle this long at the end, snapshots at 1, 2, 5, 10 min")
    args = parser.parse_args()
    args.convert = args.server == "stripwolf" and not any(e.lower() == "stripwolf__convertonscan=false" for e in args.env)
    bench = Bench(args)
    try:
        bench.run()
    finally:
        if getattr(bench, "proc", None) is not None and bench.proc.poll() is None:
            bench.stop()


if __name__ == "__main__":
    main()
