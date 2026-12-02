import { api } from "./api.js";

const main = document.querySelector("#main");

function el(tag, attrs = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs)) {
    if (value === null || value === undefined || value === false) continue;
    if (key === "class") node.className = value;
    else if (key === "htmlFor") node.htmlFor = value;
    else if (key.startsWith("on") && typeof value === "function") node.addEventListener(key.slice(2), value);
    else node.setAttribute(key, String(value));
  }
  for (const child of children.flat()) {
    if (child === null || child === undefined || child === false) continue;
    node.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return node;
}

function when(value) {
  if (!value) return "Not yet";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return String(value);
  return date.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
}

function day(value) {
  if (!value) return "Not set";
  const [year, month, date] = String(value).slice(0, 10).split("-").map(Number);
  if (!year) return String(value);
  return new Date(year, month - 1, date).toLocaleDateString(undefined, { dateStyle: "medium" });
}

function frequencyLabel(value) {
  return {
    weekly: "Weekly",
    biweekly: "Every 2 weeks",
    twice_a_month: "Twice a month",
    monthly: "Monthly",
    quarterly: "Every 3 months",
  }[value] || "Off";
}

function answerPill(result, checkedUrl) {
  if (result === "not_checked" && checkedUrl) return el("span", { class: "pill warn" }, "No answer");
  return statusPill(result);
}

const categoryNames = {
  "people-search": "People search",
  "background-check": "Background checks",
  "public-records": "Public records",
  credit: "Financial",
  marketing: "Marketing",
  other: "Other",
};

const categoryOrder = ["people-search", "background-check", "public-records", "credit", "marketing", "other"];

function categoryLabel(value) {
  if (!value) return "Other";
  if (categoryNames[value]) return categoryNames[value];
  return value.replace(/[-_]/g, " ").replace(/\b\w/g, (letter) => letter.toUpperCase());
}

function categoriesIn(brokers) {
  const found = new Set(brokers.map((broker) => broker?.category || "other"));
  const ordered = categoryOrder.filter((category) => found.has(category));
  for (const category of [...found].sort()) {
    if (!ordered.includes(category)) ordered.push(category);
  }
  return ordered;
}

function boxState(finding, hidden, category, broker) {
  const listed = finding?.result === "listed";
  const notListed = finding?.result === "not_listed";
  const removal = !!finding?.removalRequested;
  return {
    listed,
    notListed,
    removal,
    hidden: !!hidden,
    category: category || "other",
    crucial: !!broker?.crucial,
    high: !!broker?.high,
    phone: !!broker?.phone,
    idRequired: !!broker?.idRequired,
    paid: !!broker?.paid,
    rank: Number.isFinite(broker?.rank) ? broker.rank : 0,
    none: !hidden && !listed && !notListed && !removal,
  };
}

function shownFor(mode, state) {
  if (mode === "hidden") return state.hidden;
  if (state.hidden) return false;
  if (mode.startsWith("category:")) return state.category === mode.slice("category:".length);
  if (mode === "listed") return state.listed;
  if (mode === "not_listed") return state.notListed;
  if (mode === "removal") return state.removal;
  if (mode === "none") return state.none;
  if (mode === "crucial") return state.crucial;
  if (mode === "high") return state.high;
  if (mode === "phone") return state.phone;
  if (mode === "id") return state.idRequired;
  if (mode === "paid") return state.paid;
  return true;
}

function tally(counts, state) {
  if (state.hidden) {
    counts.hidden += 1;
    return;
  }
  counts.all += 1;
  if (state.listed) counts.listed += 1;
  if (state.notListed) counts.not_listed += 1;
  if (state.removal) counts.removal += 1;
  if (state.none) counts.none += 1;
  if (state.crucial) counts.crucial = (counts.crucial || 0) + 1;
  if (state.high) counts.high = (counts.high || 0) + 1;
  if (state.phone) counts.phone = (counts.phone || 0) + 1;
  if (state.idRequired) counts.id = (counts.id || 0) + 1;
  if (state.paid) counts.paid = (counts.paid || 0) + 1;
  counts.categories[state.category] = (counts.categories[state.category] || 0) + 1;
}

function siteMarks(broker) {
  if (!broker || !(broker.crucial || broker.high || broker.phone || broker.idRequired || broker.paid || broker.text || broker.links?.length)) return [];
  return [
    broker.crucial ? el("span", { class: "pill listed" }, "Crucial") : null,
    broker.high ? el("span", { class: "pill warn" }, "High priority") : null,
    broker.phone ? el("span", { class: "pill idle" }, "Asks for phone") : null,
    broker.idRequired ? el("span", { class: "pill idle" }, "Asks for ID") : null,
    broker.paid ? el("span", { class: "pill warn" }, "Charges money") : null,
    broker.text ? el("div", { class: "optout-note" }, broker.text) : null,
    ...(broker.links || []).slice(0, 4).map((link) => el("div", {}, el("a", { href: link.url, target: "_blank", rel: "noreferrer" }, link.label || link.url))),
  ];
}

function priorityModes(brokers) {
  const modes = [];
  if (brokers.some((broker) => broker.crucial)) modes.push(["crucial", "Crucial"]);
  if (brokers.some((broker) => broker.high)) modes.push(["high", "High priority"]);
  if (brokers.some((broker) => broker.phone)) modes.push(["phone", "Phone"]);
  if (brokers.some((broker) => broker.idRequired)) modes.push(["id", "ID required"]);
  if (brokers.some((broker) => broker.paid)) modes.push(["paid", "Paid"]);
  return modes;
}

function showSelect(categories, priorities = []) {
  return el("select", { "aria-label": "Sort" },
    el("optgroup", { label: "Checkboxes" },
      el("option", { value: "all" }, "All"),
      el("option", { value: "listed" }, "Listed"),
      el("option", { value: "not_listed" }, "Not listed"),
      el("option", { value: "removal" }, "Requested removal"),
      el("option", { value: "hidden" }, "Do not show again"),
      el("option", { value: "none" }, "None checked")),
    priorities.length
      ? el("optgroup", { label: "This list" },
          ...priorities.map(([value, label]) => el("option", { value, "data-label": label }, label)))
      : null,
    el("optgroup", { label: "Category" },
      ...categories.map((category) => el("option", { value: `category:${category}` }, categoryLabel(category)))));
}

function fillSortCounts(select, counts) {
  for (const option of select.options) {
    if (option.value === "all") option.textContent = `All (${counts.all})`;
    else if (option.value === "listed") option.textContent = `Listed (${counts.listed})`;
    else if (option.value === "not_listed") option.textContent = `Not listed (${counts.not_listed})`;
    else if (option.value === "removal") option.textContent = `Requested removal (${counts.removal})`;
    else if (option.value === "hidden") option.textContent = `Do not show again (${counts.hidden})`;
    else if (option.value === "none") option.textContent = `None checked (${counts.none})`;
    else if (option.value.startsWith("category:")) {
      const category = option.value.slice("category:".length);
      option.textContent = `${categoryLabel(category)} (${counts.categories[category] || 0})`;
    }
    else if (option.dataset.label) option.textContent = `${option.dataset.label} (${counts[option.value] || 0})`;
  }
}

