# First message to give Claude Code

Copy `CLAUDE.md` and the `docs/` folder into the root of your GitHub repo, open Claude Code in that
folder on your Windows PC (where Visual Studio 2026, the MAUI workload, Android SDK and PostgreSQL are
installed), then paste:

---

Read CLAUDE.md, docs/ARCHITECTURE.md, docs/DATABASE.md, docs/SECURITY.md, docs/COMPLIANCE-PH.md,
docs/HARDWARE-Z108.md, docs/DEPLOYMENT.md and docs/SPRINT-01.md. Security and Philippine compliance
rules are mandatory. Production will run on a Hostinger Ubuntu VPS at pos.fourseventechnology.com, but
Sprint 01 runs entirely on this PC and the Z108 — do not touch any server or DNS.
The POS runs on a ZCS Z108 connected to this PC by USB-C with USB debugging on.

Then:
1. Summarise in 10 lines or fewer what you understood and list anything that conflicts or is unclear.
2. Start with Sprint 01 task 0 (device smoke test on the Z108) and task 1 (prerequisite checks).
   Report what you find. If anything is missing, stop and tell me exactly what to install or do on the
   device.
3. Once those pass, work through the remaining Sprint 01 tasks in order. After each task, build, run the tests,
   tick the box in docs/SPRINT-01.md, and tell me which files changed.
4. Do not start Sprint 02. Do not push to GitHub without asking me. Never uninstall the app or clear
   its data on the Z108 without asking me.

Open questions you should ask me when you reach them: whether I have received the ZCS Z108 SDK yet,
the printer width (58 or 80 mm), and whether several devices in one store must share data over Wi-Fi
with no internet.

---
