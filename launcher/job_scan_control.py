import argparse
from datetime import datetime
import fcntl
import hashlib
import json
import os
from pathlib import Path
import plistlib
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import time

from job_scan_progress import render_progress, render_progress_line, safe_text
from job_scan_profiles import profile_namespace, load_profile


JOB_DIR = Path(os.environ.get("JOB_SEARCH_JOB_DIR", str(Path.home() / "Desktop/Job_Search"))).expanduser().resolve()
PROFILE_PATH = Path(os.environ.get("JOB_SEARCH_PROFILE_PATH", str(JOB_DIR / "candidate_profile.json"))).expanduser().resolve()
PROFILE_NAMESPACE = os.environ.get("JOB_SEARCH_PROFILE_NAMESPACE")
if PROFILE_NAMESPACE is None:
    PROFILE_NAMESPACE = profile_namespace(PROFILE_PATH, JOB_DIR)
if PROFILE_NAMESPACE and not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,80}", PROFILE_NAMESPACE):
    raise ValueError("Invalid candidate runtime namespace.")
IDENTITY = hashlib.sha256(str(JOB_DIR).encode()).hexdigest()[:12]
DEFAULT_STATE_ROOT = Path.home() / "Library/Application Support/JobSearchScanner" / IDENTITY
if PROFILE_NAMESPACE:
    DEFAULT_STATE_ROOT = DEFAULT_STATE_ROOT / "profiles" / PROFILE_NAMESPACE
STATE_ROOT = Path(os.environ.get("JOB_SEARCH_STATE_DIR", str(DEFAULT_STATE_ROOT))).expanduser().resolve()
LABEL = "com.example.jobscan." + IDENTITY + ("." + PROFILE_NAMESPACE if PROFILE_NAMESPACE else "")
TARGET = f"gui/{os.getuid()}/{LABEL}"
RECORD_PATH = (JOB_DIR / "profiles/.runtime" / PROFILE_NAMESPACE if PROFILE_NAMESPACE else JOB_DIR) / ".job_scan_worker.json"
FINISHED = {"completed", "completed_with_gaps", "interrupted", "failed"}


def read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def atomic_text(path, content):
    temporary = path.with_name(path.name + ".tmp")
    temporary.write_text(content, encoding="utf-8")
    temporary.chmod(0o600)
    temporary.replace(path)


def atomic_json(path, value):
    atomic_text(path, json.dumps(value, ensure_ascii=False, indent=2) + "\n")


def prepare_state_root():
    for protected in (Path.home() / name for name in ("Desktop", "Documents", "Downloads")):
        if STATE_ROOT.is_relative_to(protected.resolve()):
            raise RuntimeError("Background runtime must be outside Desktop, Documents, and Downloads.")
    STATE_ROOT.mkdir(mode=0o700, parents=True, exist_ok=True)


def launchctl(*arguments):
    return subprocess.run(["/bin/launchctl", *arguments], capture_output=True, text=True, timeout=35)


def service_info(target=None):
    result = launchctl("print", target or TARGET)
    if result.returncode:
        if "could not find service" in result.stderr.lower() or result.returncode == 113:
            return None
        raise RuntimeError(f"Cannot inspect scanner worker: {result.stderr.strip()}")
    pid = re.search(r"^\s*pid = (\d+)\s*$", result.stdout, re.MULTILINE)
    state = re.search(r"^\s*state = (.+)$", result.stdout, re.MULTILINE)
    exit_code = re.search(r"^\s*last exit code = (\d+)\s*$", result.stdout, re.MULTILINE)
    return {"pid": int(pid.group(1)) if pid else None, "state": state.group(1) if state else "unknown",
            "exit_code": int(exit_code.group(1)) if exit_code else None}


def scan_is_locked():
    for path in (STATE_ROOT / ".job_scan.lock", JOB_DIR / ".job_scan.lock"):
        if not path.exists():
            continue
        with path.open("r") as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                return True
    return False


def latest_run():
    path = record_directory() / "latest_run_dir.txt"
    return Path(path.read_text().strip()).resolve() if path.exists() and path.read_text().strip() else None


def record_directory():
    return JOB_DIR / "profiles/.runtime" / PROFILE_NAMESPACE if PROFILE_NAMESPACE else JOB_DIR


def public_report_root():
    return JOB_DIR / "weekly_reports" / PROFILE_NAMESPACE if PROFILE_NAMESPACE else JOB_DIR / "weekly_reports"