function sortRank(mode, state) {
  if (mode === "listed" && state.listed) return 0;
  if (mode === "not_listed" && state.notListed) return 0;
  if (mode === "removal" && state.removal) return 0;
  if (mode === "hidden" && state.hidden) return 0;
  if (mode === "none" && state.none) return 0;
  if (mode === "crucial" && state.crucial) return 0;
  if (mode === "high" && state.high) return 0;
  if (mode === "phone" && state.phone) return 0;
  if (mode === "id" && state.idRequired) return 0;
  if (mode === "paid" && state.paid) return 0;
  if (mode.startsWith("category:") && state.category === mode.slice("category:".length)) return 0;
  if (state.listed) return 1;
  if (state.removal) return 2;
  if (state.notListed) return 3;
  if (state.none) return 4;
  return 5;
}

function manualMarks(brokerId, finding, actions) {
  const listed = el("input", { type: "checkbox" });
  const notListed = el("input", { type: "checkbox" });
  const removal = el("input", { type: "checkbox" });
  const hide = el("input", { type: "checkbox" });
  listed.checked = finding.result === "listed";
  notListed.checked = finding.result === "not_listed";
  removal.checked = !!finding.removalRequested;
  listed.addEventListener("change", () => {
    if (!listed.checked) {
      listed.checked = true;
      return;
    }
    actions.onResult("listed").catch((error) => main.prepend(banner(error.message, "error")));
  });
  notListed.addEventListener("change", () => {
    if (!notListed.checked) {
      notListed.checked = true;
      return;
    }
    actions.onResult("not_listed").catch((error) => main.prepend(banner(error.message, "error")));
  });
  removal.addEventListener("change", () => {
    actions.onRemoval(removal.checked).catch((error) => {
      removal.checked = !removal.checked;
      main.prepend(banner(error.message, "error"));
    });
  });
  hide.checked = !!finding.hidden;
  hide.addEventListener("change", () => {
    api(`/api/brokers/${encodeURIComponent(brokerId)}/visibility`, {
      method: "PUT",
      body: JSON.stringify({ hidden: hide.checked }),
    }).then(() => actions.onHidden(hide.checked)).catch((error) => {
      hide.checked = !hide.checked;
      main.prepend(banner(error.message, "error"));
    });
  });
  return el("div", { class: "marks" },
    el("label", { class: "check" }, listed, "Listed"),
    el("label", { class: "check" }, notListed, "Not listed"),
    el("label", { class: "check" }, removal, "Requested removal"),
    el("label", { class: "check" }, hide, "Do not show again"));
}

function statusPill(status) {
  const map = {
    sent: ["Sent", "clear"],
    saved_to_outbox: ["Saved as a draft", "warn"],
    gmail_draft: ["In Gmail drafts", "warn"],
    failed: ["Failed", "listed"],
    confirmed: ["Confirmed", "clear"],
    listed: ["Listed", "listed"],
    not_listed: ["Not listed", "clear"],
    not_checked: ["Not checked", "idle"],
    frozen: ["Frozen", "clear"],
    checked: ["Checked", "warn"],
    not_yet: ["Not yet", "idle"],
    requested: ["Removal requested", "warn"],
    removed: ["Removed from search", "clear"],
  };
  const [label, kind] = map[status] || [status, "idle"];
  return el("span", { class: `pill ${kind}` }, label);
}

function removalSentenceOne(saved, name) {
  const who = saved.brokerName || name;
  if (saved.status === "failed" || saved.error) {
    return { error: true, text: `${who}: ${saved.error || "The removal did not go out."}` };
  }
  if (saved.status === "sent") {
    return { error: false, text: `Emailed the removal request for ${who}. Requested removal is checked.` };
  }
  if (saved.status === "gmail_draft") {
    return { error: false, text: `Put the letter for ${who} in Gmail drafts. Nothing was emailed. Open Gmail and send it. Requested removal is checked.` };
  }
  return { error: false, text: `Saved a draft for ${who}. Nothing was emailed. Open the draft and send it yourself. Requested removal is checked.` };
}

function removalSentence(batch) {
  if (!batch.recorded) return "No listed broker with a removal email was waiting.";
  const emailed = batch.sent ? `Emailed ${batch.sent}.` : "Nothing was emailed.";
  const gmail = batch.gmail ? ` Put ${batch.gmail} in Gmail drafts.` : "";
  const outbox = batch.outbox ? ` Saved ${batch.outbox} as drafts for you to send.` : "";
  const failed = batch.failed ? ` ${batch.failed} failed.` : "";
  const count = `${batch.recorded} listed broker${batch.recorded === 1 ? "" : "s"}`;
  return `Requested removal for ${count}. ${emailed}${gmail}${outbox}${failed}`;
}

function banner(text, kind) {
  return el("div", { class: `banner ${kind || ""}` }, text);
}

function field(label, control) {
  return el("label", {}, label, control);
}

function input(name, value, type = "text") {
  return el("input", { name, type, value: value ?? "" });
}

