# Beta tester invites, operator runbook

Ring staging allows **10 test users total**. The owner uses 1, so Watchdog
caps beta invites at **9** by default. Two gates must both pass for a tester:

1. **Watchdog invite** (this system): single-use, expiring, bound to one email.
2. **Ring Developer Portal test user** (manual, Ring side): the tester's Ring
   account email must be added as a staging test user, or Ring will not let
   them connect/share devices with the staging app.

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

1. **Ring portal first:** Ring Developer Console, Watchdog for Ring, Manage,
   Test users. Add the email of the Ring account the tester will connect.
   Watch the count, 10 maximum. This step is manual, there is no API for it.
2. **Watchdog invite:** sign in as admin, Settings, Beta invites, enter the
   tester's email, Create invite. Copy the invite link immediately, it is
   shown once. Only its hash is stored.
3. **Send the link** to the tester through your normal channel. Tell them:
   - Sign in with the exact email the invite was sent to.
   - The setup checklist walks through connecting Ring and picking which
     devices to share. Only Ring-plan-covered devices can be shared.
   - Enable phone alerts and send the test alert.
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
  portal test users separately if they leave the beta.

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
