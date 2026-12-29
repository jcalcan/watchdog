# Ring certification checklist — Watchdog

Independent project, not endorsed by Ring. Mapped to official Ring
developer docs checked Dec 22, 2026:
`developer.amazon.com/docs/ring/configure.html`,
`.../content-policy.html`, `.../program-requirements.html`.
Repo evidence: `docs/ring/office-hours-questions.md`,
`docs/ring/week1-mcp-verification.md`, `docs/ring/vault-media-contract.md`.
Nothing here submits anything; Juan approves submission.

## Timeline working back from March 1, 2027 go-live

Certification timing, updated Dec 22-23, 2026: Shay (Ring Developer
Support case `24514221861`) said certification is required by March 1,
2027, review currently a week or more, paid billing can take longer,
submit as early as possible. Community answer: first review feedback in
3 to 5 business days, plan at least two weeks to approval. Plan for the
slow case plus one rejection-and-fix cycle.

| By | Milestone |
| --- | --- |
| Jan 15, 2027 | Production service live on root domain `watchdogalerts.app` (decided Dec 25, 2026), Ring production endpoints validated, support mailbox staffed |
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
    "Amazon", or Amazon trademarks**. Juan decided Dec 25, 2026:
    public name **Watchdog**, root domain `watchdogalerts.app`
    (bought Dec 25). Old `watchdogforring.com` is staging/email only,
    never listing. No Shay exception will be requested.
  - Icon 1024x1024 PNG/JPG, max 2 MB, readable light and dark.
  - Short description up to 125 chars. Draft (118 chars): "One grouped
    alert per incident, offline and back online alerts, and a
    downloadable incident report with photo and clip."
  - Icon source today is only 512x512 (`client/public/icon-512.png`);
    a 1024x1024 export must be produced for the listing.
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
      Plus 2nd Gen (plan exception approved Dec 23, 2026, shared and
      button press live-proven the same day). Requirements text must
      state the Health Guardian limit: Ring does not expose camera or
      doorbell battery level or signal strength to partners (confirmed
      by Shay Dec 23, 2026), so offline/last-seen/back-online alerts
      for cameras, battery and signal warnings for sensors only.
- [ ] App Information, Additional tab: developer info up to 600 chars,
      and root-domain URLs (decided Dec 25, 2026): Website
      `https://watchdogalerts.app/`, Support
      `https://watchdogalerts.app/support`, Privacy
      `https://watchdogalerts.app/privacy`, Terms
      `https://watchdogalerts.app/terms`.
- [ ] Account linking, Production tab: Account Link
      `https://watchdogalerts.app/ring/link`, App Homepage
      `https://watchdogalerts.app/`, Token Exchange
      `https://watchdogalerts.app/auth/ring/token-exchange`, Webhook
      `https://watchdogalerts.app/webhooks/ring`, save, then
      **Validate account linking**. Changing Account Link, Homepage, or
      Token Exchange requires re-validation.

## Build and test evidence

- [x] One-way passwordless linking, nonce HMAC, claim plus PATCH
      completion, token refresh with WAF headers, needs-relink recovery.
- [x] Device discovery idempotent, health polling, motion/sensor/button
      webhooks HMAC-verified and deduplicated by `meta.request_id`.
- [x] Verified Alerts grouping, push, email, snooze, quiet hours,
      Health Guardian, Incident Vault snapshot/clip/report ZIP.
- [x] Onboarding checklist, one-tap phone alerts, wrong-email guard,
      tabbed dashboard.
- [x] Self-service account export ZIP and deletion (typed DELETE plus
      emailed code), Vault media purge, S3 object storage live on
      staging Dec 23, 2026, beta invite flow with feedback.
- [x] Back online message states offline duration with flap guard;
      every alert row opens its Vault incident with media first;
      silence suppresses at dispatch time (live-proven Dec 24, 2026).
- [ ] Production end-to-end test on root domain `watchdogalerts.app` with a fresh Ring
      account: link, share devices, motion, sensor, doorbell press,
      snooze suppression, Vault media, unlink from Watchdog, unlink from
      Ring, relink.
- [ ] Test account/data for reviewers: demo access with active demo
      account or fully featured demo mode, backend live during review,
      App Review notes documenting non-obvious features (grouping,
      snooze suppression still records, sensor-only timeline, iOS Home
      Screen push step). Content policy asks for all of this.
