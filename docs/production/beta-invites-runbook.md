# Beta tester invites, operator runbook

Ring staging allows **10 test users total**. The owner uses 1, so Watchdog
caps beta invites at **9** by default. Two gates must both pass for a tester:

1. **Watchdog invite** (this system): single-use, expiring, bound to one email.
2. **Ring Developer Portal test authorization** (tester does this): there is
   no Add by email control. The tester opens the Portal Test link, taps Log
   in with Ring, and signs in with their Ring account. That authorizes that
   account for staging, only then is Watchdog visible in their Ring app
   Appstore to connect/share devices.

## One-time setup (Render env, names only in git)

```text
BETA_INVITE_ONLY=true
BETA_ADMIN_EMAILS=<owner email, comma separated if more>
BETA_MAX_INVITES=9
BETA_INVITE_LIFETIME_DAYS=14
```

Deploy with migrations enabled once (`WATCHDOG_APPLY_MIGRATIONS=true` already
set on staging) so `20261223192645_AddBetaInvitesAndFeedback` applies. It is
additive: two new tables plus one nullable column on `magic_link_tokens`.

Existing accounts, including the owner's, sign in exactly as before. Admin
emails can also sign in without an invite. Only **new** emails are gated, and
a blocked request still gets the neutral sign-in response with no email sent,
so the gate never reveals whether an account or invite exists.

## Inviting a tester (for example David)

1. **Ring portal link first:** copy the Test page link from Ring Developer
   Console, Watchdog, Test. Tester taps Log in with Ring and authorizes
   their own Ring account. Watch the count, 10 maximum.
2. **Watchdog invite:** sign in as admin, Settings, Beta invites, enter the
   tester's email, Create invite. Copy the invite link immediately, it is
   shown once. Only its hash is stored.
3. **Send both links together** through your normal channel, Portal Test
   link plus Watchdog invite link. Tell them, in order:
   - Portal link, Log in with Ring, exact invited email.
   - Ring app, Ring Appstore, Watchdog, share a few plan covered devices.
     Not visible means Portal authorization used a different account.
   - Watchdog invite, sign in same exact email with emailed code.
   - Install if prompted, enable phone alerts, send test alert.
   - Send feedback from Settings, Beta feedback, whenever something breaks
     or confuses them.
4. **Watch status** in Settings, Beta invites: pending, redeemed, revoked,
   expired, plus slots used. Revoke a pending invite to free its slot.
   Redeemed invites keep their slot, the tester is using a Ring test seat.

## Feedback

- Testers submit rating, category, and message in Settings.
- Admin sees the list with submitter email in Settings, Beta invites, and can
  download `watchdog-beta-feedback.csv`.
- Feedback is household-scoped, included in the tester's own data export, and
  deleted when they delete their account. Their redeemed invite row is
  deleted with the account too, freeing the slot. Remove them from Ring
  Portal Test authorized users separately if they leave the beta.

## Safety notes

- Invite codes are 192-bit random, stored only as SHA-256 hashes, bound to
  one email, single-use, and expire (14 days default). Requesting a sign-in
  link does not burn the invite; it is spent atomically at first sign-in, so
  a revoked or expired invite creates no account.
- Never paste an invite link into a public post. Anyone with the link still
  needs control of the invited email inbox to redeem it, but treat it as a
  credential anyway.
- Raising `BETA_MAX_INVITES` above 9 only makes sense if Ring raises the
  staging test-user limit. Watchdog accounts without a Ring test seat can
  sign in but cannot connect Ring.
- To end the beta gate, set `BETA_INVITE_ONLY=false` and redeploy. Invites
  and feedback remain readable by admins.
