#!/bin/zsh
set -u
setopt NO_BG_NICE

JOB_DIR="${JOB_SEARCH_JOB_DIR:-$HOME/Desktop/Job_Search}"
CORE_SCRIPT="$JOB_DIR/run_browser_use_job_scan.core.sh"
WEEK_DATE="$(date +%Y-%m-%d)"
DAY_DIR="$JOB_DIR/weekly_reports/$WEEK_DATE"
RUN_DIR=""
CHILD_PID=""
FINISHED_ONCE=0
FRESH=0
MODE="foreground"
WATCH=0
SHOW_PROGRESS=0
EXPLICIT_BACKGROUND=0
if [ "${OPENCLAW_SHELL:-}" = "exec" ]; then MODE="start"; SHOW_PROGRESS=1; fi

while [ "$#" -gt 0 ]; do
  case "$1" in
    --background) MODE="start"; EXPLICIT_BACKGROUND=1; shift ;;
    --foreground) MODE="foreground"; shift ;;
    --status) MODE="status"; shift ;;
    --status-json) MODE="status-json"; shift ;;
    --stop) MODE="stop"; shift ;;
    --check) MODE="check"; shift ;;
    --watch) WATCH=1; shift ;;
    --show-progress) SHOW_PROGRESS=1; shift ;;
    --no-progress-window) SHOW_PROGRESS=0; shift ;;
    --fresh) FRESH=1; shift ;;
    --profile)
      if [ "$#" -lt 2 ]; then echo "ERROR: --profile requires a JSON path."; exit 2; fi
      export JOB_SEARCH_PROFILE_PATH="$2"
      shift 2
      ;;
    --resume)
      if [ "$#" -lt 2 ]; then
        echo "ERROR: --resume requires a saved run folder."
        exit 2
      fi
      RUN_DIR="$2"
      shift 2
      ;;
    --help)
      echo "Usage: run_browser_use_job_scan.sh [--profile PROFILE.json] [--background | --foreground | --status | --stop | --check] [--fresh | --resume RUN_FOLDER] [--watch | --show-progress | --no-progress-window]"
      echo "Automatically resumes today's latest unfinished checkpoint when available."
      echo "Terminal default: foreground with live logs. OpenClaw exec default: independent macOS worker."
      echo "--background returns after scanner readiness. --watch shows live stage bars; --show-progress opens them in Terminal."
      echo "OpenClaw starts open a progress window by default; --no-progress-window keeps scheduled runs quiet."
      echo "--check verifies background access to staged code, CV, and a local browser without searching or calling a model."
      exit 0
      ;;
    *) echo "ERROR: Unknown option: $1"; exit 2 ;;
  esac
done

if [ "$FRESH" -eq 1 ] && [ -n "$RUN_DIR" ]; then
  echo "ERROR: Choose --fresh or --resume, not both."
  exit 2
fi

if [ "$WATCH" -eq 1 ] && [ "$EXPLICIT_BACKGROUND" -eq 0 ]; then MODE="watch"; WATCH=0; fi
if [ "$MODE" != "foreground" ]; then
  PYTHON="${JOB_SEARCH_PYTHON:-$HOME/default/.venv/bin/python}"
  CONTROL_ARGS=("$MODE")
  if [ "$FRESH" -eq 1 ]; then CONTROL_ARGS+=(--fresh); fi
  if [ -n "$RUN_DIR" ]; then CONTROL_ARGS+=(--resume "$RUN_DIR"); fi
  if [ "$MODE" = "start" ]; then
    if [ "$WATCH" -eq 1 ]; then CONTROL_ARGS+=(--watch); fi
    if [ "$SHOW_PROGRESS" -eq 1 ]; then CONTROL_ARGS+=(--show-progress); fi
  fi
  export JOB_SEARCH_JOB_DIR="$JOB_DIR"
  exec "$PYTHON" "$JOB_DIR/job_scan_control.py" "${CONTROL_ARGS[@]}"
fi

export JOB_SEARCH_JOB_DIR="$JOB_DIR"
PYTHON="${JOB_SEARCH_PYTHON:-$HOME/default/.venv/bin/python}"
PREPARE_ARGS=(prepare)
if [ "$FRESH" -eq 1 ]; then PREPARE_ARGS+=(--fresh); fi
if [ -n "$RUN_DIR" ]; then PREPARE_ARGS+=(--resume "$RUN_DIR"); fi
RUN_DIR="$("$PYTHON" "$JOB_DIR/job_scan_control.py" "${PREPARE_ARGS[@]}")" || exit 1
export JOB_SEARCH_RUN_DIR="$RUN_DIR"
export JOB_SEARCH_PUBLIC_REPORT_DIR="$("$PYTHON" "$JOB_DIR/job_scan_control.py" report-root)/$(basename "$(dirname "$RUN_DIR")")"
export JOB_SEARCH_EVIDENCE_CACHE_DIR="$("$PYTHON" "$JOB_DIR/job_scan_control.py" cache-path)"
JOB_SEARCH_LOCK_PATH="$("$PYTHON" "$JOB_DIR/job_scan_control.py" lock-path)" || exit 1
export JOB_SEARCH_LOCK_PATH
export JOB_SEARCH_LATEST_PATH="$("$PYTHON" "$JOB_DIR/job_scan_control.py" latest-path)"

finish() {
  local exit_code="$1"
  if [ "$FINISHED_ONCE" -eq 1 ]; then return; fi
  FINISHED_ONCE=1
  if [ ! -f "$RUN_DIR/scan_state.json" ]; then
    {
      echo "# Job Scan Summary"
      echo
      echo "Run did not complete (exit $exit_code)."
      echo "No current-run report was produced; this does not establish that no jobs exist."
      echo "Check: $RUN_DIR/job_scan.log"
    } > "$RUN_DIR/summary.txt"
  fi
  echo
  echo "=== Final Job Scan Summary for Chatbox ==="
  cat "$RUN_DIR/summary.txt"
  echo
  echo "Outputs saved to: $JOB_SEARCH_PUBLIC_REPORT_DIR"
  echo "Scanner exit status: $exit_code"
}

on_exit() {
  local exit_code="$?"
  trap - EXIT
  finish "$exit_code"
  exit "$exit_code"
}

on_interrupt() {
  local exit_code="$1"
  trap '' INT TERM HUP
  if [ -n "$CHILD_PID" ]; then
    kill -TERM "$CHILD_PID" 2>/dev/null || true
    wait "$CHILD_PID" 2>/dev/null || true
  fi
  finish "$exit_code"
  exit "$exit_code"
}

trap on_exit EXIT
trap 'on_interrupt 130' INT
trap 'on_interrupt 143' TERM
trap 'on_interrupt 129' HUP

echo "=== Browser job scan started: $(date) ==="
echo "Run folder: $RUN_DIR"
echo "Stages: source discovery, fallback discovery, vacancy analysis, final reports."
echo "Foreground mode: keep this Terminal open. OpenClaw uses a separate one-shot macOS worker."

if [ ! -x "$CORE_SCRIPT" ]; then
  echo "ERROR: Core script missing or not executable: $CORE_SCRIPT"
  exit 127
fi

"$CORE_SCRIPT" &
CHILD_PID="$!"
wait "$CHILD_PID"
CORE_EXIT_CODE="$?"
CHILD_PID=""
exit "$CORE_EXIT_CODE"
