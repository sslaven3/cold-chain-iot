# Build Brief: Craft Beer Supply Chain Quality Auditor (Prototype)

This document merges the class project brief, the team's requirements spec, and prior planning notes into a single spec an AI coding assistant can build from directly. It is scoped for a **2-day clickable prototype**, not a production system.

---

## 1. Project Context

**App idea:** Craft Beer Supply Chain Manager & Quality Auditor
**Client (fictional, for the pitch):** West Virginia Independent Craft Brewers Association (WVICBA)
**Course:** WVU SENG 574, sponsored by the West Virginia High Technology Foundation

**What the client does:** WVICBA manages regional storage, packaging logistics, and freight delivery for independent brewers, partnering directly with brewery owners to handle delivery to grocery stores, taprooms, and bottle/can shops across the region.

**Problem:** Microbreweries often self-distribute or use small third-party carriers and lack specialized refrigerated trucks. Summer heat spikes and winter freezes during transit can ruin shipments (oxidation/"skunking" from heat, sediment "crashing" from freezing). A few bad shipments can seriously hurt a small brewery, and retailers currently have no way to tell who is at fault when a shipment arrives degraded.

**Objective:** Build an internal Supply Chain Quality Audit dashboard so the WVICBA quality control team can log shipped batches, cross-reference ship dates against NOAA/NWS weather data, and automatically flag high-risk thermal events — giving WVICBA evidence to hold freight carriers accountable and protect product quality.

---

## 2. Prototype Framing (important for the AI building this)

This is a **2-day hackathon-style demo**, not the real system. The goal is a **clickable prototype that convinces judges the team understands the workflow and could build the real thing** — not a working integration.