async function render() {
  const route = location.hash.replace(/^#/, "") || "/";
  main.replaceChildren(el("p", { class: "meta" }, "Loading…"));
  try {
    if (route === "/") await viewDesk();
    else if (route === "/people/new") viewPersonForm(null);
    else if (route === "/brokers") await viewBrokers();
    else if (route === "/opt-out") await viewOptOut();
    else if (/^\/opt-out\/[0-9a-f-]+\/new$/i.test(route)) await viewNewReport(route.split("/")[2], { ...optOutCheck(route.split("/")[2]), force: true });
    else if (/^\/opt-out\/[0-9a-f-]+$/i.test(route)) await openSavedOrCheck(route.split("/")[2], optOutCheck(route.split("/")[2]));
    else if (route === "/mail") await viewMail();
    else if (/^\/people\/[0-9a-f-]+$/i.test(route)) await viewPerson(route.split("/")[2]);
    else if (/^\/people\/[0-9a-f-]+\/report\/new$/i.test(route)) await viewNewReport(route.split("/")[2], { force: true });
    else if (/^\/people\/[0-9a-f-]+\/report$/i.test(route)) await openSavedOrCheck(route.split("/")[2]);
    else if (/^\/reports\/[0-9a-f-]+$/i.test(route)) await viewReport(route.split("/")[2]);
    else if (/^\/removals\/[0-9a-f-]+$/i.test(route)) await viewLetter(route.split("/")[2]);
    else main.replaceChildren(banner("That page is not part of OffRecord.", "error"));
  } catch (error) {
    main.replaceChildren(banner(error.message, "error"));
  }
}

async function viewDesk() {
  const desk = await api("/api/dashboard");
  const cards = desk.people.length
    ? el("div", { class: "grid" }, desk.people.map((person) => el("article", { class: "card" },
        el("h3", {}, person.fullName),
        el("p", { class: "meta" }, person.emails.join(", ")),
        el("p", {}, `Last report: ${when(person.lastReportAt)}`),
        el("p", {}, person.listedCount
          ? `${person.listedCount} broker${person.listedCount === 1 ? "" : "s"} still marked listed`
          : "No brokers marked listed"),
        el("p", { class: "meta" }, person.scheduleEnabled
          ? `Re-runs ${frequencyLabel(person.frequency).toLowerCase()} · next ${day(person.nextRun)}`
          : "Automatic re-runs are off"),
        el("a", { class: "btn", href: `#/people/${person.id}` }, "Open file"))))
    : el("div", { class: "panel" },
        el("h2", {}, "No one is on file yet"),
        el("p", {}, "Add a person, then run a report. The service checks each people-search site and records who lists that name."),
        el("a", { class: "btn", href: "#/people/new" }, "Add a person"));

  main.replaceChildren(
    el("h1", {}, "Desk"),
    el("p", { class: "lede" }, "A report asks each people-search site whether this person is listed. The check runs in the service. The page shows the answer. A later re-run checks again, and the letters stay on file."),
    ...(desk.otherDataDirectory ? [banner(`This window opened an empty file in ${desk.dataDirectory}. The earlier file is in ${desk.otherDataDirectory}.`, "error")] : []),
    desk.armed
      ? banner("Sending is armed. A re-run will email brokers that are still marked listed.")
      : banner(`Sending is off. Removal requests are saved ${desk.delivery === "gmail" ? "in Gmail drafts for you to send" : desk.delivery === "outbox" ? "as drafts on this computer for you to send" : "only after you arm SMTP"}.`),
    el("p", { class: "meta" }, `${desk.brokerCount} brokers in the local catalog. Data stays in ${desk.dataDirectory}.`),
    cards,
  );
}

function viewPersonForm(person) {
  const form = el("form", { class: "panel stack" },
    el("div", { class: "fields" },
      field("First name", input("firstName", person?.firstName)),
      field("Last name", input("lastName", person?.lastName)),
      field("Email addresses, one per line", el("textarea", { name: "emails" }, (person?.emails || []).join("\n"))),
      field("Email named in a letter", input("letterEmail", person?.letterEmail)),
      field("Street address", input("address", person?.address)),
      field("City", input("city", person?.city)),
      field("State or region", input("region", person?.region)),
      field("Postal code", input("postalCode", person?.postalCode)),
      field("Country", input("country", person?.country)),
      field("Phone", input("phone", person?.phone)),
      field("Date of birth", input("dateOfBirth", person?.dateOfBirth?.slice?.(0, 10) || person?.dateOfBirth || "", "date")),
      el("input", { type: "hidden", name: "letter", value: "generic" }),
      el("p", { class: "meta" }, "A site in the United States is asked under United States privacy law. If your state has its own consumer privacy law, the letter names that law. A site in the UK or EU is asked under the GDPR. A site in Canada is asked under PIPEDA."),
    ),
    el("div", { class: "row" },
      el("button", { class: "btn", type: "submit" }, person ? "Save" : "Add this person"),
      person ? el("button", { class: "btn danger", type: "button", onclick: () => removePerson(person.id) }, "Remove from the file") : null),
  );
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(form).entries());
    data.emails = data.emails.split(/\n+/).map((item) => item.trim()).filter(Boolean);
    data.dateOfBirth = data.dateOfBirth || null;
    try {
      const saved = await api(person ? `/api/people/${person.id}` : "/api/people", {
        method: person ? "PUT" : "POST",
        body: JSON.stringify(data),
      });
      location.hash = `#/people/${saved.id}`;
    } catch (error) {
      form.prepend(banner(error.message, "error"));
    }
  });
  main.replaceChildren(
    el("h1", {}, person ? person.fullName : "Add a person"),
    el("p", { class: "lede" }, "These details stay on this computer. A removal letter uses your name and the other details that site asks for. Your phone number is included only when that site asks for it. When a site asks for an email address, the letter names only the address in Email named in a letter. The other addresses on this page are not written into the letter. A Social Security number is never included. The law quoted in the letter is the law of the site's country."),
    form,
  );
}

function option(value, label, current) {
  return el("option", { value, selected: current === value }, label);
}

async function removePerson(id) {
  if (!confirm("Remove this person and their reports from the local file?")) return;
  await api(`/api/people/${id}`, { method: "DELETE" });
  location.hash = "#/";
}

async function viewPerson(id) {
  const [person, schedule, file, privacy] = await Promise.all([
    api(`/api/people/${id}`),
    api(`/api/people/${id}/schedule`),
    api(`/api/people/${id}/casefile`),
    api(`/api/people/${id}/privacy`),
  ]);
  const scheduleForm = el("form", { class: "stack" },
    el("label", { class: "check" }, el("input", { type: "checkbox", name: "enabled", checked: schedule.enabled ? "checked" : null }), "Re-run this report automatically"),
    el("div", { class: "fields" },
      field("Start date", input("startDate", schedule.startDate || "", "date")),
      field("Then", el("select", { name: "frequency" },
        option("", "Choose a frequency", schedule.frequency || ""),
        option("weekly", "Weekly", schedule.frequency),
        option("biweekly", "Every 2 weeks", schedule.frequency),
        option("twice_a_month", "Twice a month (every 15 days)", schedule.frequency),
        option("monthly", "Monthly", schedule.frequency),
        option("quarterly", "Every 3 months", schedule.frequency))),
    ),
    el("p", { class: "meta" }, schedule.nextRun ? `Next re-run: ${day(schedule.nextRun)}` : "Automatic re-runs are off."),
    el("button", { class: "btn", type: "submit" }, "Save schedule"),
  );
  scheduleForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(scheduleForm).entries());
    try {
      await api(`/api/people/${id}/schedule`, {
        method: "PUT",
        body: JSON.stringify({
          enabled: data.enabled === "on",
          startDate: data.startDate || null,
          frequency: data.frequency || null,
        }),
      });
      await viewPerson(id);
    } catch (error) {
      scheduleForm.prepend(banner(error.message, "error"));
    }
  });

  const rows = file.brokers.length
    ? el("table", {},
        el("thead", {}, el("tr", {}, el("th", {}, "Broker"), el("th", {}, "Reports"), el("th", {}, "Requested removal"), el("th", {}, "Last letter"))),
        el("tbody", {}, file.brokers.map((row) => {
          const latest = row.results[row.results.length - 1];
          const box = el("input", { type: "checkbox" });
          box.checked = !!latest?.removalRequested;
          box.disabled = !latest;
          box.addEventListener("change", () => {
            api(`/api/reports/${latest.reportId}/findings/${encodeURIComponent(row.broker.id)}/removal`, {
              method: "PUT",
              body: JSON.stringify({ requested: box.checked }),
            }).then(() => viewPerson(id)).catch((error) => {
              box.checked = !box.checked;
              main.prepend(banner(error.message, "error"));
            });
          });
          const letterStatus = row.lastRemoval?.status === "sent"
            ? "sent"
            : row.lastRemoval?.status === "gmail_draft"
              ? "Gmail draft"
            : row.lastRemoval?.status === "saved_to_outbox"
              ? "draft"
              : row.lastRemoval?.status === "requested"
                ? "requested removal"
                : row.lastRemoval?.status === "confirmed"
                  ? "confirmed"
                  : "failed";
          return el("tr", {},
            el("td", {}, el("strong", {}, row.broker.name), el("div", { class: "tiny" }, categoryLabel(row.broker.category))),
            el("td", {}, row.results.map((result) => el("div", {}, `${day(result.searchedAt)} `, statusPill(result.result)))),
            el("td", {}, el("label", { class: "check" }, box, "Requested removal")),
            el("td", {}, row.lastRemoval
              ? el("a", { href: `#/removals/${row.lastRemoval.id}` }, `${when(row.lastRemoval.createdAt)} · ${letterStatus}`)
              : "No letter yet"));
        })))
    : el("p", {}, "No report yet. Run a report to check the people-search sites.");

  main.replaceChildren(
    el("h1", {}, person.fullName),
    el("p", { class: "lede" }, person.emails.join(" · ")),
    el("div", { class: "row" },
      el("a", { class: "btn", href: `#/people/${id}/report` }, file.reports.some((report) => report.scope !== "optout") ? "Open the last check" : "Check who has them listed"),
      el("a", { class: "btn secondary", href: `#/opt-out/${id}` }, file.reports.some((report) => report.scope === "optout") ? "Open the opt-out check" : "Check the opt-out list"),
      el("a", { class: "btn secondary", href: `#/people/${id}` , onclick: (event) => { event.preventDefault(); viewPersonForm(person); } }, "Edit details")),
    el("h2", {}, "Re-run"),
    el("p", { class: "meta" }, "The first check runs when you ask for it. A re-run checks the same sites again and emails a broker only when sending is armed."),
    el("div", { class: "panel" }, scheduleForm),
    el("h2", {}, "Are they still listed?"),
    el("p", { class: "meta" }, "Uncheck Requested removal to send that broker again."),
    rows,
    el("h2", {}, "Reports"),
    file.reports.length
      ? el("ul", {}, [...file.reports].reverse().map((report) => el("li", {},
          el("a", { href: `#/reports/${report.id}` }, `${when(report.searchedAt)} · ${report.scope === "optout" ? "opt-out list" : "broker catalog"} · ${report.listed} listed`))))
      : el("p", {}, "No reports yet."),
    privacyBlock(person, privacy),
  );
}

