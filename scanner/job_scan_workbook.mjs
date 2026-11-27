import fs from "node:fs/promises";
import path from "node:path";
import { SpreadsheetFile, Workbook } from "@oai/artifact-tool";

const [inputPath, outputPath, verificationDirectory] = process.argv.slice(2);
if (!inputPath || !outputPath) {
  throw new Error("Usage: job_scan_workbook.mjs INPUT_JSON OUTPUT_XLSX [VERIFICATION_DIRECTORY]");
}
const payload = JSON.parse(await fs.readFile(inputPath, "utf8"));
if (!Array.isArray(payload.jobs) || !Array.isArray(payload.fields)) {
  throw new Error("Workbook input must contain jobs and fields arrays.");
}
const labels = {
  title: "Job title", country: "Country", result_bucket: "Category", review_band: "Review Band",
  fit_score: "CV fit", matched_languages: "Matched Languages", visa_sponsorship_likelihood: "Visa Status",
  url: "Job URL", recommendation: "Action", red_flags: "Cautions", sponsorship_priority: "Sponsorship Priority",
  profile_id: "Profile_id", candidate_name: "Candidate Name", experience_level: "Experience_Level",
  source: "source", search_region: "search_region", country_priority: "country_priority", role_track: "role track",
  direct_link_verified: "direct_link_verified", keyword_score: "keyword_score", opportunity_track: "opportunity_track",
  work_mode: "work_mode", application_url: "application_url",
};
const fields = Object.keys(labels);
const groups = [
  ["All Jobs", () => true, "Category tabs overlap. This tab is the unduplicated total."],
  ["Apply Now", job => job.result_bucket === "apply_now", "Check the employer's current requirements before applying."],
  ["Visa Support", job => job.result_bucket === "strict_visa", "Visa-support wording is not a visa approval."],
  ["Visa Review", job => job.result_bucket === "review_visa_unknown", "Sponsorship is unconfirmed. Contact the employer."],
  ["Remote Review", job => job.result_bucket === "remote_review", "Verify permitted residence, work rights, engagement terms and time zone."],
  ["Internships", job => job.result_bucket === "internship_review", "Verify enrolment, graduate eligibility and visa requirements."],
  ["Urgent Sponsorship", job => job.sponsorship_priority === "urgent_start_sponsorship", "Posting urgency does not establish visa-processing time."],
];

function cellValue(value) {
  if (value === undefined || value === null) return null;
  if (typeof value === "number") return Number.isFinite(value) ? value : null;
  if (typeof value === "boolean") return value;
  const text = String(value).replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f]/g, "").slice(0, 32767);
  return /^[=+@]/.test(text) ? "'" + text : text;
}

const workbook = Workbook.create();
const manifest = {fields, sheets: {}};
for (const [index, [name, include, caution]] of groups.entries()) {
  const jobs = payload.jobs.filter(include);
  const sheet = workbook.worksheets.add(name);
  sheet.showGridLines = false;
  sheet.tabColor = index === 0 ? "#243B53" : "#627D98";
  const finalRow = Math.max(6, jobs.length + 6);
  const area = sheet.getRangeByIndexes(0, 0, finalRow, fields.length);
  area.format.font = {name: "Arial", size: 10, color: "#243B53"};
  area.format.verticalAlignment = "center";
  area.format.columnWidth = 34;
  sheet.getRange("A2").values = [[name]];
  sheet.getRange("A2").format.font = {name: "Arial", size: 14, bold: true, color: "#102A43"};
  sheet.getRange("A3").values = [[`Run: ${payload.status || "unknown"} | Started: ${payload.started_at || "not started"}`]];
  sheet.getRange("A4:B4").values = [["Jobs in this category", jobs.length]];
  sheet.getRange("B4").setNumberFormat("0");
  sheet.getRange("A5").values = [[jobs.length ? caution : "No retained jobs in this category for this run."]];
  sheet.getRange("A5").format.font = {name: "Arial", size: 10, color: "#526D82", italic: true};
  const header = sheet.getRangeByIndexes(5, 0, 1, fields.length);
  header.values = [fields.map(field => labels[field] || field)];
  if (jobs.length) {
    sheet.getRangeByIndexes(6, 0, jobs.length, fields.length).values = jobs.map(job => fields.map(field => cellValue(job[field])));
    const table = sheet.tables.add(sheet.getRangeByIndexes(5, 0, jobs.length + 1, fields.length), true, `JobCategory${index}`);
    table.showFilterButton = true;
  }
  header.format = {fill: "#243B53", font: {name: "Arial", size: 10, bold: true, color: "#FFFFFF"},
    horizontalAlignment: "center", verticalAlignment: "center", wrapText: true, rowHeight: 32};
  const widths = {title: 56, country: 20, result_bucket: 26, fit_score: 12, visa_sponsorship_likelihood: 26,
    review_band: 20, matched_languages: 24, language_match_type: 32, language_match_evidence: 60,
    qualification_gaps: 65, red_flags: 55,
    url: 60, recommendation: 16, sponsorship_priority: 28, raw_excerpt: 90, fit_summary: 65,
    job_location_evidence: 60, visa_evidence: 65, remote_location_evidence: 65, work_authorization_evidence: 65};
  for (const [column, field] of fields.entries()) {
    sheet.getRangeByIndexes(0, column, finalRow, 1).format.columnWidth = widths[field] || 36;
    if (jobs.length && ["fit_score", "fast_offer_score", "keyword_score", "visa_keyword_score"].includes(field)) {
      sheet.getRangeByIndexes(6, column, jobs.length, 1).setNumberFormat("0");
    }
  }
  if (jobs.length) {
    const data = sheet.getRangeByIndexes(6, 0, jobs.length, fields.length);
    data.format.wrapText = true;
    data.format.verticalAlignment = "top";
    data.format.autofitRows();
  }
  manifest.sheets[name] = jobs.length;
}
workbook.recalculate();
if (verificationDirectory) {
  await fs.mkdir(verificationDirectory, {recursive: true});
  const inspection = await workbook.inspect({kind: "sheet,table", maxChars: 5000, tableMaxRows: 3, tableMaxCols: 8});
  await fs.writeFile(path.join(verificationDirectory, "inspection.ndjson"), inspection.ndjson);
  const errors = await workbook.inspect({kind: "match", searchTerm: "#REF!|#DIV/0!|#VALUE!|#NAME\\?|#NUM!|#NULL!|#SPILL!|#CALC!", options: {useRegex: true, maxResults: 100}});
  await fs.writeFile(path.join(verificationDirectory, "errors.ndjson"), errors.ndjson);
  for (const [name] of groups) {
    const preview = await workbook.render({sheetName: name, range: "A1:E10", scale: 1.5, format: "png"});
    await fs.writeFile(path.join(verificationDirectory, name.replaceAll(" ", "_") + ".png"), new Uint8Array(await preview.arrayBuffer()));
  }
  await fs.writeFile(path.join(verificationDirectory, "manifest.json"), JSON.stringify(manifest, null, 2));
}
const output = await SpreadsheetFile.exportXlsx(workbook);
await output.save(outputPath);
process.stdout.write(JSON.stringify(manifest) + "\n");
