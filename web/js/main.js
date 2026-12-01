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
  hide.addEventListener("change", () => {
    api(`/api/brokers/${encodeURIComponent(brokerId)}/visibility`, {
      method: "PUT",
      body: JSON.stringify({ hidden: true }),
    }).then(actions.onHidden).catch((error) => main.prepend(banner(error.message, "error")));
  });
  return el("div", { class: "marks" },
    el("label", { class: "check" }, listed, "Manual: listed"),
    el("label", { class: "check" }, notListed, "Manual: not listed"),
    el("label", { class: "check" }, removal, "Requested removal"),
    el("label", { class: "check" }, hide, "Do not show again"));
}

function statusPill(status) {
  const map = {
    sent: ["Sent", "clear"],
    saved_to_outbox: ["Saved in the outbox", "warn"],
    failed: ["Failed", "listed"],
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
    else if (route === "/mail") await viewMail();
    else if (/^\/people\/[0-9a-f-]+$/i.test(route)) await viewPerson(route.split("/")[2]);
    else if (/^\/people\/[0-9a-f-]+\/report$/i.test(route)) await viewNewReport(route.split("/")[2]);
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
    desk.armed
      ? banner("Sending is armed. A re-run will email brokers that are still marked listed.")
      : banner(`Sending is off. Removal requests are recorded ${desk.delivery === "outbox" ? "in the local outbox" : "only after you arm SMTP"}.`),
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
      field("Street address", input("address", person?.address)),
      field("City", input("city", person?.city)),
      field("State or region", input("region", person?.region)),
      field("Postal code", input("postalCode", person?.postalCode)),
      field("Country", input("country", person?.country)),
      field("Phone", input("phone", person?.phone)),
      field("Date of birth", input("dateOfBirth", person?.dateOfBirth?.slice?.(0, 10) || person?.dateOfBirth || "", "date")),
      field("Letter", el("select", { name: "letter" },
        option("generic", "Generic", person?.letter),
        option("gdpr", "GDPR", person?.letter),
        option("ccpa", "CCPA", person?.letter))),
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
    el("p", { class: "lede" }, "These details are what a removal letter will say. They stay in the local database on this computer."),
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
          const locked = row.lastRemoval && row.lastRemoval.status !== "requested";
          box.checked = !!row.lastRemoval;
          box.disabled = locked || !latest;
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
            : row.lastRemoval?.status === "saved_to_outbox"
              ? "outbox"
              : row.lastRemoval?.status === "requested"
                ? "requested removal"
                : "failed";
          return el("tr", {},
            el("td", {}, el("strong", {}, row.broker.name), el("div", { class: "tiny" }, row.broker.category)),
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
      el("a", { class: "btn", href: `#/people/${id}/report` }, "Check who has them listed"),
      el("a", { class: "btn secondary", href: `#/people/${id}` , onclick: (event) => { event.preventDefault(); viewPersonForm(person); } }, "Edit details")),
    el("h2", {}, "Re-run"),
    el("p", { class: "meta" }, "The first check runs when you ask for it. A re-run checks the same sites again and emails a broker only when sending is armed."),
    el("div", { class: "panel" }, scheduleForm),
    el("h2", {}, "Are they still listed?"),
    rows,
    el("h2", {}, "Reports"),
    file.reports.length
      ? el("ul", {}, [...file.reports].reverse().map((report) => el("li", {},
          el("a", { href: `#/reports/${report.id}` }, `${when(report.searchedAt)} · ${report.trigger} · ${report.listed} listed`))))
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

async function viewNewReport(personId) {
  const [person, brokers] = await Promise.all([
    api(`/api/people/${personId}`),
    api("/api/brokers"),
  ]);
  const searchable = brokers.filter((broker) => broker.searchUrl);
  const hiddenSearch = searchable.filter((broker) => broker.hidden).length;
  const targets = searchable.filter((broker) => !broker.hidden);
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
      onHidden: () => rows.get(brokerId)?.remove(),
    };
  }

  function paint(brokerId, finding) {
    const previous = latest.get(brokerId);
    const intent = pending.get(brokerId);
    const merged = {
      ...finding,
      result: intent?.result || finding.result,
      detail: intent?.result ? "You marked this by hand." : finding.detail,
      removalRequested: finding.removalRequested ?? intent?.removalRequested ?? previous?.removalRequested ?? false,
    };
    latest.set(brokerId, merged);
    const broker = targets.find((item) => item.id === brokerId);
    const row = rows.get(brokerId);
    if (!row) return;
    const detail = merged.detail && merged.detail !== "Checking…" ? merged.detail : (merged.checkedUrl ? "" : "Checking…");
    row.replaceChildren(
      el("div", {},
        el("strong", {}, broker?.name || merged.name || brokerId),
        " ",
        merged.checkedUrl || merged.result !== "not_checked" ? answerPill(merged.result, merged.checkedUrl) : el("span", { class: "pill idle" }, "Checking"),
        detail ? el("div", { class: "tiny" }, detail) : null,
        merged.checkedUrl ? el("div", {}, el("a", { href: merged.checkedUrl, target: "_blank", rel: "noreferrer" }, "Open the page")) : null),
      manualMarks(brokerId, merged, actionsFor(brokerId, merged)),
    );
    if (merged.result === "listed") {
      list.prepend(row);
    }
  }

  for (const broker of targets) {
    const row = el("div", { class: "broker-row" });
    rows.set(broker.id, row);
    list.append(row);
    paint(broker.id, { brokerId: broker.id, name: broker.name, result: "not_checked", detail: "Checking…", checkedUrl: null, removalRequested: false });
  }
  const summary = el("p", { class: "meta" }, `Checking ${targets.length} name-search sites out of ${brokers.length} brokers. ${brokers.length - searchable.length} have only a removal or unsubscribe address and are not opened.${hiddenSearch ? ` ${hiddenSearch} name-search sites are hidden.` : ""} Results appear as each site answers.`);
  main.replaceChildren(
    el("p", { class: "meta" }, el("a", { href: `#/people/${personId}` }, "Back to the file")),
    el("h1", {}, `Check ${person.fullName}`),
    el("p", { class: "lede" }, "Each row is one broker. Listed means that site's public name page showed a record for this name."),
    summary,
    list,
  );

  async function flushPending() {
    for (const [brokerId, intent] of pending) {
      if (intent.result) {
        await api(`/api/reports/${savedReportId}/findings/${encodeURIComponent(brokerId)}`, {
          method: "PUT",
          body: JSON.stringify({ result: intent.result }),
        });
      }
      if (intent.removalRequested !== undefined) {
        await api(`/api/reports/${savedReportId}/findings/${encodeURIComponent(brokerId)}/removal`, {
          method: "PUT",
          body: JSON.stringify({ requested: intent.removalRequested }),
        });
      }
    }
    pending.clear();
  }

  try {
    const response = await fetch(`/api/people/${personId}/reports/check`, {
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
    const counted = [...seen.values()];
    summary.textContent = `${counted.filter((result) => result === "listed").length} listed this name. ${counted.filter((result) => result === "not_listed").length} reported no record. ${counted.filter((result) => result === "not_checked").length} opened a page but gave no answer. Use the boxes to mark a page you opened yourself, or hide a site that asks for money or registration.`;
    if (saved?.reportId) {
      main.append(el("p", {}, el("a", { class: "btn", href: `#/reports/${saved.reportId}` }, "Open the saved report")));
    }
  } catch (error) {
    summary.replaceWith(banner(error.message, "error"));
  }
}

async function viewReport(id) {
  const report = await api(`/api/reports/${id}`);
  const brokers = await api("/api/brokers");
  const byId = new Map(brokers.map((broker) => [broker.id, broker]));
  const removals = await api(`/api/reports/${id}/removals`);
  const visible = report.findings.filter((finding) => !byId.get(finding.brokerId)?.hidden);
  const hiddenCount = report.findings.length - visible.length;
  const listed = visible.filter((finding) => finding.result === "listed");
  const notListed = visible.filter((finding) => finding.result === "not_listed");
  const unanswered = visible.filter((finding) => finding.result === "not_checked" && finding.checkedUrl);
  const skipped = visible.filter((finding) => finding.result === "not_checked" && !finding.checkedUrl);
  const previewBox = el("div");

  function findingRow(finding) {
    const broker = byId.get(finding.brokerId);
    return el("div", { class: "broker-row" },
      el("div", {},
        el("strong", {}, broker?.name || finding.brokerId),
        " ",
        answerPill(finding.result, finding.checkedUrl),
        el("div", { class: "tiny" }, finding.detail || broker?.email || "No removal email. Use the opt-out page."),
        finding.checkedUrl ? el("div", {}, el("a", { href: finding.checkedUrl, target: "_blank", rel: "noreferrer" }, "Open the page")) : null,
        broker?.optOutUrl ? el("div", {}, el("a", { href: broker.optOutUrl, target: "_blank", rel: "noreferrer" }, "Removal page")) : null),
      manualMarks(finding.brokerId, { ...finding, removalRequested: removals.some((removal) => removal.brokerId === finding.brokerId) }, {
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
    main.prepend(banner(`Recorded ${batch.recorded}. Sent ${batch.sent}. Outbox ${batch.outbox}. Failed ${batch.failed}.`));
  }

  main.replaceChildren(
    el("p", { class: "meta" }, el("a", { href: `#/people/${report.personId}` }, "Back to the file")),
    el("h1", {}, when(report.searchedAt)),
    el("p", { class: "lede" }, `${report.trigger === "scheduled" ? "Scheduled re-run" : "Report"}. ${report.listed} listed, ${report.notListed} not listed, ${report.notChecked} not checked.`),
    el("div", { class: "row" },
      el("button", { class: "btn secondary", type: "button", onclick: () => preview().catch((error) => previewBox.replaceChildren(banner(error.message, "error"))) }, "Read the letters"),
      el("button", { class: "btn", type: "button", onclick: () => send().catch((error) => main.prepend(banner(error.message, "error"))) }, "Record removal requests")),
    previewBox,
    el("h2", {}, "Listed"),
    el("div", { class: "panel" }, listed.length ? listed.map(findingRow) : el("p", {}, "No people-search page showed a record. A removal request would not name a broker.")),
    el("h2", {}, "Not listed"),
    el("div", { class: "panel" }, notListed.length ? notListed.map(findingRow) : el("p", {}, "No site reported a clear miss.")),
    el("h2", {}, "No answer"),
    el("p", { class: "meta" }, "These pages opened, but a popup, a payment wall, or an agreement stopped a yes or no. Mark the result after you look, or hide a site that asks for money or registration."),
    el("div", { class: "panel" }, unanswered.length ? unanswered.map(findingRow) : el("p", {}, "Every opened page returned a yes or a no.")),
    hiddenCount ? el("p", { class: "meta" }, `${hiddenCount} sites are hidden from checks. Restore one from Brokers.`) : null,
    el("p", { class: "meta" }, skipped.length
      ? `${skipped.length} rows on this report had no name-search page.`
      : "Brokers with only a removal or unsubscribe address are on the Brokers page. They are not part of this name check."),
    el("h2", {}, "Letters already logged"),
    removals.length
      ? el("ul", {}, removals.map((removal) => el("li", {}, el("a", { href: `#/removals/${removal.id}` }, `${removal.brokerName} · ${removal.status}`))))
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
    el("h2", {}, letter.subject),
    el("pre", { class: "letter" }, letter.body || ""),
  );
}

async function viewBrokers() {
  const brokers = await api("/api/brokers");
  const list = el("div");
  const query = el("input", { type: "search", placeholder: "Search the catalog" });
  const kind = el("select", {},
    el("option", { value: "all" }, "All brokers"),
    el("option", { value: "search" }, "Name search only"),
    el("option", { value: "removal" }, "Removal address only"));
  const nameSearch = brokers.filter((broker) => broker.searchUrl).length;
  function paint() {
    const needle = query.value.trim().toLowerCase();
    const matched = brokers.filter((broker) => {
      if (kind.value === "search" && !broker.searchUrl) return false;
      if (kind.value === "removal" && broker.searchUrl) return false;
      return `${broker.name} ${broker.email} ${broker.category} ${broker.optOutUrl || ""}`.toLowerCase().includes(needle);
    });
    list.replaceChildren(el("p", { class: "meta" }, `${brokers.length} in the catalog. ${nameSearch} are opened by a name check. Showing ${matched.length}.`), ...matched.map((broker) => el("div", { class: "broker-row" },
      el("div", {},
        el("strong", {}, broker.name),
        broker.custom ? el("span", { class: "pill idle" }, "Added by you") : null,
        broker.searchUrl ? el("span", { class: "pill" }, "Name search") : el("span", { class: "pill idle" }, "Unsubscribe"),
        broker.hidden ? el("span", { class: "pill warn" }, "Hidden from checks") : null,
        el("div", { class: "tiny" }, `${broker.category} · ${broker.email || "No removal email"}`),
        broker.optOutUrl ? el("div", {}, el("a", { href: broker.optOutUrl, target: "_blank", rel: "noreferrer" }, "Removal page")) : null,
        broker.searchUrl ? el("label", { class: "check" }, (() => {
          const box = el("input", { type: "checkbox" });
          box.checked = broker.hidden;
          box.addEventListener("change", () => {
            api(`/api/brokers/${encodeURIComponent(broker.id)}/visibility`, {
              method: "PUT",
              body: JSON.stringify({ hidden: box.checked }),
            }).then(() => viewBrokers()).catch((error) => main.prepend(banner(error.message, "error")));
          });
          return box;
        })(), "Do not show again") : null))));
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
    el("p", { class: "lede" }, "Name-search pages come from the v4 broker file. Removal and unsubscribe addresses from that file and from digisamroc/eraser are kept on this computer. Add a broker if someone you care about is missing."),
    el("div", { class: "panel" }, el("h2", {}, "Add one"), form),
    el("div", { class: "searchbar" }, query, kind),
    el("div", { class: "panel" }, list),
  );
}

async function viewMail() {
  const mail = await api("/api/mail");
  const form = el("form", { class: "stack" },
    el("div", { class: "fields" },
      field("Delivery", el("select", { name: "delivery" },
        option("outbox", "Outbox on this computer", mail.delivery),
        option("smtp", "SMTP", mail.delivery))),
      field("SMTP host", input("host", mail.host || "smtp.gmail.com")),
      field("Port", input("port", String(mail.port || 587), "number")),
      field("Username", input("username", mail.username)),
      field("From address", input("from", mail.from, "email")),
      field(mail.passwordSet ? "App password (leave blank to keep the saved one)" : "App password", el("input", { name: "password", type: "password", autocomplete: "new-password" })),
    ),
    el("label", { class: "check" }, el("input", { type: "checkbox", name: "armed", checked: mail.armed ? "checked" : null }), "Arm sending. Scheduled re-runs will email brokers still marked listed."),
    el("p", { class: "meta" }, "Port 465 uses implicit TLS. Other ports use STARTTLS. A connection without TLS is refused. The password is encrypted in the local data folder and is not shown again."),
    el("p", { class: "meta" }, `Database and outbox: ${mail.dataDirectory}`),
    el("button", { class: "btn", type: "submit" }, "Save mail"),
  );
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(form).entries());
    data.port = Number(data.port);
    data.armed = data.armed === "on";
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
    el("p", { class: "lede" }, "Leave delivery on the outbox until you have read a letter. To prove the mailbox works, add a broker whose address is your own inbox, arm sending, and record one request."),
    el("div", { class: "panel" }, form),
  );
}

window.addEventListener("hashchange", () => { render(); });
render();
