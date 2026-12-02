"""Build data/opt-out.json from Yael Writes's opt-out list.

The people-search entries become their own broker roster. A name-search
address is copied from data/catalog.json when the site is the same one,
so the check works the same way. The rows stay out of the main catalog.
"""

from __future__ import annotations

import json
import re
from pathlib import Path
from urllib.parse import urlsplit

ROOT = Path(__file__).resolve().parent
README = Path("/tmp/badbool.md")
CATALOG = ROOT / "catalog.json"
OUT = ROOT / "opt-out.json"

OPT = re.compile(r"opt-?out|suppression|removal|privacy|delete|optout", re.I)
LINK = re.compile(r"\[([^\]]+)\]\(([^)]+)\)")
ANGLE = re.compile(r"<([^>\s]+@[^>\s]+)>")
BARE = re.compile(r"(?<!\()https?://[^\s)>\]]+")
EMAIL = re.compile(r"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}", re.I)


def letters(value: str | None) -> str:
    return re.sub(r"[^a-z0-9]", "", (value or "").lower())


def host_of(url: str | None) -> str:
    if not url:
        return ""
    cleaned = re.sub(r"\{[^{}]+\}", "x", url)
    try:
        host = (urlsplit(cleaned).hostname or "").lower()
    except ValueError:
        return ""
    return host[4:] if host.startswith("www.") else host


def valid_email(email: str | None) -> bool:
    if not email or any(ch in email for ch in " \r\n,;"):
        return False
    parts = email.split("@")
    return len(parts) == 2 and bool(parts[0]) and "." in parts[1] and not parts[1].endswith(".")


def clean_url(url: str) -> str:
    url = url.strip().rstrip(".,)")
    if "@" in url and not url.startswith(("http://", "https://", "mailto:")):
        return "mailto:" + url
    return url


def parse_body(body: str) -> tuple[str, list[dict]]:
    links: list[dict] = []
    seen: set[str] = set()

    def add(label: str, url: str) -> None:
        url = clean_url(url)
        if not url or url in seen:
            return
        seen.add(url)
        links.append({"label": re.sub(r"\s+", " ", label).strip() or url, "url": url})

    def repl(match: re.Match) -> str:
        add(match.group(1), match.group(2))
        label = match.group(1).strip()
        if re.fullmatch(r"https?://\S+", label):
            return host_of(label) or "this page"
        return label

    step = LINK.sub(repl, body)

    def repl_mail(match: re.Match) -> str:
        add(match.group(1), "mailto:" + match.group(1))
        return match.group(1)

    step = ANGLE.sub(repl_mail, step)
    for url in BARE.findall(step):
        add(url, url)
    step = BARE.sub("", step).replace("`", "")
    step = re.sub(r"[ \t]+\n", "\n", step)
    step = re.sub(r"\n{3,}", "\n\n", step)
    step = re.sub(r"[ ]{2,}", " ", step).strip()
    return step, links


def slug(name: str) -> str:
    cleaned = re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")
    return "optout-" + (cleaned[:48] or "site")


def read_sections(text: str) -> list[dict]:
    sections: list[dict] = []
    current: dict | None = None
    entry: dict | None = None
    buf: list[str] = []
    section_buf: list[str] = []

    def flush_entry() -> None:
        nonlocal entry, buf
        if entry is None or current is None:
            return
        prose, links = parse_body("\n".join(buf))
        entry["text"] = prose
        entry["links"] = links
        current["entries"].append(entry)
        entry = None
        buf = []

    def flush_notes() -> None:
        nonlocal section_buf
        if current is None:
            section_buf = []
            return
        prose, links = parse_body("\n".join(section_buf))
        current["text"] = prose
        current["links"] = links
        section_buf = []

    for line in text.splitlines():
        if line.startswith("# ") and not line.startswith("## "):
            continue
        if line.startswith("## "):
            flush_entry()
            flush_notes()
            title = line[3:].strip()
            current = {
                "id": re.sub(r"[^a-z0-9]+", "-", title.lower()).strip("-")[:64],
                "title": title,
                "text": "",
                "links": [],
                "entries": [],
            }
            sections.append(current)
            continue
        if line.startswith("### "):
            flush_entry()
            flush_notes()
            heading = line[4:].strip()
            name = heading
            for mark in ("💐", "☠", "🎫", "📞", "💰"):
                name = name.replace(mark, "")
            name = re.sub(r"\s+", " ", name).strip()
            title = name
            lead = ""
            if len(title) > 78:
                title = title.split(",")[0].strip()
                if title.lower().startswith("consider "):
                    title = title[9:]
                title = title[:1].upper() + title[1:]
                lead = name
            entry = {
                "name": title,
                "crucial": "💐" in heading,
                "high": "☠" in heading,
                "phone": "📞" in heading,
                "idRequired": "🎫" in heading,
                "paid": "💰" in heading,
            }
            buf = [lead] if lead else []
            continue
        if entry is not None:
            buf.append(line)
        elif current is not None:
            section_buf.append(line)
    flush_entry()
    flush_notes()
    return sections


