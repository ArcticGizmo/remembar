---
name: release-next-version
description: Ship the current branch as the next Remembar release. Opens (or reuses) a PR for the current branch, waits for the PR checks, stops and reports a FAIL if any check fails, otherwise squash-merges it, then tags the new main head with the csproj version (vX.Y.Z) and pushes the tag, which kicks off the Release workflow, and watches that workflow until the GitHub Release is published or the build fails. Use when the user says "release next version", "release this", "/release-next-version", or wants to merge the current branch and cut the tagged release.
---

# Release Next Version

Takes the current branch from "done" to "published release": PR → green checks → squash-merge → tag the new
`main` head → push the tag → watch the Release workflow to completion. Pushing a `v*` tag triggers
`.github/workflows/release.yml`, which builds both architectures and publishes the GitHub Release.

Invoking this skill is the user's go-ahead for the outward-facing steps listed here (pushing the branch,
opening the PR, merging, pushing the tag). Anything *not* listed (force-pushes, bypassing checks, deleting
branches, re-tagging, changing the version) is out of scope: stop and ask.

## Repo facts this relies on

- Repo is `ArcticGizmo/remembar` (public). **Squash-merge** is what this skill uses. The repo also allows
  merge commits and rebases, and does **not** auto-delete merged branches; leave branch deletion to the user.