function privacyBlock(person, privacy) {
  const searchName = encodeURIComponent([person.fullName, person.city].filter(Boolean).join(" "));
  const emailSearch = person.emails[0] ? `https://www.google.com/search?q=${encodeURIComponent('"' + person.emails[0] + '"')}` : null;
  const freezeRows = privacy.bureaus.map((bureau) => {
    const form = el("form", { class: "row" },
      el("select", { name: "status" },
        option("not_yet", "Not yet", bureau.status),
        option("frozen", "Frozen", bureau.status),
        option("checked", "Checked", bureau.status)),
      el("input", { name: "notedOn", type: "date", value: (bureau.notedOn || "").slice(0, 10) }),
      el("button", { class: "btn secondary", type: "submit" }, "Save"),
    );
    form.addEventListener("submit", async (event) => {
      event.preventDefault();
      const data = Object.fromEntries(new FormData(form).entries());
      await api(`/api/people/${person.id}/privacy/freezes/${bureau.id}`, {
        method: "PUT",
        body: JSON.stringify({ status: data.status, notedOn: data.notedOn || null }),
      });
      await viewPerson(person.id);
    });
    return el("div", { class: "broker-row" },
      el("div", {}, el("a", { href: bureau.url, target: "_blank", rel: "noreferrer" }, bureau.name), el("div", { class: "tiny" }, bureau.note), statusPill(bureau.status)),
      form);
  });
  const resultForm = el("form", { class: "row" },
    el("input", { name: "url", type: "url", placeholder: "https://…" }),
    el("select", { name: "status" }, option("requested", "Requested", "requested"), option("removed", "Removed", "")),
    el("button", { class: "btn secondary", type: "submit" }, "Log this result"),
  );
  resultForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(resultForm).entries());
    try {
      await api(`/api/people/${person.id}/privacy/results`, { method: "POST", body: JSON.stringify(data) });
      await viewPerson(person.id);
    } catch (error) {
      resultForm.prepend(banner(error.message, "error"));
    }
  });
  return el("section", {},
    el("h2", {}, "Search and credit"),
    el("p", {}, "Google's Results about you can ask Google to drop pages that show a phone, email, or home address. OffRecord does not sign in for you, and it does not store a Social Security number. A freeze is something you place at the bureau. This page only remembers the date you set."),
    el("div", { class: "row" },
      el("a", { class: "btn secondary", href: privacy.resultsAboutYou, target: "_blank", rel: "noreferrer" }, "Results about you"),
      el("a", { class: "btn secondary", href: `https://www.google.com/search?q=${searchName}`, target: "_blank", rel: "noreferrer" }, "Search this name"),
      emailSearch ? el("a", { class: "btn secondary", href: emailSearch, target: "_blank", rel: "noreferrer" }, "Search this email") : null),
    el("div", { class: "panel" }, resultForm, privacy.results.map((result) => el("div", {}, el("a", { href: result.url, target: "_blank", rel: "noreferrer" }, result.url), " ", statusPill(result.status), el("span", { class: "tiny" }, " " + day(result.notedOn))))),
    el("h2", {}, "Credit freezes"),
    el("div", { class: "panel" }, freezeRows),
  );
}

function optOutCheck(personId) {
  return {
    kind: "optout",
    brokersUrl: "/api/opt-out",
    brokersFrom: (payload) => payload.brokers || [],
    checkUrl: `/api/people/${personId}/opt-out/check`,
  };
}

async function viewOptOut() {
  const [list, people] = await Promise.all([
    api("/api/opt-out"),
    api("/api/people"),
  ]);
  const saved = await Promise.all(people.map(async (person) => {
    const reports = await api(`/api/people/${person.id}/reports?scope=optout`);
    return { person, latest: reports.at(-1) || null };
  }));
  const searchable = (list.brokers || []).filter((broker) => broker.searchUrl).length;
  main.replaceChildren(
    el("h1", {}, "Opt-out list"),
    el("p", { class: "lede" }, "Yael Writes's people-search opt-out list. The name check, the checkboxes, and the removal letters work the same way as the broker catalog. These sites stay off that list."),
    el("p", { class: "meta" }, `${(list.brokers || []).length} sites. ${searchable} have a public name-search page. Updated ${list.updated || "from the source list"}.`),
    el("p", { class: "meta" },
      "From ",
      el("a", { href: list.source, target: "_blank", rel: "noreferrer" }, "Yael Writes, Big Ass Data Broker Opt-Out List"),
      `. ${list.license || "CC BY-NC-SA 4.0"}.`,
      list.licenseUrl ? el("a", { href: list.licenseUrl, target: "_blank", rel: "noreferrer" }, " License") : null),
    people.length
      ? el("div", { class: "panel" }, saved.map(({ person, latest }) => el("div", { class: "broker-row" },
          el("div", {},
            el("strong", {}, person.fullName),
            latest ? el("div", { class: "tiny" }, `Last check ${when(latest.searchedAt)} · ${latest.listed} listed`) : el("div", { class: "tiny" }, "Not checked on this list yet."),
            el("div", { class: "row" },
              el("a", { class: "btn", href: `#/opt-out/${person.id}` }, "Check these sites"),
              latest ? el("a", { class: "btn secondary", href: `#/reports/${latest.id}` }, "Open the last check") : null)))))
      : el("div", { class: "panel" },
          el("p", {}, "Add a person first. The check uses the name on that file."),
          el("a", { class: "btn", href: "#/people/new" }, "Add a person")),
    ...(list.notes || []).map((note) => el("section", { class: "panel" },
      el("h2", {}, note.title),
      note.text ? el("div", { class: "optout-note" }, note.text) : null,
      (note.links || []).slice(0, 8).map((link) => el("div", {}, el("a", { href: link.url, target: "_blank", rel: "noreferrer" }, link.label || link.url))))),
  );
}

