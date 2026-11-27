from datetime import datetime, timezone
from html import unescape
import json
import os
from pathlib import Path
import re
import tempfile
import time
import urllib.request
from urllib.parse import urlsplit


REMOTIVE_ENDPOINT = "https://remotive.com/api/remote-jobs"
_last_himalayas_request = 0.0


def provider_for_url(url):
    if not isinstance(url, str) or re.search(r"[\s\\]", url):
        return ""
    try:
        parsed = urlsplit(url)
        if parsed.scheme != "https" or parsed.username or parsed.password or parsed.port not in (None, 443) or parsed.fragment:
            return ""
    except ValueError:
        return ""
    if parsed.hostname == "himalayas.app" and re.fullmatch(r"/companies/[^/]+/jobs/[^/]+/?", parsed.path) and not parsed.query:
        return "himalayas"
    if parsed.hostname == "remotive.com" and re.fullmatch(r"/(?:remote/jobs|remote-jobs)/[^/]+/[^/]+-\d+/?", parsed.path):
        return "remotive"
    return ""


def validate_endpoint(url):
    if not isinstance(url, str) or re.search(r"[\s\\]", url):
        raise ValueError("Unsupported public feed endpoint")
    parsed = urlsplit(url)
    if parsed.scheme != "https" or parsed.username or parsed.password or parsed.port not in (None, 443) or parsed.fragment:
        raise ValueError("Unsupported public feed endpoint")
    allowed = parsed.hostname == "himalayas.app" and (
        parsed.path == "/jobs/api/search" or not parsed.query and re.fullmatch(r"/jobs/api/companies/[^/]+/jobs/[^/]+/?", parsed.path)
    ) or parsed.hostname == "remotive.com" and parsed.path == "/api/remote-jobs" and not parsed.query
    if not allowed:
        raise ValueError("Unsupported public feed endpoint")


class _SafeRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, new_url):
        validate_endpoint(new_url)
        if urlsplit(request.full_url).hostname != urlsplit(new_url).hostname:
            raise ValueError("Public feed redirected to another provider")
        return super().redirect_request(request, response, code, message, headers, new_url)


_open = urllib.request.build_opener(_SafeRedirect()).open


def fetch_json_text(url, cache_directory=None):
    global _last_himalayas_request
    validate_endpoint(url)
    cached = None
    if url == REMOTIVE_ENDPOINT and cache_directory is not None:
        cached = Path(cache_directory) / "remotive.json"
        try:
            saved = json.loads(cached.read_text())
            if 0 <= time.time() - saved["fetched_at"] < 86400 and isinstance(saved["payload"].get("jobs"), list):
                return json.dumps(saved["payload"])
        except (OSError, ValueError, TypeError, KeyError, AttributeError):
            pass
    if urlsplit(url).hostname == "himalayas.app":
        time.sleep(max(0, 1.1 - (time.monotonic() - _last_himalayas_request)))
        _last_himalayas_request = time.monotonic()
    request = urllib.request.Request(url, headers={"User-Agent": "JobSearchScanner/1.0", "Accept": "application/json"})
    with _open(request, timeout=15) as response:
        content = response.read(8000001)
    if len(content) > 8000000:
        raise ValueError("Public feed exceeded the response size limit")
    payload = json.loads(content.decode("utf-8"))
    if not isinstance(payload, dict):
        raise ValueError("Public feed must contain a JSON object")
    if cached is not None:
        if not isinstance(payload.get("jobs"), list):
            raise ValueError("Public feed has no jobs list")
        cached.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        descriptor, name = tempfile.mkstemp(prefix=".remotive.", dir=cached.parent)
        temporary = Path(name)
        try:
            with os.fdopen(descriptor, "w") as output:
                json.dump({"fetched_at": time.time(), "payload": payload}, output)
            temporary.replace(cached)
        finally:
            temporary.unlink(missing_ok=True)
    return json.dumps(payload)


def plain_text(value):
    return re.sub(r"\s+", " ", unescape(re.sub(r"<[^>]+>", " ", str(value or "")))).strip()


def restriction_names(values):
    if not isinstance(values, list):
        raise ValueError("Invalid API location restrictions")
    names = []
    for value in values:
        name = value.get("name") or value.get("alpha2") if isinstance(value, dict) else value
        if not isinstance(name, str) or not name.strip():
            raise ValueError("Invalid API location restriction")
        names.append(name.strip())
    return names