def best_catalog(name: str, hosts: set[str], catalog: list[dict]) -> dict | None:
    wanted = letters(name)
    best: tuple[int, dict] | None = None
    for broker in catalog:
        broker_name = letters(broker.get("name"))
        broker_id = letters(broker.get("id"))
        site = host_of(broker.get("website"))
        score = 0
        if wanted and (wanted == broker_id or wanted == broker_name):
            score = 100
        elif len(wanted) >= 6 and broker_name.startswith(wanted):
            score = 90 - min(40, len(broker_name) - len(wanted))
        elif site and site in hosts and (wanted in letters(site) or letters(site).split(".")[0] in wanted):
            score = 70
        if score and (best is None or score > best[0]):
            best = (score, broker)
    return None if best is None or best[0] < 70 else best[1]


def https_links(links: list[dict]) -> list[str]:
    return [link["url"] for link in links if str(link["url"]).startswith("https://")]


def choose_contact(entry: dict) -> tuple[str, str, str]:
    emails: list[str] = []
    for link in entry["links"]:
        url = link["url"]
        if url.startswith("mailto:"):
            emails.append(url[7:])
    for found in EMAIL.findall(entry["text"]):
        if found not in emails:
            emails.append(found)
    email = next((item for item in emails if valid_email(item)), "")
    pages = https_links(entry["links"])
    opt = next((url for url in pages if OPT.search(url)), "")
    site = next((url for url in pages if url != opt), "")
    if not opt and site:
        opt, site = site, ""
    return email, opt, site


def main() -> None:
    catalog = json.loads(CATALOG.read_text())["brokers"]
    people = next(section for section in read_sections(README.read_text()) if section["id"] == "people-search-sites")
    sections = [section for section in read_sections(README.read_text()) if section["id"] != "people-search-sites"]
    rows = []
    seen: set[str] = set()
    for index, entry in enumerate(people["entries"]):
        email, opt, site = choose_contact(entry)
        hosts = {host_of(url) for url in https_links(entry["links"]) if host_of(url)}
        match = best_catalog(entry["name"], hosts, catalog)
        search = ""
        asks: list[str] = []
        region = "us"
        category = "people-search"
        if match:
            email = email or (match.get("email") or "")
            opt = opt or (match.get("optOutUrl") or "")
            site = site or (match.get("website") or "")
            search = match.get("searchUrl") or ""
            asks = list(match.get("asksFor") or [])
            region = match.get("region") or "us"
            category = match.get("category") or "people-search"
        if entry["phone"] and "phone" not in asks:
            asks.append("phone")
        if not email and not opt:
            continue
        row_id = slug(entry["name"])
        if row_id in seen:
            row_id = f"{row_id}-{index}"
        seen.add(row_id)
        rows.append({
            "id": row_id,
            "name": entry["name"],
            "email": email,
            "website": site,
            "optOutUrl": opt,
            "searchUrl": search,
            "region": region,
            "category": category,
            "asksFor": asks,
            "crucial": entry["crucial"],
            "high": entry["high"],
            "phone": entry["phone"],
            "idRequired": entry["idRequired"],
            "paid": entry["paid"],
            "rank": index,
            "text": entry["text"],
            "links": [link for link in entry["links"] if str(link["url"]).startswith(("https://", "mailto:"))],
        })

    notes = []
    for section in sections:
        if section["text"] or section["links"]:
            notes.append({
                "id": section["id"],
                "title": section["title"],
                "text": section["text"],
                "links": [link for link in section["links"] if str(link["url"]).startswith(("https://", "mailto:"))],
            })
        for entry in section["entries"]:
            notes.append({
                "id": slug(entry["name"]).removeprefix("optout-"),
                "title": entry["name"],
                "text": entry["text"],
                "links": [link for link in entry["links"] if str(link["url"]).startswith(("https://", "mailto:"))],
            })

    payload = {
        "id": "yael-badbool-2026-10-31",
        "source": "https://github.com/yaelwrites/big-ass-data-broker-opt-out-list",
        "author": "Yael Writes",
        "updated": "2026-10-31",
        "license": "CC BY-NC-SA 4.0",
        "licenseUrl": "https://creativecommons.org/licenses/by-nc-sa/4.0/",
        "brokers": rows,
        "notes": notes,
    }
    OUT.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n")
    print(f"wrote {len(rows)} brokers, {sum(1 for row in rows if row['searchUrl'])} with a name search, {len(notes)} notes")


if __name__ == "__main__":
    main()
