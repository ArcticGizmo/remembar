---
name: bump-version
description: Bump the Remembar version and refresh the changelog. Determines the next version from the LAST GIT TAG (not the csproj value, which can drift), bumps src/Remembar.App/Remembar.App.csproj, backfills changelog sections for any tagged versions that were never documented, summarises every change since the last tag into a new CHANGELOG.md section (keeping the dry humour), clears the Unreleased section, and prints the new version plus its changelog entries. Use when the user says "bump version", "bump the version", "/bump-version", or wants to cut a new release entry.
---

# Bump Version

Bumps Remembar to the next patch version and brings `CHANGELOG.md` up to date.

**Only the user changes the version.** This skill is how they do it: run it only when the user asks for
it. Never edit `<Version>` as part of other work.

## Why the tag, not the csproj

The version in `src/Remembar.App/Remembar.App.csproj` and the `[Unreleased]` changelog section can both
drift: sometimes a version gets tagged without the csproj or changelog catching up. The **last git tag is
the source of truth**. Always derive the next version from it.

## Steps

### 1. Gather everything in one batch

Run this single block first. It collects the tag, the new commits and the dates for any backfill, so you
don't make repeated round-trips. Tags are fetched through the gh CLI's HTTPS credentials: SSH to GitHub
doesn't work on this machine, and the user asked for gh.

```bash
REMOTE=https://github.com/ArcticGizmo/remembar.git
git -c credential.helper= -c 'credential.helper=!gh auth git-credential' fetch "$REMOTE" --tags --quiet
LAST_TAG=$(git tag --sort=-v:refname | head -1)
echo "LAST_TAG=$LAST_TAG"
echo "CSPROJ=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/Remembar.App/Remembar.App.csproj | head -1)"
echo "=== all tags (oldest→newest) ==="; git tag --sort=v:refname
echo "=== new commits on HEAD since ${LAST_TAG:-the start} ==="
git log ${LAST_TAG:+$LAST_TAG..}HEAD --no-merges --date=short --pretty=format:'%h %ad %s'
```

Parse `LAST_TAG` as `vMAJOR.MINOR.PATCH`. The next version is the same with **PATCH + 1**
(e.g. `v0.1.0` → `v0.1.1`). Call it `$NEXT` (the csproj wants it without the `v`, e.g. `0.1.1`).

**No tags yet (the first release):** don't bump. The first release is the csproj `<Version>` as it stands
(`0.1.0`), so `$NEXT` is that; say so in the report. Step 2 then changes nothing.

**Scope is `HEAD`, deliberately.** Only commits reachable from `HEAD` are releasing. Don't use `--all`:
it drags in unmerged branch work that isn't shipping. If you know specific work landed on another branch
that *is* part of this release, add that branch explicitly.

Most commit subjects are self-explanatory: summarise straight from them. Only `git show <hash>` a commit
when its subject is genuinely opaque. Skip noise entirely (WIP commits, plumbing a user would never
notice), and collapse related commits into the single *net* change they add up to (see "What to write").

### 2. Bump the csproj

Edit the `<Version>` element in `src/Remembar.App/Remembar.App.csproj` to `$NEXT` (no `v` prefix). Leave
everything else untouched; set it to `$NEXT` whatever its current value.

### 3. Backfill any missing tagged versions

A version can be tagged without ever getting a changelog section. From the tag list in step 1, find tags
with **no** matching `## [v…]` heading in `CHANGELOG.md`. For each missing tag (oldest first), get its
commits and date in one call, scoped to that tag's range:

```bash
# fill in <prev_tag> and <tag>; the last line gives the heading date
git log <prev_tag>..<tag> --no-merges --date=short --pretty=format:'%h %ad %s'; \
  git log -1 --format='HEADING_DATE=%cd' --date=short <tag>
```

Insert each backfilled `## [v<tag>] - YYYY-MM-DD` (its own tag date, not today) in the correct
reverse-chronological slot, applying the same rules below. Do every missing tag, not just the latest.

### 4. Rewrite the changelog

In `CHANGELOG.md`:

- **Create a new section** directly under `## [Unreleased]`, titled `## [v$NEXT] - YYYY-MM-DD` using
  today's date.
- Fill it with the summarised, user-facing bullets from step 1. **Fold in** anything already sitting in
  the `[Unreleased]` section: those changes are part of this release. (Before the first release, the
  whole history lives in `[Unreleased]`, so the first section is mostly a tidy of that.)
- **Clear the `[Unreleased]` section** so it sits empty (keep the `## [Unreleased]` heading and the `---`
  separators; just remove its bullets).
- Preserve the file's format exactly: heading style, the `---` separators, newest version on top.

#### What to write

- **Write for the end user, not the developer.** Describe what changed for someone *using* Remembar.
  Mention implementation details only when they matter to the user ("your tasks carry over"). Internal
  refactors, file moves and plumbing don't get a bullet.
- **The UI's words:** it's a **task** (never "to-do") and **done** (never "complete/completed").
- **Keep bullets snappy.** This is the rule that gets ignored most, so enforce it hard: a short phrase,
  roughly ten words or fewer, one line. Cut "now", "the ability to", "you can now". Drop trailing "so you
  can…" rationale. After drafting, reread every bullet and shorten any that runs long.
- **Describe the cumulative change, not the commit trail.** A section is the net difference from the
  previous version. A feature added, fixed and tweaked across several commits is *one* bullet describing
  the finished feature. Never list fixes to something that didn't exist in the last release.

#### Tone: keep the dry humour

Deadpan and self-aware, in the family style of perch's changelog, e.g.:

> - Settings scrolls (it previously had other ideas)
> - The strip works on any edge (gravity is no longer a design constraint)

Write straight bullets for ordinary changes; save the parenthetical asides for the moments that earn
them. Don't force a joke into every line, and never invent changes for the sake of a punchline.

### 5. Report back

Print, plainly:

- The next version number (e.g. `v0.1.1`), or that this is the first release at the csproj's `v0.1.0`.
- The exact changelog entries you wrote for that version.
- Any backfilled tagged versions, with their entries.

## Notes

- This skill does **not** commit, tag or push. It only edits the two files and reports. Then commit the
  bump, and `/release-next-version` PRs, merges and tags it (or run `publish.bat`, which reads the version
  from the csproj, for a local build).
- Only the patch component is bumped. If the user wants a minor or major bump they'll say so; follow
  their instruction instead.