def publish_run(directory):
    display = public_report_root() / directory.parent.name
    display.mkdir(parents=True, exist_ok=True)
    if not (directory / "report.xlsx").exists():
        browser = Path(os.environ.get("JOB_SEARCH_BROWSER_DIR", str(Path.home() / "default"))).expanduser()
        shutil.copyfile(browser / "job_scan_empty.xlsx", directory / "report.xlsx")
        (directory / "report.xlsx").chmod(0o600)
    if not (directory / "summary.txt").exists():
        atomic_text(directory / "summary.txt", "# Job Scan Summary\nRun status: starting\nNo scan results are available yet.\n")
    for name in ("report.xlsx", "summary.txt", "report.csv"):
        destination = display / name
        if destination.exists() or destination.is_symlink():
            if not destination.is_symlink() or not destination.resolve().is_relative_to(STATE_ROOT / "reports"):
                raise RuntimeError(f"Refusing to overwrite an unrelated report: {destination}")
    with tempfile.TemporaryDirectory(prefix=".publish_", dir=display) as temporary:
        for name in ("report.xlsx", "summary.txt"):
            link = Path(temporary) / name
            link.symlink_to(directory / name)
            link.replace(display / name)
    legacy = display / "report.csv"
    if legacy.is_symlink():
        legacy.unlink()
    RECORD_PATH.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    atomic_json(RECORD_PATH, {"label": LABEL, "run_dir": str(directory), "report_dir": str(display), "profile_path": str(PROFILE_PATH)})
    atomic_text(record_directory() / "latest_run_dir.txt", str(directory) + "\n")
    return display


def error_tail(directory):
    lines = []
    for name in ("worker.stderr.log", "job_scan.log"):
        path = directory / name
        if path.exists():
            lines.extend(path.read_text(encoding="utf-8", errors="replace").splitlines()[-4:])
    return safe_text("; ".join(lines))[-1200:] or "Worker exited before producing a scanner checkpoint."


def process_is_alive(pid):
    if not isinstance(pid, int) or pid <= 0:
        return False
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


def status_snapshot():
    info = service_info()
    record = read_json(RECORD_PATH)
    managed_active = bool(info and info["pid"])
    run = record.get("run_dir")
    directory = Path(run).resolve() if managed_active and run else latest_run() or (Path(run).resolve() if run else None)
    state = read_json(directory / "scan_state.json") if directory else {}
    startup = read_json(directory / "startup.json") if directory else {}
    foreground_active = not managed_active and scan_is_locked() and process_is_alive(state.get("pid"))
    active = managed_active or foreground_active
    if not active and not state and directory and info and info["exit_code"] not in {None, 0}:
        startup = {"status": "failed", "reason": error_tail(directory)}
        state = {"status": "failed", "phase": "startup", "reason": startup["reason"]}
    if state.get("status") == "running" and not active and not scan_is_locked():
        state = {**state, "status": "interrupted", "reason": state.get("reason") or "No live worker; checkpoint preserved."}
    public_directory = Path(record["report_dir"]) if record.get("report_dir") and run and directory == Path(run).resolve() else directory
    return {"active": active, "managed_active": managed_active, "foreground_active": foreground_active,
            "directory": directory, "public_directory": public_directory, "state": state, "startup": startup, "service": info}


def show_status(snapshot=None, include_summary=True):
    snapshot = status_snapshot() if snapshot is None else snapshot
    state = snapshot["state"]
    active = snapshot["active"]
    status = state.get("status", "starting" if active else "not_started")
    if active and status in {"completed", "completed_with_gaps"}:
        status = "finalizing reports"
    print(f"Managed worker: {'running' if snapshot['managed_active'] else 'not running'}")
    if snapshot["foreground_active"]:
        print("Foreground scanner: running in its Terminal; Control+C there stops it.")
    print(f"Run status: {status}")
    if snapshot["directory"]:
        print(render_progress(state, active, snapshot["public_directory"], snapshot["startup"], columns=120))
        summary = snapshot["directory"] / "summary.txt"
        if include_summary and not active and status in FINISHED and summary.exists():
            print("\n=== Final Job Scan Summary for Chatbox ===")
            print("\n".join(safe_text(line) for line in summary.read_text(encoding="utf-8").splitlines()))
    return active


