import hashlib
import json
import os
import shutil
import signal
import subprocess
import time
import zipfile
from datetime import datetime
from pathlib import Path
from urllib.parse import urlparse

import fcntl


REPORT_FIELDS = (
    "profile_id", "candidate_name", "cv_sha256", "eligibility_basis",
    "sponsorship_priority", "result_bucket", "fit_score", "visa_sponsorship_likelihood",
    "role_track_match", "experience_level", "source", "country", "search_region",
    "country_priority", "role_track", "search_query", "search_url", "search_snippet",
    "direct_link_verified", "link_verification_reason", "page_status", "title", "url",
    "keyword_score", "visa_keyword_score", "key_skills", "language_requirements",
    "language_evidence", "job_location_evidence", "start_timing_evidence",
    "posting_start_timing", "visa_processing_time", "fit_summary", "red_flags",
    "fast_offer_score", "recommendation", "visa_evidence", "decision_reasons",
    "cv_profile_source", "cv_profile_status", "raw_excerpt",
    "opportunity_track", "work_mode", "work_mode_evidence", "employment_type",
    "employment_type_evidence", "remote_location_status", "remote_location_evidence",
    "remote_target_countries", "work_authorization_evidence", "remote_review_reason",
    "degree_relation",
    "application_url", "verification_method", "model_decision_reasons",
    "review_band", "matched_languages", "language_match_type", "language_match_evidence", "qualification_gaps",
)


def input_fingerprint(profile, cv_path, script_path):
    digest = hashlib.sha256(json.dumps(profile, sort_keys=True).encode())
    for path in (Path(cv_path).expanduser(), Path(script_path), Path(__file__),
                 Path(__file__).with_name("job_scan_workbook.mjs"), Path(__file__).with_name("job_scan_empty.xlsx"),
                 Path(__file__).with_name("job_scan_profiles.py"), Path(__file__).with_name("job_scan_sources.json")):
        digest.update(str(path.resolve()).encode())
        digest.update(path.read_bytes() if path.is_file() else b"missing")
    feeds = Path(__file__).with_name("job_scan_feeds.py")
    digest.update(feeds.read_bytes() if feeds.is_file() else b"missing feeds helper")
    return digest.hexdigest()


def atomic_json(path, value):
    temporary = path.with_name(path.name + ".tmp")
    with temporary.open("w", encoding="utf-8") as output:
        json.dump(value, output, ensure_ascii=False, indent=2)
        output.flush()
        os.fsync(output.fileno())
    temporary.replace(path)


