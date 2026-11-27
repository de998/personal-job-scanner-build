import copy
import hashlib
import json
import os
from pathlib import Path
import re
import fcntl
import ipaddress
import tempfile
from datetime import datetime
from urllib.parse import urlsplit


TIERS = ("primary", "secondary", "conditional", "low")
ROLE_TRACKS = ["language_commercial", "china_market_commercial", "commercial_business_development", "customer_relationships",
               "customer_operations_risk", "commercial_operations", "operations_analytics", "research_reporting",
               "data_analytics_secondary", "education_operations", "other_evidenced"]
DEFAULT_SEARCH_ENGINES = [
    {"id": "bing", "name": "Bing", "url_template": "https://www.bing.com/search?q={query}&count=20", "enabled": True, "fallback": False},
    {"id": "duckduckgo", "name": "DuckDuckGo", "url_template": "https://html.duckduckgo.com/html/?q={query}", "enabled": False, "fallback": True},
]


def validate_url_host(host):
    try:
        ipaddress.ip_address(host)
        return
    except ValueError:
        pass
    name = host[:-1] if host.endswith(".") else host
    if not name or len(name) > 253 or all(part.isdigit() for part in name.split(".")) or any(
        not re.fullmatch(r"[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?", label) for label in name.split(".")
    ):
        raise ValueError("invalid hostname")


def validate_llm_base_url(value):
    try:
        if not isinstance(value, str) or not value or any(character.isspace() for character in value):
            raise ValueError("invalid endpoint")
        endpoint = urlsplit(value)
        validate_url_host(endpoint.hostname or "")
        local = endpoint.hostname == "localhost"
        try:
            local = local or ipaddress.ip_address(endpoint.hostname or "").is_loopback
        except ValueError:
            pass
        if endpoint.username is not None or endpoint.password is not None or endpoint.query or endpoint.fragment or endpoint.port == 0 or not (
            endpoint.scheme == "https" or endpoint.scheme == "http" and local
        ):
            raise ValueError("invalid endpoint")
    except ValueError as error:
        raise ValueError("llm_base_url requires HTTPS or loopback HTTP, with a valid host and no credentials, query or fragment.") from error
    return value


def validate_https_url(value, name, template=False):
    if not isinstance(value, str) or not value or any(character.isspace() for character in value):
        raise ValueError(f"{name} must be an HTTPS URL without whitespace.")
    sample = value
    if template:
        if "{query}" not in value:
            raise ValueError(f"{name} must contain {{query}}.")
        sample = value.replace("{query}", "query").replace("{country}", "country")
    if "{" in sample or "}" in sample:
        raise ValueError(f"{name} supports only {{query}} and {{country}} placeholders.")
    try:
        parsed = urlsplit(sample)
        if parsed.scheme != "https" or not parsed.hostname or parsed.username is not None or parsed.password is not None or parsed.fragment:
            raise ValueError("invalid HTTPS endpoint")
        validate_url_host(parsed.hostname)
        if parsed.port == 0:
            raise ValueError("invalid host or port")
        if template and "{" in urlsplit(value).netloc:
            raise ValueError("placeholders cannot change the host")
    except ValueError as error:
        raise ValueError(f"{name} must have a valid HTTPS host, port and no credentials or fragment.") from error
    return value


def validate_search_engines(engines, active_discovery):
    if not isinstance(engines, list):
        raise ValueError("app_settings.search_engines must be a list.")
    result, seen = [], set()
    for engine in engines:
        if not isinstance(engine, dict):
            raise ValueError("Each search engine must be an object.")
        identity = engine.get("id", "")
        if not isinstance(identity, str) or not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,59}", identity) or identity in seen:
            raise ValueError("Search engines require unique lowercase IDs (1–60 letters, digits or hyphens).")
        seen.add(identity)
        if not isinstance(engine.get("name"), str) or not engine["name"].strip():
            raise ValueError("Each search engine requires a name.")
        for key in ("enabled", "fallback"):
            if type(engine.get(key)) is not bool:
                raise ValueError(f"Search engine {identity}.{key} must be true or false.")
        validate_https_url(engine.get("url_template"), f"Search engine {identity}", template=True)
        result.append(copy.deepcopy(engine))
    if active_discovery and not any(engine["enabled"] for engine in result):
        raise ValueError("Enable at least one primary search engine or disable active web discovery.")
    return result


