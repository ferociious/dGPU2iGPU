# Manual test plan (Windows PC)

The automated tests cover the Core library only. Everything that touches real
hardware — DisplaySwitch topology switching and DDC/CI monitor input select —
must be verified on the Windows PC before dGPU2iGPU is described as working.
No DDC/CI-verified monitor was available when v0.1.0 was built on Linux, so
treat the first run as a hardware discovery session and record what you find.

Record for each session: monitor model, dGPU and iGPU models, cable types
(HDMI/DP, direct or adapter), and which steps passed or failed.

## Setup

1. Copy the published `dGPU2iGPU.exe` to the Windows PC and run it once. It
   creates `%LOCALAPPDATA%\dGPU2iGPU\config.json` with defaults (iGPU on
   HDMI1, dGPU on HDMI2).
2. Connect one cable from the iGPU output and one from the dGPU output to the
   monitor. Note which physical monitor inputs they use.
3. Edit `iGpuInput` and `dGpuInput` in the config to match step 2.
4. Enable DDC/CI input select in the monitor's on-screen menu if it has that
   option (check the monitor manual for the exact menu name).

## Checks

1. **Config print:** run `dGPU2iGPU --print-config`. The JSON must match the
   config file values from setup.
2. **Dry run:** run `dGPU2iGPU --dry-run --toggle`. It prints the planned
   topology and input steps, exits 0, switches nothing, and leaves
   `activeMode` in the config unchanged.
3. **CLI switch to iGPU:** run `dGPU2iGPU --to-igpu`. Expect exit 0, the
   desktop moves to the iGPU output, the monitor switches input by itself,
   and the log file shows both steps.
4. **CLI switch back:** run `dGPU2iGPU --to-dgpu`. Same expectations in the
   other direction.
5. **Already active:** run `dGPU2iGPU --to-dgpu` again. Expect
   "Already using the dGPU. Nothing to do." and exit 0, with no display
   flicker.
6. **Hotkey host:** start `dGPU2iGPU.exe` with no arguments, then press
   Ctrl+Shift+G. Expect the toast "Switched to the iGPU." and a real switch.
   Press it again to switch back. Starting a second copy must exit
   immediately (single instance).
7. **Hotkey conflict:** register Ctrl+Shift+G in another app, start the host,
   and expect the error dialog naming the hotkey. Free the hotkey, remove the
   other app's binding, and confirm the host starts cleanly.
8. **Bad config:** temporarily set both inputs to the same port. A one-shot
   command must exit non-zero and name the config problem. Restore the file.
9. **DDC/CI rejected:** disable DDC/CI in the monitor menu (if possible) or
   use a cable/adapter that blocks it. Switching must report the topology
   success but the input failure (partial), in both the CLI output and the
   toast. Re-enable DDC/CI afterwards.
10. **DisplaySwitch on a desktop:** confirm `/internal` and `/external` move
    the desktop between GPUs on a machine with no built-in panel. If
    `/internal` blanks every display instead, record that here; the topology
    backend will need a different approach for desktops.

11. **Free tier without an account:** with a fresh config folder and no
    sign-in, start the host and toggle with the hotkey. Everything works and
    no tray icon appears. `--account` reports "Not signed in" and exits 0.
12. **Register and sign in:** run `dGPU2iGPU --register` with a test email.
    It exits 0 and reports plan `free`. `--account` then shows the email,
    plan `free`, and "Paid features available: no". `--logout` clears the
    sign-in; `--account` reports signed out again.
13. **Paid tray readout:** in the PocketBase dashboard, set the test user's
    entitlement `plan` to `paid`. Run `--account` and confirm it reports
    paid access. Start the host: a tray icon shows the active GPU. Toggle
    with the hotkey and confirm the icon and tooltip change. Sign out from
    the tray menu and confirm the icon disappears.
14. **Offline grace:** while signed in on a paid plan, disconnect the
    network and restart the host. The tray icon stays. Then set the test
    machine clock 31 days forward (use a VM if unsure) and restart the
    host: paid features lock, and the free hotkey toggle still works.

15. **SMTP mail:** request a password reset for a test account from the CLI
    or dashboard. The reset mail must arrive from the configured sender (by
    default `fero@ferociious.com` via Proton SMTP submission) with no send
    error in the PocketBase logs (`server/setup.py validate` covers access
    rules; this check covers real delivery).

## Rollback

At any point, `dGPU2iGPU --to-dgpu` from a terminal returns the desktop to
the dGPU path. If input switching misbehaves, set `enableInputSwitch` to
`false` in the config and restart; the topology switch still works alone.
