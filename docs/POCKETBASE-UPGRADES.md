# PocketBase upgrade rule (mandatory)

PocketBase is pre-1.0. Its docs warn that full backward compatibility is not
guaranteed and manual migration steps may be needed. Our paying users'
accounts live in that database. Follow every step below for any PocketBase
version change. No exceptions, no shortcuts.

## Standing rules

1. The server version MUST stay pinned to one exact version in the compose
   file. Never use `:latest`. Never enable auto-update.
2. Upgrades MUST happen one minor version at a time, unless the changelog
   for the target version explicitly allows skipping versions.
3. Ask the user before restarting containers or editing system files. This
   project rule never overrides that standing rule.
4. Record every completed upgrade in `HANDOFF.md`: date, from-version,
   to-version, and who validated it.

## Before the upgrade

5. Read the full changelog for the target version, start to finish. Write
   down every manual step it requires before touching the server.
6. Record the currently running version (dashboard or
   `pocketbase --version`).
7. Take a full backup of the whole `pb_data` directory with the server
   stopped, into a timestamped folder outside `pb_data` (for example
   `backups/pb_data-YYYYMMDD-HHMMSS/`). Never back up only single files from
   a running server. Note the backup path in your work log.
8. Confirm the backup exists and is non-empty before proceeding.

## The upgrade

9. Change only the pinned version. Start the server.
10. Watch the server logs at startup. If migration errors appear, stop and
    go to Rollback. Do not try to patch customer data forward without the
    user's explicit approval.

## Validation (all must pass before declaring success)

11. `GET /api/health` returns OK.
12. Password sign-in works for a known test account, and a wrong password
    is rejected.
13. A signed-in user can read their own entitlement row.
14. Cross-user entitlement reads and user-side entitlement writes are still
    denied.
15. The current dGPU2iGPU app build passes its `--account` check against
    the upgraded server.

## Rollback

16. If any validation step fails: stop the server, restore the pre-upgrade
    `pb_data` backup from step 7, restore the old pinned version, restart,
    and rerun the full validation list.
17. An upgrade is not done until validation passes on the new version or
    rollback validation passes on the old version. Say which one happened.

## Client compatibility

18. The app MUST tolerate additive API changes (new fields are ignored).
19. If a changelog entry changes the auth or entitlement endpoints, the app
    release that matches MUST ship before or with the server upgrade, never
    after. Older app builds in the field must keep signing in.
