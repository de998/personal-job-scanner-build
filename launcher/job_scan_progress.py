from datetime import datetime
import re
import shutil


def safe_text(value):
    return re.sub(r"[\x00-\x1f\x7f-\x9f]", " ", str(value))


def stage_bar(label, completed, total, width=20):
    completed = max(0, int(completed or 0))
    total = max(0, int(total or 0))
    if not total:
        return f"{label:<11} [{'?' * width}] pending"
    fraction = min(1, completed / total)
    filled = int(fraction * width)
    return f"{label:<11} [{'#' * filled}{'-' * (width - filled)}] {completed}/{total} {fraction:.0%}"


def render_progress_line(state, columns=None):
    columns = columns or shutil.get_terminal_size((80, 25)).columns
    limit = max(0, columns - 1)
    stages = {
        "discovery": ("Sources", "searches_done", "search_total"),
        "source_discovery": ("Sources", "searches_done", "search_total"),
        "fallback_discovery": ("Fallbacks", "fallbacks_done", "fallback_total"),
        "vacancy_analysis": ("Vacancies", "details_done", "detail_total"),
    }
    label, completed_key, total_key = stages.get(state.get("phase"), (
        "CV" if state.get("phase") == "cv" else "Preparing", "", ""))
    completed = len(state.get(completed_key, []))
    total = max(0, int(state.get(total_key, 0) or 0))
    if state.get("status") in {"completed", "completed_with_gaps"} or state.get("phase") == "finished":
        label, completed, total = "Reports", 0, 0
    footer = f" | Jobs {safe_text(state.get('matching_jobs_count', 0))} | Issues {len(state.get('failures', []))}"
    fixed = stage_bar(label, completed, total, width=1)
    width = max(1, min(20, limit - len(fixed) + 1 - len(footer)))
    return (stage_bar(label, completed, total, width) + footer)[:limit]


def render_progress(state, active, directory, startup=None, columns=None):
    columns = columns or shutil.get_terminal_size((100, 25)).columns
    width = max(8, min(24, columns - 37))
    status = state.get("status", "starting" if active else "not_started")
    if active and status in {"completed", "completed_with_gaps"}:
        status = "finalizing reports"
    if not active and status == "running":
        status = "interrupted — worker is no longer running"
    if not active and startup and startup.get("status") == "failed":
        status = "failed before scanning"
    lines = ["JOB SCANNER — LIVE PROGRESS", f"Status: {status}", f"Stage: {state.get('phase', 'startup')}"]
    for label, completed, total in (
        ("Sources", "searches_done", "search_total"),
        ("Fallbacks", "fallbacks_done", "fallback_total"),
        ("Vacancies", "details_done", "detail_total"),
    ):
        lines.append(stage_bar(label, len(state.get(completed, [])), state.get(total, 0), width))
    lines.append("Separate task percentages; includes skipped tasks, not job matches.")
    lines.append(f"Saved matches: {state.get('matching_jobs_count', 'unknown')} | Reported issues: {len(state.get('failures', []))}")
    preparing = "Reading CV and building search profile" if state.get("phase") == "cv" else "Preparing inputs"
    lines.append(f"Current: {state.get('current_item', preparing if active else '—')}")
    if state.get("updated_at"):
        try:
            age = max(0, int((datetime.now() - datetime.fromisoformat(state["updated_at"])).total_seconds()))
            lines.append(f"Last checkpoint: {age}s ago | Active work: {state.get('active_seconds', 0) / 60:.1f} min")
        except (ValueError, TypeError):
            lines.append(f"Last checkpoint: {state['updated_at']}")
    reason = state.get("reason") or (startup or {}).get("reason")
    if reason:
        lines.append(f"Reason: {reason}")
    if directory:
        lines.append(f"Reports: {directory}")
    lines.append("Ctrl+C closes this monitor only. Use --stop to stop the scan.")
    return "\n".join(safe_text(line)[:max(20, columns - 1)] for line in lines)