def blank_profile(profile_id, display_name):
    return {"schema_version": 2, "profile_id": profile_id, "display_name": display_name,
            "cv_path": "", "auto_extract_cv": True, "cv_policy": {"fallback": "same_cv_cache"},
            "candidate_info": {"citizenships": [], "current_residence": "unknown", "languages": [], "work_authorizations": []},
            "visa_preferences": {"require_sponsorship": True, "review_unknown": True, "prioritize_urgent": True},
            "matching": {"excluded_seniority": [], "minimum_review_fit": 60, "standard_review_fit": 60, "internship_minimum_fit": 45,
                         "include_internships": True, "working_language": ""},
            "language_search": {"enabled": True, "include_working_language": False, "languages": [], "role_terms": [], "max_role_queries": 8},
            "active_web_discovery": True, "country_priorities": {tier: [] for tier in TIERS},
            "priority_roles": [], "strong_role_fits": [], "conditional_role_fits": [], "not_evidenced_or_poor_fit": [],
            "non_negotiables": [], "country_guidance": [], "notes": "", "ranking": {},
            "source_preferences": {"use_default_sources": True, "disabled_sources": [], "additional_sources": []},
            "remote_search": {"enabled": True, "employment_types": ["employee", "contractor"],
                              "work_country_scope": "configured_countries", "include_worldwide": True,
                              "minimum_fit_score": 65, "standard_fit_score": 65, "reserved_analysis_slots": 30,
                              "max_active_search_pages": 40, "role_terms": [], "role_tracks": [track for track in ROLE_TRACKS if track != "china_market_commercial"]},
            "app_settings": {"llm_provider": "ollama", "llm_model": "", "llm_base_url": "http://127.0.0.1:11434",
                             "allow_remote_data": False, "max_active_search_pages": 80, "max_fallback_search_pages": 64,
                             "min_links_before_fallback": 2, "engine_failure_limit": 3, "engine_empty_limit": 6,
                             "detail_host_failure_limit": 3, "llm_timeout_seconds": 90,
                             "llm_fallback": {"enabled": False, "model": "", "base_url": "http://127.0.0.1:11434",
                                              "num_ctx": 8192, "timeout_seconds": 180},
                             "max_jobs_to_analyze": 90, "max_targeted_board_pages": 8,
                             "max_language_search_pages": 8, "language_reserved_slots": 8,
                             "search_engines": copy.deepcopy(DEFAULT_SEARCH_ENGINES)}}


