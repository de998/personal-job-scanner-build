#!/usr/bin/env python3

import csv
import json
import sys
from pathlib import Path
from collections import Counter

if len(sys.argv) < 2:
    print("Usage: summarize_latest_csv.py /path/to/jobs.csv")
    sys.exit(1)

csv_path = Path(sys.argv[1]).resolve()

if not csv_path.exists():
    print(f"ERROR: CSV not found: {csv_path}")
    sys.exit(1)

rows = []

with csv_path.open("r", encoding="utf-8-sig", newline="") as f:
    reader = csv.DictReader(f)
    fieldnames = reader.fieldnames or []
    for row in reader:
        rows.append(row)

print(f"# Job Scan Summary")
print()
state_path = csv_path.parent / "scan_state.json"
run_state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
run_status = run_state.get("status", "unknown")
print(f"Run status: {run_status}")
print(f"Stage: {run_state.get('phase', 'unknown')}")
if run_state:
    print(f"Source pages processed: {len(run_state.get('searches_done', []))}/{run_state.get('search_total', 0)}")
    print(f"Fallback pages processed: {len(run_state.get('fallbacks_done', []))}/{run_state.get('fallback_total', 0)}")
    print(f"Vacancies reviewed: {len(run_state.get('details_done', []))}/{run_state.get('detail_total', 0)}")
    print(f"Source/verification issues: {len(run_state.get('failures', []))}")
    print(f"Pages skipped after search-engine failures/no usable links: {len(run_state.get('skipped_pages', []))}")
    if run_state.get("reason"):
        print(f"Stop reason: {run_state['reason']}")
    print(f"Active scan time: {run_state.get('active_seconds', 0) / 60:.1f} minutes")
    for label, metric in run_state.get("timings", {}).items():
        print(f"{label}: {metric['calls']} calls, {metric['seconds'] / 60:.1f} minutes")
    if run_state.get("host_skips"):
        print(f"Detail tasks skipped after repeated host failures: {run_state['host_skips']}")
if run_status not in {"completed", "completed_with_gaps"}:
    print("Partial results only. The scan has not been confirmed complete.")
elif run_status == "completed_with_gaps":
    print("Search finished with source/verification failures; coverage was incomplete.")
print()
print(f"CSV file: {csv_path}")
print(f"Total rows: {len(rows)}")
print(f"Major-related remote roles for review: {sum(row.get('opportunity_track') == 'remote' for row in rows)}")
print()

if not rows:
    if run_status in {"completed", "completed_with_gaps"}:
        print("No matching verified vacancies were retained from the pages successfully checked.")
    else:
        print("No matching jobs saved yet. This does not establish that no suitable jobs exist.")
    sys.exit(0)

def pick_field(possible_names):
    lower_map = {name.lower().strip(): name for name in fieldnames}
    for name in possible_names:
        key = name.lower().strip()
        if key in lower_map:
            return lower_map[key]
    return None

title_field = pick_field(["title", "job_title", "Job Title", "position", "role"])
company_field = pick_field(["company", "Company", "employer"])
location_field = pick_field(["location", "Location", "city", "country"])
url_field = pick_field(["url", "link", "job_url", "apply_url", "source_url"])
date_field = pick_field(["date", "posted_date", "created_at", "scraped_at"])
fast_offer_field = pick_field(["fast_offer_score"])
recommendation_field = pick_field(["recommendation"])
visa_evidence_field = pick_field(["visa_evidence"])
reasons_field = pick_field(["decision_reasons"])
bucket_field = pick_field(["result_bucket"])
visa_priority_field = pick_field(["sponsorship_priority"])
start_timing_field = pick_field(["posting_start_timing"])
link_verified_field = pick_field(["direct_link_verified"])
link_reason_field = pick_field(["link_verification_reason"])
track_field = pick_field(["opportunity_track"])

print("## Detected CSV columns")
print()
print(", ".join(fieldnames))
print()

if company_field:
    print("## Top companies")
    print()
    for company, count in Counter(row.get(company_field, "").strip() or "Unknown" for row in rows).most_common(10):
        print(f"- {company}: {count}")
    print()

if location_field:
    print("## Top locations")
    print()
    for location, count in Counter(row.get(location_field, "").strip() or "Unknown" for row in rows).most_common(10):
        print(f"- {location}: {count}")
    print()

print("## Jobs")
print()

for i, row in enumerate(rows[:50], start=1):
    title = row.get(title_field, "").strip() if title_field else ""
    company = row.get(company_field, "").strip() if company_field else ""
    location = row.get(location_field, "").strip() if location_field else ""
    url = row.get(url_field, "").strip() if url_field else ""
    date = row.get(date_field, "").strip() if date_field else ""

    line = f"{i}. "
    if title:
        line += title
    else:
        line += "Untitled role"

    details = []
    if company:
        details.append(company)
    if location:
        details.append(location)
    if date:
        details.append(date)

    if details:
        line += " — " + " | ".join(details)

    if row.get("opportunity_track") == "remote":
        line += f" | CV-fit score: {row.get('fit_score', '').strip() or 'unknown'}"
    elif fast_offer_field:
        line += f" | fast-offer score: {row.get(fast_offer_field, '').strip() or 'unknown'}"
    if track_field:
        line += f" | track: {row.get(track_field, '').strip() or 'unknown'}"
    if visa_priority_field:
        line += f" | sponsorship priority: {row.get(visa_priority_field, '').strip() or 'unknown'}"
    if bucket_field:
        line += f" | bucket: {row.get(bucket_field, '').strip() or 'unknown'}"
    if start_timing_field:
        line += f" | posting start: {row.get(start_timing_field, '').strip() or 'not stated'}"
    if recommendation_field:
        line += f" | recommendation: {row.get(recommendation_field, '').strip() or 'review'}"

    print(line)

    if url:
        print(f"   {url}")
    if visa_evidence_field and row.get(visa_evidence_field, "").strip():
        print(f"   Visa evidence: {row[visa_evidence_field].strip()}")
    if row.get("opportunity_track") == "remote":
        print(f"   Work locations: {row.get('remote_location_status', 'unknown')} | {row.get('remote_location_evidence', 'unknown')}")
        print(f"   Engagement: {row.get('employment_type', 'unknown')} | {row.get('employment_type_evidence', 'unknown')}")
        print(f"   Degree connection: {row.get('degree_relation', 'unknown')}")
        print(f"   Work-rights evidence: {row.get('work_authorization_evidence', 'unknown')}")
        print(f"   Review: {row.get('remote_review_reason', 'Eligibility requires review')}")
    if reasons_field and row.get(reasons_field, "").strip():
        print(f"   Why: {row[reasons_field].strip()}")
    if link_verified_field:
        verified = row.get(link_verified_field, "").strip().lower()
        link_reason = row.get(link_reason_field, "").strip() if link_reason_field else ""
        print(f"   Direct vacancy link: {'verified' if verified == 'true' else 'not verified'}{': ' + link_reason if link_reason else ''}")

print()

if len(rows) > 50:
    print(f"...and {len(rows) - 50} more rows.")