async function openSavedOrCheck(personId, options = {}) {
  const scope = options.kind === "optout" ? "optout" : "catalog";
  const reports = await api(`/api/people/${personId}/reports?scope=${scope}`);
  const latest = reports.at(-1);
  if (latest) {
    await viewReport(latest.id);
    return;
  }

  await viewNewReport(personId, options);
}

async function viewNewReport(personId, options = {}) {
  const [person, payload] = await Promise.all([
    api(`/api/people/${personId}`),
    api(options.brokersUrl || "/api/brokers"),
  ]);
  const brokers = options.brokersFrom ? options.brokersFrom(payload) : payload;
  const optOut = options.kind === "optout";
  const searchable = brokers.filter((broker) => broker.searchUrl && !broker.hidden);
  const hiddenCount = brokers.filter((broker) => broker.hidden).length;
  const targets = brokers;
  const rows = new Map();
  const list = el("div", { class: "panel" });
  let savedReportId = null;
  const latest = new Map();
  const pending = new Map();

  function actionsFor(brokerId, finding) {
    return {
      onResult: async (next) => {
        const updated = { ...finding, result: next, detail: "You marked this by hand.", removalRequested: !!finding.removalRequested };
        if (!savedReportId) {
          pending.set(brokerId, { ...(pending.get(brokerId) || {}), result: next });
          paint(brokerId, updated);
          return;
        }
        await api(`/api/reports/${savedReportId}/findings/${encodeURIComponent(brokerId)}`, {
          method: "PUT",
          body: JSON.stringify({ result: next }),
        });
        paint(brokerId, updated);
      },
      onRemoval: async (requested) => {
        const updated = { ...finding, removalRequested: requested };
        if (!savedReportId) {
          pending.set(brokerId, { ...(pending.get(brokerId) || {}), removalRequested: requested });
          paint(brokerId, updated);
          return;
        }
        await api(`/api/reports/${savedReportId}/findings/${encodeURIComponent(brokerId)}/removal`, {
          method: "PUT",
          body: JSON.stringify({ requested }),
        });
        paint(brokerId, updated);
      },
      onHidden: (hidden) => {
        if (hidden) hiddenNow.add(brokerId);
        else hiddenNow.delete(brokerId);
        arrange();
      },
    };
  }

  function paint(brokerId, finding) {
    const previous = latest.get(brokerId);
    const intent = pending.get(brokerId);
    const merged = {
      ...finding,
      result: intent?.result || (finding.result === "not_checked" && previous?.result && previous.result !== "not_checked" ? previous.result : finding.result),
      detail: intent?.result ? "You marked this by hand." : finding.detail,
      removalRequested: finding.removalRequested ?? intent?.removalRequested ?? previous?.removalRequested ?? false,
    };
    latest.set(brokerId, merged);
    const broker = brokerById.get(brokerId);
    const row = rows.get(brokerId);
    if (!row) return;
    const detail = merged.detail && merged.detail !== "Checking…" ? merged.detail : (broker?.searchUrl ? "Checking…" : "Removal or unsubscribe address only. Not opened by the name check.");
    const waiting = !merged.checkedUrl && merged.result === "not_checked" && broker?.searchUrl && !hiddenNow.has(brokerId);
    row.replaceChildren(
      el("div", {},
        el("strong", {}, broker?.name || merged.name || brokerId),
        " ",
        el("span", { class: "pill idle" }, categoryLabel(broker?.category)),
        " ",
        broker?.searchUrl ? null : el("span", { class: "pill idle" }, "Unsubscribe"),
        broker?.email ? el("span", { class: "pill warn" }, "Automatic email") : null,
        " ",
        ...siteMarks(broker),
        waiting ? el("span", { class: "pill idle" }, "Checking") : answerPill(merged.result, merged.checkedUrl),
        detail ? el("div", { class: "tiny" }, detail) : null,
        merged.checkedUrl ? el("div", {}, el("a", { href: merged.checkedUrl, target: "_blank", rel: "noreferrer" }, "Open the page")) : null,
        savedReportId && broker?.email ? el("button", { class: "btn secondary", type: "button", onclick: () => removeOne(brokerId, broker.name) }, "Remove") : null),
      manualMarks(brokerId, { ...merged, hidden: hiddenNow.has(brokerId) }, actionsFor(brokerId, merged)),
    );
    if (!bulk) arrange();
  }

  const hiddenNow = new Set(brokers.filter((broker) => broker.hidden).map((broker) => broker.id));
  const show = showSelect(categoriesIn(targets), priorityModes(targets));
  const brokerById = new Map(targets.map((broker) => [broker.id, broker]));
  let bulk = true;

  function arrange() {
    const mode = show.value;
    const counts = { all: 0, listed: 0, not_listed: 0, removal: 0, hidden: 0, none: 0, categories: {} };
    const items = [...rows.entries()].map(([id, row]) => {
      const broker = brokerById.get(id);
      const state = boxState(latest.get(id), hiddenNow.has(id), broker?.category, broker);
      tally(counts, state);
      return { id, row, state, name: broker?.name || id };
    });
    items.sort((a, b) => sortRank(mode, a.state) - sortRank(mode, b.state) || a.state.rank - b.state.rank || a.name.localeCompare(b.name));
    for (const item of items) {
      item.row.hidden = !shownFor(mode, item.state);
      list.append(item.row);
    }
    fillSortCounts(show, counts);
  }

  show.addEventListener("change", arrange);

  for (const broker of targets) {
    const row = el("div", { class: "broker-row" });
    rows.set(broker.id, row);
    list.append(row);
    paint(broker.id, {
      brokerId: broker.id,
      name: broker.name,
      result: "not_checked",
      detail: broker.hidden
        ? "Hidden from checks."
        : broker.searchUrl
          ? "Checking…"
          : "Removal or unsubscribe address only. Not opened by the name check.",
      checkedUrl: null,
      removalRequested: false,
    });
  }
  bulk = false;
  arrange();
  const summary = el("p", { class: "meta" }, `Showing ${brokers.length - hiddenCount} brokers. Checking ${searchable.length} name-search sites. ${hiddenCount} marked do not show again stay out of this list until you pick that sort.`);
  const engineNote = el("p", { class: "meta" }, "Name-search pages open in Chromium.");
  async function refreshEngine() {
    try {
      const engine = await api("/api/checks");
      engineNote.textContent = engine.detail;
    } catch {
      engineNote.textContent = "Name-search pages open in Chromium when it is installed.";
    }
  }
  main.replaceChildren(
    el("p", { class: "meta" }, el("a", { href: optOut ? "#/opt-out" : `#/people/${personId}` }, optOut ? "Back to the opt-out list" : "Back to the file")),
    el("h1", {}, optOut ? `Opt-out list for ${person.fullName}` : `Check ${person.fullName}`),
    el("p", { class: "lede" }, optOut
      ? "These sites stay off the broker catalog. Listed means the public name page showed a record. Remove writes the same letter the catalog uses. Do not show again is a separate list."
      : "Every broker is in this list. Listed means that site's public name page showed a record for this name. Do not show again is a separate list."),
    engineNote,
    summary,
    el("div", { class: "row" },
      el("button", { class: "btn", type: "button", onclick: () => removeListed().catch((error) => main.prepend(banner(error.message, "error"))) }, "Remove all listed")),
    el("p", { class: "meta" }, "Uncheck Requested removal to send that broker again. A failed letter, a draft, or any other earlier attempt stays on file."),
    el("div", { class: "searchbar" }, show),
    list,
  );
  refreshEngine();

  async function removeOne(brokerId, name) {
    if (!savedReportId) {
      main.prepend(banner("The check is still running. Use Remove after it finishes.", "error"));
      return;
    }
    try {
      const saved = await api(`/api/reports/${savedReportId}/removals/${encodeURIComponent(brokerId)}`, { method: "POST" });
      const current = latest.get(brokerId) || {};
      paint(brokerId, { ...current, removalRequested: true });
      const outcome = removalSentenceOne(saved, name);
      main.prepend(banner(outcome.text, outcome.error ? "error" : ""));
    } catch (error) {
      main.prepend(banner(error.message, "error"));
    }
  }

  async function removeListed() {
    if (!savedReportId) {
      main.prepend(banner("The check is still running. Remove all listed after it finishes.", "error"));
      return;
    }
    const batch = await api(`/api/reports/${savedReportId}/removals/listed`, { method: "POST" });
    for (const removal of batch.removals || []) {
      const current = latest.get(removal.brokerId) || {};
      paint(removal.brokerId, { ...current, removalRequested: true });
    }
    main.prepend(banner(removalSentence(batch), batch.failed && !batch.sent && !batch.outbox ? "error" : ""));
  }

  async function flushPending() {
    for (const [brokerId, intent] of pending) {
      if (intent.result) {
        try {
          await api(`/api/reports/${savedReportId}/findings/${encodeURIComponent(brokerId)}`, {
            method: "PUT",
            body: JSON.stringify({ result: intent.result }),
          });
        } catch (error) {
          main.prepend(banner(error.message, "error"));
        }
      }
      if (intent.removalRequested !== undefined) {
        try {
          await api(`/api/reports/${savedReportId}/findings/${encodeURIComponent(brokerId)}/removal`, {
            method: "PUT",
            body: JSON.stringify({ requested: intent.removalRequested }),
          });
        } catch (error) {
          main.prepend(banner(error.message, "error"));
        }
      }
    }
    pending.clear();
  }

  try {
    const response = await fetch(options.checkUrl || `/api/people/${personId}/reports/check`, {
      method: "POST",
      headers: { "X-OffRecord": "1" },
    });
    if (!response.ok) {
      const data = await response.json().catch(() => null);
      throw new Error(data?.error || "The check did not finish.");
    }
    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = "";
    let saved = null;
    const seen = new Map();
    const take = (text) => {
      for (const line of text.split("\n")) {
        if (!line.trim()) continue;
        const item = JSON.parse(line);
        if (item.reportId) {
          saved = item;
          savedReportId = item.reportId;
        }
        else {
          seen.set(item.brokerId, item.result);
          paint(item.brokerId, item);
        }
      }
    };
    while (true) {
      const chunk = await reader.read();
      buffer += decoder.decode(chunk.value || new Uint8Array(), { stream: !chunk.done });
      const lines = buffer.split("\n");
      buffer = chunk.done ? "" : (lines.pop() || "");
      take(lines.join("\n"));
      if (chunk.done) {
        take(buffer);
        break;
      }
    }
    if (savedReportId && pending.size) await flushPending();
    for (const [brokerId, finding] of latest) paint(brokerId, finding);
    await refreshEngine();
    const counted = [...seen.values()];
    summary.textContent = `Showing ${brokers.length - hiddenCount} brokers. ${counted.filter((result) => result === "listed").length} listed this name. ${counted.filter((result) => result === "not_listed").length} reported no record. ${counted.filter((result) => result === "not_checked").length} opened a page but gave no answer. Do not show again stays out until you pick that sort.`;
    if (saved?.reportId) {
      main.append(el("p", {}, el("a", { class: "btn", href: `#/reports/${saved.reportId}` }, "Open the saved report")));
    }
  } catch (error) {
    summary.replaceWith(banner(error.message, "error"));
  }
}

