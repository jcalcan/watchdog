# Watchdog for Ring — Office Hours Questions
## Office Hours #1 — Tuesday, December 15, 2026, 11am–12pm PT (1–2pm Chicago)

Submit ahead of time via the Pulse link on the onboarding kit page, and bring the top 3 live.

## Ask these first (money / prize rules)

1. How does an annual subscription count toward Grand Prize MRR on May 1, 2027? Example: a founding offer at $39.99/year — does that count as $39.99 in MRR, as ~$3.33/month amortized, or something else?
2. Is Grand Prize MRR calculated gross, or net after the Ring Appstore revenue share and fees?
3. What is the Ring Appstore revenue share percentage, and when/how are developers paid?
4. For the $25/month per-account MRR cap: if one Ring account has multiple properties/locations under it, is the cap still $25 total for that account?
5. Can a developer offer a free trial, and do trial users count toward Most Popular total users before they convert to paid?

## Scopes / API (Watchdog: Verified Alerts, Health Guardian, Incident Vault)

6. MCP docs say Watchdog one-way scopes are portal-selected groups, not ava.v1:read. Confirm I should select Cameras and Doorbells plus Sensors contact sensor only. What are the exact third configurable group and always-granted fourth group, and what does each grant?
7. Battery status: is polling the only way to get battery percentage, and what polling interval do you recommend to stay under rate limits?
8. What are the actual rate limits per endpoint, and is there a higher limit for webhooks vs. polling?
9. MCP docs put motion subtype at data.attributes.sub_type. Confirm the full subtype list and which subtypes have no clip or snapshot available.
10. How long after a motion event is the clip available to download, and how long are clips/snapshots retained for partner apps?

## Account linking / certification

11. Passwordless one-way account linking is recommended — is it required for certification, or can we ship manual sign-in first?
12. What are the most common certification failures, and how long does certification actually take from submission to approval?
13. If I submit by February 15, 2027, is March 1 go-live realistic, or should I submit earlier?
14. Can I test account linking end-to-end with my own Ring account and Challenge Kit camera before certification, or is there a sandbox I must use?

## Kit / testing

15. I now test with an Indoor Cam 2nd Gen, Outside Door Sensor 3rd Gen, and Battery Doorbell Plus 2nd Gen. Does the Partner API expose the Outside Door Sensor open/close events, battery, and online status under the contact-sensor scope, and are there sandbox devices for faster battery-drain and offline edge cases?
16. Kit letter says free Ring Multi Plan for the competition, activate shipped devices using development Ring account, Ring applies plan to that account and notifies before coverage changes. I activated the Indoor Cam on Dec 12, 2026 and the app shows a Ring Protect 30 day trial, not Multi. When and how does the Multi Plan replace the trial, and how do I confirm Ring has matched my development account? Confirm also: does Multi cover a self-bought battery doorbell added at the same location/account for clip recording during testing, and when does coverage end?

## Naming / listing

17. Are there naming/trademark rules for an app called "Watchdog for Ring"? Can "for Ring" be in the public app name, or must it be "Watchdog" with Ring mentioned only in the description?
18. What screenshots, icon specs, privacy policy, and terms URLs are required for the Appstore listing?

## MCP verification follow-ups (added Dec 13, 2026)

19. Is there truly no API field for device kind, model, or power type? Is deriving power type from capabilities.battery_status.supported, with unknown as the default, the sanctioned approach?
20. Confirm meta.request_id is the intended idempotency key for every webhook type and that a retried delivery reuses the same request_id.
21. Deleting a device reportedly does not fire device_removed. What is the current status, and how should Health Guardian distinguish deleted from offline?
22. What are the exact subscription_activated and subscription_deactivated payload fields, including plan, price, period end, trial, and cancellation state?
23. Webhook URL cannot be changed via API. What is the staging-to-production URL process, and can one app have separate staging and production endpoints?
24. Confirm battery percentage 255 and absent values should both be treated as null, and reported_at epoch means never reported.

---
Watchdog for Ring — independent project, not endorsed by Ring. Ring App Challenge finalist, build Dec 15, 2026–Feb 15, 2027, planned go-live Mar 1, 2027.
