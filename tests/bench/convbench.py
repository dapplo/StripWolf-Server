#!/usr/bin/env python3
"""Conversion and image benchmark of a published StripWolf Server (the AOT binary) through its API.

    python3 genconv.py --out /var/tmp/bench-conv
    python3 convbench.py --bin /tmp/pub/StripWolf.Server --inputs /var/tmp/bench-conv --label conv-before

Starts the server on an empty data folder (ConvertOnScan off, so every conversion is started here, one at a time), creates a library
on <inputs>/Conv (text books included) and waits for the analysis. Then, each with the peak RSS reset first (/proc/<pid>/clear_refs,
needs root) and CPU time (utime + stime) and wall time measured:

- one conversion to CBZ per book (POST .../conversion, polled until ready): wall, CPU, peak RSS and the CBZ size;
- pdf_pages: the first 20 pages of a second render-path PDF, rendered by PDFium on request (reader path: render, encode, page
  cache; opening it also queues its conversion in the background, which is why the conversions come first);
- page_thumbnails: 100 page thumbnails of CBZ-like pages (EPUB pages, 1988x3056 JPEGs, resized to 300);
- png_pages: 10 EPUB pages converted to PNG (convert=png).

Writes results/<label>.json and prints a table.
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import time

import requests

HERE = os.path.dirname(os.path.abspath(__file__))
EMAIL, PASSWORD = "bench@example.org", "bench-password-1"
TICK = os.sysconf("SC_CLK_TCK")


def cpu(pid):
    fields = open(f"/proc/{pid}/stat").read().rsplit(")", 1)[1].split()
    return (int(fields[11]) + int(fields[12])) / TICK


def status(pid):
    values = {}
    for line in open(f"/proc/{pid}/status"):
        key, _, value = line.partition(":")
        if value.strip().endswith("kB"):
            values[key] = int(value.split()[0])
    return values


def reset_peak(pid):
    try:
        with open(f"/proc/{pid}/clear_refs", "w") as f:
            f.write("5\n")
        return True
    except OSError:
        return False


class Run:
    def __init__(self, args):
        self.args = args
        self.data = f"/var/tmp/bench-data/{args.label}"
        self.base = f"http://127.0.0.1:{args.port}"
        self.session = requests.Session()
        self.session.auth = (EMAIL, PASSWORD)
        self.results = {"label": args.label, "bin": args.bin, "env": args.env, "phases": {}}

    def start(self):
        shutil.rmtree(self.data, ignore_errors=True)
        os.makedirs(self.data)
        env = dict(os.environ)
        env.update({"StripWolf__DataPath": self.data, "ASPNETCORE_URLS": self.base, "StripWolf__ConvertOnScan": "false",
                    "StripWolf__ScanOnStartup": "false"})
        for item in self.args.env:
            key, _, value = item.partition("=")
            env[key] = value
        self.log = open(f"{self.data}.log", "w")
        cmd = [self.args.bin]
        if self.args.taskset:
            cmd = ["taskset", "-c", self.args.taskset] + cmd
        self.proc = subprocess.Popen(cmd, env=env, stdout=self.log, stderr=subprocess.STDOUT, cwd=self.data)
        while True:
            if self.proc.poll() is not None:
                sys.exit(f"server exited, see {self.data}.log")
            try:
                if requests.get(self.base + "/api/stripwolf/v1/claim", timeout=2).status_code == 200:
                    break
            except requests.RequestException:
                pass
            time.sleep(0.05)
        requests.post(self.base + "/api/stripwolf/v1/claim", headers={"X-Komga-Email": EMAIL, "X-Komga-Password": PASSWORD}, timeout=60).raise_for_status()

    def stop(self):
        self.proc.terminate()
        try:
            self.proc.wait(30)
        except subprocess.TimeoutExpired:
            self.proc.kill()

    def measure(self, name, work, **extra):
        pid = self.proc.pid
        reset_peak(pid)
        rss0 = status(pid)["VmRSS"]
        c0, t0 = cpu(pid), time.time()
        info = work() or {}
        wall, used = time.time() - t0, cpu(pid) - c0
        st = status(pid)
        row = {"wall_s": round(wall, 2), "cpu_s": round(used, 2), "rss_before_mib": round(rss0 / 1024, 1),
               "peak_rss_mib": round(st["VmHWM"] / 1024, 1), "rss_after_mib": round(st["VmRSS"] / 1024, 1)}
        row.update(info)
        row.update(extra)
        self.results["phases"][name] = row
        print(f"  {name}: {json.dumps(row)}", flush=True)
        time.sleep(self.args.pause)

    def library(self):
        root = os.path.join(self.args.inputs, "Conv")
        r = self.session.post(self.base + "/api/stripwolf/v1/admin/libraries", json={"name": "Conv", "root": root, "includeTextBooks": True}, timeout=60)
        r.raise_for_status()
        self.library_id = r.json()["id"]
        deadline = time.time() + 600
        while time.time() < deadline:
            books = self.session.get(self.base + f"/api/stripwolf/v1/books?library_id={self.library_id}&unpaged=true", timeout=60).json()["content"]
            if len(books) == 6 and all(b["media"]["status"] not in ("UNKNOWN", "OUTDATED") for b in books):
                break
            time.sleep(0.5)
        self.books = {b["name"]: b for b in books}
        time.sleep(3)

    def convert(self, book_id):
        r = self.session.post(self.base + f"/api/stripwolf/v1/books/{book_id}/conversion", timeout=60)
        r.raise_for_status()
        while True:
            state = self.session.get(self.base + f"/api/stripwolf/v1/books/{book_id}/conversion", timeout=60).json()
            if state["state"] == "ready":
                return {"cbz_mib": round((state.get("size") or 0) / 2**20, 1)}
            if state["state"] in ("failed", "unsupported"):
                raise RuntimeError(json.dumps(state))
            time.sleep(0.1)

    def get_all(self, urls):
        total = 0
        for url in urls:
            r = self.session.get(self.base + url, timeout=120)
            r.raise_for_status()
            total += len(r.content)
        return {"requests": len(urls), "response_mib": round(total / 2**20, 2)}

    def run(self):
        self.start()
        self.library()
        for name in ["Image PDF 200", "Passthrough PDF 200", "Text PDF", "Image EPUB", "Solid 7z"]:
            book = self.books[name]
            self.measure("convert " + name, lambda: self.convert(book["id"]), pages=book["media"]["pagesCount"],
                         source_mib=round(book["sizeBytes"] / 2**20, 1))
        # reading opens a conversion of the book in the background: these come after the conversions, on a book of their own
        pdf = self.books["Image PDF reader"]["id"]
        epub = self.books["Image EPUB"]["id"]
        self.measure("pdf_pages", lambda: self.get_all([f"/api/stripwolf/v1/books/{pdf}/pages/{n}" for n in range(1, 21)]))
        self.measure("page_thumbnails", lambda: self.get_all([f"/api/stripwolf/v1/books/{epub}/pages/{n % 60 + 1}/thumbnail" for n in range(100)]))
        self.measure("png_pages", lambda: self.get_all([f"/api/stripwolf/v1/books/{epub}/pages/{n}?convert=png" for n in range(1, 11)]))
        self.results["vm_peak_total_mib"] = round(status(self.proc.pid)["VmPeak"] / 1024, 1)  # virtual size, not RSS
        self.stop()
        os.makedirs(os.path.join(HERE, "results"), exist_ok=True)
        with open(os.path.join(HERE, "results", self.args.label + ".json"), "w") as f:
            json.dump(self.results, f, indent=1)
        shutil.rmtree(self.data, ignore_errors=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--bin", required=True)
    parser.add_argument("--inputs", required=True)
    parser.add_argument("--label", required=True)
    parser.add_argument("--port", type=int, default=25611)
    parser.add_argument("--taskset")
    parser.add_argument("--pause", type=float, default=2.0, help="seconds between phases")
    parser.add_argument("--env", action="append", default=[])
    Run(parser.parse_args()).run()


if __name__ == "__main__":
    main()