def validate_profile(profile, require_ready=False):
    if not isinstance(profile, dict) or type(profile.get("schema_version")) is not int or profile["schema_version"] != 2:
        raise ValueError("Select a version-2 candidate profile; legacy personal defaults are not used.")
    identity = profile.get("profile_id", "")
    if not isinstance(identity, str) or not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,47}", identity):
        raise ValueError("profile_id must be 1-48 lowercase letters, numbers or hyphens.")
    if "country_priorities" in profile and (not isinstance(profile["country_priorities"], dict) or set(profile["country_priorities"]) != set(TIERS)):
        raise ValueError("All four country tiers must be explicit; empty tiers use [].")
    result = blank_profile(identity, profile.get("display_name", identity))
    for key, value in profile.items():
        if key in {"candidate_facts", "cv_verified_skills", "cv_verified_languages", "cv_search_families", "cv_evidence_text", "cv_profile_source"}:
            continue
        if isinstance(result.get(key), dict) and isinstance(value, dict):
            result[key].update(copy.deepcopy(value))
        else:
            result[key] = copy.deepcopy(value)
    for section in ("candidate_info", "visa_preferences", "matching", "language_search", "cv_policy", "remote_search", "app_settings", "source_preferences", "ranking"):
        if not isinstance(result[section], dict):
            raise ValueError(f"{section} must be an object.")
    for section, keys in ((result, ("cv_path", "notes")), (result["candidate_info"], ("current_residence", "visa_notes")),
                          (result["app_settings"], ("llm_model", "llm_base_url")), (result["matching"], ("working_language",))):
        for key in keys:
            if not isinstance(section.get(key, ""), str):
                raise ValueError(f"{key} must be a string.")
    if result["app_settings"]["llm_provider"] not in ("ollama", "openai_compatible"):
        raise ValueError("Choose ollama or openai_compatible as the model provider.")
    if not isinstance(result.get("display_name"), str) or not result["display_name"].strip():
        raise ValueError("Enter a candidate display name.")
    countries = result["country_priorities"]
    if not isinstance(countries, dict) or set(countries) != set(TIERS):
        raise ValueError("country_priorities must contain exactly the four country tiers.")
    seen = set()
    for tier in TIERS:
        names = string_list(countries[tier], f"country_priorities.{tier}")
        for name in names:
            if name.casefold() in seen:
                raise ValueError(f"Duplicate country: {name}")
            seen.add(name.casefold())
        countries[tier] = names
    for key in ("citizenships", "languages", "work_authorizations"):
        result["candidate_info"][key] = string_list(result["candidate_info"][key], f"candidate_info.{key}")
    for key in ("priority_roles", "strong_role_fits", "conditional_role_fits", "not_evidenced_or_poor_fit", "non_negotiables", "country_guidance"):
        result[key] = string_list(result[key], key)
    if result["cv_policy"]["fallback"] not in ("same_cv_cache", "stop"):
        raise ValueError("CV fallback must be same_cv_cache or stop; unrelated saved facts are never allowed.")
    if any(level not in {"entry", "junior", "mid", "senior", "manager", "unknown"}
           for level in string_list(result["matching"]["excluded_seniority"], "matching.excluded_seniority")):
        raise ValueError("Unknown excluded seniority level.")
    for section, bounds in (("matching", {"minimum_review_fit": (0, 100), "standard_review_fit": (0, 100), "internship_minimum_fit": (0, 100)}),
                            ("language_search", {"max_role_queries": (0, 32)}),
                            ("remote_search", {"minimum_fit_score": (0, 100), "standard_fit_score": (0, 100), "reserved_analysis_slots": (0, 90), "max_active_search_pages": (0, 160)}),
                            ("app_settings", {"max_active_search_pages": (1, 240), "max_fallback_search_pages": (0, 240),
                                              "min_links_before_fallback": (0, 12), "engine_failure_limit": (1, 20),
                                              "engine_empty_limit": (1, 40), "detail_host_failure_limit": (1, 20), "llm_timeout_seconds": (30, 300),
                                              "max_jobs_to_analyze": (1, 180), "max_targeted_board_pages": (0, 24),
                                              "max_language_search_pages": (0, 64), "language_reserved_slots": (0, 30)})):
        for name, (minimum, maximum) in bounds.items():
            value = result[section][name]
            if type(value) is not int or not minimum <= value <= maximum:
                raise ValueError(f"{section}.{name} must be an integer between {minimum} and {maximum}.")
    for section, keys in (("visa_preferences", ["require_sponsorship", "review_unknown", "prioritize_urgent"]),
                          ("matching", ["include_internships"]), ("language_search", ["enabled", "include_working_language"]), ("source_preferences", ["use_default_sources"]),
                          ("remote_search", ["enabled", "include_worldwide"]), ("app_settings", ["allow_remote_data"])):
        for key in keys:
            if type(result[section][key]) is not bool:
                raise ValueError(f"{section}.{key} must be true or false.")
    if result.get("auto_extract_cv") is not True:
        raise ValueError("CV extraction cannot be disabled. Choose a safe CV fallback instead.")
    if type(result.get("active_web_discovery")) is not bool:
        raise ValueError("active_web_discovery must be true or false.")
    settings = result["app_settings"]
    validate_llm_base_url(settings["llm_base_url"])
    fallback = settings["llm_fallback"]
    if not isinstance(fallback, dict):
        raise ValueError("app_settings.llm_fallback must be an object.")
    fallback = {**blank_profile(identity, result["display_name"])["app_settings"]["llm_fallback"], **fallback}
    settings["llm_fallback"] = fallback
    if type(fallback["enabled"]) is not bool or not isinstance(fallback["model"], str):
        raise ValueError("Local fallback requires a boolean enabled flag and a model name string.")
    validate_llm_base_url(fallback["base_url"])
    fallback_host = urlsplit(fallback["base_url"]).hostname
    if fallback_host != "localhost":
        try:
            if not ipaddress.ip_address(fallback_host).is_loopback:
                raise ValueError("not loopback")
        except ValueError as error:
            raise ValueError("Local model fallback must use a loopback Ollama endpoint.") from error
    if urlsplit(fallback["base_url"]).path.rstrip("/") not in ("", "/api/chat"):
        raise ValueError("Local fallback endpoint must be the Ollama root or /api/chat.")
    if fallback["enabled"] and (not fallback["model"].strip() or "cloud" in fallback["model"].casefold()):
        raise ValueError("Select an installed local fallback model, not a cloud model.")
    for key, minimum, maximum in (("num_ctx", 4096, 16384), ("timeout_seconds", 30, 300)):
        if type(fallback[key]) is not int or not minimum <= fallback[key] <= maximum:
            raise ValueError(f"llm_fallback.{key} must be an integer between {minimum} and {maximum}.")
    if "active_web_discovery" in settings:
        if type(settings["active_web_discovery"]) is not bool:
            raise ValueError("app_settings.active_web_discovery must be true or false.")
        if settings["active_web_discovery"] != result["active_web_discovery"]:
            raise ValueError("Conflicting active_web_discovery values; use the same value in both places.")
    settings["search_engines"] = validate_search_engines(settings["search_engines"], result["active_web_discovery"])
    for key in ("languages", "role_terms"):
        result["language_search"][key] = string_list(result["language_search"][key], f"language_search.{key}")
    if len(result["language_search"]["languages"]) > 12 or len(result["language_search"]["role_terms"]) > 32:
        raise ValueError("Language search accepts at most 12 languages and 32 short role interests.")
    if any(len(term) > 70 for term in result["language_search"]["role_terms"]):
        raise ValueError("Language-search role interests must be at most 70 characters each.")
    for name, terms in result["ranking"].items():
        if name == "excluded_title_pattern":
            if not isinstance(terms, str):
                raise ValueError("ranking.excluded_title_pattern must be a regular expression string.")
            try:
                re.compile(terms)
            except re.error as error:
                raise ValueError(f"Invalid excluded title regular expression: {error}") from error
        else:
            result["ranking"][name] = string_list(terms, f"ranking.{name}")
    remote = result["remote_search"]
    if remote["work_country_scope"] != "configured_countries":
        raise ValueError("Remote searching cannot expand the configured country list.")
    if not remote["employment_types"] or any(kind not in {"employee", "contractor"} for kind in string_list(remote["employment_types"], "remote_search.employment_types")):
        raise ValueError("Choose employee and/or contractor remote work.")
    remote["role_terms"] = string_list(remote["role_terms"], "remote_search.role_terms")
    if len(remote["role_terms"]) > 12:
        raise ValueError("Use at most 12 remote role phrases; leave blank for CV-derived roles.")
    if any(track not in ROLE_TRACKS for track in string_list(remote["role_tracks"], "remote_search.role_tracks")):
        raise ValueError("Unknown remote role track.")
    source = result["source_preferences"]
    source["disabled_sources"] = string_list(source["disabled_sources"], "source_preferences.disabled_sources")
    if not isinstance(source["additional_sources"], list):
        raise ValueError("additional_sources must be a list.")
    catalogue = Path(__file__).with_name("job_scan_sources.json")
    source_names = {item["source"].strip().casefold() for item in json.loads(catalogue.read_text())["sources"]} if catalogue.is_file() else set()
    for item in source["additional_sources"]:
        if not isinstance(item, dict) or not isinstance(item.get("source"), str) or not item["source"].strip():
            raise ValueError("Additional sources require a name and an HTTPS URL.")
        name = item["source"].strip().casefold()
        if name in source_names:
            raise ValueError("Additional source names must be unique.")
        source_names.add(name)
        validate_https_url(item.get("url"), f"Source {item['source']}")
        for key in ("country", "role_track", "query"):
            if key in item and not isinstance(item[key], str):
                raise ValueError(f"Additional source {key} must be a string.")
        if "enabled" in item and type(item["enabled"]) is not bool:
            raise ValueError("Additional source enabled must be true or false.")
    if require_ready:
        if not seen:
            raise ValueError("Select at least one target country; countries are never filled automatically.")
        cv = Path(os.environ.get("JOB_SEARCH_CV_PATH") or str(result.get("cv_path", ""))).expanduser()
        if not cv.is_file() or cv.suffix.casefold() != ".pdf":
            raise ValueError("Select a readable PDF CV with selectable text.")
        if not str(result["app_settings"].get("llm_model", "")).strip():
            raise ValueError("Select an LLM model before starting.")
    return result