def watch(interval=1.0):
    print("Live progress | Ctrl+C closes monitor; --stop stops scan.", flush=True)
    interactive = sys.stdout.isatty() and os.environ.get("TERM") != "dumb"
    previous = ""
    try:
        while True:
            snapshot = status_snapshot()
            if not snapshot["active"]:
                if interactive and previous:
                    print()
                show_status(snapshot, include_summary=False)
                return
            frame = render_progress_line(snapshot["state"])
            if interactive and frame != previous:
                print("\r\033[2K" + frame, end="", flush=True)
            elif not interactive and frame != previous:
                print(frame, flush=True)
            previous = frame
            time.sleep(interval)
    except KeyboardInterrupt:
        if interactive and previous:
            print()
        print("Monitor closed. The scanner continues; use --stop to stop it.")


def choose_run(fresh, resume):
    day = STATE_ROOT / "reports" / datetime.now().strftime("%Y-%m-%d")
    day.mkdir(parents=True, exist_ok=True)
    directory = Path(resume).expanduser().resolve() if resume else None
    previous = latest_run()
    if not directory and not fresh and previous and previous.parent == day:
        if read_json(previous / "checkpoint.json").get("status") in {"running", "interrupted", "failed"}:
            directory = previous
    if directory:
        if not directory.is_relative_to(STATE_ROOT / "reports"):
            raise RuntimeError("This checkpoint belongs to the previous runtime layout. Keep it unchanged; use --fresh for the updated background worker.")
        if not (directory / "checkpoint.json").is_file():
            raise RuntimeError(f"No checkpoint in {directory}")
        if read_json(directory / "checkpoint.json").get("status") in {"completed", "completed_with_gaps"}:
            raise RuntimeError("This checkpoint already finished. Use --fresh for a new scan.")
        return directory
    return Path(tempfile.mkdtemp(prefix=datetime.now().strftime("run_%H-%M-%S_"), dir=day))


def source_files():
    browser = Path(os.environ.get("JOB_SEARCH_BROWSER_DIR", str(Path.home() / "default"))).expanduser()
    scanner = Path(os.environ.get("JOB_SEARCH_SCRIPT_PATH", str(browser / "vw_job_scan.py"))).expanduser()
    profile_path = Path(os.environ.get("JOB_SEARCH_PROFILE_PATH", str(JOB_DIR / "candidate_profile.json"))).expanduser()
    profile = json.loads(profile_path.read_text(encoding="utf-8"))
    if not isinstance(profile, dict):
        raise RuntimeError("Candidate profile must contain a JSON object.")
    if scanner.name == "vw_job_scan.py":
        load_profile(profile_path, require_ready=True)
    files = {scanner.name: scanner, "job_scan_runtime.py": browser / "job_scan_runtime.py",
             "job_scan_profiles.py": browser / "job_scan_profiles.py", "job_scan_sources.json": browser / "job_scan_sources.json",
             "job_scan_workbook.mjs": browser / "job_scan_workbook.mjs",
             "job_scan_empty.xlsx": browser / "job_scan_empty.xlsx",
             "run_browser_use_job_scan.core.sh": JOB_DIR / "run_browser_use_job_scan.core.sh",
             "summarize_latest_csv.py": JOB_DIR / "summarize_latest_csv.py",
             "job_scan_control.py": Path(__file__), "job_scan_progress.py": Path(__file__).with_name("job_scan_progress.py"),
             "candidate_profile.json": profile_path}
    if scanner.name == "vw_job_scan.py":
        files["job_scan_feeds.py"] = browser / "job_scan_feeds.py"
    cv_value = os.environ.get("JOB_SEARCH_CV_PATH") or profile.get("cv_path", "")
    if cv_value:
        cv = Path(cv_value).expanduser()
        if cv.is_file():
            files["candidate_cv.pdf"] = cv
        elif profile.get("auto_extract_cv", True):
            raise RuntimeError(f"CV file is not readable: {cv}")
    elif profile.get("auto_extract_cv", True):
        raise RuntimeError("Select a readable CV before starting the scanner.")
    return files, scanner.name


def stage_inputs(directory):
    files, scanner_name = source_files()
    sources = {name: {"path": str(path.resolve()), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()} for name, path in files.items()}
    inputs = directory / "inputs"
    manifest_path = inputs / "manifest.json"
    if manifest_path.exists():
        if read_json(manifest_path).get("sources") != sources:
            raise RuntimeError("CV, settings, or scanner code changed. Use --fresh rather than reinterpreting this checkpoint.")
    else:
        inputs.mkdir(mode=0o700)
        for name, path in files.items():
            shutil.copyfile(path, inputs / name)
            (inputs / name).chmod(0o600)
        atomic_json(manifest_path, {"sources": sources, "scanner": scanner_name})
    return inputs, scanner_name


