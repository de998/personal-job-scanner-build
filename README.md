# Personal Job Scanner Build

A personal job-search tool built around OpenClaw, an open-source AI agent. OpenClaw schedules and starts the scans; a Python scanner then searches public job boards and company career pages, an AI model compares each vacancy with your CV and preferences, and the results are saved as an Excel report. A native macOS control panel lets you manage profiles and run scans by hand.

I built it with AI assistance and my own coding knowledge, for my own job search. It is a working personal tool, not a polished product.

## How OpenClaw fits in
- OpenClaw runs the job on a schedule and calls the launcher script (`launcher/run_browser_use_job_scan.sh`). When the launcher sees OpenClaw's shell (`OPENCLAW_SHELL=exec`), it starts an independent background worker and opens a progress window, then sends a macOS notification when the scan finishes.
- The scanner, the profile system and the control panel are in this repository. OpenClaw itself is a separate project and is not included.
- You can also run everything without OpenClaw: use the control panel app, or run the launcher from Terminal (for example `--check`, `--status` or `--stop`). Only the scheduled, agent-driven runs need OpenClaw.

## What it does
- Searches a catalogue of about 30 public sources (remote-job boards, company career sites, regional job sites) plus search engines and any custom HTTPS sources you add
- Reads your CV (a text-readable PDF) and checks each vacancy against it, your declared languages, target countries and visa preferences
- Sorts results into categories such as "Apply Now" in an Excel workbook, with fit scores, cautions and links
- Supports several independent candidate profiles, each with its own settings, reports and API-key entry
- Runs the scan as a background worker that keeps checkpoints, shows live progress, and can be stopped safely

## Repository layout
```
app-controller/   C# Avalonia macOS control panel (source, build scripts, icon)
scanner/          Python scanner, profile validator, source catalogue, Excel exporter
launcher/         Shell launchers, worker control, progress display, PROFILE_GUIDE.md
```

See [`app-controller/README.md`](app-controller/README.md) for the control panel and [`launcher/PROFILE_GUIDE.md`](launcher/PROFILE_GUIDE.md) for the profile schema and safety rules.

## Requirements
- macOS on Apple Silicon (the build script targets `osx-arm64`; the app uses the macOS Keychain)
- .NET 10 SDK, to build the control panel
- Python 3.12 or newer and [uv](https://docs.astral.sh/uv/), for the scanner
- Node.js, for the Excel report export
- OpenClaw, if you want scheduled runs (optional)
- A model: a local or cloud [Ollama](https://ollama.com) model, or an API provider with your own key

## Setup
The code uses these default locations. Environment variables override them (`JOB_SEARCH_JOB_DIR`, `JOB_SEARCH_BROWSER_DIR`, `JOB_SEARCH_PYTHON`, `JOB_SEARCH_SCRIPT_PATH`, `JOB_SEARCH_PROFILE_PATH`).

```bash
# Scanner code and Python environment
mkdir -p ~/default && cp -R scanner/. ~/default/
cd ~/default && uv sync

# Launchers and per-candidate settings
mkdir -p ~/Desktop/Job_Search && cp -R launcher/. ~/Desktop/Job_Search/

# Control panel app (close the app first; installs a test build into ~/Applications)
cd app-controller && ./build-macos.command
```

Then open the app, choose **New candidate**, select your CV, add target countries and a model, and run **Check CV & runtime** before starting a scan. You can also use the launcher from Terminal, for example `~/Desktop/Job_Search/run_browser_use_job_scan.sh --check`.

## Privacy and safety
- No CVs, candidate profiles, API keys, scan reports or logs are included in this repository, and `.gitignore` keeps them out
- API keys are stored in the macOS Keychain, never in profile files
- Sending data to an API provider requires explicit consent in the app
- Results are review aids. Language matches, work-right declarations and visa likelihoods are not legal advice or a guarantee of eligibility, and the AI model can make mistakes

## Known limitations
- macOS only; the setup steps above follow the code's default paths and have not been verified on a fresh machine
- The Excel export (`scanner/job_scan_workbook.mjs`) imports `@oai/artifact-tool`, which is not listed in this repository's dependencies and has to be available to Node
- `scanner/uv.lock` does not list `playwright`, which the scanner imports; install it if it is missing (`uv pip install playwright`, then `playwright install chromium`)
- `job_scan_profiles.py` exists in both `scanner/` and `launcher/` and the two copies must stay identical
- Scheduling depends on a separately installed OpenClaw setup, which is not included here, so the job definitions and schedules themselves are not part of this repository
- No automated tests yet, and `scanner/vw_job_scan.py` is a single large file
- The scanner reads public web pages. Respect each site's terms of use and rate limits

## Status
Personal project, actively changed. Released under the MIT License. [LICENSE](LICENSE). All rights are reserved by default.