def string_list(value, name):
    if not isinstance(value, list) or any(not isinstance(item, str) or not item.strip() for item in value):
        raise ValueError(f"{name} must be a list of non-empty strings.")
    return [item.strip() for item in value]


def load_profile(path, require_ready=False):
    try:
        return validate_profile(json.loads(Path(path).read_text(encoding="utf-8")), require_ready)
    except (OSError, ValueError) as error:
        raise ValueError(f"Cannot use candidate profile {path}: {error}") from error


def profile_namespace(path, job_dir):
    path, job_dir = Path(path).resolve(), Path(job_dir).resolve()
    if path == job_dir / "candidate_profile.json":
        return ""
    profile = load_profile(path)
    return profile["profile_id"] + "-" + hashlib.sha256(str(path).encode()).hexdigest()[:8]


def profile_identity(path, job_dir):
    namespace = profile_namespace(path, job_dir)
    canonical = Path(path).resolve()
    legacy = (Path.home() / "Desktop/Job_Search/candidate_profile.json").resolve()
    key_namespace = namespace or "default-" + hashlib.sha256(str(canonical).encode()).hexdigest()[:12]
    account = "llm-api-key" if not namespace and canonical == legacy else "profile-" + key_namespace
    return {"canonical_path": str(canonical), "namespace": namespace, "keychain_account": account}