let reportShow = "all";

async function viewReport(id) {
  const report = await api(`/api/reports/${id}`);
  const payload = report.scope === "optout" ? await api("/api/opt-out") : await api("/api/brokers");
  const brokers = report.scope === "optout" ? payload.brokers : payload;
  const byId = new Map(brokers.map((broker) => [broker.id, broker]));
  const removals = await api(`/api/reports/${id}/removals`);
  const previewBox = el("div");
  const list = el("div", { class: "panel" });
  const show = showSelect(categoriesIn(brokers), priorityModes(brokers));
  show.value = reportShow;

  function findingRow(finding) {
    const broker = byId.get(finding.brokerId);
    return el("div", { class: "broker-row" },
      el("div", {},
        el("strong", {}, broker?.name || finding.brokerId),
        " ",
        el("span", { class: "pill idle" }, categoryLabel(broker?.category)),
        " ",
        answerPill(finding.result, finding.checkedUrl),
        ...siteMarks(broker),
        broker?.email ? el("span", { class: "pill warn" }, "Automatic email") : null,
        el("div", { class: "tiny" }, finding.detail || broker?.email || "No removal email. Use the opt-out page."),
        finding.checkedUrl ? el("div", {}, el("a", { href: finding.checkedUrl, target: "_blank", rel: "noreferrer" }, "Open the page")) : null,
        broker?.optOutUrl ? el("div", {}, el("a", { href: broker.optOutUrl, target: "_blank", rel: "noreferrer" }, "Removal page")) : null,
        broker?.email ? el("button", { class: "btn secondary", type: "button", onclick: () => removeOne(broker.id).catch((error) => main.prepend(banner(error.message, "error"))) }, "Remove") : null),
      manualMarks(finding.brokerId, finding, {
        onResult: async (next) => {
          await api(`/api/reports/${id}/findings/${encodeURIComponent(finding.brokerId)}`, {
            method: "PUT",
            body: JSON.stringify({ result: next }),
          });
          await viewReport(id);
        },
        onRemoval: async (requested) => {
          await api(`/api/reports/${id}/findings/${encodeURIComponent(finding.brokerId)}/removal`, {
            method: "PUT",
            body: JSON.stringify({ requested }),
          });
          await viewReport(id);
        },
        onHidden: () => viewReport(id),
      }));
  }

  const findingByBroker = new Map(report.findings.map((finding) => [finding.brokerId.toLowerCase(), finding]));
  const entries = brokers.map((broker) => {
    const finding = findingByBroker.get(broker.id.toLowerCase());
    return {
      finding: {
        brokerId: broker.id,
        result: finding?.result || "not_checked",
        detail: finding?.detail || (broker.searchUrl ? "Not on this report." : "Removal or unsubscribe address only. Not opened by the name check."),
        checkedUrl: finding?.checkedUrl || null,
        removalRequested: !!finding?.removalRequested,
        hidden: !!broker.hidden,
      },
      name: broker.name,
    };
  });
  const rows = new Map(entries.map((entry) => [entry.finding.brokerId, { ...entry, row: findingRow(entry.finding) }]));

  function arrangeReport() {
    reportShow = show.value;
    const counts = { all: 0, listed: 0, not_listed: 0, removal: 0, hidden: 0, none: 0, categories: {} };
    const items = [...rows.values()].map((item) => {
      const state = boxState(item.finding, item.finding.hidden, byId.get(item.finding.brokerId)?.category, byId.get(item.finding.brokerId));
      tally(counts, state);
      return { ...item, state };
    });
    items.sort((a, b) => sortRank(reportShow, a.state) - sortRank(reportShow, b.state) || a.state.rank - b.state.rank || a.name.localeCompare(b.name));
    for (const item of items) {
      item.row.hidden = !shownFor(reportShow, item.state);
      list.append(item.row);
    }
    fillSortCounts(show, counts);
  }

  show.addEventListener("change", arrangeReport);
  arrangeReport();

  async function removeOne(brokerId) {
    const saved = await api(`/api/reports/${id}/removals/${encodeURIComponent(brokerId)}`, { method: "POST" });
    await viewReport(id);
    const outcome = removalSentenceOne(saved);
    main.prepend(banner(outcome.text, outcome.error ? "error" : ""));
  }

  async function removeListed() {
    const batch = await api(`/api/reports/${id}/removals/listed`, { method: "POST" });
    await viewReport(id);
    main.prepend(banner(removalSentence(batch), batch.failed && !batch.sent && !batch.outbox ? "error" : ""));
  }

  async function preview() {
    previewBox.replaceChildren(el("p", { class: "meta" }, "Preparing the letters…"));
    const letters = await api(`/api/reports/${id}/preview`, { method: "POST" });
    previewBox.replaceChildren(...letters.map((letter) => el("article", { class: "panel" },
      el("h3", {}, letter.brokerName),
      el("p", { class: "meta" }, `To ${letter.to}`),
      el("p", {}, letter.subject),
      el("pre", { class: "letter" }, letter.body))));
  }

  async function send() {
    const batch = await api(`/api/reports/${id}/removals`, { method: "POST" });
    location.hash = `#/reports/${id}`;
    await viewReport(id);
    main.prepend(banner(`Recorded ${batch.recorded}. Sent ${batch.sent}. Gmail drafts ${batch.gmail || 0}. Drafts ${batch.outbox}. Failed ${batch.failed}.`));
  }

  main.replaceChildren(
    el("p", { class: "meta" }, el("a", { href: report.scope === "optout" ? "#/opt-out" : `#/people/${report.personId}` }, report.scope === "optout" ? "Back to the opt-out list" : "Back to the file")),
    el("h1", {}, when(report.searchedAt)),
    el("p", { class: "lede" }, `${report.scope === "optout" ? "Opt-out list. " : ""}${report.trigger === "scheduled" ? "Scheduled re-run" : "Report"}. ${report.listed} listed, ${report.notListed} not listed, ${report.notChecked} not checked.`),
    el("div", { class: "row" },
      el("a", { class: "btn", href: report.scope === "optout" ? `#/opt-out/${report.personId}/new` : `#/people/${report.personId}/report/new` }, "Check again"),
      el("button", { class: "btn secondary", type: "button", onclick: () => preview().catch((error) => previewBox.replaceChildren(banner(error.message, "error"))) }, "Read the letters"),
      el("button", { class: "btn", type: "button", onclick: () => send().catch((error) => main.prepend(banner(error.message, "error"))) }, "Record removal requests"),
      el("button", { class: "btn", type: "button", onclick: () => removeListed().catch((error) => main.prepend(banner(error.message, "error"))) }, "Remove all listed")),
    el("p", { class: "meta" }, "Uncheck Requested removal to send that broker again. A failed letter, a draft, or any other earlier attempt stays on file."),
    previewBox,
    el("div", { class: "searchbar" }, show),
    el("p", { class: "meta" }, "Every broker is listed. Do not show again stays out of the other sorts."),
    list,
    el("h2", {}, "Letters already logged"),
    removals.length
      ? el("ul", {}, removals.map((removal) => el("li", {},
          el("a", { href: `#/removals/${removal.id}` }, `${removal.brokerName} · ${removal.status}`),
          removal.error ? el("div", { class: "tiny" }, removal.error) : null)))
      : el("p", {}, "None yet."),
  );
}

