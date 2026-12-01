"""Build data/catalog.json from the v4 broker file and the Eraser unsubscribe list.

The v4 file is not copied whole. Each row keeps the name, the removal page,
the removal email, and a name-search address when the page can be filled
with a first and last name. Eraser rows that are not already present are
appended so their opt-out addresses stay in the catalog.
"""

from __future__ import annotations

import json
import re
import sys
import urllib.request
from pathlib import Path
from urllib.parse import urlsplit

ROOT = Path(__file__).resolve().parent
ERASER = ROOT / "brokers.yaml"
OUT = ROOT / "catalog.json"
V4_URL = "https://raw.githubusercontent.com/cvs0/data-brokers-list/main/data/v4/brokers.json"

FIRST = {
    "firstname", "first", "fname", "fn", "givenname", "searchfirstname", "uffname",
}
LAST = {
    "lastname", "last", "lname", "ln", "surname", "searchlastname", "uflname",
}
FULL = {"name", "fullname", "qfullname", "names", "searchname", "ownername", "search"}
CITY = {"city", "town", "cityname", "ufcity"}
REGION = {"state", "region", "statename", "ufstate", "province"}
TOKEN = {"firstname": "{first}", "first": "{first}", "fname": "{first}", "fn": "{first}",
         "givenname": "{first}", "searchfirstname": "{first}", "uffname": "{first}",
         "lastname": "{last}", "last": "{last}", "lname": "{last}", "ln": "{last}",
         "surname": "{last}", "searchlastname": "{last}", "uflname": "{last}",
         "name": "{name}", "fullname": "{name}", "qfullname": "{name}", "names": "{name}",
         "searchname": "{name}", "ownername": "{name}", "search": "{name}",
         "city": "{city}", "town": "{city}", "cityname": "{city}", "ufcity": "{city}",
         "state": "{region}", "region": "{region}", "statename": "{region}",
         "ufstate": "{region}", "province": "{region}"}


def letters(value: str) -> str:
    return re.sub(r"[^a-z]", "", value.lower())


def host_of(url: str | None) -> str:
    if not url:
        return ""
    host = (urlsplit(url).hostname or "").lower()
    if host.startswith("www."):
        host = host[4:]
    return host


def norm_token(raw: str) -> str:
    return re.sub(r"[^a-z]", "", raw.lower())


def usable_email(broker: dict) -> str:
    usable = broker.get("automation", {}).get("usable_emails") or []
    for email in usable:
        if valid_email(email):
            return email.strip()
    for item in broker.get("removal", {}).get("emails") or []:
        email = item.get("email") if isinstance(item, dict) else item
        confidence = item.get("confidence") if isinstance(item, dict) else "extracted"
        if confidence == "uncertain":
            continue
        if valid_email(email):
            return email.strip()
    return ""


def valid_email(email: str | None) -> bool:
    if not email or any(ch in email for ch in " \r\n,;"):
        return False
    parts = email.split("@")
    return len(parts) == 2 and parts[0] and "." in parts[1]


def http_url(url: str | None) -> str:
    if not url:
        return ""
    url = url.strip()
    parts = urlsplit(url)
    if parts.scheme not in ("http", "https") or not parts.hostname:
        return ""
    return url


def search_template(broker: dict) -> str:
    search = broker.get("search") or {}
    if not search.get("available"):
        return ""
    pattern = search.get("url_pattern") or ""
    if not pattern.startswith("https://") and not pattern.startswith("http://"):
        return ""
    required = set()
    known = set()
    for field in search.get("inputs") or []:
        token = norm_token(str(field.get("canonical") or field.get("name") or ""))
        if not token:
            continue
        known.add(token)
        if field.get("required"):
            required.add(token)
    placeholders = re.findall(r"\{([^{}]+)\}", pattern)
    if not placeholders:
        return ""
    mapped = []
    for raw in placeholders:
        token = norm_token(raw)
        mapped.append(token)
        if token not in TOKEN and token in required:
            return ""
    if not any(token in FIRST or token in LAST or token in FULL for token in mapped):
        return ""
    if not any(token in FIRST or token in LAST or token in FULL for token in mapped if token in TOKEN):
        return ""

    def replace(match: re.Match[str]) -> str:
        token = norm_token(match.group(1))
        return TOKEN.get(token, "")

    template = re.sub(r"\{([^{}]+)\}", replace, pattern)
    template = re.sub(r"[?&][^=&]+=(?=&|$)", "", template)
    template = template.replace("?&", "?").replace("&&", "&")
    template = re.sub(r"[?&]$", "", template)
    if "{" in template and not re.fullmatch(r"https?://[^{}]*(\{(first|last|name|city|region)\}[^{}]*)+", template):
        # A placeholder we could not name is still in the address.
        if re.search(r"\{(?!first\}|last\}|name\}|city\}|region\})", template):
            return ""
    if not any(token in template for token in ("{first}", "{last}", "{name}")):
        return ""
    return template


def category_of(raw: str) -> str:
    return {
        "people-search": "people-search",
        "background-checks": "background-check",
        "public-records": "public-records",
        "marketing": "marketing",
        "credit-financial": "credit",
    }.get(raw, "other")


def region_of(broker: dict) -> str:
    country = ((broker.get("location") or {}).get("country") or "").strip().lower()
    if country in ("", "us", "usa", "united states"):
        return "us"
    return country[:16]


