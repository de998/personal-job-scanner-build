#!/usr/bin/env bash
set -uo pipefail

BROWSER_USE_DIR="${JOB_SEARCH_BROWSER_DIR:-$HOME/default}"
JOB_DIR="${JOB_SEARCH_JOB_DIR:-$HOME/Desktop/Job_Search}"
BROWSER_USE_PYTHON="${JOB_SEARCH_PYTHON:-$BROWSER_USE_DIR/.venv/bin/python}"
BROWSER_USE_SCRIPT="${JOB_SEARCH_SCRIPT_PATH:-$BROWSER_USE_DIR/vw_job_scan.py}"
if [ -z "${JOB_SEARCH_RUN_DIR:-}" ]; then
  echo "ERROR: Start with run_browser_use_job_scan.sh to prepare the private run and dated reports."
  exit 2
fi
RUN_DIR="$JOB_SEARCH_RUN_DIR"
export JOB_SEARCH_RUN_DIR JOB_SEARCH_JOB_DIR="$JOB_DIR"
export JOB_SEARCH_LOCK_PATH="${JOB_SEARCH_LOCK_PATH:-$JOB_DIR/.job_scan.lock}"
export JOB_SEARCH_LATEST_PATH="${JOB_SEARCH_LATEST_PATH:-$JOB_DIR/latest_run_dir.txt}"
mkdir -p "$RUN_DIR" || exit 1
LOG_FILE="$RUN_DIR/job_scan.log"
exec > >(tee -a "$LOG_FILE") 2>&1

echo "=== Scanner worker started: $(date) ==="
echo "Run folder: $RUN_DIR"

if [ ! -x "$BROWSER_USE_PYTHON" ] || [ ! -f "$BROWSER_USE_SCRIPT" ]; then
  echo "ERROR: Missing scanner or Python: $BROWSER_USE_SCRIPT | $BROWSER_USE_PYTHON"
  exit 1
fi
cd "$BROWSER_USE_DIR" || exit 1

SCANNER_PID=""
INTERRUPTED_CODE=0
on_interrupt() {
  INTERRUPTED_CODE="$1"
  trap '' INT TERM HUP
  if [ -n "$SCANNER_PID" ]; then
    kill -TERM "$SCANNER_PID" 2>/dev/null || true
    wait "$SCANNER_PID" 2>/dev/null || true
  fi
}
trap 'on_interrupt 130' INT
trap 'on_interrupt 143' TERM
trap 'on_interrupt 129' HUP

"$BROWSER_USE_PYTHON" -u "$BROWSER_USE_SCRIPT" &
SCANNER_PID="$!"
wait "$SCANNER_PID"
SCAN_EXIT_CODE="$?"
SCANNER_PID=""
if [ "$INTERRUPTED_CODE" -ne 0 ]; then SCAN_EXIT_CODE="$INTERRUPTED_CODE"; fi
if [ "$SCAN_EXIT_CODE" -eq 75 ]; then exit 75; fi

if [ "$SCAN_EXIT_CODE" -eq 0 ] && { [ ! -f "$RUN_DIR/report.xlsx" ] || [ ! -f "$RUN_DIR/summary.txt" ] || [ ! -f "$RUN_DIR/scan_state.json" ]; }; then
  echo "ERROR: The scanner exited without its report.xlsx, summary.txt, or completion checkpoint."
  SCAN_EXIT_CODE=1
fi
if [ "$SCAN_EXIT_CODE" -eq 0 ] && ! "$BROWSER_USE_PYTHON" -c 'import json,sys; sys.exit(bool(json.load(open(sys.argv[1])).get("workbook_export_error")))' "$RUN_DIR/scan_state.json"; then
  echo "ERROR: Workbook export did not finish successfully; check summary.txt. Checkpoints are retained."
  SCAN_EXIT_CODE=1
fi

echo "=== Scanner worker stopped: $(date); exit $SCAN_EXIT_CODE ==="
if [ "$SCAN_EXIT_CODE" -eq 0 ] && [ "${JOB_SEARCH_NOTIFY:-1}" = "1" ] && command -v osascript >/dev/null 2>&1; then
  osascript -e 'display notification "Job scan finished. Check the latest run folder." with title "OpenClaw Job Scan"' >/dev/null 2>&1 || true
fi
exit "$SCAN_EXIT_CODE"