def worker():
    directory = Path(os.environ["JOB_SEARCH_RUN_DIR"])
    try:
        manifest = read_json(JOB_DIR / "manifest.json")
        if not manifest.get("sources"):
            raise RuntimeError("Missing worker input manifest.")
        for name, metadata in manifest["sources"].items():
            if hashlib.sha256((JOB_DIR / name).read_bytes()).hexdigest() != metadata["sha256"]:
                raise RuntimeError(f"Input snapshot failed verification: {name}")
        profile = json.loads((JOB_DIR / "candidate_profile.json").read_text())
        if profile.get("auto_extract_cv", True) and not (JOB_DIR / "candidate_cv.pdf").is_file():
            raise RuntimeError("The background worker cannot read its CV snapshot.")
        if os.environ.get("JOB_SEARCH_PREFLIGHT_ONLY") == "1":
            import pypdf
            from job_scan_runtime import REPORT_FIELDS, write_workbook
            from playwright.sync_api import sync_playwright
            if manifest.get("scanner") == "vw_job_scan.py":
                load_profile(JOB_DIR / "candidate_profile.json", require_ready=True)
            if (JOB_DIR / "candidate_cv.pdf").exists():
                reader = pypdf.PdfReader(JOB_DIR / "candidate_cv.pdf")
                if not reader.pages or not any(page.extract_text() for page in reader.pages):
                    raise RuntimeError("CV has no selectable text; check the PDF before scanning.")
            with sync_playwright() as playwright:
                browser = playwright.chromium.launch(headless=True)
                browser.new_page().goto("about:blank")
                browser.close()
            write_workbook(directory, [], REPORT_FIELDS, {"status": "preflight", "started_at": "not started"})
            atomic_json(directory / "startup.json", {"status": "checked", "updated_at": datetime.now().isoformat(timespec="seconds"),
                                                       "message": "Real worker read its staged code, settings, and CV; local browser and seven-sheet workbook export passed. No job search or model call performed."})
            return 0
        atomic_json(directory / "startup.json", {"status": "ready", "updated_at": datetime.now().isoformat(timespec="seconds")})
        os.execv("/bin/bash", ["/bin/bash", str(JOB_DIR / "run_browser_use_job_scan.core.sh")])
    except Exception as error:
        atomic_json(directory / "startup.json", {"status": "failed", "reason": f"{type(error).__name__}: {error}"})
        print(f"WORKER_START_FAILED: {error}", file=sys.stderr, flush=True)
        return 1