async function viewLetter(id) {
  const letter = await api(`/api/removals/${id}`);
  main.replaceChildren(
    el("p", { class: "meta" }, el("a", { href: `#/reports/${letter.reportId}` }, "Back to the report")),
    el("h1", {}, letter.brokerName),
    el("p", {}, statusPill(letter.status)),
    el("p", { class: "meta" }, `${when(letter.createdAt)} · To ${letter.to} · From ${letter.from}`),
    letter.error ? banner(letter.error, "error") : "",
    letter.status === "saved_to_outbox" ? el("p", {}, el("a", { class: "btn", href: `/api/removals/${letter.id}/draft` }, "Open draft")) : null,
    letter.status === "saved_to_outbox" ? el("p", { class: "meta" }, "Nothing was emailed. Open the draft in your mail program and send it.") : null,
    letter.status === "gmail_draft" ? el("p", {}, el("a", { class: "btn", href: "https://mail.google.com/mail/u/0/#drafts", target: "_blank", rel: "noreferrer" }, "Open Gmail drafts")) : null,
    letter.status === "gmail_draft" ? el("p", { class: "meta" }, "The letter is in Gmail drafts. Nothing was emailed.") : null,
    confirmationForm(letter),
    el("h2", {}, letter.subject),
    el("pre", { class: "letter" }, letter.body || ""),
  );
}

function confirmationForm(letter) {
  const note = el("input", { name: "note", placeholder: "What came back, if it failed" });
  async function record(confirmed) {
    const saved = await api(`/api/removals/${letter.id}/confirmation`, {
      method: "POST",
      body: JSON.stringify({ confirmed, note: note.value }),
    });
    await viewLetter(saved.id);
    main.prepend(saved.error && !confirmed ? banner(saved.error, "error") : banner(confirmed ? "Confirmation logged." : "Confirmation error logged."));
  }
  return el("div", { class: "row" },
    note,
    el("button", { class: "btn", type: "button", onclick: () => record(true).catch((error) => main.prepend(banner(error.message, "error"))) }, "Broker confirmed"),
    el("button", { class: "btn secondary", type: "button", onclick: () => record(false).catch((error) => main.prepend(banner(error.message, "error"))) }, "Log confirmation error"));
}