def save_profile(path, expected_sha, profile):
    path = Path(path).resolve()
    normalized = validate_profile(profile)
    payload = (json.dumps(normalized, ensure_ascii=False, indent=2) + "\n").encode()
    with path.with_name("." + path.name + ".save.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        original = path.read_bytes()
        if hashlib.sha256(original).hexdigest() != expected_sha.casefold():
            raise ValueError("Profile changed outside the app; reload before saving.")
        backups = path.parent / ".profile-backups"
        backups.mkdir(mode=0o700, exist_ok=True)
        backup = backups / (path.name + "." + datetime.now().strftime("%Y%m%d-%H%M%S-%f"))
        with backup.open("xb") as output:
            os.chmod(backup, 0o600)
            output.write(original)
        descriptor, temporary = tempfile.mkstemp(prefix="." + path.name + ".", dir=path.parent)
        try:
            with os.fdopen(descriptor, "wb") as output:
                output.write(payload)
                output.flush()
                os.fsync(output.fileno())
            if path.read_bytes() != original:
                raise ValueError("Profile changed during save; reload before saving.")
            os.replace(temporary, path)
        finally:
            if os.path.exists(temporary):
                os.unlink(temporary)
    return normalized


def declared_information(profile):
    return json.dumps(profile.get("candidate_info", {}), ensure_ascii=False, sort_keys=True)


def has_declared_work_rights(profile, country):
    return bool(country and country != "unknown" and country.casefold() in {
        value.casefold() for value in profile.get("candidate_info", {}).get("work_authorizations", [])})


def main():
    import argparse
    parser = argparse.ArgumentParser(description="Candidate profiles; no searches or model calls.")
    commands = parser.add_subparsers(dest="command", required=True)
    validate = commands.add_parser("validate")
    validate.add_argument("path")
    validate.add_argument("--ready", action="store_true")
    identity = commands.add_parser("identity")
    identity.add_argument("path")
    identity.add_argument("--job-dir", required=True)
    save = commands.add_parser("save")
    save.add_argument("path")
    save.add_argument("--expected-sha", required=True)
    create = commands.add_parser("create")
    create.add_argument("path")
    create.add_argument("profile_id")
    create.add_argument("display_name")
    arguments = parser.parse_args()
    try:
        if arguments.command == "validate":
            print(json.dumps(load_profile(arguments.path, arguments.ready), ensure_ascii=False, indent=2))
        elif arguments.command == "identity":
            load_profile(arguments.path)
            print(json.dumps(profile_identity(arguments.path, arguments.job_dir)))
        elif arguments.command == "save":
            print(json.dumps(save_profile(arguments.path, arguments.expected_sha, json.load(__import__("sys").stdin)), ensure_ascii=False, indent=2))
        else:
            profile = validate_profile(blank_profile(arguments.profile_id, arguments.display_name))
            path = Path(arguments.path).expanduser()
            path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            descriptor = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
            with os.fdopen(descriptor, "w", encoding="utf-8") as output:
                json.dump(profile, output, ensure_ascii=False, indent=2)
            print(path)
        return 0
    except (OSError, ValueError) as error:
        print(f"PROFILE_ERROR: {error}", file=__import__("sys").stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