- **Fake the hard integrations** (NOAA GHCN-D, Google Maps Routes API). Spend the time budget on screens and logic that tell the story.
- **No real backend.** Keep all "data" in a local JSON file or in-memory array/state. Nothing to deploy, configure, or break live.
- **One app covers "web and mobile."** Phase 1 is a responsive web app anyway — build one React (or plain HTML/JS) app that also demos cleanly in a mobile browser.
- **Skip:** authentication/roles, push notifications, real API keys, Phase 2 mobile-native work.
- **Optional stretch (only if time remains):** the shelf-life calculator (Requirement #4) — it's fully hardcoded and cheap to add, so it's a good filler feature but not core.

### Golden path to build (in priority order)
1. Shipment entry form
2. Weather flag logic against a small hardcoded lookup table (not a live API call)
3. Dashboard with filterable list and flag status
4. Review flow (reviewer sets an outcome)
5. Canned PDF/CSV export button
6. *(Stretch)* Shelf-life calculator

### Demo script the UI should support (3–4 minutes)
1. Enter a new shipment.
2. Watch it get auto-flagged for heat (or freeze) risk.
3. Open it as a reviewer and set a review outcome.
4. Filter the dashboard by carrier/route/date/flag type.
5. Export a report (PDF or CSV) with the NOAA disclaimer.

Be ready to state plainly which parts are mocked (NOAA, Google Maps, auth) and what a real build would swap in.

---

## 3. Functional Requirements

### 3.1 Shipment Entry & Routing
Fields to capture on a short, validated form:
- Beer name
- Brewer
- Batch ID
- Departure date
- Container type (e.g., can, bottle, keg)
- Packaging material
- Carrier (self-distributed or third-party) + carrier name
- Pickup location / ZIP
- Destination ZIP code

On submit, the system (mocked) calculates an estimated route time/ETA (stand-in for the Google Maps Routes API) and immediately runs the weather-flagging logic below.

### 3.2 Weather Lookup & Threshold Rules ("Route Climate Auditor")
- Look up the closest weather station to both pickup and destination (mocked stand-in for a GHCN-D station lookup keyed by ZIP).
- Pull TMAX/TMIN for the shipment's transit date range at each station.
- **Heat-Accelerated Oxidation Alert:** flag if TMAX > 85°F (29°C) on any day in the transit range (risk: reduced carbonation / "skunking").
- **Thermal Shock / Freeze Risk:** flag if TMIN < 32°F (0°C) on any day in the transit range (risk: sediment buildup / "crashing").
- If neither threshold is breached: **"Not Flagged."**
- If the closest station has no usable data, fall back to the next-closest station and record the fallback in the audit history.
- If no usable data exists anywhere: **"Incomplete / Unable to Verify"** (never invent data or show a false "safe" result).
- Historical lookups are limited to the most recent 5 years (keeps scope/sample size consistent — mostly a data-modeling note for the prototype, not a UI requirement).

### 3.3 Post-Flag Review & Reporting
- When a shipment is flagged, notify (in-app is fine for the prototype) so a reviewer knows to investigate.
- Reviewer opens the flagged shipment and records a final outcome: **"Concern Found," "No Concern Found,"** or **"Not Enough Information."** This becomes part of the permanent audit record.
- Generate a PDF or CSV report summarizing, per shipment or per carrier/date range: stations used, temperature readings, thresholds, and review status. This is the artifact WVICBA would hand to a freight carrier as evidence.
- **Every exported report must include a caveat** that NOAA weather is environmental proxy evidence, not a direct in-truck temperature reading.

### 3.4 Audit Dashboard & Filtering
- List/table of all shipments with flag status.
- Filters: carrier, route (origin/destination), date range, flag type.
- This is the screen that best sells Requirements 3 and 5 — give it the most visual polish.

### 3.5 Operational Analytics (nice-to-have framing)
- Ability to view flagged shipments grouped/aggregated by carrier, route, date range, and flag type to spot recurring quality patterns. Can reuse the dashboard's filtered view rather than building a separate analytics screen for the prototype.

### 3.6 (Stretch) Shelf-Life Predictor
- Given a container type, show a baseline shelf life and light/oxidation sensitivity:
  - Aluminum can: longest shelf life, best light-blocking.
  - Glass bottle: most light-sensitive.
  - Keg: most heat-sensitive.
- Values can be hardcoded/approximated.
- Optional: let the user add a confirmed delivery/tap date to gauge remaining quality.

---

## 4. Data Model (suggested, for mocked/local storage)

```json
{
  "shipments": [
    {
      "id": "SHIP-001",
      "beerName": "River Trail Pale Ale",
      "brewer": "Blackwater Brewing Co.",
      "batchId": "BW-2026-014",
      "departureDate": "2026-07-12",
      "containerType": "can",
      "packagingMaterial": "aluminum",
      "carrierType": "third-party",
      "carrierName": "Ridge Freight Co.",
      "originZip": "26505",
      "destinationZip": "25301",
      "estimatedRouteTime": "3h 45m",
      "estimatedArrival": "2026-07-12T18:00:00",
      "weatherCheck": {
        "originStation": { "id": "USW00013735", "usedFallback": false },
        "destinationStation": { "id": "USW00013739", "usedFallback": true },
        "readings": [
          { "date": "2026-07-12", "station": "USW00013735", "tmaxF": 91, "tminF": 68 }
        ]
      },
      "flagStatus": "Heat Risk",
      "reviewOutcome": null,
      "auditHistory": [
        { "timestamp": "2026-07-12T09:00:00", "actor": "system", "event": "Shipment created" },
        { "timestamp": "2026-07-12T09:00:05", "actor": "system", "event": "Flagged: Heat Risk (TMAX 91F at USW00013735)" }
      ]
    }
  ],
  "weatherStations": [
    { "zip": "26505", "stationId": "USW00013735", "hasFallback": true },
    { "zip": "25301", "stationId": "USW00013739", "hasFallback": false }
  ]
}
```

`flagStatus` enum: `"Heat Risk" | "Freeze Risk" | "Not Flagged" | "Incomplete / Unable to Verify"`
`reviewOutcome` enum: `null | "Concern Found" | "No Concern Found" | "Not Enough Information"`

Seed the mock data with **5–8 sample shipments**, covering: at least one heat flag, one freeze flag, one clean/not-flagged, and one incomplete/fallback case, so every dashboard filter and the review flow all have something to show.

For the mocked weather layer, build a small hardcoded ZIP → station → readings table with a handful of ZIPs (some readings above 85°F, some below 32°F, some in the normal range) rather than calling NOAA/GHCN-D live.

---

## 5. Non-Functional Requirements (context for design decisions, not hard prototype constraints)

- **Latency (target system):** route ETA + weather flags within 3 seconds of form submission. *(For the prototype, this is trivially met since everything is local/mocked — no need to engineer for it.)*
- **Data integrity:** NOAA temperature evidence must never be user-editable; station, date, source, and temperature must stay reproducible/traceable in the audit trail.
- **Auditability:** any user correction to shipment details (carrier, batch, etc.) should be visible in a history log showing who changed what and when. For the prototype, a simple append-only `auditHistory` array per shipment (as modeled above) satisfies this.
- **Resiliency:** on missing/failed weather data, never fabricate a "safe" result — show "Incomplete / Unable to Verify" instead. Worth demonstrating explicitly in the prototype since it's an acceptance criterion.
- **Access control (real system only, skip in prototype):** delivery-company users should only see shipments explicitly shared with them; brewery staff and admins have broader access.
- **Security (real system only, skip in prototype):** hashed passwords, HTTPS/TLS in transit, ≥2-year retention of audit logs/records/reports.

---

## 6. Acceptance Criteria (use as your prototype test/demo checklist)

Both source documents converge on the same core tests — run through these live during the demo as proof the build matches the spec:

1. A known observation above 85°F → engine returns a heat flag, every time.
2. A known observation below 32°F → engine returns a freeze flag, every time.
3. A shipment with no threshold breach shows **no flag** ("Not Flagged").
4. Missing data at the closest station → system falls back to the next-closest station and records the fallback in audit history.
5. No usable data anywhere → shipment marked "Incomplete / Unable to Verify" (never a false "safe" result).
6. Dashboard filters (carrier, route, date range, flag type) correctly narrow the shipment list.
7. Report export includes only the shipment(s)/date range selected, and includes the required NOAA-is-proxy-evidence disclaimer.
8. *(Real system only — skip for prototype unless auth is in scope)* A delivery-company user cannot open records not explicitly shared with them.

---

## 7. Recommended Stack for the Prototype

- **Frontend:** Single React app (or plain HTML/JS if faster for the team) — responsive enough to demo in a mobile browser, covering the "web + mobile" story without building two clients.
- **State/data:** Local JSON file or in-memory array/state; no real database.
- **Backend:** None — keep all logic client-side for the demo.
- **Weather/routing "integrations":** Hardcoded lookup tables and functions that mimic the NOAA/GHCN-D and Google Maps Routes API shapes, so swapping in the real APIs later is a drop-in replacement, not a rewrite.
- **Export:** A pre-built PDF/CSV template populated with the selected shipment's data (no live report generation needed).
- **Deployment:** Something like Vercel or Netlify so it's reachable on a phone in the room.
- **Team split (if multiple builders):** divide by screen (entry form / dashboard / review+export), not by layer — there's effectively no real backend layer to split off.

---

## 8. Explicitly Out of Scope for This Prototype

- Authentication and role-based access control
- Push notifications
- Real API keys / live NOAA or Google Maps calls
- Phase 2 mobile-native app work
- Persistent/shared backend or database