def feed_links(payload, provider, country_name):
    if not isinstance(payload, dict) or not isinstance(payload.get("jobs"), list):
        raise ValueError("Public feed has no jobs list")
    links = []
    for item in payload["jobs"][:2000]:
        if not isinstance(item, dict):
            continue
        href = item.get("guid", "") if provider == "himalayas" else item.get("url", "")
        if provider_for_url(href) != provider or not isinstance(item.get("title"), str):
            continue
        if provider == "himalayas":
            if not isinstance(item.get("expiryDate"), (int, float)) or item["expiryDate"] <= time.time():
                continue
            restrictions = restriction_names(item.get("locationRestrictions", []))
            if restrictions and not any(country_name(name) for name in restrictions):
                continue
        links.append({"href": href, "text": item["title"], "snippet": plain_text(item.get("excerpt") or item.get("description"))[:500],
                      "feed_provider": provider})
    return links


def provider_detail(job, cache_directory=None):
    provider = provider_for_url(job["url"])
    if provider == "himalayas":
        endpoint = "https://himalayas.app/jobs/api" + urlsplit(job["url"]).path.rstrip("/")
        payload = json.loads(fetch_json_text(endpoint))
        item = payload.get("job")
        if not isinstance(item, dict) or item.get("guid", "").rstrip("/") != job["url"].rstrip("/"):
            raise ValueError("API record does not identify this vacancy")
        if not isinstance(item.get("expiryDate"), (int, float)) or item["expiryDate"] <= time.time():
            raise ValueError("API vacancy is closed or expired")
        application = item.get("applicationLink", "")
        if not isinstance(application, str) or re.search(r"[\s\\]", application):
            raise ValueError("API application link is missing or invalid")
        parsed = urlsplit(application)
        if parsed.scheme != "https" or parsed.hostname != "himalayas.app" or parsed.username or parsed.password or parsed.port not in (None, 443):
            raise ValueError("API application link is missing or invalid")
        restrictions = restriction_names(item.get("locationRestrictions", []))
        locations = "; ".join(restrictions) if restrictions else "Worldwide"
        employment = str(item.get("employmentType", "unknown"))
        company = item.get("companyName")
        verification = "Himalayas public detail API; open record checked; applicationLink preserved"
    elif provider == "remotive":
        payload = json.loads(fetch_json_text(REMOTIVE_ENDPOINT, cache_directory))
        item = next((record for record in payload.get("jobs", []) if isinstance(record, dict) and record.get("url") == job["url"]), None)
        if not isinstance(item, dict) or item.get("url") != job["url"] or not str(item.get("id", "")).isdigit():
            raise ValueError("Public API does not list this vacancy")
        if not urlsplit(job["url"]).path.rstrip("/").endswith("-" + str(item["id"])):
            raise ValueError("API vacancy identifier does not match its URL")
        publication = datetime.fromisoformat(str(item.get("publication_date", "")).replace("Z", "+00:00"))
        if publication.replace(tzinfo=publication.tzinfo or timezone.utc).timestamp() > time.time() + 3600:
            raise ValueError("API publication date is invalid")
        application = job["url"]
        locations = str(item.get("candidate_required_location") or "unknown")
        employment = str(item.get("job_type") or "unknown")
        company = item.get("company_name")
        verification = "Remotive active-jobs public API; data delayed 24 hours; application status requires review"
    else:
        raise ValueError("Unsupported vacancy provider")
    title = plain_text(item.get("title"))
    description = plain_text(item.get("description"))
    if not title or not company or len(description) < 300:
        raise ValueError("API record has insufficient vacancy details")
    metadata = {"provider": provider, "title": title, "company": company, "employment_type": employment,
                "timezone_restrictions": item.get("timezoneRestrictions", "not supplied")}
    text = ("API vacancy remote work location: " + locations + "\nVacancy-specific API metadata: "
            + json.dumps(metadata, ensure_ascii=False) + "\n" + description[:18000])
    return {"title": title, "raw_text": text, "application_url": application, "verification_method": verification,
            "provider_locations": locations, "provider_employment_type": employment, "provider": provider}
