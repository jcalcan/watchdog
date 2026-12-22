# Ring certification checklist — Watchdog

Independent project, not endorsed by Ring. Mapped to official Ring
developer docs checked Dec 22, 2026:
`developer.amazon.com/docs/ring/configure.html`,
`.../content-policy.html`, `.../program-requirements.html`.
Repo evidence: `docs/ring/office-hours-questions.md`,
`docs/ring/week1-mcp-verification.md`, `docs/ring/vault-media-contract.md`.
Nothing here submits anything; Juan approves submission.

## Timeline working back from March 1, 2027 go-live

Certification duration is unconfirmed (FAQ said 1-2 weeks; office-hours
question 12/13 still open with Ring). Plan for the slow case plus one
rejection-and-fix cycle.

| By | Milestone |
| --- | --- |
| Jan 15, 2027 | Production service live on final domain, Ring production endpoints validated, support mailbox staffed |
| Jan 22, 2027 | Listing assets final, privacy/terms effective date set, demo/test account ready, pricing and billing setup decided |
| Jan 29, 2027 | Internal freeze: feature-complete, full regression on production, security pass done |
| Feb 1, 2027 | **Submit for certification** (buffer: 4 weeks) |
| Feb 8-15, 2027 | Reviewer questions, fixes, resubmission window |
| Feb 22, 2027 | Approval target, publish settings ready, founding list launch email drafted |
| Mar 1, 2027 | Go live, remain live through May 1, 2027 |

Submitting Feb 15 leaves no room for a rejection cycle. Feb 1 is the
working target until Ring confirms review duration in writing.

## Configure phase (portal)

- [x] Public app created, identity verification done, credentials stored
      in Render only (shown once, no regeneration; replacement means
      delete and recreate before certification).
- [x] Scopes minimal: Cameras and Doorbells, Contact Sensors (Indoor and
      Outdoor), Account and Lifecycle automatic. Two-way talk off, all
      other sensor groups and Chimes off.
- [ ] Re-verify scope selection in portal before submit. After
      certification scopes can be added, removal needs Ring Support.
- [ ] App Information, General tab:
  - Public name up to 50 chars, unique, **cannot include "Ring",
    "Amazon", or Amazon trademarks**. "Watchdog for Ring" likely fails
    this rule. Juan decision: public name probably "Watchdog" with the
    independent-project line in descriptions. Confirm with Ring.
  - Icon 1024x1024 PNG/JPG, max 2 MB, readable light and dark.
  - Short description up to 125 chars. Draft: "One grouped alert per
    incident, device health warnings, and a downloadable incident
    report for your cameras and sensors."
  - Detailed description up to 500 chars, honest limits included.
  - Category selection, latest release notes up to 500 chars.
- [ ] App Information, Media Assets tab:
  - Main image 1024x1024 PNG/JPEG max 2 MB.
  - 1-5 additional images, same specs: Home tiles, grouped alert,
    snooze, health attention, Vault report. Real screenshots, no fake
    data presented as real users.
  - Optional video MP4 up to 50s, min 720p, max 5 MB, plus thumbnail.
- [ ] App Information, Compatibility tab: features up to 400 chars,
      requirements up to 500 chars (Ring plan needed for shared devices,
      iPhone Home Screen step for push), customer types, supported
      devices, camera types. Only claim devices actually tested:
      Indoor Cam 2nd Gen, Outside Door Sensor 3rd Gen, Battery Doorbell
      Plus 2nd Gen pending plan coverage.
- [ ] App Information, Additional tab: developer info up to 600 chars,
      Website, Support, Privacy, Terms URLs on the production domain.
- [ ] Account linking, Production tab: Account Link, App Homepage,
      Token Exchange, Webhook URLs (HTTPS), save, then **Validate
      account linking**. Changing Account Link, Homepage, or Token
      Exchange requires re-validation.

## Build and test evidence

- [x] One-way passwordless linking, nonce HMAC, claim plus PATCH
      completion, token refresh with WAF headers, needs-relink recovery.
- [x] Device discovery idempotent, health polling, motion/sensor/button
      webhooks HMAC-verified and deduplicated by `meta.request_id`.
- [x] Verified Alerts grouping, push, email, snooze, quiet hours,
      Health Guardian, Incident Vault snapshot/clip/report ZIP.
- [x] Onboarding checklist, one-tap phone alerts, wrong-email guard,
      tabbed dashboard.
- [ ] Production end-to-end test on final domain with a fresh Ring
      account: link, share devices, motion, sensor, doorbell press,
      snooze suppression, Vault media, unlink from Watchdog, unlink from
      Ring, relink.
- [ ] Test account/data for reviewers: demo access with active demo
      account or fully featured demo mode, backend live during review,
      App Review notes documenting non-obvious features (grouping,
      snooze suppression still records, sensor-only timeline, iOS Home
      Screen push step). Content policy asks for all of this.
- [ ] Pricing and billing step in portal: plan, tax, payouts decided.
      Open Ring questions: annual plan MRR counting, revenue share,
      payout timing, trial counting. Do not submit pricing guesses.

## Content policy and program requirements

- [ ] No stalking, harassment, covert surveillance, or cross-property
      tracking features. Watchdog is single-household, owner-consented.
- [ ] Meaningful functionality beyond a repackaged website: grouping,
      health, Vault. State it plainly in review notes.
- [ ] Complete metadata, accurate descriptions, screenshots, privacy
      information; contact info current so App Review can reach Juan.
- [ ] Security: reasonable measures against unauthorized access to Ring
      data and video; automated security scanning passed if Ring runs it.
- [ ] No misrepresentation of identity or origin; independent-project
      disclaimer in listing, site footer, privacy, and terms.
- [ ] App must not be positioned for life-safety reliance; terms say not
      a monitored alarm service. Keep listing copy consistent.
- [ ] Privacy and Security Questionnaire answers drafted from code
      facts: encrypted tokens, hashed sign-in/session tokens, 90-day
      media retention, SES/Render subprocessors, deletion path.

## Known gaps before submission

1. Public name trademark rule vs "Watchdog for Ring". Needs Juan
   decision and possibly Ring confirmation.
2. Production domain, service, DB, and Ring production validation not
   done. Support mailbox `support@watchdogforring.com` not confirmed
   created. Privacy/terms effective date is a placeholder.
3. Self-service account deletion and full export do not exist; support
   request path is stated in privacy/support pages.
4. Media bytes in PostgreSQL bytea; object storage migration planned
   before scale, disk sizing decision needed either way.
5. Front Door doorbell still blocked by Ring Plan coverage; Multi Plan
   question open with Ring support. Doorbell press is code-complete but
   not live-proven on Juan's account.
6. Webhook delivery stopped Dec 18-19 and resumed Dec 20 with no Ring
   explanation yet. Support case `24514221861` and community post open.
7. Certification duration, MRR/revenue-share, and listing asset
   questions still open with Ring.
8. No native iOS/Android app; PWA only. iOS push needs Home Screen
   install. Listing requirements text must say so.
9. Standard `dotnet test` does not run on the build machine (vstest
   loopback); backend suites run via in-process harness. Run the real
   suite on Juan's Mac or CI before submission and record the result.
