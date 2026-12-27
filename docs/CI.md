# CI

`.github/workflows/ci.yml` runs on PRs into and pushes to `dev`, `beta` and `main`:

- `build-and-test`: Release build of `Cinder.sln`, then `scripts/ci-test.sh`. It runs the whole
  suite once, then re-runs each failed test alone, up to two more times. A few tests (tools face/mood,
  voice, schedule dash, RPC server, filter, three desktop paint tests) leak static state into each
  other and only pass alone. If a test fails alone too, the job fails. More than
  25 failures or a crashed test host fail it as well.
- `format-and-scan`: the diff must not add tokens, private keys, LAN addresses outside the
  placeholder ranges or conflict markers. Shellcheck and the auto-update tests run here too.
- `large-files`: nothing over 10 MB.

`.github/workflows/release.yml` runs after CI passes on a push to `dev`, `beta` or `main` and
publishes `cinder-linux-x64.tar.gz` with its `.sha256`:

| branch | release | |
|---|---|---|
| `main` | `main-<short sha>` | marked latest, this is stable |
| `beta` | `beta-<short sha>` | prerelease |
| `dev` | `dev-<short sha>` | prerelease |

After a beta or dev release, older prereleases of that channel are deleted (with their tags) so
only the newest 3 stay. Main releases are never pruned. You can also start it by hand from the
Actions tab on any of the three branches.

`workflow_run` starts the release workflow, and GitHub always reads that file from the default
branch (`main`). So a change to `release.yml` does nothing for automatic releases until it's on
`main`.

CI checks out the cinder-ui branch with the same name (`dev`, `beta` or `main`) for the tests that
need it, and `main` for anything else.

## Tests that need cinder-ui

The dashboard, avatar, activity, scene, site, shell and Kestrel tests read files from a
`cinder-ui` checkout next to this repo (`../cinder-ui/ui`, `desktop_apps.json`, the avatar fixture).
CI just checks cinder-ui out. While cinder-ui is private that fails, and CI carries on with a warning
on the run and skips the tests listed in `scripts/ci-needs-ui.txt`. They'll run once it's public.
