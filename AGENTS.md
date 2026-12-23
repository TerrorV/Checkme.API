# AGENTS.md - Checkme (Checkme.API + Check-me)

- Team guide, roles and tools: /home/openclaw/.t3/projects/inventory-platform/AGENTS.md (read it first).
- Canonical worktrees on the Engineering node: /home/openclaw/workspaces/Checkme.API (API) and /home/openclaw/workspaces/Check-me (web client).
- The plan is docs/PLAN.md, the work queue docs/BACKLOG.md, the API contract docs/api-v2.md - all in the Checkme.API repo and covering both repos.
- Pick the first unticked task in your track (API or Client, see BACKLOG.md) whose Dep tasks are all ticked. One task per run and per commit. One agent per repo at a time (currently one agent in total, see the team guide).
- Before committing: `./scripts/check.sh` in the repo you changed must exit 0. If a tool is missing, stop and report the exact error; do not tick the task.
- Commit on the local branch `dev` with a Conventional Commit subject carrying the task ID, e.g. `feat(CM-012): add ops endpoint`. Set the task to `[r]` (review) in Checkme.API/docs/BACKLOG.md; only the verifier sets `[x]`. If blocked, set `[!]` with `BLOCKED: <reason>` and stop.
- docs/api-v2.md is the contract. Change it only in a task that says so, and in the same commit as the code.
- **A push to `main` of either repo deploys to production today.** Commit on `dev`; do not push. The hub's `tools/push-dev.sh` batch-pushes `dev` a few times a day (owner 2026-12-15: CI minutes; `dev` CI deploys nothing). Never push any other branch, merge to main, deploy, or touch the production Azure app or storage without the owner's approval for that action.
- One exception to "do not deploy" (owner 2026-12-23): the test phone. `scripts/phone-deploy.sh deploy` may be run without asking; rules and limits in docs/phone-stack.md. It is not production and holds test data only.
- Never call the production endpoint `GET /api/v1/Lists`; it returns other people's lists.
- Never commit secrets, database files, exported production data, or build output. Preserve unrelated working-tree changes.
- If no task is unblocked, say so in one line and stop.
