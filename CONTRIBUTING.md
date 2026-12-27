# Contributing to cinder

Everything goes through pull requests. Nobody pushes to `dev`, `beta` or `main` directly, me included.

## Branches

- `dev`: the newest stuff, it may break. Every feature PR goes here and it publishes a `dev-<sha>` prerelease.
- `beta`: for testing. It gets `dev` by PR when there's something worth trying, and publishes a `beta-<sha>` prerelease.
- `main`: stable and the default branch. It gets `beta` by PR once that held up, and publishes the `main-<sha>` latest release.

## Workflow

1. Branch off the latest `dev`:
   - `feat/<short-name>` for new things
   - `fix/<short-name>` for bug fixes
   - `chore/<short-name>` for CI, deps, docs, cleanup
2. Commit in small steps with short messages (`Fix gpu queue retry`, `Add voice test`).
3. Run the tests locally:
   ```
   dotnet build Cinder.sln -c Release
   scripts/ci-test.sh
   ```
   `scripts/ci-test.sh` runs the whole suite and runs any failed test again on its own, because a few
   tests leak static state into each other. If it fails alone too it's really broken.
4. Push the branch and open a PR against `dev`. Fill in the template.
5. CI has to be green: `build-and-test` (build and tests), `format-and-scan` (secrets, LAN addresses,
   conflict markers in the diff) and `large-files` (nothing over 10 MB).
6. Squash merge, delete the branch.
7. Moving a channel up is its own PR: `dev` -> `beta`, later `beta` -> `main`. Merge those with a merge commit, not a squash, so the branches keep sharing history.

## Reviews

- Every PR needs one approving review from a code owner (`.github/CODEOWNERS`).
- Check that it's correct first, then look for private info. Style comes last.
- If you push after an approval it needs another look. Resolve open conversations before merging.
- Keep PRs small enough to read in one go, and split up big work.

## Private info rule

This repo is a cleaned up copy of my real bot, so none of this can ever end up in it:

- secrets: tokens, API keys, passwords, private keys, `.env` / `cinder.env` files,
- real Discord IDs, usernames or handles,
- real IPs, hostnames or domains of the home network or servers,
- personal info about anyone.

Use the placeholders that are already here: the owner is `ned`, domains are `example.com`, IDs are
obviously fake, LAN addresses are `192.168.1.x` or `192.168.10.x`. Fake tokens in tests must look
fake (`abcdefgh...`, `fake...`) so the scan skips them. Real values come from env files that are
never committed.

If a secret ever gets pushed, rotate it before you clean it out of git.