def bootstrap(directory, label, preflight_only=False):
    inputs, scanner_name = stage_inputs(directory)
    environment = {name: value for name, value in os.environ.items() if name.startswith("JOB_SEARCH_") or name in {
        "HOME", "PATH", "LANG", "LC_ALL", "TZ", "TMPDIR", "SSL_CERT_FILE", "SSL_CERT_DIR",
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "all_proxy", "no_proxy"}}
    python = str(Path(os.environ.get("JOB_SEARCH_PYTHON", str(Path.home() / "default/.venv/bin/python"))).expanduser())
    environment.update({"JOB_SEARCH_JOB_DIR": str(inputs), "JOB_SEARCH_BROWSER_DIR": str(inputs),
        "JOB_SEARCH_SCRIPT_PATH": str(inputs / scanner_name), "JOB_SEARCH_PROFILE_PATH": str(inputs / "candidate_profile.json"),
        "JOB_SEARCH_CV_PATH": str(inputs / "candidate_cv.pdf"), "JOB_SEARCH_PYTHON": python,
        "JOB_SEARCH_RUN_DIR": str(directory), "JOB_SEARCH_STATE_DIR": str(STATE_ROOT),
        "JOB_SEARCH_PROFILE_NAMESPACE": PROFILE_NAMESPACE,
        "JOB_SEARCH_EVIDENCE_CACHE_DIR": str(STATE_ROOT / "evidence"),
        "JOB_SEARCH_PUBLIC_REPORT_DIR": str(public_report_root() / directory.parent.name),
        "JOB_SEARCH_LOCK_PATH": str(STATE_ROOT / ".job_scan.lock"),
        "JOB_SEARCH_LATEST_PATH": str(STATE_ROOT / "latest_run_dir.txt"),
        "JOB_SEARCH_PREFLIGHT_ONLY": "1" if preflight_only else "0"})
    specification = {"Label": label, "ProgramArguments": ["/usr/bin/caffeinate", "-i", python, str(inputs / "job_scan_control.py"), "worker"],
        "EnvironmentVariables": environment, "WorkingDirectory": str(inputs), "RunAtLoad": True,
        "KeepAlive": False, "ExitTimeOut": 20, "Umask": 0o077,
        "StandardOutPath": str(directory / "worker.stdout.log"), "StandardErrorPath": str(directory / "worker.stderr.log")}
    specification_path = directory / "worker.plist"
    descriptor = os.open(specification_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    try:
        with os.fdopen(descriptor, "wb") as output:
            plistlib.dump(specification, output)
        result = launchctl("bootstrap", f"gui/{os.getuid()}", str(specification_path))
        if result.returncode:
            raise RuntimeError(f"Worker launch failed: {result.stderr.strip()}")
    finally:
        specification_path.unlink(missing_ok=True)


def startup_failure(directory, reason):
    state = read_json(directory / "scan_state.json")
    if not state:
        atomic_json(directory / "scan_state.json", {"status": "failed", "phase": "startup", "reason": safe_text(reason),
            "updated_at": datetime.now().isoformat(timespec="seconds"), "searches_done": [], "fallbacks_done": [], "details_done": []})
        atomic_text(directory / "summary.txt", "# Job Scan Summary\nRun status: failed\nStage: startup\n" + safe_text(reason) + "\nNo search completed; this is not a zero-jobs result.\n")


def start(fresh=False, resume=None):
    print("STARTING: scanner is not ready yet; a launcher process ID is not confirmation.", flush=True)
    info = service_info()
    if info and info["pid"]:
        record = read_json(RECORD_PATH)
        if not record.get("run_dir"):
            raise RuntimeError("A worker exists but its run record is missing. No duplicate was started; inspect --status.")
        directory = Path(record["run_dir"])
        existing = read_json(directory / "scan_state.json")
        print("A worker already exists; no duplicate was started.")
        if existing.get("status") == "running" and process_is_alive(existing.get("pid")):
            print("SCAN_READY: existing Python scanner checkpoint is live.")
        else:
            print("Worker readiness is not confirmed yet; check --status rather than assuming it started.")
        show_status()
        return directory
    if scan_is_locked():
        raise RuntimeError("A foreground scan already owns the lock. Do not start a second scan.")
    if info:
        result = launchctl("bootout", "--wait", TARGET)
        if result.returncode:
            raise RuntimeError(f"Cannot clear the finished worker: {result.stderr.strip()}")
    directory = choose_run(fresh, resume)
    previous_pid = read_json(directory / "scan_state.json").get("pid")
    display = publish_run(directory)
    try:
        bootstrap(directory, LABEL)
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            info = service_info()
            startup = read_json(directory / "startup.json")
            state = read_json(directory / "scan_state.json")
            if startup.get("status") == "failed":
                raise RuntimeError(startup.get("reason", "Worker preflight failed"))
            if state.get("status") == "failed":
                raise RuntimeError(state.get("reason", "Scanner initialization failed"))
            ready = startup.get("status") == "ready" and state.get("pid") and state["pid"] != previous_pid
            if state.get("status") == "running":
                ready = ready and process_is_alive(state["pid"]) and scan_is_locked()
            if ready and state.get("status") in {"running", "completed", "completed_with_gaps"}:
                if info and (info["pid"] or info["exit_code"] == 0):
                    print("SCAN_READY: Python scanner initialized and wrote its checkpoint.")
                    print(f"Live Desktop reports: {display}")
                    print(f"Private background runtime: {directory}")
                    show_status()
                    return directory
            if info and not info["pid"] and info["exit_code"] is not None:
                raise RuntimeError(error_tail(directory))
            time.sleep(0.15)
        raise RuntimeError("Worker did not confirm readiness within 10 seconds; it was stopped, not left untracked.")
    except Exception as error:
        launchctl("bootout", "--wait", TARGET)
        startup_failure(directory, str(error))
        raise


def stop():
    info = service_info()
    if not info or not info["pid"]:
        print("No active managed scan to stop.")
        show_status()
        return
    result = launchctl("bootout", "--wait", TARGET)
    if result.returncode:
        raise RuntimeError(f"Worker stop failed: {result.stderr.strip()}")
    print("Managed scanner stopped; saved checkpoints and reports are retained.")
    show_status()


def check_runtime():
    directory = Path(tempfile.mkdtemp(prefix="check_", dir=STATE_ROOT))
    label = LABEL + ".check." + directory.name.split("_")[-1]
    target = f"gui/{os.getuid()}/{label}"
    try:
        bootstrap(directory, label, preflight_only=True)
        deadline = time.monotonic() + 25
        while time.monotonic() < deadline:
            startup = read_json(directory / "startup.json")
            info = service_info(target)
            if startup.get("status") == "checked":
                print("PREFLIGHT_PASSED: " + startup["message"])
                print(f"Diagnostic folder: {directory}")
                return
            if startup.get("status") == "failed" or (info and not info["pid"] and info["exit_code"] not in {None, 0}):
                raise RuntimeError(startup.get("reason") or error_tail(directory))
            time.sleep(0.2)
        raise RuntimeError(f"Background preflight did not finish. Check {directory}")
    finally:
        launchctl("bootout", "--wait", target)


def open_progress(directory):
    command_path = STATE_ROOT / "Show Job Scan Progress.command"
    python = os.environ.get("JOB_SEARCH_PYTHON", str(Path.home() / "default/.venv/bin/python"))
    helper = Path(__file__).resolve()
    command = ["/usr/bin/env", f"JOB_SEARCH_JOB_DIR={JOB_DIR}", f"JOB_SEARCH_STATE_DIR={STATE_ROOT}",
               f"JOB_SEARCH_PROFILE_PATH={PROFILE_PATH}", f"JOB_SEARCH_PROFILE_NAMESPACE={PROFILE_NAMESPACE}", python, str(helper), "watch"]
    atomic_text(command_path, "#!/bin/zsh\nexec " + shlex.join(command) + "\n")
    command_path.chmod(0o700)
    result = subprocess.run(["/usr/bin/open", "-a", "Terminal", str(command_path)], capture_output=True, text=True, timeout=10)
    if result.returncode:
        print("WARNING: Could not open the progress window. Run the launcher with --watch. " + safe_text(result.stderr), file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description="Permission-safe one-shot macOS scanner and live progress.")
    parser.add_argument("action", choices=("start", "prepare", "status", "status-json", "stop", "watch", "check", "worker", "lock-path", "report-root", "latest-path", "cache-path"))
    selection = parser.add_mutually_exclusive_group()
    selection.add_argument("--fresh", action="store_true")
    selection.add_argument("--resume")
    parser.add_argument("--watch", action="store_true")
    parser.add_argument("--show-progress", action="store_true")
    arguments = parser.parse_args()
    if arguments.action == "worker":
        return worker()
    if arguments.action == "status-json":
        try:
            print(json.dumps(status_snapshot(), default=str))
            return 0
        except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as error:
            print(f"SCAN_COMMAND_FAILED: {error}", file=sys.stderr)
            return 1
    if arguments.action in {"report-root", "latest-path", "cache-path"}:
        paths = {"report-root": public_report_root(), "latest-path": record_directory() / "latest_run_dir.txt", "cache-path": STATE_ROOT / "evidence"}
        print(paths[arguments.action])
        return 0
    if arguments.action not in {"start", "prepare"} and (arguments.fresh or arguments.resume or arguments.watch or arguments.show_progress):
        parser.error("Selection and progress-start options apply only to start")
    try:
        if arguments.action in {"status", "watch"}:
            if arguments.action == "watch":
                watch()
            else:
                show_status()
        else:
            prepare_state_root()
            if arguments.action == "lock-path":
                if scan_is_locked():
                    raise RuntimeError("Another scanner holds the lock; do not start a duplicate.")
                print(STATE_ROOT / ".job_scan.lock")
                return 0
            JOB_DIR.mkdir(parents=True, exist_ok=True)
            with (STATE_ROOT / ".job_scan_control.lock").open("a+") as lock:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                if arguments.action == "start":
                    directory = start(arguments.fresh, arguments.resume)
                elif arguments.action == "prepare":
                    if scan_is_locked():
                        raise RuntimeError("Another scanner holds the lock; do not start a duplicate.")
                    directory = choose_run(arguments.fresh, arguments.resume)
                    publish_run(directory)
                    print(directory)
                elif arguments.action == "check":
                    check_runtime()
                else:
                    stop()
            if arguments.action == "start":
                if arguments.show_progress:
                    open_progress(directory)
                if arguments.watch:
                    watch()
        return 0
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as error:
        print(f"SCAN_COMMAND_FAILED: {error}", file=sys.stderr, flush=True)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