def write_workbook(directory, jobs, fields, state):
    runtime = Path.home() / ".cache/codex-runtimes/codex-primary-runtime/dependencies/node"
    node = Path(os.environ.get("JOB_SEARCH_NODE", str(runtime / "bin/node"))).expanduser()
    modules = Path(os.environ.get("JOB_SEARCH_NODE_MODULES", str(runtime / "node_modules"))).expanduser()
    if not node.is_file() or not (modules / "@oai/artifact-tool").is_dir():
        raise RuntimeError("Workbook runtime missing. Set JOB_SEARCH_NODE and JOB_SEARCH_NODE_MODULES to a Node runtime with @oai/artifact-tool.")
    workspace = Path(directory) / ".workbook"
    workspace.mkdir(mode=0o700, exist_ok=True)
    builder = workspace / "job_scan_workbook.mjs"
    shutil.copyfile(Path(__file__).with_name(builder.name), builder)
    builder.chmod(0o600)
    module_link = workspace / "node_modules"
    if module_link.is_symlink() and module_link.resolve() != modules.resolve():
        module_link.unlink()
    if not module_link.exists():
        module_link.symlink_to(modules, target_is_directory=True)
    payload = workspace / "input.json"
    atomic_json(payload, {"jobs": jobs, "fields": fields, "status": state.get("status"),
                          "started_at": state.get("started_at")})
    payload.chmod(0o600)
    output = workspace / "report.xlsx"
    output.unlink(missing_ok=True)
    process = subprocess.Popen([str(node), str(builder), str(payload), str(output)],
                               cwd=workspace, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
    try:
        stdout, stderr = process.communicate(timeout=30)
        if process.returncode:
            raise RuntimeError("Workbook export failed: " + stderr.strip()[-1200:])
        with zipfile.ZipFile(output) as archive:
            if archive.testzip() or "xl/workbook.xml" not in archive.namelist():
                raise RuntimeError("Workbook export produced an invalid XLSX file.")
        output.chmod(0o600)
        output.replace(Path(directory) / "report.xlsx")
    finally:
        if process.poll() is None:
            process.terminate()
            try:
                process.communicate(timeout=3)
            except subprocess.TimeoutExpired:
                process.kill()
                process.communicate()


class ScanInterrupted(SystemExit):
    def __init__(self, signum):
        self.signum = signum
        super().__init__(128 + signum)


class ScanProgress:
    def __init__(self, directory, fingerprint):
        self.directory = Path(directory)
        self.path = self.directory / "checkpoint.json"
        self.fingerprint = fingerprint
        self.lock = None
        self.handlers = {}
        self.state = {}
        self.workbook_signature = None

    def __enter__(self):
        self.directory.mkdir(parents=True, exist_ok=True)
        lock_path = Path(os.environ.get("JOB_SEARCH_LOCK_PATH", str(self.directory / ".scan.lock")))
        self.lock = lock_path.open("a+")
        try:
            fcntl.flock(self.lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            if self.path.exists():
                self.state = json.loads(self.path.read_text(encoding="utf-8"))
                if self.state.get("fingerprint") != self.fingerprint:
                    raise RuntimeError("CV, preferences, or scanner changed. Start a fresh run with --fresh.")
                if self.state.get("status") in {"completed", "completed_with_gaps"}:
                    raise RuntimeError("This run already finished. Start a fresh run with --fresh.")
                print(f"Resuming saved progress: {self.directory}", flush=True)
            else:
                self.state = {
                    "fingerprint": self.fingerprint,
                    "timestamp": datetime.now().strftime("%Y-%m-%d_%H-%M-%S"),
                    "started_at": datetime.now().isoformat(timespec="seconds"),
                    "phase": "cv", "candidates": [], "jobs": [], "failures": [],
                    "fallback_queue": [], "searches_done": [], "fallbacks_done": [],
                    "details_done": [], "search_total": 0, "detail_total": 0,
                    "fallback_total": 0, "skipped_pages": [],
                }
            self.state.update(status="running", pid=os.getpid(), reason="")
            latest_path = os.environ.get("JOB_SEARCH_LATEST_PATH")
            if latest_path:
                Path(latest_path).write_text(str(self.directory) + "\n", encoding="utf-8")
            self.save()
            for signum in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
                self.handlers[signum] = signal.signal(signum, self._interrupt)
            return self
        except BaseException:
            self.lock.close()
            raise

    def _interrupt(self, signum, frame):
        for registered in self.handlers:
            signal.signal(registered, signal.SIG_IGN)
        raise ScanInterrupted(signum)

    def __exit__(self, exception_type, exception, traceback):
        try:
            if exception is None:
                self.state["status"] = "completed_with_gaps" if self.state["failures"] else "completed"
                self.state["phase"] = "finished"
                self.state["reason"] = ""
            elif isinstance(exception, (ScanInterrupted, KeyboardInterrupt)):
                self.state["status"] = "interrupted"
                self.state["reason"] = (
                    signal.Signals(exception.signum).name
                    if isinstance(exception, ScanInterrupted) else "KeyboardInterrupt"
                )
            else:
                self.state["status"] = "failed"
                self.state["reason"] = f"{type(exception).__name__}: {exception}"
            self.save()
            print(f"Run status: {self.state['status']}; saved progress: {self.directory}", flush=True)
        finally:
            for signum, handler in self.handlers.items():
                signal.signal(signum, handler)
            self.lock.close()

    def pending(self, items, completed_key, phase, key):
        completed = set(self.state[completed_key])
        self.state["phase"] = phase
        self.save()
        for item in items:
            identity = key(item)
            if identity in completed:
                continue
            self.state["current_item"] = identity
            self.state["current_item_started_at"] = datetime.now().isoformat(timespec="seconds")
            self.save()
            started = time.monotonic()
            try:
                yield item
            finally:
                self.state["active_seconds"] = self.state.get("active_seconds", 0) + time.monotonic() - started
            self.state[completed_key].append(identity)
            completed.add(identity)
            self.state.pop("current_item", None)
            self.state.pop("current_item_started_at", None)
            self.save()

    def measure(self, label, action, *arguments, **keywords):
        started = time.monotonic()
        try:
            return action(*arguments, **keywords)
        finally:
            metric = self.state.setdefault("timings", {}).setdefault(label, {"calls": 0, "seconds": 0})
            metric["calls"] += 1
            metric["seconds"] += time.monotonic() - started

    def save(self):
        self.state["matching_jobs_count"] = len(self.state.get("jobs", []))
        self.state["updated_at"] = datetime.now().isoformat(timespec="seconds")
        atomic_json(self.path, self.state)
        self.write_state()
        self.write_reports()
        atomic_json(self.path, self.state)
        self.write_state()

    def write_state(self):
        atomic_json(self.directory / "scan_state.json", {
            name: value for name, value in self.state.items()
            if name not in {"candidates", "jobs", "runtime_profile", "fallback_queue", "analyses"}
        })

    def write_reports(self):
        jobs = sorted(self.state["jobs"], key=lambda job: (
            {"urgent_start_sponsorship": 5, "confirmed_sponsorship": 4,
             "remote_review": 4, "support_mentioned": 3, "sponsorship_unknown": 2}.get(job.get("sponsorship_priority"), 0),
            {"apply_now": 4, "strict_visa": 3, "review_visa_unknown": 2,
             "remote_review": 3, "internship_review": 1}.get(job.get("result_bucket"), 0),
            job.get("fit_score", 0) if job.get("opportunity_track") == "remote" else job.get("fast_offer_score", 0),
            job.get("fit_score", 0),
            {"primary": 4, "secondary": 3, "conditional": 2, "low": 1}.get(job.get("country_priority"), 0),
            job.get("visa_keyword_score", 0), job.get("keyword_score", 0),
        ), reverse=True)
        signature = hashlib.sha256(json.dumps([jobs, self.state["status"]], sort_keys=True).encode()).hexdigest()
        if signature != self.workbook_signature:
            self.workbook_signature = signature
            try:
                write_workbook(self.directory, jobs, REPORT_FIELDS, self.state)
                self.state.pop("workbook_export_error", None)
            except Exception as error:
                message = f"Workbook export unavailable: {type(error).__name__}: {error}"
                self.state["workbook_export_error"] = message
                if message not in self.state["failures"]:
                    self.state["failures"].append(message)
                if self.state["status"] == "completed":
                    self.state["status"] = "completed_with_gaps"
                print(message, flush=True)
        public_directory = Path(os.environ.get("JOB_SEARCH_PUBLIC_REPORT_DIR", str(self.directory)))
        summary = [
            "# Job Scan Summary", "", f"Run status: {self.state['status']}",
            f"Candidate: {self.state.get('candidate_name', 'unknown')} | Profile: {self.state.get('profile_id', 'unknown')}",
            f"Run started: {self.state['started_at']}", f"Last updated: {self.state['updated_at']}",
            f"Stage: {self.state['phase']}",
            f"Source pages processed: {len(self.state['searches_done'])}/{self.state['search_total']}",
            f"Fallback pages processed: {len(self.state['fallbacks_done'])}/{self.state['fallback_total']}",
            f"Vacancies reviewed: {len(self.state['details_done'])}/{self.state['detail_total']}",
            f"Model-assessed vacancies: {len(self.state.get('analyses', {}))}/{self.state.get('model_review_limit', 90)}; detail tasks include failed/skipped attempts",
            f"Candidate links saved: {len(self.state['candidates'])}",
            f"Matching jobs saved: {len(jobs)}", f"Source/verification issues: {len(self.state['failures'])}",
            f"Major-related remote roles for review: {sum(job.get('opportunity_track') == 'remote' for job in jobs)}",
            f"Pages skipped after search-engine failures/no usable links: {len(self.state['skipped_pages'])}",
            f"Workbook file: {public_directory / 'report.xlsx'}", "",
        ]
        if self.state.get("workbook_export_error"):
            summary.extend([self.state["workbook_export_error"],
                            "The workbook may be an older snapshot. Jobs remain saved in the private checkpoint."])
        for label, bucket in (("Apply-now jobs", "apply_now"), ("Strict visa jobs", "strict_visa"),
                              ("Visa-unknown review", "review_visa_unknown"), ("Internship review", "internship_review"),
                              ("Remote review", "remote_review")):
            summary.append(f"{label}: {sum(job.get('result_bucket') == bucket for job in jobs)}")
        summary.append(f"Urgent-start sponsorship: {sum(job.get('sponsorship_priority') == 'urgent_start_sponsorship' for job in jobs)}")
        summary.append(f"Exploratory leads: {sum(job.get('review_band') == 'exploratory' for job in jobs)}; lower-scoring manual selections, not confirmed eligibility")
        outcomes = list(self.state.get("discovery_outcomes", {}).values())
        language_sources = [item for item in outcomes if item.get("language_search")]
        summary.append(f"Language-specific discovery: {len(language_sources)} successful page/API reads; {sum(item['candidate_links'] for item in language_sources)} candidate links before deduplication")
        summary.append("Empty/blocked sources do not establish that no suitable jobs exist. Language mentions do not prove professional qualification or work rights.")
        if self.state.get("reason"):
            summary.append(f"Stop reason: {self.state['reason']}")
        if self.state["status"] not in {"completed", "completed_with_gaps"}:
            summary.append("Partial results only. The scan has not completed; zero saved matches is not a completed no-results search.")
        elif not jobs:
            summary.append("No matching verified vacancies were retained from the pages successfully checked.")
        if self.state["status"] == "completed_with_gaps":
            summary.append("Search completed with source/verification failures; coverage was incomplete.")
        summary.append(f"Active scan time: {self.state.get('active_seconds', 0) / 60:.1f} minutes")
        for label, metric in self.state.get("timings", {}).items():
            summary.append(f"{label}: {metric['calls']} calls, {metric['seconds'] / 60:.1f} minutes")
        if self.state.get("host_skips"):
            summary.append(f"Detail tasks skipped after repeated host failures: {self.state['host_skips']}")
        if self.state["failures"]:
            summary.extend(["", "## Source / verification issues", *self.state["failures"], ""])
        for index, job in enumerate(jobs[:50], 1):
            summary.extend([
                f"{index}. {job.get('title', 'Untitled')} | {job.get('country', 'unknown')} | {job.get('sponsorship_priority', 'unknown')} | {job.get('result_bucket', 'unknown')}",
                f"   {job.get('url', '')}", f"   Visa evidence: {job.get('visa_evidence', 'unknown')}",
            ])
            if job.get("opportunity_track") == "remote":
                summary.extend([
                    f"   Remote work locations: {job.get('remote_location_status', 'unknown')} | {job.get('remote_location_evidence', 'unknown')}",
                    f"   Engagement: {job.get('employment_type', 'unknown')} | {job.get('remote_review_reason', '')}",
                ])
        temporary = self.directory / "summary.txt.tmp"
        temporary.write_text("\n".join(summary) + "\n", encoding="utf-8")
        temporary.replace(self.directory / "summary.txt")


class SearchEngineHealth:
    def __init__(self, failure_limit=3, empty_limit=6):
        self.failure_limit = failure_limit
        self.empty_limit = empty_limit
        self.counters = {}
        self.disabled = set()

    def allows(self, meta):
        key = (meta.get("search_engine_id", ""), meta.get("search_track", "relocation"))
        return key not in self.disabled

    def record(self, meta, count=0, failed=False):
        engine = meta.get("search_engine_id", "")
        if not engine:
            return ""
        key = (engine, meta.get("search_track", "relocation"))
        counters = self.counters.setdefault(key, {"failures": 0, "empty": 0})
        counters["failures"] = counters["failures"] + 1 if failed else 0
        counters["empty"] = counters["empty"] + 1 if not failed and count == 0 else 0
        if counters["failures"] >= self.failure_limit or counters["empty"] >= self.empty_limit:
            self.disabled.add(key)
            return f"Search engine {engine} ({key[1]}): skipping remaining queries this run after repeated failures or no usable links; continuing other configured sources."
        return ""


class HostHealth:
    def __init__(self, failure_limit=3):
        self.failure_limit = failure_limit
        self.failures = {}

    def allows(self, url):
        return self.failures.get(urlparse(url).hostname, 0) < self.failure_limit

    def record(self, url, failed):
        host = urlparse(url).hostname
        self.failures[host] = self.failures.get(host, 0) + 1 if failed else 0


def read_public_page(page, url, wait_ms, timeout_ms=20000):
    deadline = time.monotonic() + min(timeout_ms * 1.5, 30000) / 1000
    for attempt in range(2):
        try:
            remaining = max(1, int((deadline - time.monotonic()) * 1000))
            response = page.goto(url, wait_until="commit", timeout=min(timeout_ms, remaining))
            if response is not None and response.status >= 400:
                raise RuntimeError(f"HTTP {response.status}")
            remaining = max(1, int((deadline - time.monotonic()) * 1000))
            page.wait_for_timeout(min(wait_ms, remaining))
            remaining = max(1, int((deadline - time.monotonic()) * 1000))
            body = page.locator("body").inner_text(timeout=min(5000, remaining))
            return response, body
        except Exception as error:
            transient = any(term in str(error).lower() for term in (
                "timeout", "timed out", "err_connection_closed", "err_connection_reset",
                "err_http2_protocol_error", "http 502", "http 503", "http 504",
            ))
            if attempt or not transient or time.monotonic() >= deadline:
                raise
            print(f"Retrying one transient page failure: {url}", flush=True)
            page.wait_for_timeout(min(500, max(0, int((deadline - time.monotonic()) * 1000))))