- **Git talks to GitHub through the gh CLI's HTTPS credentials, never SSH.** SSH auth fails on this
  machine (the local key isn't on the account) and the user asked for gh. Every fetch, pull and push below
  goes through `$GHGIT` against `$REMOTE`. Because the `origin` remote is an SSH URL, `origin/main` is
  refreshed with an explicit refspec.
- Tags are **lightweight**, `vMAJOR.MINOR.PATCH`, and must match `<Version>` in
  `src/Remembar.App/Remembar.App.csproj` (the release build takes its version from the tag). **Only the
  user changes the version** (through `/bump-version`); this skill never edits it.
- CI (`ci.yml`) runs on pull requests only, and its `changes` job skips the build when a PR only touches
  root `*.md`, `docs/**` or `captures/**`. So a PR can have only the `changes` check plus skipped jobs.
- The Release workflow (`release.yml`): `build-windows` (an x64 and an ARM64 leg) and then `release`, which
  `needs` it and is the **only** job that creates the GitHub Release. A failed build means no Release at all,
  never a half-populated one. A tag-triggered run's `headBranch` is the tag name (e.g. `v0.1.0`). A healthy
  run takes roughly 10–20 minutes.
- Use the Bash tool (Git Bash) for the snippets below.

Define these at the start of every Bash call that touches the remote:

```bash
REMOTE=https://github.com/ArcticGizmo/remembar.git
GHGIT() { git -c credential.helper= -c 'credential.helper=!gh auth git-credential' "$@"; }
```

## Steps

### 1. Preflight: gather everything in one batch

```bash
REMOTE=https://github.com/ArcticGizmo/remembar.git
GHGIT() { git -c credential.helper= -c 'credential.helper=!gh auth git-credential' "$@"; }
BRANCH=$(git rev-parse --abbrev-ref HEAD); echo "BRANCH=$BRANCH"
echo "=== status ==="; git status --porcelain
GHGIT fetch "$REMOTE" '+refs/heads/main:refs/remotes/origin/main' --tags --quiet
VERSION=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/Remembar.App/Remembar.App.csproj | head -1); echo "VERSION=$VERSION"
echo "LAST_TAG=$(git tag --sort=-v:refname | head -1)"
echo "TAG_EXISTS_LOCAL=$(git tag -l "v$VERSION")"
echo "TAG_EXISTS_REMOTE=$(GHGIT ls-remote --tags "$REMOTE" "refs/tags/v$VERSION")"
echo "=== commits on $BRANCH not on origin/main ==="
git log origin/main..HEAD --no-merges --pretty=format:'%h %s'
echo; echo "=== existing PR ==="; gh pr view "$BRANCH" --json number,state,url,title 2>&1
echo "=== [v$VERSION] in CHANGELOG ==="; grep -n "^## \[v$VERSION\]" CHANGELOG.md || echo "(none)"
```

Stop and report (don't try to fix it yourself) if any of these hold:

- `BRANCH` is `main` (or detached `HEAD`): there's nothing to PR. Say so, and suggest a branch (the work
  may have been committed straight to `main`; moving it is the user's call).
- The working tree is dirty: uncommitted changes wouldn't be in the release. List them and ask whether
  to commit them first.
- There are no commits on the branch ahead of `origin/main`.
- `v$VERSION` already exists (locally or on the remote), or `VERSION` isn't greater than `LAST_TAG`: the
  version hasn't been bumped. Suggest `/bump-version` (and committing its csproj + `CHANGELOG.md` edits)
  first. Never move or overwrite an existing tag. (With no tags at all, the csproj version is the first
  release; that's fine.)
- `CHANGELOG.md` has no `## [v$VERSION]` section: the release notes weren't written. Suggest `/bump-version`.
- An existing PR for the branch is `CLOSED` or `MERGED`: ask rather than open a second one.

### 2. Push the branch and open (or reuse) the PR

```bash
GHGIT push "$REMOTE" "HEAD:refs/heads/$BRANCH"
```

If step 1 found an `OPEN` PR, reuse it. Otherwise create one against `main`:

- **Title:** a concise summary of the branch's net change, ending with `; bump to $VERSION` when the
  branch carries the bump, e.g. `Kanban, waiting on someone, search; bump to 0.1.1`.
- **Body:** a short `## Summary` of the user-facing changes (from the commits and the new `## [v$VERSION]`
  section in `CHANGELOG.md`), a `## Test plan` noting what CI covers (build + tests on x64 and ARM64, a
  headless render of the ARM64 build) and anything still unverified on a real desktop (drag and drop,
  toasts, the hotkey, virtual desktops), then the PR attribution line.

Write the body to a temp file and pass it with `--body-file`:

```bash
gh pr create --repo ArcticGizmo/remembar --base main --head "$BRANCH" --title "<title>" --body-file <file>
```

Record the PR number and URL.

### 3. Wait for the checks

CI takes several minutes (each job has a 30-minute ceiling), so run the wait with the Bash tool's
`run_in_background: true` and a timeout of about 45 minutes (`2700000` ms), then wait for the completion
notification; don't poll. Checks take a few seconds to register after the PR opens, hence the lead-in loop:

```bash
PR=<number>
found=0
for i in $(seq 1 18); do
  if gh pr checks "$PR" --repo ArcticGizmo/remembar 2>&1 | grep -q 'no checks reported'; then sleep 10; else found=1; break; fi
done
if [ "$found" = 0 ]; then echo "RESULT=NO_CHECKS"; exit 0; fi
gh pr checks "$PR" --repo ArcticGizmo/remembar --watch --fail-fast --interval 30
echo "RESULT=EXIT_$?"
```

Then branch on the result:

- **`EXIT_0`**: all checks passed (skipped jobs count as passed). Continue to step 4.
- **Any other exit**: a check failed or was cancelled. **Stop: this is a FAIL that needs fixing.** Don't
  merge, don't tag. Gather the evidence:

  ```bash
  gh pr checks "$PR" --repo ArcticGizmo/remembar
  gh run list --repo ArcticGizmo/remembar --branch "$BRANCH" --workflow ci.yml --limit 1 --json databaseId,url,conclusion
  gh run view <databaseId> --repo ArcticGizmo/remembar --log-failed | tail -80
  ```

  Report back headed **`RELEASE FAILED — checks did not pass`**, with the PR URL, which job/step failed,
  the run URL, and the relevant tail of the log. Leave the PR open. Don't attempt a fix unless asked.
- **`NO_CHECKS`**: nothing ran (the workflow may be disabled). Say so and ask whether to merge without
  checks. Don't merge on your own.

### 4. Squash-merge

```bash
gh pr merge "$PR" --repo ArcticGizmo/remembar --squash
```

Don't pass `--delete-branch`, `--admin` or `--auto`. If the merge is refused (review, protection,
conflict), stop and report the message.

Then confirm the merge and capture the squash commit:

```bash
REMOTE=https://github.com/ArcticGizmo/remembar.git
GHGIT() { git -c credential.helper= -c 'credential.helper=!gh auth git-credential' "$@"; }
gh pr view "$PR" --repo ArcticGizmo/remembar --json state,mergeCommit -q '.state + " " + .mergeCommit.oid'
GHGIT fetch "$REMOTE" '+refs/heads/main:refs/remotes/origin/main' --tags --quiet
git checkout main && git merge --ff-only origin/main
echo "MAIN_HEAD=$(git rev-parse HEAD)"
```

`state` must be `MERGED`. Normally `MAIN_HEAD` equals the merge commit; if it doesn't, something else
landed on `main` meanwhile: stop and ask which commit to tag rather than guessing. If the fast-forward
fails (local `main` had diverged), stop and report; don't reset it.

### 5. Tag the new main head and push the tag

```bash
git tag "v$VERSION" "$MAIN_HEAD"
GHGIT push "$REMOTE" "refs/tags/v$VERSION"
```

(Lightweight, matching the other tags.) Then find the Release run the tag triggered, filtering on the tag
so a stale or concurrent run can't be picked up:

```bash
RUN=""
for i in $(seq 1 24); do
  RUN=$(gh run list --repo ArcticGizmo/remembar --workflow release.yml --branch "v$VERSION" --event push --limit 1 --json databaseId -q '.[0].databaseId')
  [ -n "$RUN" ] && break
  sleep 5
done
echo "RUN=$RUN"
[ -n "$RUN" ] && gh run view "$RUN" --repo ArcticGizmo/remembar --json url -q .url
```

If `RUN` is still empty after about 2 minutes, stop and report: the tag is pushed but no Release run
started (check the Actions tab; the workflow may be disabled). Don't re-push or re-tag.

### 6. Watch the Release workflow

Run the watch with `run_in_background: true` and a 60-minute timeout (`3600000` ms), then wait for the
notification; don't poll. The watch output is discarded (it redraws every interval); read the summary:

```bash
RUN=<id>
gh run watch "$RUN" --repo ArcticGizmo/remembar --exit-status --interval 30 > /dev/null 2>&1
echo "RESULT=EXIT_$?"
gh run view "$RUN" --repo ArcticGizmo/remembar --json status,conclusion,url,jobs \
  -q '"run: " + .status + " " + (.conclusion // "-") + "  " + .url, (.jobs[] | "  " + .name + ": " + .status + " " + (.conclusion // "-"))'
```

Then branch on the result:

- **`EXIT_0`**: confirm the Release exists with the assets an install depends on:

  ```bash
  gh release view "v$VERSION" --repo ArcticGizmo/remembar --json url,isDraft,assets \
    -q '.url, ("draft: " + (.isDraft|tostring)), (.assets[] | "  " + .name)'
  ```

  `Remembar-win-Setup.exe`, `Remembar-win-arm64-Setup.exe` and `SHA256SUMS.txt` must all be listed (the M5
  one-line installer resolves a Setup.exe by architecture and verifies it against the sums). If any is
  missing, or the Release is a draft, report it as a problem.
- **Any other exit**: a job failed or was cancelled. **Stop: this is a RELEASE BUILD FAILURE.** The tag is
  pushed but, because `release` needs the builds, **no GitHub Release was published**. Gather the evidence:

  ```bash
  gh run view "$RUN" --repo ArcticGizmo/remembar --log-failed | tail -80
  ```

  Report back headed **`RELEASE BUILD FAILED — v$VERSION tagged, no Release published`**, with the run URL,
  the failing job/step and the relevant log tail. Don't re-run, re-tag, delete the tag or push a fix on your
  own. Say the usual recovery is `gh run rerun "$RUN" --failed` (a flaky runner) or a fix plus a new patch
  version via `/bump-version` (a real break), and let the user choose.
- **The background task timed out**: report the run URL and current job statuses; don't wait further
  unless asked.

### 7. Report back

Print, plainly:

- **`Released v$VERSION`**
- The PR URL (merged) and the squash commit SHA that was tagged.
- The Release workflow run URL and its outcome (both build legs and `release` green).
- The GitHub Release URL, with the two Setup.exe files and `SHA256SUMS.txt` attached.
- That local `main` is checked out and up to date, and that the branch `$BRANCH` still exists locally and
  on GitHub (the repo doesn't auto-delete merged branches; deleting it is the user's call).

On any stop in steps 1–6, report exactly which step stopped, why, and what state things were left in
(e.g. "PR #3 open, not merged, no tag", or "PR #3 merged, v0.1.1 tagged, Release build failed on the
arm64 leg; no Release published").
