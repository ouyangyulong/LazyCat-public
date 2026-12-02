#!/usr/bin/env python3
"""Run an opt-in LazyCat profile and sample macOS RSS/physical footprint without forcing GC.

ABI: CommandLineTools SDK sys/resource.h rusage_info_v0 (96 bytes), libproc.h,
and sys/proc_info.h PROC_PIDLISTFDS / proc_fdinfo (8 bytes). No third-party modules.
"""
import argparse
import ctypes
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time


class Usage(ctypes.Structure):
    _fields_ = [("uuid", ctypes.c_uint8 * 16)] + [(name, ctypes.c_uint64) for name in (
        "user", "system", "idle_wakeups", "interrupt_wakeups", "pageins", "wired",
        "resident", "physical", "start", "exit")]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("config", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--assembly", type=Path, default=Path("tests/LazyCat.UiChecks/bin/Release/net10.0/LazyCat.UiChecks.dll"))
    parser.add_argument("--dotnet", default=shutil.which("dotnet") or str(Path.home() / ".dotnet/dotnet"))
    args = parser.parse_args()
    if sys.platform != "darwin":
        parser.error("This sampler requires macOS.")
    lib = ctypes.CDLL("/usr/lib/libproc.dylib", use_errno=True)
    lib.proc_pid_rusage.argtypes = [ctypes.c_int, ctypes.c_int, ctypes.POINTER(Usage)]
    lib.proc_pid_rusage.restype = ctypes.c_int
    lib.proc_pidinfo.argtypes = [ctypes.c_int, ctypes.c_int, ctypes.c_uint64, ctypes.c_void_p, ctypes.c_int]
    lib.proc_pidinfo.restype = ctypes.c_int
    assert ctypes.sizeof(Usage) == 96
    args.output.parent.mkdir(parents=True, exist_ok=True)
    samples = []
    start = time.monotonic()
    with args.output.with_suffix(".log").open("w") as log, args.output.with_suffix(".jsonl").open("w") as trace:
        child = subprocess.Popen([args.dotnet, str(args.assembly.resolve()), "--resource-profile", str(args.config.resolve())],
                                 stdout=log, stderr=subprocess.STDOUT)
        try:
            while child.poll() is None:
                if time.monotonic() - start > 600:
                    raise TimeoutError("Profile exceeded 10 minutes")
                usage = Usage()
                if lib.proc_pid_rusage(child.pid, 0, ctypes.byref(usage)) == 0 and usage.physical > 0:
                    size = lib.proc_pidinfo(child.pid, 1, 0, None, 0)
                    fds = None
                    if size > 0:
                        buffer = ctypes.create_string_buffer(size + 256)
                        count = lib.proc_pidinfo(child.pid, 1, 0, buffer, len(buffer))
                        if count >= 0:
                            fds = count // 8
                    row = dict(seconds=time.monotonic() - start, pid=child.pid, rss=usage.resident,
                               physical=usage.physical, fds=fds)
                    samples.append(row)
                    trace.write(json.dumps(row) + "\n")
                    trace.flush()
                time.sleep(0.25)
        except BaseException:
            child.terminate()
            try:
                child.wait(timeout=10)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait()
            raise
    summary = dict(exit=child.returncode, seconds=time.monotonic() - start, samples=len(samples),
                   peak_sampled_rss=max((s["rss"] for s in samples), default=None),
                   peak_sampled_physical=max((s["physical"] for s in samples), default=None),
                   first=samples[0] if samples else None, last=samples[-1] if samples else None)
    if not samples:
        summary["sampling_error"] = "No native measurements were available; this is not a successful resource measurement."
    args.output.with_suffix(".summary.json").write_text(json.dumps(summary, indent=2))
    print(json.dumps(summary))
    return child.returncode or (0 if samples else 2)


if __name__ == "__main__":
    sys.exit(main())