async function viewBrokers() {
  const brokers = await api("/api/brokers");
  const list = el("div");
  const query = el("input", { type: "search", placeholder: "Search the catalog" });
  const kind = el("select", { "aria-label": "Sort" },
    el("optgroup", { label: "What they publish" },
      el("option", { value: "all" }, "All brokers"),
      el("option", { value: "search" }, "Name search only"),
      el("option", { value: "removal" }, "Removal address only"),
      el("option", { value: "hidden" }, "Do not show again")),
    el("optgroup", { label: "Category" },
      ...categoriesIn(brokers).map((category) => el("option", { value: `category:${category}` }, categoryLabel(category)))));
  const nameSearch = brokers.filter((broker) => broker.searchUrl).length;
  function paint() {
    const needle = query.value.trim().toLowerCase();
    const matched = brokers.filter((broker) => {
      if (kind.value === "hidden") return broker.hidden;
      if (broker.hidden) return false;
      if (kind.value === "search" && !broker.searchUrl) return false;
      if (kind.value === "removal" && broker.searchUrl) return false;
      if (kind.value.startsWith("category:") && (broker.category || "other") !== kind.value.slice("category:".length)) return false;
      return `${broker.name} ${broker.email} ${broker.category} ${broker.optOutUrl || ""}`.toLowerCase().includes(needle);
    });
    list.replaceChildren(el("p", { class: "meta" }, `${brokers.length} in the catalog. ${nameSearch} are opened by a name check. Showing ${matched.length}.`), ...matched.map((broker) => el("div", { class: "broker-row" },
      el("div", {},
        el("strong", {}, broker.name),
        broker.custom ? el("span", { class: "pill idle" }, "Added by you") : null,
        broker.searchUrl ? el("span", { class: "pill" }, "Name search") : el("span", { class: "pill idle" }, "Unsubscribe"),
        broker.email ? el("span", { class: "pill warn" }, "Automatic email") : null,
        broker.hidden ? el("span", { class: "pill warn" }, "Hidden from checks") : null,
        el("div", { class: "tiny" }, `${categoryLabel(broker.category)} · ${broker.email || "No removal email"}`),
        broker.optOutUrl ? el("div", {}, el("a", { href: broker.optOutUrl, target: "_blank", rel: "noreferrer" }, "Removal page")) : null,
        el("label", { class: "check" }, (() => {
          const box = el("input", { type: "checkbox" });
          box.checked = broker.hidden;
          box.addEventListener("change", () => {
            api(`/api/brokers/${encodeURIComponent(broker.id)}/visibility`, {
              method: "PUT",
              body: JSON.stringify({ hidden: box.checked }),
            }).then(() => viewBrokers()).catch((error) => main.prepend(banner(error.message, "error")));
          });
          return box;
        })(), "Do not show again")))));
  }
  query.addEventListener("input", paint);
  kind.addEventListener("change", paint);
  paint();
  const form = el("form", { class: "fields" },
    field("Name", input("name")),
    field("Privacy email", input("email", "", "email")),
    field("Website", input("website", "", "url")),
    field("Opt-out page", input("optOutUrl", "", "url")),
    field("Region", input("region", "us")),
    field("Category", input("category", "custom")),
    el("button", { class: "btn", type: "submit" }, "Add broker"),
  );
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(form).entries());
    try {
      await api("/api/brokers", { method: "POST", body: JSON.stringify(data) });
      await viewBrokers();
    } catch (error) {
      form.prepend(banner(error.message, "error"));
    }
  });
  main.replaceChildren(
    el("h1", {}, "Brokers"),
    el("p", { class: "lede" }, "Name-search pages and removal addresses are kept on this computer. Add a broker if someone you care about is missing."),
    el("div", { class: "panel" }, el("h2", {}, "Add one"), form),
    el("div", { class: "searchbar" }, query, kind),
    el("div", { class: "panel" }, list),
  );
}

async function viewMail() {
  const [mail, entries] = await Promise.all([
    api("/api/mail"),
    api("/api/logs/unsubscribe"),
  ]);
  const attempts = entries.slice(0, 12);
  const form = el("form", { class: "stack" },
    el("div", { class: "fields" },
      field("Delivery", el("select", { name: "delivery" },
        option("gmail", "Drafts in Gmail", mail.delivery),
        option("outbox", "Folder on this computer", mail.delivery),
        option("smtp", "SMTP", mail.delivery))),
      field("SMTP host", input("host", mail.host || "smtp.gmail.com")),
      field("Port", input("port", String(mail.port || 587), "number")),
      field("Username", input("username", mail.username)),
      field("From address", input("from", mail.from, "email")),
      field(mail.passwordSet ? "App password (leave blank to keep the saved one)" : "App password", el("input", { name: "password", type: "password", autocomplete: "new-password" })),
    ),
    el("label", { class: "check" }, el("input", { type: "checkbox", name: "armed", checked: mail.armed ? "checked" : null }), "Arm sending. Scheduled re-runs will email brokers still marked listed."),
    el("p", { class: "meta" }, "Gmail drafts use imap.gmail.com on port 993. The host and port above are for SMTP. Gmail accepts an app password from https://myaccount.google.com/apppasswords, not the account password."),
    el("p", { class: "meta" }, "Port 465 uses implicit TLS. Other ports use STARTTLS. A connection without TLS is refused. The password is encrypted in the local data folder and is not shown again."),
    el("p", { class: "meta" }, mail.delivery === "gmail"
      ? "Remove places each letter in Gmail Drafts for this username. The drafts folder on this computer is not used."
      : `Letters are saved in the drafts folder under ${mail.dataDirectory}.`),
    el("button", { class: "btn", type: "submit" }, "Save mail"),
    mail.delivery === "gmail" ? el("button", { class: "btn secondary", type: "button", id: "draft-test" }, "Place a test draft in Gmail") : null,
  );
  form.querySelector("#draft-test")?.addEventListener("click", async () => {
    try {
      const result = await api("/api/mail/draft-test", { method: "POST", body: "{}" });
      main.prepend(banner(`Gmail accepted "${result.subject}" in ${result.folder} for ${result.account} through imap.gmail.com port 993. That folder now has ${result.count}. Refresh Gmail while signed in as ${result.account}.`));
    } catch (error) {
      main.prepend(banner(error.message, "error"));
    }
  });
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(form).entries());
    data.port = Number(data.port);
    data.armed = data.delivery === "smtp" && data.armed === "on";
    if (!data.password) data.password = null;
    try {
      await api("/api/mail", { method: "PUT", body: JSON.stringify(data) });
      await viewMail();
      main.prepend(banner("Mail settings saved."));
    } catch (error) {
      form.prepend(banner(error.message, "error"));
    }
  });
  main.replaceChildren(
    el("h1", {}, "Mail"),
    el("p", { class: "lede" }, "With a Gmail address and an app password saved, Remove puts each letter in that account's Drafts folder. The folder on this computer is only used when Gmail is not filled in."),
    el("div", { class: "panel" }, form),
    el("h2", {}, "Recent mail attempts"),
    el("p", { class: "meta" }, `Saved in logs/unsubscribe.log under ${mail.dataDirectory}.`),
    el("div", { class: "panel" }, attempts.length
      ? attempts.map((entry) => el("div", { class: "broker-row" },
          el("div", {},
            el("strong", {}, entry.broker),
            " ",
            el("span", { class: "pill listed" }, entry.kind),
            " ",
            statusPill(entry.outcome === "error" ? "failed" : entry.outcome),
            el("div", { class: "tiny" }, `${when(entry.at)}${entry.error ? ` · ${entry.error}` : ""}`))))
      : el("p", {}, "No mail attempts yet.")),
  );
}

window.addEventListener("hashchange", () => { render(); });
render();