ASKS = {
    "first_name",
    "last_name",
    "full_name",
    "street_address",
    "address_line1",
    "city",
    "region",
    "postal_code",
    "postcode",
    "country",
    "date_of_birth",
    "email",
    "phone",
}
SENSITIVE = {"email", "phone"}
DOB = {"subject_dob_day", "subject_dob_month", "subject_dob_year", "day", "month", "year"}


def blocked(name: str) -> bool:
    token = name.lower().replace("-", "_")
    return "ssn" in token or "social_security" in token


def asks_for(broker: dict) -> list[str]:
    auto = broker.get("automation") or {}
    required = [item for item in (auto.get("removal_required") or []) if isinstance(item, str)]
    fields = (broker.get("removal") or {}).get("form_fields") or []
    chosen = required
    if not chosen:
        chosen = [
            field.get("canonical")
            for field in fields
            if isinstance(field, dict) and field.get("required") is True and field.get("canonical")
        ]
    marked = bool(chosen)
    if not chosen:
        chosen = [
            field.get("canonical")
            for field in fields
            if isinstance(field, dict) and field.get("canonical") in ASKS and field.get("canonical") not in SENSITIVE
        ]
    kept = []
    for name in chosen:
        if not isinstance(name, str) or blocked(name):
            continue
        if name in SENSITIVE and not marked:
            continue
        mapped = "date_of_birth" if name in DOB else name
        if mapped in ASKS and mapped not in kept:
            kept.append(mapped)
    return kept


def row_from_v4(broker: dict) -> dict | None:
    email = usable_email(broker)
    opt_out = http_url((broker.get("removal") or {}).get("url"))
    if not email and not opt_out:
        return None
    name = (broker.get("name") or "").strip()
    if not name or not broker.get("id"):
        return None
    return {
        "id": broker["id"].strip(),
        "name": name,
        "email": email,
        "website": http_url(broker.get("homepage")),
        "optOutUrl": opt_out,
        "searchUrl": search_template(broker),
        "region": region_of(broker),
        "category": category_of(broker.get("category") or ""),
        "asksFor": asks_for(broker),
    }


def parse_eraser(text: str) -> list[dict]:
    rows = []
    for block in re.split(r"\n    - id: ", text)[1:]:
        lines = block.splitlines()
        fields = {"id": lines[0].strip()}
        for line in lines[1:]:
            match = re.match(r"\s{6}([a-z_]+):\s*(.*)$", line)
            if match:
                fields[match.group(1)] = match.group(2).strip()
        rows.append(fields)
    return rows


def load_v4() -> dict:
    if len(sys.argv) > 1:
        return json.loads(Path(sys.argv[1]).read_text())
    with urllib.request.urlopen(V4_URL, timeout=120) as response:
        return json.load(response)


def main() -> None:
    v4 = load_v4()
    catalog = []
    by_id = {}
    by_host = {}
    for broker in v4["brokers"].values():
        row = row_from_v4(broker)
        if row is None or row["id"] in by_id:
            continue
        catalog.append(row)
        by_id[row["id"]] = row
        for url in (row["website"], row["optOutUrl"]):
            host = host_of(url)
            if host and host not in by_host:
                by_host[host] = row

    added = 0
    filled = 0
    for raw in parse_eraser(ERASER.read_text()):
        email = raw.get("email", "")
        if not valid_email(email):
            email = ""
        opt_out = http_url(raw.get("opt_out_url"))
        website = http_url(raw.get("website"))
        if not email and not opt_out:
            continue
        match = by_id.get(raw.get("id", "")) or by_host.get(host_of(website)) or by_host.get(host_of(opt_out))
        if match is not None:
            if not match["email"] and email:
                match["email"] = email
                filled += 1
            if not match["optOutUrl"] and opt_out:
                match["optOutUrl"] = opt_out
                filled += 1
            if not match["website"] and website:
                match["website"] = website
            continue
        ident = raw.get("id", "").strip()
        name = raw.get("name", "").strip()
        if not ident or not name or ident in by_id:
            continue
        row = {
            "id": ident,
            "name": name,
            "email": email,
            "website": website,
            "optOutUrl": opt_out,
            "searchUrl": "",
            "region": (raw.get("region") or "us").lower(),
            "category": (raw.get("category") or "other").lower(),
            "asksFor": [],
        }
        catalog.append(row)
        by_id[ident] = row
        added += 1

    catalog.sort(key=lambda item: item["name"].lower())
    if "411-ca" in by_id:
        by_id["411-ca"]["website"] = "https://www.canada411.ca/"
    payload = {
        "id": "cvs0-v4-2026-11-23+eraser+411ca-site+asks-mail",
        "source": "https://github.com/cvs0/data-brokers-list/blob/main/data/v4/brokers.json checked 2026-11-23, plus removal and unsubscribe addresses from https://github.com/digisamroc/eraser/blob/main/data/brokers.yaml",
        "brokers": catalog,
    }
    OUT.write_text(json.dumps(payload, indent=2) + "\n")
    searchable = sum(1 for row in catalog if row["searchUrl"])
    with_email = sum(1 for row in catalog if row["email"])
    with_opt = sum(1 for row in catalog if row["optOutUrl"])
    print(f"brokers {len(catalog)} searchable {searchable} email {with_email} opt-out {with_opt}")
    print(f"eraser added {added} eraser fields filled {filled}")


if __name__ == "__main__":
    main()