- [ ] Pricing and billing step in portal: Ring bills customers selected
      Dec 28, 2026, tax interview complete, planned plan $0.99 per device
      monthly with 3 day free trial that converts unless cancelled.
      Sensors are free add ons, Ring handles billing, taxes, refunds, and
      cancellation, customer needs eligible Ring plan. Stripe Connect
      payout setup blocked by Amazon MFA and locked company name, Shay
      case 24514221861. Ring fee is 10% of price excluding tax, extra
      Stripe fee question sent to Shay Dec 29, 2026.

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

1. ~~Public name/domain trademark rule~~ Resolved Dec 25, 2026:
   public name Watchdog, domain watchdogalerts.app bought. No exception
   request. Listing, website, support, privacy, terms use new domain.
2. Root domain decided Dec 25, 2026 (`watchdogalerts.app`); production
   service, DB, DNS/TLS, and Ring production validation not done yet.
   Support mailbox `support@watchdogalerts.app` not confirmed
   created. Privacy/terms effective date is a placeholder.
3. ~~Self-service deletion/export~~ Done and live. Throwaway-account
   live test still owed (never Juan's account).
4. ~~Media bytes in PostgreSQL~~ S3 object storage live on staging
   Dec 23, 2026 with bytea backfill. Production needs its own bucket,
   scoped IAM user, and lifecycle rule.
5. ~~Front Door doorbell blocked~~ Exception approved Dec 23, 2026,
   shared, button press live-proven. No Multi Plan for finalists;
   Lifetime free Basic covers kit devices only. Do not buy a plan.
6. Webhook delivery Dec 18-19: Shay answered Dec 23, 2026 that Ring
   sent all four events and the endpoint returned HTTP 200, dedupe on
   `meta.request_id`. Remaining check is Watchdog-side processing of
   those four events.
7. MRR counting and payout questions still open with Ring; revenue
   share is 10% per Juan's reading of Ring terms. Listing icon must
   be exported at 1024x1024 (repo icon is 512x512 today).
8. No native iOS/Android app; PWA only. iOS push needs Home Screen
   install. Listing requirements text must say so.
9. Standard `dotnet test` does not run on the build machine (vstest
   loopback); backend suites run via in-process harness. Run the real
   suite on Juan's Mac or CI before submission and record the result.

## Listing asset production list (exact)

Produce these files before Jan 22, 2027. Real screenshots only, no
mockup or fake user data presented as real. Capture on production or
staging with Juan's own 3 devices after the final UI freeze.

| # | Asset | Spec | Source / content | Status |
| --- | --- | --- | --- | --- |
| 1 | App icon | 1024x1024 PNG/JPG, max 2 MB, readable light and dark | Export from icon source; repo only has `client/public/icon-512.png` today | TODO export |
| 2 | Main image | 1024x1024 PNG/JPEG, max 2 MB | Home screen: status card, tiles, latest incident with snapshot | TODO capture |
| 3 | Screenshot: grouped alert | 1024x1024 PNG/JPEG, max 2 MB | Alerts tab, one incident grouping 2+ devices | TODO capture |
| 4 | Screenshot: snooze | same | Home silence controls with active mute state | TODO capture |
| 5 | Screenshot: health | same | Devices tab, online/last-seen, sensor battery/signal, honest camera limit visible | TODO capture |
| 6 | Screenshot: Vault report | same | Vault incident detail, snapshot and clip first, timeline, download | TODO capture |
| 7 | Optional video | MP4, max 50s, min 720p, max 5 MB, plus thumbnail | Motion to grouped push to Vault clip, one take | Optional |
| 8 | Short description | max 125 chars | Draft in Configure section above, 118 chars | Drafted |
| 9 | Detailed description | max 500 chars, honest limits included | Must include camera battery/signal limit and independent-project line | TODO write |
| 10 | Features / requirements | 400 / 500 chars | Ring plan for shared devices, iPhone Home Screen step, tested devices only | TODO write |
| 11 | Developer info | max 600 chars | Independent project, support email, launch price $0.99 per device monthly, 3 day trial | TODO write |
| 12 | Release notes | max 500 chars | First release summary | TODO write |
| 13 | Reviewer demo access | Active demo account or demo mode, backend live during review | Demo Ring account with shared devices plus App Review notes: grouping, snooze still records, sensor-only timeline, iOS push step, camera battery limit | TODO set up |
| 14 | Privacy questionnaire answers | From code facts | Encrypted tokens, hashed sign-in/session, 90-day media retention in Privacy and Terms, Render/SES/S3 subprocessors, self-service export/deletion | Draft from docs |
